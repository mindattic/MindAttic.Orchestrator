using System.ComponentModel;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// The mesh-wide agent directory (M.ORCH-T2716, docs/plans/mesh-collaboration-plan.md F2a): one <c>mesh_agents</c> row per machine
/// and CLI session holding what <see cref="MailTargets.Live"/> knows of it here (agent id, process, product, folder, login, start),
/// stamped by the database's clock. The daemon publishes this machine's rows and deletes those of CLIs that ended; any machine
/// reads them all to address mail and work across the mesh. A machine writes only its own rows (<see cref="MeshOwners"/>).
/// On a shared database older than <see cref="SchemaVersion"/> nothing is published or read.
/// </summary>
public sealed class MeshAgents(MeshConfig config, int connectTimeoutSeconds = 0) : MeshAgents.IStore
{
    /// <summary>The schema version that has <c>mesh_agents</c>, <c>mesh_mail</c> and <c>mesh_databases</c>.</summary>
    public const int SchemaVersion = 5;

    /// <summary>One CLI on this machine as it's published.</summary>
    public sealed record Local(string SessionId, string? AgentId, int? Pid, string? Product, string? Folder, string? Login, DateTime? StartedUtc);

    /// <summary>One machine's CLI as the directory holds it. Times are the database's clock, in UTC.</summary>
    public sealed record Row(string Machine, string SessionId, string? AgentId, int? Pid, string? Product, string? Folder, string? Login,
        DateTime? StartedUtc, DateTime LastSeenUtc);

    /// <summary>What the keeper needs of the directory, so it runs against a fake in tests.</summary>
    public interface IStore
    {
        /// <summary>Writes or refreshes one row per CLI in <paramref name="live"/> and deletes this machine's rows for
        /// <paramref name="ended"/>, together. The session ids of this machine's rows after it; null (nothing written) while the
        /// shared schema is older than <see cref="SchemaVersion"/>.</summary>
        IReadOnlyList<string>? Publish(IReadOnlyList<Local> live, IReadOnlyList<string> ended);
    }

    public string Machine => config.Machine;

    /// <summary>The hub's store on a spoke, which every read and write then goes through, no SQL opened (M.ORCH-T5605); null for this
    /// machine's own SQL.</summary>
    internal IMeshStore? Hub { get; init; }

    /// <summary>What this machine may publish when it is a member's own (M.ORCH-T5006); null on the owner's, where every row goes.</summary>
    internal KeptNode? Kept { get; init; }

    /// <summary>Built from this machine's mesh config, through the hub on a spoke; null when it isn't in a mesh.</summary>
    public static MeshAgents? For(OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is { } c ? new MeshAgents(c, settings.MeshConnectTimeoutSeconds)
            { Hub = c.Store(settings) as HubMeshStore, Kept = KeptNode.Here() } : null;

    internal const string Schema = """
        IF OBJECT_ID(N'dbo.mesh_agents') IS NULL
        BEGIN
            CREATE TABLE dbo.mesh_agents (
                machine NVARCHAR(128) NOT NULL,
                session_id NVARCHAR(128) NOT NULL,
                agent_id NVARCHAR(64) NULL,
                pid INT NULL,
                product NVARCHAR(32) NULL,
                folder NVARCHAR(260) NULL,
                login NVARCHAR(256) NULL,
                started_at DATETIME2 NULL,
                last_seen DATETIME2 NOT NULL,
                CONSTRAINT PK_mesh_agents PRIMARY KEY (machine, session_id));
            CREATE INDEX IX_mesh_agents_agent ON dbo.mesh_agents (agent_id);
        END
        """;

    /// <summary>This machine's live CLIs, as mail addresses them (<see cref="MailTargets.Live"/>), with each process's product and
    /// start where they can be read.</summary>
    public static IReadOnlyList<Local> Here() => Shared(KeptNode.Here(), From(MailTargets.Live(new ContextCycler(), new AccountDirs())));

    /// <summary><paramref name="live"/> as <paramref name="kept"/> lets it out: on a kept node only the CLIs in its org's repos, each
    /// naming its login only when that is lent (M.ORCH-T5006); all of it on the owner's machine.</summary>
    internal static IReadOnlyList<Local> Shared(KeptNode? kept, IReadOnlyList<Local> live) => kept is null ? live
        : [.. live.Where(c => kept.Repo(c.Folder)).Select(c => kept.Lent(c.Login) ? c : c with { Login = null })];

    /// <summary><paramref name="live"/> as directory rows, one per session.</summary>
    public static IReadOnlyList<Local> From(IReadOnlyList<LiveCli> live, Func<int, (string? Product, DateTime? StartedUtc)>? process = null) =>
        [.. live.DistinctBy(c => c.SessionId, StringComparer.OrdinalIgnoreCase).Select(c =>
        {
            var (product, started) = (process ?? ProcessOf)(c.Pid);
            return new Local(c.SessionId, c.Agent.ToLowerInvariant(), c.Pid, product, c.Folder, c.Login?.ToLowerInvariant(), started);
        })];

    private static (string? Product, DateTime? StartedUtc) ProcessOf(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            var name = p.ProcessName;
            var product = Providers.IsClaudeProcess(name) ? "claude" : string.Equals(name, "node", StringComparison.OrdinalIgnoreCase) ? "gemini" : name.ToLowerInvariant();
            try { return (product, p.StartTime.ToUniversalTime()); }
            catch (Win32Exception) { return (product, null); }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return (null, null); }
    }

