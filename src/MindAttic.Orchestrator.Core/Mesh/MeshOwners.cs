namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Row ownership enforced by the shared database (docs/MESH_ARCHITECTURE.md b, M.ORCH-T2600). Every node login may write every
/// table's rows, so without this any node could write another machine's <c>mesh_members</c> row (its gateway URL, pin or join nonce) and pass
/// <c>/mesh/join</c> as that machine. A trigger on each table keyed by machine (<c>mesh_members</c>, <c>mesh_burn</c>,
/// <c>mesh_logins</c>, <c>mesh_machine_stats</c>) fails any insert or update of machine X's row unless the connection's original login is <c>mesh_X</c>, or the
/// caller is a sysadmin or the database's owner (the administrator, who could drop the trigger anyway). The one change anyone may
/// make to another machine's <c>mesh_members</c> row is clearing its join nonce, which is how an admitting peer spends it
/// (<see cref="MeshMembers.SpendNonce"/>). The caller comes from <c>dbo.mesh_caller()</c> and <c>dbo.mesh_caller_is_admin()</c>
/// (<c>ORIGINAL_LOGIN()</c>, which <c>EXECUTE AS</c> can't change), made only when missing so a test database can swap them.
/// Node logins hold data rights only (M.ORCH-T2604), so none can drop a trigger; <see cref="MeshSchema"/> makes them.
/// </summary>
public static class MeshOwners
{
    private static string Guard(string table) => $$"""
        CREATE TRIGGER dbo.{{table}}_owner ON dbo.{{table}} AFTER INSERT, UPDATE AS
        BEGIN
            SET NOCOUNT ON;
            IF dbo.mesh_caller_is_admin() = 1 RETURN;
            DECLARE @me NVARCHAR(128) = UPPER(ISNULL(dbo.mesh_caller(), N''));
            {{(table == "mesh_members" ? NonceSpend : "")}}
            IF EXISTS (SELECT 1 FROM inserted WHERE UPPER(N'mesh_' + machine) <> @me) OR EXISTS (SELECT 1 FROM deleted WHERE UPPER(N'mesh_' + machine) <> @me)
                THROW 51000, N'a mesh machine writes only its own rows (its login is mesh_ and its machine name)', 1;
        END
        """;

    private const string NonceSpend = """
        IF EXISTS (SELECT 1 FROM deleted) AND NOT EXISTS (SELECT 1 FROM inserted WHERE join_nonce IS NOT NULL)
                AND NOT (UPDATE(machine) OR UPDATE(protocol) OR UPDATE(version) OR UPDATE(key_fingerprint) OR UPDATE(joined) OR UPDATE(last_seen)
                         OR UPDATE(gateway_url) OR UPDATE(gateway_pin) OR UPDATE(display_name))
                RETURN;
        """;

    private static string Create(string name, string sql, string? when = null) => $"""
        IF OBJECT_ID(N'dbo.{name}') IS NULL{(when is null ? "" : " AND " + when)}
        BEGIN TRY EXEC(N'{sql.Replace("'", "''")}'); END TRY
        BEGIN CATCH IF ERROR_NUMBER() <> 2714 THROW; END CATCH;
        """;

    /// <summary>A <c>mesh_members</c> trigger made before <c>display_name</c> (M.ORCH-T2615) is dropped to be made again with it.</summary>
    private const string RenewMembersGuard = """
        IF COL_LENGTH(N'dbo.mesh_members', N'display_name') IS NOT NULL
                AND OBJECT_DEFINITION(OBJECT_ID(N'dbo.mesh_members_owner')) NOT LIKE N'%display_name%'
        BEGIN TRY DROP TRIGGER dbo.mesh_members_owner; END TRY
        BEGIN CATCH IF ERROR_NUMBER() <> 3701 THROW; END CATCH;
        """;

    /// <summary>The caller functions and every trigger whose table (and, for <c>mesh_members</c>, whose gateway columns) exists;
    /// idempotent and safe to run from every machine at once.</summary>
    public static readonly string Schema = string.Join("\n",
        RenewMembersGuard,
        Create("mesh_caller", "CREATE FUNCTION dbo.mesh_caller() RETURNS NVARCHAR(128) AS BEGIN RETURN ORIGINAL_LOGIN(); END"),
        Create("mesh_caller_is_admin", """
            CREATE FUNCTION dbo.mesh_caller_is_admin() RETURNS BIT AS BEGIN
                RETURN CASE WHEN IS_SRVROLEMEMBER(N'sysadmin') = 1
                    OR ORIGINAL_LOGIN() = (SELECT SUSER_SNAME(owner_sid) FROM sys.databases WHERE database_id = DB_ID()) THEN 1 ELSE 0 END;
            END
            """),
        Create("mesh_members_owner", Guard("mesh_members"),
            "COL_LENGTH(N'dbo.mesh_members', N'join_nonce') IS NOT NULL AND COL_LENGTH(N'dbo.mesh_members', N'display_name') IS NOT NULL"),
        Create("mesh_burn_owner", Guard("mesh_burn"), "OBJECT_ID(N'dbo.mesh_burn') IS NOT NULL"),
        Create("mesh_logins_owner", Guard("mesh_logins"), "OBJECT_ID(N'dbo.mesh_logins') IS NOT NULL"),
        Create("mesh_machine_stats_owner", Guard("mesh_machine_stats"), "OBJECT_ID(N'dbo.mesh_machine_stats') IS NOT NULL"));
}
