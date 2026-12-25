namespace MindAttic.SideBar.Mesh;

/// <summary>
/// Row ownership enforced by the shared database (docs/MESH_ARCHITECTURE.md b, M.ORCH-T2600). Every node login may write every
/// table's rows, so without this any node could write another machine's <c>mesh_members</c> row (its gateway URL, pin or join nonce) and pass
/// <c>/mesh/join</c> as that machine. A trigger on each table keyed by machine (<c>mesh_members</c>, <c>mesh_burn</c>,
/// <c>mesh_logins</c>, <c>mesh_machine_stats</c>, <c>mesh_agents</c>, <c>mesh_builds</c>, <c>mesh_resources</c>, <c>mesh_accounts</c>, <c>mesh_repo_pushes</c>) fails any insert or update of machine X's row unless the connection's original login is <c>mesh_X</c>, or the
/// caller is a sysadmin or the database's owner (the administrator, who could drop the trigger anyway). The one change anyone may
/// make to another machine's <c>mesh_members</c> row is clearing its join nonce, which is how an admitting peer spends it
/// (<see cref="MeshMembers.SpendNonce"/>). The caller comes from <c>dbo.mesh_caller()</c> and <c>dbo.mesh_caller_is_admin()</c>
/// (<c>ORIGINAL_LOGIN()</c>, which <c>EXECUTE AS</c> can't change, or the node the hub's Gateway runs a call for, M.ORCH-T5166), made only when missing so a test database can swap them.
/// Node logins hold data rights only (M.ORCH-T2604), so none can drop a trigger; <see cref="MeshSchema"/> makes them.
/// </summary>
public static class MeshOwners
{
    private static string Guard(string table, string column = "machine", string events = "INSERT, UPDATE") => $$"""
        CREATE TRIGGER dbo.{{table}}_owner ON dbo.{{table}} AFTER {{events}} AS
        BEGIN
            SET NOCOUNT ON;
            IF dbo.mesh_caller_is_admin() = 1 RETURN;
            DECLARE @me NVARCHAR(128) = UPPER(ISNULL(dbo.mesh_caller(), N''));
            {{(table == "mesh_members" ? NonceSpend : "")}}
            IF EXISTS (SELECT 1 FROM inserted WHERE UPPER(N'mesh_' + {{column}}) <> @me) OR EXISTS (SELECT 1 FROM deleted WHERE UPPER(N'mesh_' + {{column}}) <> @me)
                THROW 51000, N'a mesh machine writes only its own rows (its login is mesh_ and its machine name)', 1;
        END
        """;

    /// <summary><c>mesh_mail</c> (M.ORCH-T2716): a machine inserts only rows it sends (<c>from_machine</c> is itself); only the
    /// recipient machine updates a row, and only its receipts (<c>delivered_at</c>, <c>delivered_to</c>, <c>read_at</c>); the sender
    /// or the recipient may delete it.</summary>
    private const string MailGuard = """
        CREATE TRIGGER dbo.mesh_mail_owner ON dbo.mesh_mail AFTER INSERT, UPDATE, DELETE AS
        BEGIN
            SET NOCOUNT ON;
            IF dbo.mesh_caller_is_admin() = 1 RETURN;
            DECLARE @me NVARCHAR(128) = UPPER(ISNULL(dbo.mesh_caller(), N''));
            IF NOT EXISTS (SELECT 1 FROM deleted)
            BEGIN
                IF EXISTS (SELECT 1 FROM inserted WHERE UPPER(N'mesh_' + from_machine) <> @me)
                    THROW 51000, N'a mesh machine sends mail only as itself (from_machine is its own name)', 1;
                RETURN;
            END
            IF NOT EXISTS (SELECT 1 FROM inserted)
            BEGIN
                IF EXISTS (SELECT 1 FROM deleted WHERE UPPER(N'mesh_' + from_machine) <> @me AND UPPER(N'mesh_' + to_machine) <> @me)
                    THROW 51000, N'only the sending or receiving machine deletes mesh mail', 1;
                RETURN;
            END
            IF UPDATE(id) OR UPDATE(from_machine) OR UPDATE(from_agent) OR UPDATE(from_session) OR UPDATE(to_machine) OR UPDATE(to_agent)
                    OR UPDATE(to_session) OR UPDATE(to_folder) OR UPDATE(unit) OR UPDATE(body) OR UPDATE(created_at)
                    OR EXISTS (SELECT 1 FROM deleted WHERE UPPER(N'mesh_' + to_machine) <> @me)
                THROW 51000, N'only the receiving machine changes mesh mail, and only its delivered and read receipts', 1;
        END
        """;

