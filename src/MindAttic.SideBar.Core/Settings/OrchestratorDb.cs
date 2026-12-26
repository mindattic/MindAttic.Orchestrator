using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace MindAttic.SideBar.Settings;

/// <summary>
/// The orchestrator's SQLite database (M.ORCH-T490), kept in the MindAttic.Orchestrator repo and committed, as
/// MindAttic.Tickets keeps <c>data/Tickets.db</c>: <c>&lt;workspace&gt;\MindAttic.Orchestrator\data\orchestrator.db</c>, or the
/// file <see cref="EnvVar"/> names, so every process and worktree uses the main checkout's copy. Rollback journal (not WAL),
/// so the .db file alone holds every committed write and git commits it whole; <c>data/orchestrator.sql</c> beside it is a
/// readable dump (<see cref="Dump"/>) so its changes show up as text diffs. The schema is versioned by <c>PRAGMA user_version</c>:
/// each step in <see cref="Migrations"/> runs once, in order, so later tables (the rest of the orchestrator's JSON state) are
/// added as new steps.
/// Once <see cref="OrchestratorServer"/> is configured (M.ORCH-T658), that's true of none of it, the hooks reading SQL Server
/// too (M.ORCH-T5096): this file's tables — <c>usage_samples</c>, <c>pace_ledger</c> among them — was cleared at the
/// cutover (<see cref="OrchestratorMigration.ToServer"/>) and stays empty from then on, the server alone keeping it current;
/// the daemon's next start moves what only this file and <see cref="LocalPath"/> still hold into the server and renames both
/// aside (<see cref="OrchestratorMigration.RetireFiles"/>, M.ORCH-T5097), so nothing opens either but <c>orchestrator db back</c>
/// and <c>db migrate</c>.
/// <c>data/orchestrator.sql</c> keeps dumping the live store either way, so it (or <c>orchestrator db status</c> /
/// <c>orchestrator ledger</c>) is where to look for the current history — not a bare read of this file, which an empty
/// pace_ledger here correctly says nothing about (M.ORCH-T812: a stale, un-cleared copy of it once did, and was mistaken for
/// a daemon that had stopped closing windows).
/// </summary>
public sealed class OrchestratorDb(string path)
{
    /// <summary>The database file's path relative to the checkout root.</summary>
    public const string RelativePath = "data/orchestrator.db";
    /// <summary>The SQL text dump kept beside the database, relative to the checkout root, so the data diffs in git.</summary>
    public const string DumpRelativePath = "data/orchestrator.sql";
    /// <summary>Environment variable that overrides the database path (every process and worktree then shares that one file).</summary>
    public const string EnvVar = "MINDATTIC_ORCHESTRATOR_DB";

    /// <summary>The database every process uses: <see cref="EnvVar"/> when set, else the main checkout's
    /// <c>MindAttic.Orchestrator\data\orchestrator.db</c> under <paramref name="workspaceRoot"/> (never a worktree's), or a
    /// checkout's under one of the repo's earlier names (<see cref="Platform.SideBarNames.LegacyRepos"/>) while only that one has
    /// the file (M.ORCH-T5276). A folder holding the repo's solution goes first, so an archived MindAttic.Orchestrator.Legacy still
    /// named MindAttic.Orchestrator on a machine not renamed yet loses to its MindAttic.SideBar checkout.</summary>
    public static string DefaultPath(string? workspaceRoot = null)
    {
        if (Environment.GetEnvironmentVariable(EnvVar) is { Length: > 0 } env) return env;
        var root = workspaceRoot ?? MindAttic.Tickets.Workspace.DefaultRoot;
        var relative = RelativePath.Replace('/', System.IO.Path.DirectorySeparatorChar);
        return MindAttic.SideBar.Platform.SideBarNames.RepoFolders.Select(n => System.IO.Path.Combine(root, n))
                .OrderBy(d => System.IO.File.Exists(System.IO.Path.Combine(d, MindAttic.SideBar.Platform.SideBarNames.Solution)) ? 0 : 1)
                .Select(d => System.IO.Path.Combine(d, relative)).FirstOrDefault(System.IO.File.Exists)
            ?? System.IO.Path.Combine(MindAttic.SideBar.Platform.SideBarNames.RepoCheckout(root), relative);
    }

    /// <summary>Whether <paramref name="workspaceRoot"/> holds this repo's checkout, under its name or an earlier one.</summary>
    private static bool HasCheckout(string workspaceRoot) =>
        MindAttic.SideBar.Platform.SideBarNames.RepoFolders.Any(n => System.IO.Directory.Exists(System.IO.Path.Combine(workspaceRoot, n)));

    /// <summary>
    /// The database <see cref="JsonStore"/> keeps the orchestrator's settings and state in (M.ORCH-T524): <see cref="DefaultPath"/>
    /// under the default workspace, found before any setting is read (the workspace root is itself a setting). On a machine
    /// without a MindAttic.Orchestrator (or MindAttic.SideBar) checkout there, so no repo to commit it to, a machine-local <c>orchestrator.db</c> in
    /// <paramref name="fallbackDirectory"/> (the store's folder under <c>%APPDATA%</c>). The hooks find it the same way
    /// (<see cref="Setup.AgentGate"/>).
    /// </summary>
    public static string StatePath(string fallbackDirectory) =>
        Environment.GetEnvironmentVariable(EnvVar) is { Length: > 0 } env ? env
            // A client never writes the checkout's copy, which the host commits: its pull would be blocked (M.ORCH-T1473).
            : !Setup.MachineTopology.Current.UsesCheckoutDatabase ? Setup.MachineRole.ClientOrchestratorDb
            : HasCheckout(MindAttic.Tickets.Workspace.DefaultRoot)
                ? DefaultPath(MindAttic.Tickets.Workspace.DefaultRoot)
                : System.IO.Path.Combine(fallbackDirectory, "orchestrator.db");

    /// <summary>The one database every process opens (M.ORCH-T535): <see cref="StatePath"/> with the live store's folder as the
    /// fallback. Nothing opens <see cref="DefaultPath"/> under the configured workspace root, which would split the state across
    /// two files whenever that root isn't the default one or has no checkout.</summary>
    public static string LivePath => StatePath(JsonStore.LiveDirectory);

    /// <summary>The checkout <paramref name="dbPath"/> is committed in: the folder holding <c>data/orchestrator.db</c>, or null for
    /// a database kept anywhere else (the machine-local fallback, a file the environment names), which no sync commits.</summary>
    public static string? RepoOf(string dbPath)
    {
        var full = System.IO.Path.GetFullPath(dbPath);
        var data = System.IO.Path.GetDirectoryName(full);
        return string.Equals(System.IO.Path.GetFileName(full), "orchestrator.db", StringComparison.OrdinalIgnoreCase)
            && string.Equals(System.IO.Path.GetFileName(data), "data", StringComparison.OrdinalIgnoreCase)
            ? System.IO.Path.GetDirectoryName(data) : null;
    }

    /// <summary>The full path of the database file this instance opens.</summary>
    public string Path { get; } = System.IO.Path.GetFullPath(path);

    /// <summary>The readable dump written beside the database: <c>orchestrator.sql</c>.</summary>
    public string DumpPath => System.IO.Path.ChangeExtension(Path, ".sql");

    // ---- SQL Server, the store of record once configured (M.ORCH-T658) ----

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, OrchestratorServer> Servers = new(StringComparer.Ordinal);

    /// <summary>The one <see cref="OrchestratorServer"/> for <paramref name="connectionString"/>; the cache holds at most
    /// <see cref="CacheBound.Max"/> of them (M.ORCH-T3186).</summary>
    internal static OrchestratorServer ServerFor(string connectionString)
    {
        var server = Servers.GetOrAdd(connectionString, s => new OrchestratorServer(s));
        CacheBound.Trim(Servers, connectionString);
        return server;
    }

    /// <summary>How many servers, local stores and ready schemas are cached (M.ORCH-T3186).</summary>
    internal static (int Servers, int LocalStores) CachedCounts => (Servers.Count, LocalStores.Count);

    /// <summary>Whether this is the live database every process opens (not a test's or a scratch one), the one SQL Server
    /// takes over from.</summary>
    public bool IsLive => Environment.GetEnvironmentVariable(EnvVar) is not { Length: > 0 } &&
        string.Equals(Path, System.IO.Path.GetFullPath(LivePath), StringComparison.OrdinalIgnoreCase);

    /// <summary>The orchestrator's SQL Server database, the store of its data, when this is the live database and this machine
    /// has one configured (<see cref="OrchestratorServer.Configured"/>); null keeps everything in this SQLite file.</summary>
    public OrchestratorServer? Server => TestServer ?? (IsLive && Setup.MachineTopology.Current.UsesSqlServer && OrchestratorServer.Configured() is { } c ? ServerFor(c) : null);

    /// <summary>A scratch SQL Server database for a test's scratch file, which the live setting never reaches.</summary>
    internal OrchestratorServer? TestServer { get; init; }

    /// <summary>The tables SQL Server keeps that are copied into this file as well (<see cref="SyncMirror"/>): none any more, the
    /// hooks reading the settings and the assignments from SQL Server once it is configured (M.ORCH-T5096). The saved state rows
    /// stopped being copied first (M.ORCH-T5095).</summary>
    public static readonly string[] Mirrored = [];

