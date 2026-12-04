using System.ComponentModel;
using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh;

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
        /// <summary>Whether the shared schema has <c>mesh_agents</c> (<see cref="SchemaVersion"/>).</summary>
        bool Ready();

        /// <summary>The session ids of this machine's rows.</summary>
        IReadOnlyList<string> Sessions();

        /// <summary>Writes or refreshes one row per CLI in <paramref name="live"/>.</summary>
        void Upsert(IReadOnlyList<Local> live);

        /// <summary>Deletes this machine's rows for <paramref name="sessions"/>.</summary>
        void Delete(IReadOnlyList<string> sessions);
    }

    public string Machine => config.Machine;

    /// <summary>Built from this machine's mesh config; null when it isn't in a mesh.</summary>
    public static MeshAgents? For(OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is { } c ? new MeshAgents(c, settings.MeshConnectTimeoutSeconds) : null;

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
    public static IReadOnlyList<Local> Here() => From(MailTargets.Live(new ContextCycler(), new AccountDirs()));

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
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public bool Ready()
    {
        using var connection = Open();
        return MeshSchema.Has(config.ConnectionString, SchemaVersion);
    }

    public IReadOnlyList<string> Sessions()
    {
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, SchemaVersion)) return [];
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT session_id FROM dbo.mesh_agents WHERE machine = @m;";
        command.Parameters.AddWithValue("@m", config.Machine);
        var sessions = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) sessions.Add(reader.GetString(0));
        return sessions;
    }

    public void Upsert(IReadOnlyList<Local> live)
    {
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, SchemaVersion)) return;
        foreach (var cli in live)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE dbo.mesh_agents SET agent_id = @a, pid = @p, product = @r, folder = @f, login = @l, started_at = @s, last_seen = SYSUTCDATETIME()
                WHERE machine = @m AND session_id = @id;
                IF @@ROWCOUNT = 0
                BEGIN TRY
                    INSERT dbo.mesh_agents (machine, session_id, agent_id, pid, product, folder, login, started_at, last_seen)
                    VALUES (@m, @id, @a, @p, @r, @f, @l, @s, SYSUTCDATETIME());
                END TRY
                BEGIN CATCH
                    IF ERROR_NUMBER() NOT IN (2601, 2627) THROW;
                END CATCH;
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
    }

    public void Delete(IReadOnlyList<string> sessions)
    {
        if (sessions.Count == 0) return;
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, SchemaVersion)) return;
        foreach (var session in sessions)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE dbo.mesh_agents WHERE machine = @m AND session_id = @id;";
            command.Parameters.AddWithValue("@m", config.Machine);
            command.Parameters.AddWithValue("@id", session);
            command.ExecuteNonQuery();
        }
    }

    private const string Columns = "machine, session_id, agent_id, pid, product, folder, login, started_at, last_seen";

    /// <summary>Every machine's rows, or <paramref name="machine"/>'s alone, by machine and folder; empty while the shared schema is
    /// older than <see cref="SchemaVersion"/>.</summary>
    public IReadOnlyList<Row> List(string? machine = null) =>
        Query($"SELECT {Columns} FROM dbo.mesh_agents" + (machine is null ? "" : " WHERE machine = @v") + " ORDER BY machine, folder, session_id;", machine);

    /// <summary>The rows of agent <paramref name="agentId"/> (one agent may run in more than one CLI).</summary>
    public IReadOnlyList<Row> ByAgent(string agentId) =>
        Query($"SELECT {Columns} FROM dbo.mesh_agents WHERE agent_id = @v ORDER BY machine, session_id;", agentId.Trim().ToLowerInvariant());

    /// <summary>The rows whose folder (the repo, or the workspace root's name) is <paramref name="folder"/>, on
    /// <paramref name="machine"/> when given.</summary>
    public IReadOnlyList<Row> ByFolder(string folder, string? machine = null) =>
        Query($"SELECT {Columns} FROM dbo.mesh_agents WHERE folder = @v" + (machine is null ? "" : " AND machine = @w") + " ORDER BY machine, session_id;",
            folder.Trim(), machine);

    /// <summary>The row of session <paramref name="sessionId"/>, or null.</summary>
    public Row? BySession(string sessionId) =>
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
    /// deletes the rows of those that ended, so the tick never waits on the shared database. An unreachable database is left to the
    /// lease pass to report; a shared schema older than <see cref="SchemaVersion"/> is said once and nothing is written.</summary>
    public sealed class Keeper(Func<OrchestratorSettings, IStore?>? storeFor = null, Func<IReadOnlyList<Local>>? here = null)
    {
        private readonly object gate = new();
        private readonly List<(bool, string)> pending = [];
        private Task? pass;
        private DateTime last = DateTime.MinValue;
        private bool waiting;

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
                if (!store.Ready())
                {
                    if (!waiting) lock (gate) pending.Add((true, WaitNotice));
                    waiting = true;
                    return;
                }
                waiting = false;
                var live = (here ?? Here)();
                var ended = Ended(store.Sessions(), live);
                store.Upsert(live);
                store.Delete(ended);
            }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException or IOException or UnauthorizedAccessException) { }
        }
    }
}