    /// <summary><c>mesh_databases</c> (M.ORCH-T3236): a machine writes the rows it hosts, and any paired machine (one with a
    /// <c>mesh_members</c> row) also writes a <c>remote</c> row whose host is no mesh machine, such as an app's database on
    /// mindattic-01 (<see cref="AppLogins"/>); a row hosted by another machine stays that machine's own.</summary>
    private const string DatabasesGuard = """
        CREATE TRIGGER dbo.mesh_databases_owner ON dbo.mesh_databases AFTER INSERT, UPDATE, DELETE AS
        BEGIN
            SET NOCOUNT ON;
            IF dbo.mesh_caller_is_admin() = 1 RETURN;
            DECLARE @me NVARCHAR(128) = UPPER(ISNULL(dbo.mesh_caller(), N''));
            DECLARE @paired BIT = CASE WHEN EXISTS (SELECT 1 FROM dbo.mesh_members WHERE UPPER(N'mesh_' + machine) = @me) THEN 1 ELSE 0 END;
            IF EXISTS (SELECT 1 FROM inserted r WHERE UPPER(N'mesh_' + host_machine) <> @me AND NOT (@paired = 1 AND r.kind = N'remote'
                    AND NOT EXISTS (SELECT 1 FROM dbo.mesh_members m WHERE UPPER(m.machine) = UPPER(r.host_machine))))
                OR EXISTS (SELECT 1 FROM deleted r WHERE UPPER(N'mesh_' + host_machine) <> @me AND NOT (@paired = 1 AND r.kind = N'remote'
                    AND NOT EXISTS (SELECT 1 FROM dbo.mesh_members m WHERE UPPER(m.machine) = UPPER(r.host_machine))))
                THROW 51000, N'a mesh machine writes only the databases it hosts, or as a paired machine a remote one no mesh machine hosts', 1;
        END
        """;

    /// <summary>A <c>mesh_databases</c> trigger made before remote rows (M.ORCH-T3236) is dropped to be made again with them.</summary>
    private const string RenewDatabasesGuard = """
        IF OBJECT_ID(N'dbo.mesh_databases_owner') IS NOT NULL
                AND OBJECT_DEFINITION(OBJECT_ID(N'dbo.mesh_databases_owner')) NOT LIKE N'%remote%'
        BEGIN TRY DROP TRIGGER dbo.mesh_databases_owner; END TRY
        BEGIN CATCH IF ERROR_NUMBER() <> 3701 THROW; END CATCH;
        """;

    private const string NonceSpend = """
        IF EXISTS (SELECT 1 FROM deleted) AND NOT EXISTS (SELECT 1 FROM inserted WHERE join_nonce IS NOT NULL)
                AND NOT (UPDATE(machine) OR UPDATE(protocol) OR UPDATE(version) OR UPDATE(key_fingerprint) OR UPDATE(joined) OR UPDATE(last_seen)
                         OR UPDATE(gateway_url) OR UPDATE(gateway_pin) OR UPDATE(display_name) OR UPDATE(runtime_id))
                RETURN;
        """;

    private static string Create(string name, string sql, string? when = null) => $"""
        IF OBJECT_ID(N'dbo.{name}') IS NULL{(when is null ? "" : " AND " + when)}
        BEGIN TRY EXEC(N'{sql.Replace("'", "''")}'); END TRY
        BEGIN CATCH IF ERROR_NUMBER() <> 2714 THROW; END CATCH;
        """;

    /// <summary>A <c>mesh_members</c> trigger made before <c>display_name</c> (M.ORCH-T2615) or <c>runtime_id</c> (M.ORCH-T4751) is
    /// dropped to be made again with them.</summary>
    private const string RenewMembersGuard = """
        IF COL_LENGTH(N'dbo.mesh_members', N'display_name') IS NOT NULL AND COL_LENGTH(N'dbo.mesh_members', N'runtime_id') IS NOT NULL
                AND OBJECT_DEFINITION(OBJECT_ID(N'dbo.mesh_members_owner')) NOT LIKE N'%runtime_id%'
        BEGIN TRY DROP TRIGGER dbo.mesh_members_owner; END TRY
        BEGIN CATCH IF ERROR_NUMBER() <> 3701 THROW; END CATCH;
        """;

    /// <summary>The error number a trigger refuses another machine's row with.</summary>
    public const int NotYours = 51000;

    /// <summary>The schema version whose caller functions read <see cref="MeshConfig.CallerKey"/> (M.ORCH-T5166).</summary>
    public const int CallerContextVersion = 19;

    private const string Administrator = "(IS_SRVROLEMEMBER(N'sysadmin') = 1 OR ORIGINAL_LOGIN() = (SELECT SUSER_SNAME(owner_sid) FROM sys.databases WHERE database_id = DB_ID()))";