    /// <summary>An open connection to the store of the orchestrator's data: SQL Server once configured, else this file.</summary>
    public DbConnection OpenData() => Server is { } server ? server.Open() : Open();

    /// <summary>
    /// Runs <paramref name="change"/> in one write transaction on the store of the orchestrator's data (its write lock taken at
    /// once, so writers queue rather than fail at commit), then rewrites the dump from what it committed. Nothing is copied into
    /// this file once SQL Server is configured: the hooks read SQL Server (M.ORCH-T5096).
    /// </summary>
    public void WriteData(Action<DbConnection, DbTransaction> change, bool dump = true) =>
        WriteDataIf((connection, tx) => { change(connection, tx); return dump; });

    /// <summary><see cref="WriteData(Action{DbConnection, DbTransaction}, bool)"/>, the change saying whether the dump
    /// needs writing (whether it changed anything the dump holds).</summary>
    public void WriteDataIf(Func<DbConnection, DbTransaction, bool> change)
    {
        var server = Server;
        if (server is null)
        {
            using var local = Open();
            var dump = false;
            using (var localTx = local.BeginTransaction(deferred: false))
            {
                // Waited on the file's lock while orchestrator db migrate held it: the data is SQL Server's now, written there below.
                server = Server;
                if (server is null)
                {
                    dump = change(local, localTx);
                    CommitChange(localTx);
                }
            }
            if (dump) WriteCommittedDump(local, () => local.BeginTransaction(deferred: false));
        }
        if (server is not null)
            WithBusyRetry(() =>
            {
                using var connection = server.Open();
                bool dump;
                using (var tx = connection.BeginTransaction())
                {
                    OrchestratorServer.Lock(connection, tx);
                    dump = change(connection, tx);
                    CommitChange(tx);
                }
                if (dump) WriteCommittedDump(connection, () => LockedTransaction(connection));
                return dump;
            });
    }

    // ---- the tables kept out of the committed file (M.ORCH-T3040) ----

    /// <summary>The tables only this machine reads, kept out of the committed file (<see cref="OpenMachine"/>: SQL Server, each row
    /// keyed by its machine, once configured, M.ORCH-T5095; else the machine-local file): <c>resources</c>, whose rows are this
    /// machine's paths, and <c>agent_messages</c>, the mailbox this machine's daemon delivers to the CLIs running here (mail for
    /// another machine goes through <c>mesh_mail</c>).</summary>
    internal static readonly string[] MachineTables = ["resources", "agent_messages"];

    /// <summary>An open connection to <c>term_audit</c>'s store: SQL Server once configured, where every node reads it, else the
    /// machine-local file (<see cref="LocalStore"/>), so the gateway's audit, written with every view, never changes the committed one.</summary>
    public DbConnection OpenUntracked() => Server is { } server ? server.Open() : LocalStore.Open();

    /// <summary>Runs <paramref name="change"/> in one write transaction on <see cref="OpenUntracked"/>'s store; no dump is written.</summary>
    public void WriteUntracked(Action<DbConnection, DbTransaction> change)
    {
        if (Server is null) LocalStore.Write((connection, tx) => change(connection, tx), dump: false);
        else WriteData(change, dump: false);
    }

    /// <summary>Moves the <see cref="MachineTables"/> rows and <c>term_audit</c>'s this file still holds (written before
    /// M.ORCH-T3040) into <paramref name="local"/>, in one transaction across both files, the newer copy of a row kept.</summary>
    private void MoveMachineRows(OrchestratorDb local)
    {
        string[] tables = [.. MachineTables, "term_audit"];
        using (var connection = Open())
            if (Convert.ToInt64(Sql.Scalar(connection, null, "SELECT " + string.Join(" + ", tables.Select(t => $"(SELECT COUNT(*) FROM {t})")) + ";"),
                    CultureInfo.InvariantCulture) == 0) return;
        using var lc = local.Open();
        Sql.Run(lc, null, "ATTACH DATABASE @path AS tracked;", ("@path", Path));
        try
        {
            using var tx = lc.BeginTransaction(deferred: false);
            // A release is a resource row's last write; a message changes only when it's read; an audit record never changes.
            Sql.Run(lc, tx, "INSERT INTO main.resources AS cur SELECT * FROM tracked.resources WHERE true ON CONFLICT (machine, kind, path) DO UPDATE SET " +
                "owner = excluded.owner, ticket = excluded.ticket, created_utc = excluded.created_utc, expires_utc = excluded.expires_utc, released_utc = excluded.released_utc " +
                "WHERE COALESCE(excluded.released_utc, excluded.created_utc) > COALESCE(cur.released_utc, cur.created_utc);");
            Sql.Run(lc, tx, "INSERT INTO main.agent_messages AS cur SELECT * FROM tracked.agent_messages WHERE true ON CONFLICT (id) DO UPDATE SET " +
                "read_utc = excluded.read_utc WHERE cur.read_utc IS NULL;");
            Sql.Run(lc, tx, "INSERT INTO main.term_audit SELECT * FROM tracked.term_audit WHERE true ON CONFLICT (id) DO NOTHING;");
            foreach (var table in tables) Sql.Run(lc, tx, $"DELETE FROM tracked.{table};");
            tx.Commit();
        }
        finally { Sql.Run(lc, null, "DETACH DATABASE tracked;"); }
    }

    // ---- the organization tables, shared through the mesh connection (M.ORCH-T2580) ----

    /// <summary>This machine's mesh config when this is the live database and the machine is in a mesh
    /// (<see cref="Mesh.MeshConfig.Load"/>); null keeps the organization tables in the store of the orchestrator's data.</summary>
    public Mesh.MeshConfig? MeshShare => TestMesh ?? (IsLive ? Mesh.MeshConfig.Load() : null);

    /// <summary>A throwaway mesh database for a test's scratch file, which the live mesh config never reaches.</summary>
    internal Mesh.MeshConfig? TestMesh { get; init; }

    /// <summary>A test's stand-in for the hub <see cref="SharedSnapshot"/> and <see cref="HubWrite"/> ask; with <see cref="TestMesh"/> alone the shared
    /// tables are that database's.</summary>
    internal Mesh.HubMeshStore? TestHub { get; init; }

    private JsonStore? meshSettings;

    /// <summary>On a spoke (<see cref="Mesh.MeshConfig.Store"/> is the hub's, M.ORCH-T5667) the organization tables as the hub has
    /// them now, no SQL opened and nothing seeded; null anywhere else, where <see cref="OpenShared"/> has them. Throws
    /// <see cref="Mesh.MeshStoreException"/> when the hub can't answer, or when the settings that say which this machine is can't
    /// be read: a spoke never goes to SQL on a guess.</summary>
    public Mesh.MeshOrgSnapshot? SharedSnapshot() =>
        Hub() is { } hub ? Task.Run(() => hub.OrgSnapshotAsync()).GetAwaiter().GetResult() : null;

    /// <summary>On a spoke, one change to the organization tables made by the hub (<c>store.org.write</c>, M.ORCH-T5652):
    /// <paramref name="verb"/> is one of <see cref="Mesh.MeshOrgWrites"/>' and <paramref name="row"/> its columns, no SQL opened. The
    /// dump is rewritten once it changed anything. Null anywhere else, where <see cref="WriteShared"/> makes the change. It's sent
    /// once: the hub has already waited for its lock, and what it refuses it would refuse again. Throws
    /// <see cref="Mesh.MeshStoreException"/> as <see cref="SharedSnapshot"/> does, and with the hub's words when it refuses.</summary>
    internal Mesh.MeshOrgWrites.Written? HubWrite(string verb, JsonObject row)
    {
        if (Hub() is not { } hub) return null;
        var written = Task.Run(() => hub.OrgWriteAsync(Guid.NewGuid().ToString("N"), verb, row)).GetAwaiter().GetResult();
        if (written.Changed) TryWriteSharedDump();
        return written;
    }

    /// <summary>The hub this machine reaches the organization tables through; null when it isn't a spoke.</summary>
    private Mesh.HubMeshStore? Hub()
    {
        if (MeshShare is not { } mesh) return null;
        if (TestMesh is not null) return TestHub;
        if (!(meshSettings ??= new JsonStore(db: this)).TryLoad<OrchestratorSettings>(JsonStore.SettingsName, out var settings))
            throw new Mesh.MeshStoreException(Mesh.MeshStoreException.Unavailable, "the settings that say how this machine reaches the shared organization tables can't be read");
        return mesh.Store(settings) as Mesh.HubMeshStore;
    }

    /// <summary>An open connection to the organization tables (<see cref="Mesh.MeshOrgTables.Tables"/>): the shared mesh
    /// database in a mesh, else the store of the orchestrator's data (<see cref="OpenData"/>).</summary>
    public DbConnection OpenShared() => MeshShare is { } mesh ? Mesh.MeshOrgTables.Open(mesh, this) : OpenData();

    /// <summary>Runs <paramref name="change"/> to the organization tables in one write transaction: on the shared mesh database
    /// under its write lock in a mesh, else as <see cref="WriteData(Action{DbConnection, DbTransaction}, bool)"/>. A spoke's go
    /// through <see cref="HubWrite"/> instead, and are refused here before any SQL.</summary>
    public void WriteShared(Action<DbConnection, DbTransaction> change) => WriteSharedIf((connection, tx) => { change(connection, tx); return true; });