    /// <summary>The sessions in <paramref name="published"/> no CLI in <paramref name="live"/> runs any more.</summary>
    public static IReadOnlyList<string> Ended(IReadOnlyList<string> published, IReadOnlyList<Local> live)
    {
        var running = live.Select(l => l.SessionId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. published.Where(s => !running.Contains(s))];
    }

    private SqlConnection Open()
    {
        var connection = new SqlConnection(connectTimeoutSeconds > 0
            ? new SqlConnectionStringBuilder(config.ConnectionString) { ConnectTimeout = connectTimeoutSeconds }.ConnectionString
            : config.ConnectionString);
        try
        {
            connection.Open();
            MeshSchema.Ensure(connection, config.ConnectionString);
            config.StampCaller(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public IReadOnlyList<string>? Publish(IReadOnlyList<Local> live, IReadOnlyList<string> ended)
    {
        live = Shared(Kept, live);
        if (Hub is { } hub) return MeshDatabases.AskHub(() => hub.AgentsPublishAsync(Guid.NewGuid().ToString(), live, ended));
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, SchemaVersion)) return null;
        using var tx = connection.BeginTransaction();
        foreach (var cli in live)
        {
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = """
                UPDATE dbo.mesh_agents SET agent_id = @a, pid = @p, product = @r, folder = @f, login = @l, started_at = @s, last_seen = SYSUTCDATETIME()
                WHERE machine = @m AND session_id = @id;
                IF @@ROWCOUNT = 0
                    INSERT dbo.mesh_agents (machine, session_id, agent_id, pid, product, folder, login, started_at, last_seen)
                    VALUES (@m, @id, @a, @p, @r, @f, @l, @s, SYSUTCDATETIME());
                """;
            command.Parameters.AddWithValue("@m", config.Machine);
            command.Parameters.AddWithValue("@id", cli.SessionId);
            command.Parameters.AddWithValue("@a", (object?)cli.AgentId ?? DBNull.Value);
            command.Parameters.AddWithValue("@p", (object?)cli.Pid ?? DBNull.Value);
            command.Parameters.AddWithValue("@r", (object?)cli.Product ?? DBNull.Value);
            command.Parameters.AddWithValue("@f", (object?)cli.Folder ?? DBNull.Value);
            command.Parameters.AddWithValue("@l", (object?)cli.Login ?? DBNull.Value);
            command.Parameters.AddWithValue("@s", (object?)cli.StartedUtc ?? DBNull.Value);
            command.ExecuteNonQuery();
        }
        foreach (var session in ended)
        {
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = "DELETE dbo.mesh_agents WHERE machine = @m AND session_id = @id;";
            command.Parameters.AddWithValue("@m", config.Machine);
            command.Parameters.AddWithValue("@id", session);
            command.ExecuteNonQuery();
        }
        var sessions = new List<string>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText = "SELECT session_id FROM dbo.mesh_agents WHERE machine = @m;";
            command.Parameters.AddWithValue("@m", config.Machine);
            using var reader = command.ExecuteReader();
            while (reader.Read()) sessions.Add(reader.GetString(0));
        }
        tx.Commit();
        return sessions;
    }

    /// <summary>What <c>store.agents.read</c> reads by: <see cref="List"/>, <see cref="ByAgent"/>, <see cref="ByFolder"/> or
    /// <see cref="BySession"/>.</summary>
    public const string ByAll = "all", ByAgentId = "agent", ByFolderName = "folder", BySessionId = "session";

    private const string Columns = "machine, session_id, agent_id, pid, product, folder, login, started_at, last_seen";

    /// <summary>Every machine's rows, or <paramref name="machine"/>'s alone, by machine and folder; empty while the shared schema is
    /// older than <see cref="SchemaVersion"/>.</summary>
    public IReadOnlyList<Row> List(string? machine = null) =>
        Hub is { } hub ? MeshDatabases.AskHub(() => hub.AgentsAsync(ByAll, null, machine)) :
        Query($"SELECT {Columns} FROM dbo.mesh_agents" + (machine is null ? "" : " WHERE machine = @v") + " ORDER BY machine, folder, session_id;", machine);

