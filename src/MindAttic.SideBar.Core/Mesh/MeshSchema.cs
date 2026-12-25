using System.Collections.Concurrent;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// The shared mesh database's whole schema as one idempotent script (M.ORCH-T2604, docs/MESH_ARCHITECTURE.md b): the claims,
/// members, burn and login tables, the shared organization tables, the row-ownership functions and triggers
/// (<see cref="MeshOwners"/>), and last the <c>mesh_schema</c> row naming <see cref="Version"/>. Node logins hold only data
/// rights, so they can neither change the schema nor drop a trigger: the owner applies <see cref="Script"/> as the server's
/// administrator through setup-node.ps1's Tailscale SSH step (<c>orchestrator mesh schema --print</c>). At run time
/// <see cref="Ensure"/> asks one question, and runs the script only when the database is behind this build and the caller may
/// change it (the database's owner, as a test's throwaway database's maker is); otherwise it fails naming the owner step, unless
/// the database is at least <see cref="Required"/>: then this build runs on it without the later versions' features
/// (<see cref="Has"/>), and <see cref="Behind"/> says to run setup-node (M.ORCH-T2615).
/// </summary>
public static class MeshSchema
{
    /// <summary>The schema this build needs; one more with every change to <see cref="Script"/>.</summary>
    public const int Version = 20;

    /// <summary>The oldest schema this build still runs on: version 2 (M.ORCH-T2615) only adds <c>mesh_members.display_name</c>
    /// and <c>mesh_machine_stats</c>, version 3 (M.ORCH-T2624) <c>mesh_pins</c>, which a node on an older database goes
    /// without (no pins are set or enforced there), version 4 (M.ORCH-T2631, T2637, T2641) <c>mesh_meta</c>'s restore epoch,
    /// <c>mesh_claims.request_id</c> and <c>mesh_pins.hard</c>/<c>expires</c>, every one a new table or a nullable column, so a
    /// version 3 build keeps working on it and this build on a version 3 database goes without them, and version 5
    /// (M.ORCH-T2716) the new tables <c>mesh_agents</c>, <c>mesh_mail</c> and <c>mesh_databases</c> with their owner triggers,
    /// which no older build writes, and version 6 (M.ORCH-T2736) the new table <c>mesh_builds</c> with its owner trigger, and version 7 (M.ORCH-T2771)
    /// the new table <c>mesh_resources</c> with its owner trigger, and version 8 (M.ORCH-T2814) nullable display name and usage
    /// columns on <c>mesh_logins</c>, and version 9 (M.ORCH-T2812) the new table <c>mesh_accounts</c> with its owner trigger, and version 10 (M.ORCH-T3018) the
    /// shared UI state (<see cref="MeshUiState"/>): the <c>mesh_ui_rev</c> sequence, the new tables <c>mesh_ui_state</c> and
    /// <c>mesh_ui_ops_seen</c>, the <c>set_by</c> trigger and the <c>mesh_ui_set</c> procedure, which no older build uses, and version 11
    /// (<see cref="MeshOrgTables.AgentsVersion"/>, M.ORCH-T3046) the new shared table <c>agents</c>, which an older build never
    /// reads there and this build on an older database keeps in each machine's own store, and version 12
    /// (<see cref="MeshResources.AdmissionSchemaVersion"/>, M.ORCH-T3138) nullable commit, handle and admission columns on
    /// <c>mesh_resources</c>, which an older build neither writes nor reads and this build on an older database goes without, and
    /// version 13 (M.ORCH-T3236) the <c>mesh_databases</c> owner trigger made again to let a paired machine write a <c>remote</c>
    /// row no mesh machine hosts, which only widens what a node may write, and version 14
    /// (<see cref="MeshRepoPushes.SchemaVersion"/>, M.ORCH-T3436) the new table <c>mesh_repo_pushes</c> with its owner trigger, which
    /// an older build never touches and this build on an older database goes without (its catch-up reads only the peers), and version 15
    /// (<see cref="MeshLogins.StatusSchemaVersion"/>, M.ORCH-T3541) a nullable status column on <c>mesh_logins</c>, which an older
    /// build neither writes nor reads and this build on an older database goes without (a login's status reads as unknown), and
    /// version 16 (<see cref="MeshMembers.RuntimeIdVersion"/>, M.ORCH-T4751) a nullable <c>runtime_id</c> column on <c>mesh_members</c>
    /// with the <c>mesh_members</c> owner trigger made again to cover it, which an older build neither writes nor reads and this build
    /// on an older database goes without (a node's OS reads as unknown), and version 17 (<see cref="MeshLogins.PlanSchemaVersion"/>,
    /// M.ORCH-T5329) a nullable <c>plan_name</c> column on <c>mesh_logins</c>, which an older build neither writes nor reads and this
    /// build on an older database goes without (a peer's account kinds read as unknown), and version 18 (M.ORCH-T5366) the <c>seat</c> column
    /// on the shared <c>members</c> table, which an older build neither writes nor reads and this build on an older database goes without
    /// (every member reads as a Team seat, and none can be set to not be one), and version 19
    /// (<see cref="MeshOwners.CallerContextVersion"/>, M.ORCH-T5166) the owner triggers' caller functions made again to take the node a
    /// hub's Gateway runs a call for from the session context, which changes nothing for a connection that sets none, and version 20
    /// (<see cref="MeshHubRequests.SchemaVersion"/>, M.ORCH-T5597) the new table <c>mesh_hub_requests</c> with its trigger, which only the
    /// hub's Gateway uses.</summary>
    public const int Required = 1;