    /// <summary>The caller: the node the hub's Gateway named for this connection (<see cref="MeshConfig.StampCaller"/>), believed only
    /// from the administrator, since any login may set its own session context; the original login otherwise.</summary>
    private const string CallerFunction = $"""
        FUNCTION dbo.mesh_caller() RETURNS NVARCHAR(128) AS BEGIN
            RETURN CASE WHEN SESSION_CONTEXT(N'{MeshConfig.CallerKey}') IS NOT NULL AND {Administrator}
                THEN CONVERT(NVARCHAR(128), SESSION_CONTEXT(N'{MeshConfig.CallerKey}')) ELSE ORIGINAL_LOGIN() END;
        END
        """;

    /// <summary>Whether the caller is the administrator doing its own work, not a node's.</summary>
    private const string AdminFunction = $"""
        FUNCTION dbo.mesh_caller_is_admin() RETURNS BIT AS BEGIN
            RETURN CASE WHEN SESSION_CONTEXT(N'{MeshConfig.CallerKey}') IS NULL AND {Administrator} THEN 1 ELSE 0 END;
        END
        """;

    /// <summary>Alters a function made before <see cref="CallerContextVersion"/>, known by <paramref name="old"/> in its text; one a test
    /// database swapped in is left alone.</summary>
    private static string Renew(string name, string old, string function) => $"""
        IF OBJECT_DEFINITION(OBJECT_ID(N'dbo.{name}')) LIKE N'%{old.Replace("'", "''")}%'
                AND OBJECT_DEFINITION(OBJECT_ID(N'dbo.{name}')) NOT LIKE N'%{MeshConfig.CallerKey}%'
            EXEC(N'{("ALTER " + function).Replace("'", "''")}');
        """;

    /// <summary>The caller functions and every trigger whose table (and, for <c>mesh_members</c>, whose gateway columns) exists;
    /// idempotent and safe to run from every machine at once.</summary>
    public static readonly string Schema = string.Join("\n",
        RenewMembersGuard,
        RenewDatabasesGuard,
        Renew("mesh_caller", "RETURN ORIGINAL_LOGIN();", CallerFunction),
        Renew("mesh_caller_is_admin", "OR ORIGINAL_LOGIN() = (SELECT SUSER_SNAME(owner_sid)", AdminFunction),
        Create("mesh_caller", "CREATE " + CallerFunction),
        Create("mesh_caller_is_admin", "CREATE " + AdminFunction),
        Create("mesh_members_owner", Guard("mesh_members"),
            "COL_LENGTH(N'dbo.mesh_members', N'join_nonce') IS NOT NULL AND COL_LENGTH(N'dbo.mesh_members', N'display_name') IS NOT NULL"
            + " AND COL_LENGTH(N'dbo.mesh_members', N'runtime_id') IS NOT NULL"),
        Create("mesh_burn_owner", Guard("mesh_burn"), "OBJECT_ID(N'dbo.mesh_burn') IS NOT NULL"),
        Create("mesh_logins_owner", Guard("mesh_logins"), "OBJECT_ID(N'dbo.mesh_logins') IS NOT NULL"),
        Create("mesh_machine_stats_owner", Guard("mesh_machine_stats"), "OBJECT_ID(N'dbo.mesh_machine_stats') IS NOT NULL"),
        Create("mesh_agents_owner", Guard("mesh_agents", events: "INSERT, UPDATE, DELETE"), "OBJECT_ID(N'dbo.mesh_agents') IS NOT NULL"),
        Create("mesh_mail_owner", MailGuard, "OBJECT_ID(N'dbo.mesh_mail') IS NOT NULL"),
        Create("mesh_databases_owner", DatabasesGuard, "OBJECT_ID(N'dbo.mesh_databases') IS NOT NULL"),
        Create("mesh_builds_owner", Guard("mesh_builds", events: "INSERT, UPDATE, DELETE"), "OBJECT_ID(N'dbo.mesh_builds') IS NOT NULL"),
        Create("mesh_resources_owner", Guard("mesh_resources", events: "INSERT, UPDATE, DELETE"), "OBJECT_ID(N'dbo.mesh_resources') IS NOT NULL"),
        Create("mesh_accounts_owner", Guard("mesh_accounts", events: "INSERT, UPDATE, DELETE"), "OBJECT_ID(N'dbo.mesh_accounts') IS NOT NULL"),
        Create("mesh_repo_pushes_owner", Guard("mesh_repo_pushes", events: "INSERT, UPDATE, DELETE"), "OBJECT_ID(N'dbo.mesh_repo_pushes') IS NOT NULL"));
}