    /// <summary><see cref="WriteShared"/>, the change saying whether it changed anything.</summary>
    public void WriteSharedIf(Func<DbConnection, DbTransaction, bool> change) => WriteMeshIf(change, agents: false);

    /// <summary>An open connection to the <c>agents</c> table (M.ORCH-T3046): the shared mesh database in a mesh whose schema
    /// has it (<see cref="Mesh.MeshOrgTables.SharesAgents"/>), else the store of the orchestrator's data (<see cref="OpenData"/>).</summary>
    public DbConnection OpenAgents()
    {
        if (MeshShare is not { } mesh) return OpenData();
        var connection = Mesh.MeshOrgTables.Open(mesh, this);
        if (Mesh.MeshOrgTables.SharesAgents(mesh)) return connection;
        connection.Dispose();
        return OpenData();
    }

    /// <summary>Runs <paramref name="change"/> to the <c>agents</c> table in one write transaction, in <see cref="OpenAgents"/>'s
    /// store, the change saying whether it changed anything.</summary>
    public void WriteAgentsIf(Func<DbConnection, DbTransaction, bool> change) => WriteMeshIf(change, agents: true);

    private void WriteMeshIf(Func<DbConnection, DbTransaction, bool> change, bool agents)
    {
        if (MeshShare is not { } mesh)
        {
            WriteDataIf(change);
            return;
        }
        if (Hub() is not null)
            throw new Mesh.MeshStoreException(Mesh.MeshStoreException.Refused, "this machine changes the shared organization tables through the hub, not in SQL");
        var unshared = false;
        var changed = WithBusyRetry(() =>
        {
            using var connection = Mesh.MeshOrgTables.Open(mesh, this);
            if (agents && !Mesh.MeshOrgTables.SharesAgents(mesh))
            {
                unshared = true;
                return false;
            }
            using var tx = connection.BeginTransaction();
            Mesh.MeshOrgTables.Lock(connection, tx);
            var c = change(connection, tx);
            CommitChange(tx);
            return c;
        });
        if (unshared) WriteDataIf(change);
        else if (changed) TryWriteSharedDump();
    }

    /// <summary><see cref="WriteSharedDump"/> after a change; one that can't be written now is left for the next.</summary>
    private void TryWriteSharedDump()
    {
        try { WriteSharedDump(); }
        catch (Exception ex) when (ex is DbException or IOException or UnauthorizedAccessException) { }
    }

    /// <summary>What the dump holds in a mesh (M.ORCH-T2586): the shared tables alone, each machine's own staying out of what's
    /// committed. <c>mesh_members</c> without its last-seen time, which changes with every lease pass.</summary>
    private static readonly (string Table, string Order, string Where)[] SharedDumpTables =
        [("members", "email", ""), ("organizations", "id", ""), ("org_members", "provider, login", ""), ("mesh_members", "machine", "")];

    private const string SharedDumpHeader =
        "-- MindAttic.Orchestrator shared tables dump (a mesh's organization tables and membership; each machine's own tables aren't committed in a mesh).\n";

    /// <summary>In a mesh, rewrites the dump from the shared tables (<see cref="SharedDumpTables"/>, M.ORCH-T2586). False,
    /// writing nothing, when this machine isn't in a mesh. Throws <see cref="DbException"/> when the shared database can't be
    /// reached, and <see cref="Mesh.MeshStoreException"/> when a spoke's hub can't (<see cref="SharedSnapshot"/>).</summary>
    public bool WriteSharedDump()
    {
        if (MeshShare is not { } mesh) return false;
        if (SharedSnapshot() is { } snapshot)
        {
            WriteDump(SharedDump(snapshot));
            return true;
        }
        using var connection = Mesh.MeshOrgTables.Open(mesh, this);
        WriteDump(Dump(connection, null, Mesh.MeshOrgTables.SharesAgents(mesh) ? [.. SharedDumpTables, (Sessions.AgentBook.Table, "id", "")] : SharedDumpTables,
            SharedDumpHeader));
        return true;
    }

    /// <summary>The dump <see cref="WriteSharedDump"/> reads from SQL, byte for byte, made from the hub's rows, which come in the
    /// dump's own column and row order.</summary>
    internal static string SharedDump(Mesh.MeshOrgSnapshot snapshot)
    {
        var sb = new StringBuilder(SharedDumpHeader);
        void Table(string table, IReadOnlyList<JsonObject> rows)
        {
            DumpTable(sb, table);
            foreach (var row in rows)
                DumpRow(sb, table, row.Select(c => c.Key), row.Select(c => c.Value switch
                {
                    null => "NULL",
                    JsonValue v when v.GetValueKind() == JsonValueKind.Number => v.ToJsonString(),
                    JsonValue v when v.TryGetValue<string>(out var text) => DumpText(text),
                    _ => throw Mesh.MeshOrgSnapshot.Unreadable(c.Key),
                }));
        }
        Table("members", snapshot.Members);
        Table("organizations", snapshot.Organizations);
        Table("org_members", snapshot.OrgMembers);
        Table("mesh_members", snapshot.MeshMembers);
        if (snapshot.Agents is { } agents) Table(Sessions.AgentBook.Table, agents);
        return sb.ToString();
    }

    private static void DumpTable(StringBuilder sb, string table) => sb.Append("\n-- ").Append(table).Append('\n');

    private static void DumpRow(StringBuilder sb, string table, IEnumerable<string> columns, IEnumerable<string> values) =>
        sb.Append("INSERT INTO ").Append(table).Append(" (").Append(string.Join(", ", columns)).Append(") VALUES (")
            .Append(string.Join(", ", values)).Append(");\n");

    private static string DumpText(string text) => "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>A transaction on <paramref name="connection"/> (SQL Server) holding the orchestrator's write lock.</summary>
    private static DbTransaction LockedTransaction(DbConnection connection)
    {
        var tx = connection.BeginTransaction();
        try { OrchestratorServer.Lock(connection, tx); }
        catch { tx.Dispose(); throw; }
        return tx;
    }

    /// <summary>
    /// Rewrites the dump from what's committed, under a write lock <paramref name="begin"/> takes afresh once the change has
    /// committed: writers' dumps land in commit order, so a stale one can't overwrite a newer one (M.ORCH-T1969), and a commit
    /// that failed never reaches the dump (M.ORCH-T2145). One that can't be written now is left for the next change.
    /// </summary>
    private void WriteCommittedDump(DbConnection connection, Func<DbTransaction> begin)
    {
        // In a mesh the dump holds only the shared tables (WriteSharedDump, M.ORCH-T2586).
        if (MeshShare is not null) return;
        try
        {
            BeforeCommittedDump?.Invoke();
            using var tx = begin();
            TryWriteDump(Dump(connection, tx));
            tx.Rollback();
        }
        catch (Exception ex) when (ex is DbException or IOException) { }
    }

    /// <summary>Commits a change's transaction; a test makes it throw to see that a failed commit never reaches the dump.</summary>
    internal Action<DbTransaction> CommitChange { get; init; } = tx => tx.Commit();

    /// <summary>Runs before the dump is rewritten after a commit; a test makes it throw to see that the save still stands.</summary>
    internal Action? BeforeCommittedDump { get; init; }