    /// <summary>The one line a node whose shared database is behind this build shows and logs.</summary>
    public const string UpdateNotice = "update the shared schema on the machine whose SQL Server holds MindAttic.Mesh: there, " +
        "`orchestrator mesh schema --apply` (or setup-node.ps1) applies it to its own SQL Server as its administrator";

    /// <summary>What the caller found: the database's schema version (0 when it has none) and whether this login may change
    /// the schema (<c>db_owner</c>, a database CONTROL grant or a sysadmin), and whether it is <c>db_owner</c> itself.</summary>
    public sealed record State(int Version, bool CanChange, bool DbOwner);

    private static string Exec(string sql) => $"EXEC(N'{sql.Replace("'", "''", StringComparison.Ordinal)}');";

    private static string OrgTable((string Table, string Columns, string? Index) t) =>
        $"IF OBJECT_ID(N'dbo.{t.Table}') IS NULL " + Exec($"CREATE TABLE dbo.{t.Table} ({t.Columns});" + (t.Index is null ? "" : " " + t.Index));

    /// <summary>Every step, each in a batch of its own (so one may use what an earlier one made) and each made only when
    /// missing: safe to run again, and from two places at once.</summary>
    public static readonly string Script = string.Join("\n", Steps());

    private static IEnumerable<string> Steps()
    {
        yield return Exec(MeshClaims.Schema);
        yield return Exec(MeshMembers.Schema);
        yield return Exec(MeshBurn.Schema);
        yield return Exec(MeshLogins.Schema);
        yield return Exec(MeshLogins.UsageSchema);
        yield return Exec(MeshLogins.StatusSchema);
        yield return Exec(MeshLogins.PlanSchema);
        yield return Exec(MeshStats.Schema);
        yield return Exec(MeshPins.Schema);
        yield return Exec(MeshAgents.Schema);
        yield return Exec(MeshMail.Schema);
        yield return Exec(MeshDatabases.Schema);
        yield return Exec(MeshBuilds.Schema);
        yield return Exec(MeshResources.Schema);
        yield return Exec(MeshResources.AdmissionSchema);
        yield return Exec(MeshAccounts.Schema);
        yield return Exec(MeshRepoPushes.Schema);
        foreach (var t in OrchestratorServer.Tables.Where(t => MeshOrgTables.Tables.Contains(t.Table) && t.Table != Sessions.AgentBook.Table))
            yield return OrgTable(t);
        yield return Exec("IF COL_LENGTH(N'dbo.members', N'seat') IS NULL ALTER TABLE dbo.members ADD seat BIGINT NOT NULL DEFAULT 1;");
        yield return Exec(MeshOwners.Schema);
        yield return Exec(MeshHubRequests.Schema);
        yield return Exec(MeshUiState.Schema);
        yield return OrgTable(OrchestratorServer.Tables.Single(t => t.Table == Sessions.AgentBook.Table));
        yield return "IF OBJECT_ID(N'dbo.mesh_schema') IS NULL CREATE TABLE dbo.mesh_schema (version INT NOT NULL);";
        yield return Exec($"IF NOT EXISTS (SELECT 1 FROM dbo.mesh_schema WHERE version >= {Version}) BEGIN DELETE dbo.mesh_schema; INSERT dbo.mesh_schema (version) VALUES ({Version}); END");
    }

    private const string StateQuery = """
        DECLARE @v INT = 0;
        IF OBJECT_ID(N'dbo.mesh_schema') IS NOT NULL SELECT @v = ISNULL(MAX(version), 0) FROM dbo.mesh_schema;
        SELECT @v,
            CASE WHEN IS_ROLEMEMBER(N'db_owner') = 1 OR HAS_PERMS_BY_NAME(DB_NAME(), N'DATABASE', N'CONTROL') = 1 OR IS_SRVROLEMEMBER(N'sysadmin') = 1 THEN 1 ELSE 0 END,
            CASE WHEN IS_ROLEMEMBER(N'db_owner') = 1 THEN 1 ELSE 0 END;
        """;

    /// <summary>The schema version on <paramref name="connection"/>'s database and what its login may do there.</summary>
    public static State Read(SqlConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = StateQuery;
        using var reader = command.ExecuteReader();
        reader.Read();
        return new(reader.GetInt32(0), reader.GetInt32(1) == 1, reader.GetInt32(2) == 1);
    }

    /// <summary>Why a database at <paramref name="state"/> can't be used by this build from this login, or null when it can
    /// (current already, or this login may bring it up to date).</summary>
    public static string? Refusal(State state) => state.Version >= Required || state.CanChange ? null :
        $"The shared mesh database's schema is version {state.Version}, this build needs {Version}, and this machine's SQL login " +
        "holds only data rights, so it can't change it. The owner applies it on the machine whose SQL Server holds MindAttic.Mesh: " +
        "there, `orchestrator mesh schema --apply` (or setup-node.ps1) runs it on its own SQL Server as its administrator " +
        "(M.ORCH-T5370); see docs/MESH_ARCHITECTURE.md.";

    private static readonly ConcurrentDictionary<string, int> Found = new(StringComparer.Ordinal);

    /// <summary>Brings <paramref name="connection"/>'s database up to <see cref="Version"/> the first time in each process for
    /// <paramref name="key"/> (the connection string as configured), and asks again on every call while it stays behind, so a node
    /// picks up the owner step's update without a restart. Throws <see cref="MeshSchemaException"/> when it's behind
    /// <see cref="Required"/> and this login can't change it, <see cref="SqlException"/> when the database can't be reached.</summary>
    public static void Ensure(SqlConnection connection, string key)
    {
        if (Found.TryGetValue(key, out var found) && found >= Version) return;
        var state = Read(connection);
        if (state.Version < Version && state.CanChange && IsSpokeHere()) state = state with { CanChange = false };
        if (Refusal(state) is { } refusal) throw new MeshSchemaException(refusal);
        if (state.Version < Version && state.CanChange)
        {
            using var command = connection.CreateCommand();
            command.CommandText = Script;
            command.ExecuteNonQuery();
            Record(key, Version);
        }
        else Record(key, state.Version);
    }

    /// <summary>The store settings this process loaded last, which say whether this machine is a spoke.</summary>
    internal static MeshHubOptions? Hub { get; set; }

    /// <summary>Whether this machine is a spoke, which never runs DDL whatever its login may do (M.ORCH-T5171).</summary>
    private static bool IsSpokeHere() => Hub is { Access: MeshHubOptions.Hub } hub && hub.IsSpoke(MeshConfig.Load()?.Machine ?? Environment.MachineName);

    /// <summary><see cref="Ensure"/> for a spoke (M.ORCH-T5171): notes the version <paramref name="hub"/> answers for
    /// <paramref name="key"/>, asked again on every call while it is behind this build, and changes nothing. Throws
    /// <see cref="MeshSchemaException"/> naming the owner step when it's behind <see cref="Required"/>, and
    /// <see cref="MeshStoreException"/> when the hub can't answer.</summary>
    internal static void EnsureHub(IMeshStore hub, string key)
    {
        if (Found.TryGetValue(key, out var found) && found >= Version) return;
        var version = Task.Run(() => hub.SchemaVersionAsync()).GetAwaiter().GetResult();
        if (version < Required) throw new MeshSchemaException($"The hub's shared mesh schema is version {version}, this build needs {Version}: {UpdateNotice}");
        Record(key, version);
    }

    /// <summary>Notes the schema version <paramref name="key"/>'s database has, keeping at most <see cref="CacheBound.Max"/>
    /// databases (M.ORCH-T3188); a dropped one is just asked again.</summary>
    internal static void Record(string key, int version)
    {
        Found[key] = version;
        CacheBound.Trim(Found, key);
    }

    /// <summary>How many databases' versions are noted.</summary>
    internal static int FoundCount => Found.Count;

    /// <summary>Whether <paramref name="key"/>'s database, as <see cref="Ensure"/> last found it, has <paramref name="version"/>'s
    /// tables and columns.</summary>
    public static bool Has(string key, int version) => Found.TryGetValue(key, out var found) && found >= version;

    /// <summary>The one-line notice while <paramref name="key"/>'s database is behind this build (it runs, without the newer
    /// features), or null when it's current or hasn't been asked yet.</summary>
    public static string? Behind(string key) => Found.TryGetValue(key, out var found) && found < Version
        ? $"Shared mesh schema is version {found}, this build's is {Version}: {UpdateNotice}" : null;
}

/// <summary>The shared mesh database is behind this build and this machine's login can't bring it up to date: the owner step
/// (setup-node.ps1) has to (M.ORCH-T2604).</summary>
public sealed class MeshSchemaException(string message) : InvalidOperationException(message);