    /// <summary>The rows of agent <paramref name="agentId"/> (one agent may run in more than one CLI).</summary>
    public IReadOnlyList<Row> ByAgent(string agentId) =>
        Hub is { } hub ? MeshDatabases.AskHub(() => hub.AgentsAsync(ByAgentId, agentId)) :
        Query($"SELECT {Columns} FROM dbo.mesh_agents WHERE agent_id = @v ORDER BY machine, session_id;", agentId.Trim().ToLowerInvariant());

    /// <summary>The rows whose folder (the repo, or the workspace root's name) is <paramref name="folder"/>, on
    /// <paramref name="machine"/> when given.</summary>
    public IReadOnlyList<Row> ByFolder(string folder, string? machine = null) =>
        Hub is { } hub ? MeshDatabases.AskHub(() => hub.AgentsAsync(ByFolderName, folder, machine)) :
        Query($"SELECT {Columns} FROM dbo.mesh_agents WHERE folder = @v" + (machine is null ? "" : " AND machine = @w") + " ORDER BY machine, session_id;",
            folder.Trim(), machine);

    /// <summary>The row of session <paramref name="sessionId"/>, or null.</summary>
    public Row? BySession(string sessionId) =>
        Hub is { } hub ? MeshDatabases.AskHub(() => hub.AgentsAsync(BySessionId, sessionId)).FirstOrDefault() :
        Query($"SELECT {Columns} FROM dbo.mesh_agents WHERE session_id = @v;", sessionId.Trim()).FirstOrDefault();

    private List<Row> Query(string sql, string? v, string? w = null)
    {
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, SchemaVersion)) return [];
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        if (v is not null) command.Parameters.AddWithValue("@v", v);
        if (w is not null) command.Parameters.AddWithValue("@w", w);
        var rows = new List<Row>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            rows.Add(new(reader.GetString(0), reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetInt32(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : DateTime.SpecifyKind(reader.GetDateTime(7), DateTimeKind.Utc),
                DateTime.SpecifyKind(reader.GetDateTime(8), DateTimeKind.Utc)));
        return rows;
    }

    /// <summary>The daemon's side: every <c>MeshAgentPublishSeconds</c> (Vault) a background task writes this machine's live CLIs and
    /// deletes the rows of those that ended, in one <see cref="IStore.Publish"/> whose answer is what the next pass finds the ended
    /// in (so the first pass after a start deletes none), so the tick never waits on the shared database. An unreachable database is left to the
    /// lease pass to report; a shared schema older than <see cref="SchemaVersion"/> is said once and nothing is written.</summary>
    public sealed class Keeper(Func<OrchestratorSettings, IStore?>? storeFor = null, Func<IReadOnlyList<Local>>? here = null)
    {
        private readonly object gate = new();
        private readonly List<(bool, string)> pending = [];
        private Task? pass;
        private DateTime last = DateTime.MinValue;
        private bool waiting;
        private IReadOnlyList<string> published = [];

        /// <summary>The one line logged while the shared schema is older than <see cref="SchemaVersion"/>.</summary>
        public static string WaitNotice => $"mesh: agent directory waits for schema v{SchemaVersion}; {MeshSchema.UpdateNotice}";

        /// <summary>Starts a publish when one is due and none is running, and hands back the lines finished ones left. Never waits on
        /// the shared database.</summary>
        public IReadOnlyList<(bool Warn, string Line)> Tick(OrchestratorSettings settings, DateTime nowUtc)
        {
            if ((storeFor ?? (s => For(s)))(settings) is { } store && (pass is null || pass.IsCompleted)
                && nowUtc - last >= TimeSpan.FromSeconds(Math.Max(1, settings.MeshAgentPublishSeconds)))
            {
                last = nowUtc;
                pass = Task.Run(() => Pass(store));
            }
            lock (gate)
            {
                var lines = pending.ToList();
                pending.Clear();
                return lines;
            }
        }

        /// <summary>Waits for a running publish (tests and shutdown).</summary>
        public void Wait() => pass?.Wait();

        /// <summary>One publish, run synchronously.</summary>
        public void Pass(IStore store)
        {
            try
            {
                var live = (here ?? Here)();
                if (store.Publish(live, Ended(published, live)) is not { } now)
                {
                    if (!waiting) lock (gate) pending.Add((true, WaitNotice));
                    waiting = true;
                    return;
                }
                waiting = false;
                published = now;
            }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException or IOException or UnauthorizedAccessException) { }
        }
    }
}