    /// <summary><see cref="WriteDump"/> when there's a dump; one that can't be written now (the file held) is left for the next change.</summary>
    private void TryWriteDump(string? text)
    {
        if (text is null) return;
        try { WriteDump(text); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>How many extra times a write retries taking SQL Server's write lock (<see cref="OrchestratorServer.Lock"/>) after
    /// it stayed busy past its timeout, and how long it waits before each retry (longer each time): many CLIs and subagents
    /// writing at once under heavy load is the normal case here (M.ORCH-T811), not a reason to fail the command outright over a
    /// lock another writer was about to release. Tests shorten both.</summary>
    internal static int BusyRetries { get; set; } = 6;
    internal static TimeSpan BusyRetryDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>Runs <paramref name="attempt"/>, retrying it (waiting <see cref="BusyRetryDelay"/> longer each time) whenever it
    /// throws because SQL Server's write lock stayed busy past its timeout, up to <see cref="BusyRetries"/> extra times. The
    /// exception from the last try is thrown as is once every retry still finds it busy. What a hub answered
    /// (<see cref="Mesh.MeshStoreException"/>, an <see cref="IOException"/> too) is thrown at once (M.ORCH-T5652).</summary>
    internal static T WithBusyRetry<T>(Func<T> attempt)
    {
        for (var retry = 0; ; retry++)
        {
            try { return attempt(); }
            catch (IOException ex) when (ex is not Mesh.MeshStoreException && retry < BusyRetries)
            {
                Thread.Sleep(BusyRetryDelay * (retry + 1));
            }
        }
    }

    private static (string Column, object? Value)[] MirrorRow(DbDataReader r) =>
        [.. Enumerable.Range(0, r.FieldCount).Select(i => (r.GetName(i), r.IsDBNull(i) ? null : r.GetValue(i)))];

    /// <summary>Writes <paramref name="copies"/> (each a table as read from SQL Server) into this file, replacing what it had of each.</summary>
    private void Mirror(List<(string Table, List<(string Column, object? Value)[]> Rows)> copies)
    {
        Write((connection, tx) =>
        {
            foreach (var (table, rows) in copies)
            {
                Sql.Run(connection, tx, $"DELETE FROM {table};");
                foreach (var row in rows)
                    Sql.Run(connection, tx, $"INSERT INTO {table} ({string.Join(", ", row.Select(c => Sql.Quote(c.Column)))}) VALUES ({string.Join(", ", row.Select(c => "@" + c.Column))});",
                        [.. row.Select(c => ("@" + c.Column, c.Value))]);
            }
        }, dump: false);
    }

    /// <summary>Copies every mirrored table (<see cref="Mirrored"/>) from SQL Server into this file: the daemon runs it now and
    /// then. Nothing while <see cref="Mirrored"/> is empty (M.ORCH-T5096).</summary>
    public void SyncMirror()
    {
        if (Server is not { } server || Mirrored.Length == 0) return;
        using var connection = server.Open();
        List<(string Table, List<(string Column, object? Value)[]> Rows)> copies;
        using (var tx = connection.BeginTransaction())
        {
            // The write lock, so this reads one snapshot: a concurrent WriteData's row can't land between these reads and be
            // overwritten here, or be read half-written.
            OrchestratorServer.Lock(connection, tx);
            copies = [.. Mirrored.Select(table => (table, Sql.Read(connection, tx, $"SELECT * FROM {table};", MirrorRow)))];
        }
        Mirror(copies);
    }

    /// <summary>The schema, one step per version: step i takes the database from version i to i + 1.</summary>
    private static readonly string[] Migrations =
    [
        // 1: the account roster (M.ORCH-T490). Times are Unix seconds, as account.json and claude-usage.json keep them.
        """
        CREATE TABLE accounts (
            id                TEXT PRIMARY KEY,
            email             TEXT,
            org               TEXT,
            plan              TEXT,
            five_hour_percent REAL,
            five_hour_reset   REAL,
            week_percent      REAL,
            week_reset        REAL,
            read_at           REAL,
            signed_in_at      REAL
        );
        """,
        // 2: the orchestrator's history, moved out of JSON files (M.ORCH-T494; see OrchestratorHistory). Times are ISO-8601 UTC
        // text, days yyyy-MM-dd. A unique index on each row's key makes the one-time import from the old files safe to repeat.
        """
        CREATE TABLE usage_samples (
            at           TEXT PRIMARY KEY,
            percent      REAL NOT NULL,
            reset        TEXT NOT NULL,
            window_fresh INTEGER NOT NULL
        );
        CREATE TABLE pace_ledger (
            end_utc           TEXT NOT NULL,
            account           TEXT,
            start_utc         TEXT NOT NULL,
            grade             TEXT NOT NULL,
            why               TEXT NOT NULL,
            peak_percent      REAL,
            final_percent     REAL,
            fresh             INTEGER NOT NULL,
            samples           INTEGER NOT NULL,
            minutes_at_target REAL NOT NULL,
            limit_hit_utc     TEXT,
            weekly_hit_utc    TEXT,
            held              INTEGER NOT NULL,
            held_minutes      REAL NOT NULL,
            refused           INTEGER NOT NULL,
            prompts_answered  INTEGER NOT NULL,
            exempt            INTEGER NOT NULL,
            gaps              TEXT NOT NULL
        );
        CREATE UNIQUE INDEX pace_ledger_window ON pace_ledger (end_utc, IFNULL(account, ''));
        CREATE TABLE usage_history (
            day        TEXT NOT NULL,
            repo       TEXT NOT NULL,
            provider   TEXT NOT NULL,
            account    TEXT,
            before_utc TEXT,
            fresh      INTEGER NOT NULL
        );
        CREATE UNIQUE INDEX usage_history_key ON usage_history (day, repo, provider, IFNULL(account, ''), IFNULL(before_utc, ''));
        CREATE TABLE ticket_costs (
            session_id TEXT PRIMARY KEY,
            ticket_id  TEXT NOT NULL,
            type       TEXT,
            repo       TEXT NOT NULL,
            fresh      INTEGER NOT NULL,
            last_utc   TEXT NOT NULL,
            own_share  INTEGER NOT NULL
        );
        """,
        // 3: the rest of the orchestrator's JSON state (M.ORCH-T524; see JsonStore). settings.json is one row per setting, its
        // value as JSON, so a change shows up as one line of the dump; assignments.json one row per assignment, in list order;
        // every other JsonStore file (limits, reminders, audit, the pace alarms, allocate holds, ...) one row of JSON under
        // its old file name, with when it was written (Unix seconds) so a reader can tell a running daemon's from a stale one.
        """
        CREATE TABLE settings (
            name  TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );
        CREATE TABLE assignments (
            position          INTEGER PRIMARY KEY,
            ticket_id         TEXT,
            repo              TEXT,
            directory         TEXT,
            provider          TEXT,
            started_utc       TEXT,
            worktree          INTEGER,
            pilot             INTEGER,
            pilot_started_utc TEXT,
            log               TEXT
        );
        CREATE TABLE state (
            name       TEXT PRIMARY KEY,
            value      TEXT NOT NULL,
            written_at REAL NOT NULL
        );
        """,
        // 4: the lease files and the pace gate's event log (M.ORCH-T526). A lease (dispatch, limit-wake, pace-ledger,
        // reminders) is one row naming the process holding it (its pid and start time, so a holder that exited or crashed is
        // told from a live one, and a reused pid isn't taken for it); the pace gate's holds, refusals and answered prompts, one
        // row each, were pace-gate.jsonl. Neither is in the dump: they change every tick and mean nothing on another machine.
        """
        CREATE TABLE leases (
            name     TEXT PRIMARY KEY,
            holder   TEXT NOT NULL,
            pid      INTEGER NOT NULL,
            started  REAL,
            taken_at REAL NOT NULL
        );
        CREATE TABLE gate_events (
            id       INTEGER PRIMARY KEY AUTOINCREMENT,
            at       TEXT NOT NULL,
            decision TEXT NOT NULL,
            held     REAL NOT NULL,
            tool     TEXT,
            percent  REAL
        );
        CREATE INDEX gate_events_at ON gate_events (at);
        """,
        // 5: the pace gate's subagent slots and wants (M.ORCH-T527), were files in ~/.claude/session-context's subagent-slots
        // and subagent-wants with a subagent-slots.lock beside them. A slot is a place an Agent call was let through into,
        // held for the CLI it's for until its SubagentStart marks the subagent (or it goes untouched past its life); a want is
        // one waiting call (its CLI and the gate's pid). Each gate's check and the slot it takes are one write transaction,
        // so calls sent together queue on SQLite's lock instead of the .lock file. Not in the dump: they last seconds.
        """
        CREATE TABLE subagent_slots (
            id         INTEGER PRIMARY KEY AUTOINCREMENT,
            cli        TEXT NOT NULL,
            gate_pid   INTEGER NOT NULL,
            taken_ns   INTEGER NOT NULL,
            touched_at REAL NOT NULL
        );
        CREATE TABLE subagent_wants (
            cli        TEXT NOT NULL,
            gate_pid   INTEGER NOT NULL,
            touched_at REAL NOT NULL,
            PRIMARY KEY (cli, gate_pid)
        );
        """,
        // 6: each CLI's /allocate, /allocate off and /crossrepo marks (M.ORCH-T528), were allocate-<pid>, noallocate-<pid>
        // and crossrepo-<pid> files in ~/.claude/session-context: one row per kind and CLI process, its text as the file held
        // it (the repos, comma-separated; empty for noallocate). The hooks wrote them through stdlib sqlite3 (SQL Server's through
        // pyodbc once configured, M.ORCH-T5096); a file is
        // written again only while the database is held, and the daemon reads it in. Not in the dump: they last as long as
        // a CLI does.
        """
        CREATE TABLE cli_marks (
            kind       TEXT NOT NULL,
            pid        INTEGER NOT NULL,
            value      TEXT NOT NULL,
            written_at REAL NOT NULL,
            PRIMARY KEY (kind, pid)
        );
        """,
        // 7: which CLI made each claim (M.ORCH-T532): its process id as the pace gate resolves it, and its session then, so the
        // idle-claim nudge, the fair share and the agent board give a claim to the CLI that made it, not whichever /allocate
        // CLI covers its repo. Rows already there keep NULL in both: claimed by a CLI not known.
        """
        ALTER TABLE assignments ADD COLUMN cli INTEGER;
        ALTER TABLE assignments ADD COLUMN cli_session TEXT;
        """,
        // 8: each session's state as the context gate keeps it (M.ORCH-T528): its turn, CLI process, cwd, /goal, limit stop...
        // one row per session, its value the JSON <session>.state.json held. The context gate writes the row and still exports
        // the file (the Launcher's ClaudeRestartGate reads it); the daemon reads in a file without a row. Not in the dump.
        """
        CREATE TABLE session_states (
            session_id TEXT PRIMARY KEY,
            value      TEXT NOT NULL,
            written_at REAL NOT NULL
        );
        """,
        // 9: when each CLI's mark was first written (M.ORCH-T558), kept while the mark is rewritten (repos added) and gone with
        // it: /allocate warms up from it, one more subagent each minute since it turned on, across restarts. Rows already there
        // keep NULL: their written_at stands in.
        """
        ALTER TABLE cli_marks ADD COLUMN since REAL;
        """,
        // 10: the model each ticket is worked on (M.ORCH-T563): the one a claim's subagent was told to run on, and when its diff
        // had its one Opus review; and the model each session's cost was spent on, so orchestrator report can compare what a
        // completed ticket costs on Sonnet and on Opus. Rows already there keep NULL: not known.
        """
        ALTER TABLE assignments ADD COLUMN model TEXT;
        ALTER TABLE assignments ADD COLUMN reviewed_utc TEXT;
        ALTER TABLE ticket_costs ADD COLUMN model TEXT;
        """,
        // 11: the organization's members (M.ORCH-T670; see MemberRoster), the one record of who's in it: keyed by email
        // (normalized as AccountDirs.Normalize does), with a name, a role, a seat tier and whether they've joined yet (active)
        // or are still invited (pending). Edited with orchestrator members; joined to accounts (this machine's sign-ins) by
        // email. Times are Unix seconds, as accounts keeps them. A column added later is one more step here (ALTER TABLE).
        """
        CREATE TABLE members (
            email      TEXT PRIMARY KEY,
            name       TEXT,
            role       TEXT NOT NULL,
            tier       TEXT NOT NULL,
            status     TEXT NOT NULL,
            joined_at  REAL NOT NULL,
            updated_at REAL NOT NULL
        );
        """,
        // 12: the login each assignment was dispatched on, by its account email (M.ORCH-T668): a ticket assigned to a user is
        // dispatched only on that user's login, and its claim says so. Rows already there keep NULL: not known.
        """
        ALTER TABLE assignments ADD COLUMN account TEXT;
        """,
        // 13: organizations above people (M.ORCH-T655): each org by id, its name and its place in the switcher; and who's in
        // each, one row per login (its LLM provider and the login, for Claude its email or '' for the global login) naming its
        // org and the person it's theirs. A login no row names is the default org's ('default', MindAttic; not a row until
        // renamed), so everything that was here before is that one org.
        """
        CREATE TABLE organizations (
            id          TEXT PRIMARY KEY,
            name        TEXT NOT NULL,
            position    INTEGER NOT NULL,
            created_utc TEXT
        );
        CREATE TABLE org_members (
            provider  TEXT NOT NULL,
            login     TEXT NOT NULL,
            org_id    TEXT NOT NULL,
            person    TEXT NOT NULL,
            added_utc TEXT,
            PRIMARY KEY (provider, login)
        );
        CREATE INDEX org_members_org ON org_members (org_id);
        """,
        // 14: the Autopilot subsystem renamed to Allocate (M.ORCH-T779), internal naming only: the /allocate and /allocate off
        // marks this database already held under the old internal kind ("autopilot", "noautopilot") carry forward under the
        // new one, so a CLI with /allocate already on (or off) doesn't appear to flip the moment this ships; same for the
        // settings a saved settings.json or this table already held by their old property names. A guard row (same kind or
        // name already under the new one) is dropped first so the rename can't collide with its own primary key.
        """
        DELETE FROM cli_marks WHERE kind = 'allocate' AND pid IN (SELECT pid FROM cli_marks WHERE kind = 'autopilot');
        UPDATE cli_marks SET kind = 'allocate' WHERE kind = 'autopilot';
        DELETE FROM cli_marks WHERE kind = 'noallocate' AND pid IN (SELECT pid FROM cli_marks WHERE kind = 'noautopilot');
        UPDATE cli_marks SET kind = 'noallocate' WHERE kind = 'noautopilot';
        DELETE FROM settings WHERE name = 'Allocate' AND EXISTS (SELECT 1 FROM settings WHERE name = 'Autopilot');
        UPDATE settings SET name = 'Allocate' WHERE name = 'Autopilot';
        DELETE FROM settings WHERE name = 'AllocateSkip' AND EXISTS (SELECT 1 FROM settings WHERE name = 'AutopilotSkip');
        UPDATE settings SET name = 'AllocateSkip' WHERE name = 'AutopilotSkip';
        DELETE FROM settings WHERE name = 'AllocateHandMinutes' AND EXISTS (SELECT 1 FROM settings WHERE name = 'AutopilotHandMinutes');
        UPDATE settings SET name = 'AllocateHandMinutes' WHERE name = 'AutopilotHandMinutes';
        """,
        // 15: which Claude login each gate event was for (M.ORCH-T774): the gate log is one shared table for every CLI on the
        // machine, so a per-CLI login's own window (PaceLedgerWatch.TickAccounts) couldn't tell its own held and refused calls
        // from another account's and counted none at all, leaving its "closed over" tickets with no idea what the gate did
        // around the window. Rows already there keep NULL (from before this was kept), which still counts everywhere, as before.
        """
        ALTER TABLE gate_events ADD COLUMN account TEXT;
        """,
        // 16: the team gateway's viewing ACL and audit (M.ORCH-T934; see Sessions.TermGrants). term_grants: who (viewer, a
        // member's email) may watch or interact with the owner's sessions, all of them (session '') or one, until when (ISO-8601
        // UTC; NULL only for watch), and who granted it when. term_audit: one row per attach, detach, refusal or batch of remote
        // input (counts and sizes, never content), keyed by the id the gateway gave it so a repeated import adds it once; not
        // in the dump, as it grows with every attach.
        """
        CREATE TABLE term_grants (
            owner       TEXT NOT NULL,
            viewer      TEXT NOT NULL,
            session     TEXT NOT NULL,
            level       TEXT NOT NULL,
            expires_utc TEXT,
            created_by  TEXT,
            created_utc TEXT NOT NULL,
            PRIMARY KEY (owner, viewer, session)
        );
        CREATE TABLE term_audit (
            id      TEXT PRIMARY KEY,
            at_utc  TEXT NOT NULL,
            event   TEXT NOT NULL,
            viewer  TEXT NOT NULL,
            owner   TEXT,
            session TEXT NOT NULL,
            level   TEXT NOT NULL,
            remote  TEXT,
            frames  INTEGER NOT NULL,
            bytes   INTEGER NOT NULL,
            detail  TEXT
        );
        CREATE INDEX term_audit_at ON term_audit (at_utc);
        """,
        // 17: the resource ledger (M.ORCH-T1676, roadmap Phase 4; see Activity.ResourceLedger): every scratch dir, worktree and
        // temp file the orchestrator creates, keyed by the machine it's on, its kind and its full path, with the owner holding it
        // (ticket:<id>, session:<id>, pid:<n>, daemon), the ticket it's for, when it was registered, when its lease runs out
        // (NULL: none) and when its owner released it (NULL: still held); times ISO-8601 UTC text. Not in the dump: it churns
        // and its paths mean nothing on another machine.
        """
        CREATE TABLE resources (
            machine      TEXT NOT NULL,
            kind         TEXT NOT NULL,
            path         TEXT NOT NULL,
            owner        TEXT NOT NULL,
            ticket       TEXT,
            created_utc  TEXT NOT NULL,
            expires_utc  TEXT,
            released_utc TEXT,
            PRIMARY KEY (machine, kind, path)
        );
        CREATE INDEX resources_owner ON resources (owner);
        """,
        // 18: the reminders that nag (M.ORCH-T1932; see Reminders.NagBook): one row per reminder, keyed by its short id, with
        // what it says, its first gap (minutes), the backoff each gap grows by and the longest it grows to (NULL: the default
        // cap), the ticket whose closing ends it (NULL: none), when it was added, when it next nags, how many times it has and
        // when it last did, and when and why it ended (NULL while active). Times ISO-8601 UTC text. In the dump: it changes
        // only when a reminder nags, is added or ends. (The one-shot texted reminders stay in the 'reminders' state row.)
        """
        CREATE TABLE reminders (
            id                TEXT PRIMARY KEY,
            message           TEXT NOT NULL,
            every_minutes     REAL NOT NULL,
            backoff           REAL NOT NULL,
            max_every_minutes REAL,
            until_ticket      TEXT,
            created_utc       TEXT NOT NULL,
            next_utc          TEXT NOT NULL,
            nags              INTEGER NOT NULL,
            last_nag_utc      TEXT,
            ended_utc         TEXT,
            ended_why         TEXT
        );
        """,
        // 19: roles and agents, the "who" (M.ORCH-T1742, roadmap Phase 1). roles: the catalog, one row per role by its name, with
        // its brief (what it's for, as its role file's description says), the model and effort it runs on (NULL: ModelChoice and
        // the CLI's default decide), the tools it may use (comma-separated; NULL: all, so a reviewer is read-only by naming only
        // read tools), what it takes (the kinds of unit it accepts, comma-separated; NULL: any), the file it was rendered from and
        // when it was last written. In the dump: it changes only when the catalog does. agents: one row per agent by a stable id
        // that outlives PIDs, /clear and restarts, naming its role, its owner (the login it runs on, by account email), its
        // runtime (claude, codex, ...), its state (idle, running, paused or terminated), its last heartbeat, the unit it's on now
        // (NULL: none), when it was made and when its state last changed. Times ISO-8601 UTC text. Not in the dump: heartbeats churn.
        """
        CREATE TABLE roles (
            name        TEXT PRIMARY KEY,
            brief       TEXT NOT NULL,
            model       TEXT,
            effort      TEXT,
            tools       TEXT,
            takes       TEXT,
            source      TEXT,
            updated_utc TEXT NOT NULL
        );
        CREATE TABLE agents (
            id            TEXT PRIMARY KEY,
            role          TEXT NOT NULL,
            owner         TEXT NOT NULL,
            runtime       TEXT NOT NULL,
            state         TEXT NOT NULL,
            heartbeat_utc TEXT,
            unit          TEXT,
            created_utc   TEXT NOT NULL,
            state_utc     TEXT NOT NULL
        );
        CREATE INDEX agents_owner ON agents (owner);
        CREATE INDEX agents_role ON agents (role);
        """,
        // 20: the agent working each assignment (M.ORCH-T1743, roadmap Phase 1): the stable id (an agents row's) of the tab's CLI
        // the dispatcher opened, which outlives its pid, /clear and restarts as cli (a pid) doesn't. Rows already there keep NULL:
        // made before agents had ids. A session's own agent rides in its session_states row's value ("agent"), as its turn does.
        """
        ALTER TABLE assignments ADD COLUMN agent TEXT;
        """,
        // 21: the role each assignment is worked as (M.ORCH-T1746, roadmap Phase 1): the ticket's role: label, else implementer.
        // Rows already there keep NULL: made before roles were recorded.
        """
        ALTER TABLE assignments ADD COLUMN role TEXT;
        """,
        // 22: the agent mailbox (M.ORCH-T1745, roadmap Phase 1): durable, addressed handoffs between roles. One row per message
        // by a text id, to the agent it's for (an agt- id), from whoever sent it (an agent id, a login or a name), about the unit
        // (a ticket id; NULL: none), its body, when it was sent and when its agent was handed it (NULL: unread). The daemon hands
        // an agent's unread mail to its CLI as a nudge file (Daemon.Mail.cs). Times ISO-8601 UTC text. Not in the dump: read_utc churns.
        """
        CREATE TABLE agent_messages (
            id         TEXT PRIMARY KEY,
            to_agent   TEXT NOT NULL,
            from_agent TEXT NOT NULL,
            unit       TEXT,
            body       TEXT NOT NULL,
            sent_utc   TEXT NOT NULL,
            read_utc   TEXT
        );
        CREATE INDEX agent_messages_to ON agent_messages (to_agent, read_utc);
        """,
        // 23: a member's alias (M.ORCH-T2221; see MemberRoster), a short display name for <who> lookups when the email's part
        // before the @ clashes with another member's: membership is keyed by the full email (always unique), so the alias
        // disambiguates two members who'd otherwise answer to the same local-part. Rows already there keep NULL: none set yet.
        """
        ALTER TABLE members ADD COLUMN alias TEXT;
        """,
        // 24: which login each meter reading is for (M.ORCH-T3112): NULL for the global login (the readings this table always
        // held, which StatusAggregator and PaceLedgerWatch still read alone), else the per-CLI login's account email, so its
        // readings reach the table too instead of only its own JSON file. A reading is keyed by its time and its login, so the
        // table is rebuilt (SQLite can't change a primary key); rows already there keep NULL. Safe to repeat: a table that
        // already has the column is rebuilt the same way.
        """
        CREATE TABLE usage_samples_rebuilt (
            at           TEXT NOT NULL,
            percent      REAL NOT NULL,
            reset        TEXT NOT NULL,
            window_fresh INTEGER NOT NULL,
            account      TEXT
        );
        INSERT INTO usage_samples_rebuilt (at, percent, reset, window_fresh) SELECT at, percent, reset, window_fresh FROM usage_samples;
        DROP TABLE usage_samples;
        ALTER TABLE usage_samples_rebuilt RENAME TO usage_samples;
        CREATE UNIQUE INDEX usage_samples_key ON usage_samples (at, IFNULL(account, ''));
        """,
        // 25: whether a member holds one of the Team plan's seats (M.ORCH-T5366; see MemberRoster, TeamApiCredit): 1 yes, 0 no.
        // A login on the roster that isn't a seat (its own subscription) earns no Team API credit. Rows already there are seats.
        """
        ALTER TABLE members ADD COLUMN seat INTEGER NOT NULL DEFAULT 1;
        """,
    ];

    /// <summary>State rows rewritten every daemon tick or dashboard minute, left out of the dump so they don't produce a
    /// commit every <see cref="DataSync.SyncOrchestratorDbIfDue"/>: what allocate holds back right now, the stale claims, when
    /// the dashboard was last looked at, the pace status the hooks read (rl-status) and the roster of open CLIs. They're
    /// still in the .db, which is committed whenever the dump changes.</summary>
    internal static readonly string[] Volatile =
        [Daemon.AllocateHoldsName, Daemon.StaleTicketsName, "dashboard-seen", Budget.RateLimitStatusWriter.StateName, Sessions.CliRoster.StateName,
         // The hooks' own marks (M.ORCH-T528): written by every CLI's hooks, never history worth a commit.
         Setup.AgentGate.StopLatchStateName, Setup.AgentGate.ApiKeySetAsideStateName,
         Sessions.StopResumer.StateName, // the /do resumes recorded for this machine's hosted CLIs at their login's stop (M.ORCH-T5033)
         Billing.BillingModeFile.StateName, Budget.ClaudeAccount.StateName, Budget.ReportedUsage.StateName,
         OrchestratorHistory.GateLogImportedName,
         Sessions.MoveLocks.StateName, // the account moves in flight (M.ORCH-T637)
         Budget.AccountPacer.ProbeStateName, // each login's meter probe: its asks and what came of them (M.ORCH-T659)
         Budget.BorrowedLoginAlerts.StateName, // this machine's login folders already said to hold another account (M.ORCH-T5535)
         Reminders.OwnerMessages.StateName, // what this machine last told the owner and holds over quiet hours (M.ORCH-T4998)
         "pace-plan", // the retired weekly-aware pace plan's row (M.ORCH-T669, retired by M.ORCH-T4546), kept out of the dump
         Sessions.ProcessReaper.SeenStore.StateName, // this machine's processes seen under an agent, rewritten as they come and go (M.ORCH-T1678)
         Health.DaemonTick.StateName, // the daemon's tick timing, written at each tick's start and end for the links probe (M.ORCH-T2032)
         MachineCareReadings.StateName, // this machine's RAM, drives, guards and health as machine care last read them (M.ORCH-T4996)
         GateRunnerStatus.StateName, // what this machine's repo gates did last, written every pass (M.ORCH-T4995)
         Mesh.MeshJoin.RefusedStateName, // the peers that refused this machine's peer key, for the daemon to pair again (M.ORCH-T2602)
         Foreman.ForemanLoop.StateName, // what the Foreman decided about each CLI this machine hosts (M.ORCH-T5553)
         Scheduling.ReleasedTickets.StoreName, // the tickets this machine's CLIs claimed and released themselves (M.ORCH-T5582)
         Budget.ProviderLimitsState.StateName, // the other providers' own limits, for their CLIs' hooks (M.ORCH-T5623)
         Mesh.MeshUiReplica.StateName]; // this machine's replica of the shared UI state, caught up from the mesh (M.ORCH-T3020)

    /// <summary>The volatile rows kept in the untracked machine-local file beside the database (<see cref="LocalPath"/>)
    /// instead of the committed one, so their writes never leave the checkout's tracked <c>data/orchestrator.db</c> changed
    /// (M.ORCH-T2975): every one of <see cref="Volatile"/>, the hooks' own included, which open the local file by path for
    /// them (M.ORCH-T3037), and the pace gate's import mark, beside the <c>gate_events</c> it marks (M.ORCH-T3039).</summary>
    internal static readonly string[] Local = Volatile;

    /// <summary>The tables only this machine's processes write, the hooks most of all, kept in the machine-local file
    /// (<see cref="LocalStore"/>) instead of the committed one (M.ORCH-T3039) while no SQL Server is configured; once one is,
    /// SQL Server's machine-keyed tables (M.ORCH-T5095), the hooks' included (M.ORCH-T5096), and the file is retired
    /// (<see cref="OrchestratorMigration.RetireFiles"/>, M.ORCH-T5097).</summary>
    internal static readonly string[] LocalTables = ["leases", "gate_events", "subagent_slots", "subagent_wants", "cli_marks", "session_states"];

    /// <summary>Whether <paramref name="name"/>'s <c>state</c> row is this machine's own (<see cref="Local"/>).</summary>
    public static bool IsLocal(string name) => Local.Contains(name);

    /// <summary>The <see cref="Local"/> rows kept in the machine-local file even with SQL Server configured: none, the hooks
    /// reading and writing SQL Server too (M.ORCH-T5096), so every <see cref="Local"/> row is SQL Server's <c>machine_state</c>,
    /// keyed by <see cref="MachineKey"/>, once it is configured.</summary>
    internal static readonly string[] HookState = [];

    /// <summary>The key this machine's rows go under in SQL Server's machine-keyed tables (<see cref="OrchestratorServer.MachineTables"/>).</summary>
    public static string MachineKey => Environment.MachineName;

    /// <summary>Whether <paramref name="name"/>'s <c>state</c> row is in SQL Server's <c>machine_state</c> (M.ORCH-T5095): a
    /// <see cref="Local"/> row not in <see cref="HookState"/>, with SQL Server configured.</summary>
    private bool InMachineState(string name) => IsLocal(name) && !HookState.Contains(name) && Server is not null;

    /// <summary>An open connection to where <paramref name="name"/>'s <c>state</c> row is kept: SQL Server for one in
    /// <c>machine_state</c>, the machine-local file for the rest of <see cref="Local"/>, else the store of the orchestrator's data.</summary>
    public DbConnection OpenState(string name) =>
        InMachineState(name) ? Server!.Open() : IsLocal(name) ? LocalStore.Open() : Volatile.Contains(name) ? Open() : OpenData();

    /// <summary>An open connection to <see cref="MachineTables"/>' store (M.ORCH-T5095): SQL Server once configured, its rows
    /// keyed by <see cref="MachineKey"/> (<see cref="Mine"/>), else the machine-local file.</summary>
    public DbConnection OpenMachine() => Server is { } server ? server.Open() : LocalStore.Open();

    /// <summary>Runs <paramref name="change"/> in one write transaction on <see cref="OpenMachine"/>'s store; no dump is written.</summary>
    public void WriteMachine(Action<DbConnection, DbTransaction> change)
    {
        if (Server is null) LocalStore.Write((connection, tx) => change(connection, tx), dump: false);
        else WriteData(change, dump: false);
    }

    /// <summary>The condition, with its trailing <c>AND</c>, keeping a query on <paramref name="connection"/> to this machine's
    /// rows: <c>machine = @machine AND </c> on SQL Server (pass <see cref="MachineParameter"/>), nothing on the machine's own file.</summary>
    public static string Mine(DbConnection connection) => Sql.IsServer(connection) ? "machine = @machine AND " : "";

    /// <summary>The <c>@machine</c> parameter <see cref="Mine"/> names.</summary>
    public static (string Name, object? Value) MachineParameter => ("@machine", MachineKey);

    /// <summary><paramref name="name"/>'s <c>state</c> value on <paramref name="connection"/>: <c>machine_state</c>'s row for
    /// this machine there on SQL Server when it is <see cref="Local"/>, else <c>state</c>'s.</summary>
    internal static (string Value, double WrittenAt)? ReadState(DbConnection connection, DbTransaction? tx, string name) =>
        Sql.Read(connection, tx, $"SELECT value, written_at FROM {StateTable(connection, name)} WHERE {StateKey(connection, name)};",
                r => (r.GetString(0), Sql.Real(r, 1)), ("@name", name), MachineParameter)
            .Select(row => ((string, double)?)row).FirstOrDefault();

    /// <summary>Replaces <paramref name="name"/>'s <c>state</c> value on <paramref name="connection"/> (see <see cref="ReadState"/>);
    /// whether it's another value than the one kept.</summary>
    internal static bool WriteState(DbConnection connection, DbTransaction tx, string name, string value)
    {
        var changed = ReadState(connection, tx, name)?.Value != value;
        var at = (DateTime.UtcNow - DateTime.UnixEpoch).Ticks / (double)TimeSpan.TicksPerSecond;
        if (StateTable(connection, name) == "state") Sql.Upsert(connection, tx, "state", ["name"], ("name", name), ("value", value), ("written_at", at));
        else Sql.Upsert(connection, tx, "machine_state", ["machine", "name"], ("machine", MachineKey), ("name", name), ("value", value), ("written_at", at));
        return changed;
    }

    /// <summary>Drops <paramref name="name"/>'s <c>state</c> value on <paramref name="connection"/> (see <see cref="ReadState"/>); whether one was kept.</summary>
    internal static bool DeleteState(DbConnection connection, DbTransaction tx, string name) =>
        Sql.Run(connection, tx, $"DELETE FROM {StateTable(connection, name)} WHERE {StateKey(connection, name)};", ("@name", name), MachineParameter) > 0;

    private static string StateTable(DbConnection connection, string name) => Sql.IsServer(connection) && IsLocal(name) ? "machine_state" : "state";

    private static string StateKey(DbConnection connection, string name) => (StateTable(connection, name) == "state" ? "" : Mine(connection)) + "name = @name";

    /// <summary>The machine-local file beside the database (<c>orchestrator.local.db</c>), never committed.</summary>
    public string LocalPath => System.IO.Path.ChangeExtension(Path, ".local.db");

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (OrchestratorDb Store, DateTime MoveDueUtc)> LocalStores = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How often <see cref="LocalStore"/> looks again for <see cref="Local"/> rows and <see cref="LocalTables"/> rows
    /// left in this file: a hook written before M.ORCH-T3037 or M.ORCH-T3039 (one not yet rewritten, or a copy committed in
    /// another repo) still writes its marks, leases, slots and events here.</summary>
    internal static TimeSpan LocalMoveEvery { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>The machine-local file (<see cref="LocalPath"/>) the <see cref="Local"/> rows and <see cref="LocalTables"/> are
    /// kept in. The first use in a process, and the first after each <see cref="LocalMoveEvery"/>, moves any of those rows this
    /// file still holds (an install from before M.ORCH-T2975, or an older hook's write) into it, the newer copy of a row kept;
    /// what can't be moved now is tried again on the next use.</summary>
    public OrchestratorDb LocalStore
    {
        get
        {
            var now = DateTime.UtcNow;
            LocalStores.TryGetValue(LocalPath, out var kept);
            // A local file gone (deleted, the checkout cleaned) sends the hooks back to this one: what they wrote here moves now.
            if (kept.Store is not null && now < kept.MoveDueUtc && File.Exists(LocalPath)) return kept.Store;
            var store = kept.Store ?? new OrchestratorDb(LocalPath);
            try
            {
                MoveLocalRows(store);
                MoveMachineRows(store);
                LocalStores[LocalPath] = (store, now + LocalMoveEvery);
                CacheBound.Trim(LocalStores, LocalPath);
            }
            catch (Exception ex) when (ex is DbException or IOException or UnauthorizedAccessException) { }
            return store;
        }
    }

    private void MoveLocalRows(OrchestratorDb local)
    {
        var names = "name IN (" + string.Join(", ", Local.Select(n => "'" + n + "'")) + ")";
        var counts = LocalTables.Select(t => $"(SELECT COUNT(*) FROM {t})").Prepend($"(SELECT COUNT(*) FROM state WHERE {names})");
        using (var connection = Open())
            if (Convert.ToInt64(Sql.Scalar(connection, null, "SELECT " + string.Join(" + ", counts) + ";"), CultureInfo.InvariantCulture) == 0) return;
        // One transaction across both files (the database attached to the local one), so a row is either moved or left, never
        // copied twice: gate_events and subagent_slots have no key to tell a copy by.
        using var lc = local.Open();
        Sql.Run(lc, null, "ATTACH DATABASE @path AS tracked;", ("@path", Path));
        try
        {
            using var tx = lc.BeginTransaction(deferred: false);
            foreach (var sql in MoveSql(names)) Sql.Run(lc, tx, sql);
            tx.Commit();
        }
        finally { Sql.Run(lc, null, "DETACH DATABASE tracked;"); }
    }

    /// <summary>The statements moving the attached <c>tracked</c> file's local rows into the local file's own tables: a row
    /// with a key keeps the newer copy, by the time its writer stamped; the rest are added.</summary>
    private static IEnumerable<string> MoveSql(string names)
    {
        static string Upsert(string table, string columns, string key, string at, string where = "true", string? set = null) =>
            $"INSERT INTO main.{table} AS cur ({columns}) SELECT {columns} FROM tracked.{table} WHERE {where} " +
            $"ON CONFLICT ({key}) DO UPDATE SET {set ?? string.Join(", ", columns.Split(", ").Except(key.Split(", ")).Select(c => $"{c} = excluded.{c}"))} " +
            $"WHERE excluded.{at} > cur.{at};";
        yield return Upsert("state", "name, value, written_at", "name", "written_at", names);
        yield return Upsert("leases", "name, holder, pid, started, taken_at", "name", "taken_at");
        yield return "INSERT INTO main.gate_events (at, decision, held, tool, percent, account) " +
            "SELECT at, decision, held, tool, percent, account FROM tracked.gate_events ORDER BY id;";
        yield return "INSERT INTO main.subagent_slots (cli, gate_pid, taken_ns, touched_at) SELECT cli, gate_pid, taken_ns, touched_at FROM tracked.subagent_slots ORDER BY id;";
        yield return Upsert("subagent_wants", "cli, gate_pid, touched_at", "cli, gate_pid", "touched_at");
        yield return Upsert("cli_marks", "kind, pid, value, written_at, since", "kind, pid", "written_at",
            set: "value = excluded.value, written_at = excluded.written_at, since = MIN(COALESCE(cur.since, cur.written_at), COALESCE(excluded.since, excluded.written_at))");
        yield return Upsert("session_states", "session_id, value, written_at", "session_id", "written_at");
        yield return $"DELETE FROM tracked.state WHERE {names};";
        foreach (var table in LocalTables) yield return $"DELETE FROM tracked.{table};";
    }

    /// <summary>Every table, with the order the dump lists its rows in: by key, so a change shows up as a few lines in its diff.</summary>
    private static readonly (string Table, string Order, string Where)[] Tables =
    [
        ("accounts", "id", ""),
        ("members", "email", ""),
        ("usage_samples", "at, account", ""),
        ("pace_ledger", "end_utc, account", ""),
        ("usage_history", "day, repo, provider, account, before_utc", ""),
        ("ticket_costs", "session_id", ""),
        ("settings", "name", ""),
        ("assignments", "position", ""),
        ("organizations", "id", ""),
        ("org_members", "provider, login", ""),
        ("term_grants", "owner, viewer, session", ""),
        ("reminders", "id", ""),
        ("roles", "name", ""),
        ("agents", "id", ""),
        ("state", "name", " WHERE name NOT IN (" + string.Join(", ", Volatile.Select(v => "'" + v + "'")) + ")"),
    ];

    /// <summary>The columns the dump lists for <paramref name="table"/>: all of them, but <c>state</c>'s write time, which
    /// changes with every write where only the name and value are history worth a diff.</summary>
    internal static string Columns(string table) => table switch
    {
        "state" => "name, value",
        "mesh_members" => "machine, CAST(protocol AS bigint) AS protocol, version, key_fingerprint, CONVERT(nvarchar(33), joined, 126) AS joined",
        _ => "*",
    };

    /// <summary>How long a connection waits for another process's write before giving up with SQLITE_BUSY; tests shorten it.
    /// Microsoft.Data.Sqlite also retries a busy command until its own timeout (30 s by default), so that's held to the same.</summary>
    internal static int BusyTimeoutMs { get; set; } = 5000;

    /// <summary>The schema version: how many migrations there are, so a database at this number is current.</summary>
    public static int Version => Migrations.Length;

    /// <summary>An open connection with the schema brought up to date. Not pooled: a closed connection lets go of the file, so
    /// git can commit or replace it.</summary>
    public SqliteConnection Open()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path,
            Pooling = false,
            DefaultTimeout = Math.Max(1, (BusyTimeoutMs + 999) / 1000),
        }.ToString());
        try
        {
            connection.Open();
            Execute(connection, $"PRAGMA busy_timeout = {BusyTimeoutMs}; PRAGMA journal_mode = DELETE;");
            Migrate(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>A readable, deterministic SQL dump of the whole database (one INSERT per row, in key order), committed beside it.</summary>
    public static string Dump(DbConnection connection, DbTransaction? tx = null) =>
        Dump(connection, tx, Tables, "-- MindAttic.Orchestrator database dump (written with every change; the .db file is the store).\n");

    private static string Dump(DbConnection connection, DbTransaction? tx, (string Table, string Order, string Where)[] tables, string header)
    {
        var sb = new StringBuilder(header);
        static string Select((string Table, string Order, string Where) t) => $"SELECT {Columns(t.Table)} FROM {t.Table}{t.Where} ORDER BY {t.Order};";
        // SQL Server answers every table in one round trip (M.ORCH-T1748), its result sets in the tables' order: a dump is
        // written inside each write's transaction, holding the write lock, and across a network twelve round trips are slow.
        using var batch = Sql.IsServer(connection) ? connection.CreateCommand() : null;
        DbDataReader? all = null;
        if (batch is not null)
        {
            batch.Transaction = tx;
            batch.CommandText = string.Join("\n", tables.Select(Select));
            all = batch.ExecuteReader();
        }
        using var allReader = all;
        var first = true;
        foreach (var t in tables)
        {
            var table = t.Table;
            DumpTable(sb, table);
            if (all is not null && !first && !all.NextResult())
                throw new InvalidOperationException($"The dump's read of {table} came back without a result.");
            first = false;
            using var command = all is null ? connection.CreateCommand() : null;
            if (command is not null)
            {
                command.Transaction = tx;
                command.CommandText = Select(t);
            }
            using var own = command?.ExecuteReader();
            var r = all ?? own!;
            var columns = Enumerable.Range(0, r.FieldCount).Select(r.GetName).ToList();
            while (r.Read())
                DumpRow(sb, table, columns, Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "NULL" : r.GetValue(i) switch
                {
                    long n => n.ToString(CultureInfo.InvariantCulture),
                    double d => d.ToString("R", CultureInfo.InvariantCulture),
                    var v => DumpText(v.ToString()!),
                }));
        }
        return sb.ToString();
    }

    /// <summary>The dump as it stands now, from the store of the orchestrator's data.</summary>
    public string Dump()
    {
        using var connection = OpenData();
        return Dump(connection);
    }

    /// <summary>Writes <see cref="DumpPath"/> when its text changed (no BOM, LF, so it diffs as git keeps it).</summary>
    public void WriteDump(string dump)
    {
        try { if (File.Exists(DumpPath) && File.ReadAllText(DumpPath) == dump) return; }
        catch (IOException) { }
        // Each writer its own temp file, so two processes writing at once can't move each other's half-written text into place.
        var temp = $"{DumpPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, dump, new UTF8Encoding(false));
            File.Move(temp, DumpPath, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    /// <summary>
    /// Runs <paramref name="change"/> in one write transaction (taken at once, so writers queue on the busy timeout rather than
    /// fail at commit), then rewrites the dump from what it committed. A dump that can't be written now (the file held) is left
    /// for the next change: the .db is the store.
    /// </summary>
    public void Write(Action<SqliteConnection, SqliteTransaction> change, bool dump = true)
    {
        using var connection = Open();
        using (var tx = connection.BeginTransaction(deferred: false))
        {
            change(connection, tx);
            CommitChange(tx);
        }
        // A change only to rows the dump leaves out (Volatile) can't change it: not worth reading every table for. With SQL
        // Server the store of record, this file holds only what this machine shares, and the dump is written from the server.
        if (dump && Server is null) WriteCommittedDump(connection, () => connection.BeginTransaction(deferred: false));
    }

    /// <summary>Runs <paramref name="action"/> holding the database's write lock (BEGIN IMMEDIATE), so no other process's write is
    /// mid-flight and none starts until it returns: the file is whole while git reads it (M.ORCH-T536). Nothing is written.</summary>
    public T HoldingWrites<T>(Func<T> action)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction(deferred: false);
        try { return action(); }
        finally { tx.Rollback(); }
    }

    // ---- one state row, for the stores kept outside JsonStore (M.ORCH-T526) ----

    /// <summary><paramref name="name"/>'s <c>state</c> value and when it was written; null when none is kept.</summary>
    public (string Value, DateTime WrittenUtc)? LoadState(string name)
    {
        // A volatile row is this machine's (M.ORCH-T5095: SQL Server's machine_state, or the local file the hooks read); the rest
        // are the orchestrator's data (M.ORCH-T658).
        using var connection = OpenState(name);
        return ReadState(connection, null, name) is { } row
            ? (row.Value, DateTime.UnixEpoch.AddTicks((long)(row.WrittenAt * TimeSpan.TicksPerSecond))) : null;
    }

    /// <summary>Replaces <paramref name="name"/>'s <c>state</c> value (a volatile one without rewriting the dump).</summary>
    public void SaveState(string name, string json) => ChangeState(name, (connection, tx) => WriteState(connection, tx, name, json));

    /// <summary>Drops <paramref name="name"/>'s <c>state</c> value.</summary>
    public void DeleteState(string name) => ChangeState(name, (connection, tx) => DeleteState(connection, tx, name));

    /// <summary><see cref="WriteStateRow"/>, said as it commits when <paramref name="change"/> says the value changed (M.ORCH-T5726).</summary>
    private void ChangeState(string name, Func<DbConnection, DbTransaction, bool> change)
    {
        var changed = false;
        WriteStateRow(name, (connection, tx) => changed = change(connection, tx));
        if (changed) StoreChanges.NoteRow(this, name);
    }

    /// <summary>Runs <paramref name="change"/> in one write transaction on <see cref="OpenState"/>'s store for
    /// <paramref name="name"/>; only a saved (not volatile) row rewrites the dump.</summary>
    public void WriteStateRow(string name, Action<DbConnection, DbTransaction> change)
    {
        if (InMachineState(name)) WriteData(change, dump: false);
        else if (IsLocal(name)) LocalStore.Write((connection, tx) => change(connection, tx), dump: false);
        else if (Volatile.Contains(name)) Write((connection, tx) => change(connection, tx), dump: false);
        else WriteData(change);
    }

    private static void Migrate(SqliteConnection connection)
    {
        if (Scalar(connection) >= Migrations.Length) return;
        // Taken before reading the version again, so two processes opening a new database at once don't both migrate it.
        using var tx = connection.BeginTransaction(System.Data.IsolationLevel.Serializable);
        var version = Scalar(connection, tx);
        for (; version < Migrations.Length; version++)
            Execute(connection, Migrations[version], tx);
        Execute(connection, $"PRAGMA user_version = {Migrations.Length};", tx);
        tx.Commit();
    }

    private static long Scalar(SqliteConnection connection, SqliteTransaction? tx = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "PRAGMA user_version;";
        return (long)command.ExecuteScalar()!;
    }

    internal static void Execute(SqliteConnection connection, string sql, SqliteTransaction? tx = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
