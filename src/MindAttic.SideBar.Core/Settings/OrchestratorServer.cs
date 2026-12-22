using System.Data.Common;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace MindAttic.SideBar.Settings;

/// <summary>
/// The orchestrator's SQL Server database (M.ORCH-T658): the store of record for its data — the account roster, Claude's
/// meter readings, the pace ledger, the usage and ticket-cost history, the settings, the assignments and the saved state —
/// on the full SQL Server instance beside the Prose database, in a database of its own (<see cref="DefaultDatabase"/>).
/// What only this machine's processes share is here too, each row keyed by its machine (<see cref="MachineTables"/>): the
/// leases, the pace gate's slots and events, each CLI's marks, the sessions' states and the volatile state rows
/// (<see cref="OrchestratorDb.Volatile"/>), which the hooks read and write on every tool call through pyodbc and ODBC Driver 18
/// (M.ORCH-T5096), as they read the settings and assignments; nothing is copied into <c>data/orchestrator.db</c> any more.
/// Turned on by <c>orchestrator db migrate</c>, which writes <see cref="ConfigFile"/>; with no connection configured (another
/// machine, a test's scratch database), everything stays in SQLite as before.
/// </summary>
public sealed class OrchestratorServer(string connectionString)
{
    /// <summary>The SQL Server database the orchestrator's store goes in unless <c>orchestrator db migrate</c> names another.</summary>
    public const string DefaultDatabase = "MindAttic.Orchestrator";

    /// <summary>A connection string to use instead of <see cref="ConfigFile"/>'s; "off" keeps everything in SQLite.</summary>
    public const string EnvVar = "MINDATTIC_ORCHESTRATOR_SQLSERVER";

    /// <summary>The machine's setting, under <c>%APPDATA%\MindAttic\MindAttic.Orchestrator</c>: <c>{"SqlServer": "..."}</c>.</summary>
    public static string ConfigFile => Path.Combine(JsonStore.LiveDirectory, "database.json");

    /// <summary>The full instance on this machine, Windows sign-in. Only what <c>orchestrator db migrate --server</c> builds when
    /// no connection string is given: a configured string (<see cref="ConfigFile"/>, <see cref="EnvVar"/>, <c>--connection</c>) is
    /// used exactly as written, so one naming its own <c>Authentication</c> (Entra ID, for Azure SQL Database), <c>Encrypt</c> and
    /// <c>Connect Timeout</c> keeps them (M.ORCH-T1748).</summary>
    public static string DefaultConnection(string server = "localhost", string database = DefaultDatabase) => new SqlConnectionStringBuilder
    {
        DataSource = server,
        InitialCatalog = database,
        IntegratedSecurity = true,
        TrustServerCertificate = true,
        Encrypt = false,
        ConnectTimeout = 5,
        ApplicationName = "MindAttic.Orchestrator",
    }.ConnectionString;

    /// <summary><c>orchestrator db migrate --mesh</c>'s target (M.ORCH-T3221): the mesh's server and this node's mesh login
    /// (<see cref="Mesh.MeshConfig"/>), in a database of the node's own, <c>MindAttic.Orchestrator.&lt;machine&gt;</c>.
    /// <c>Connection</c> holds the password, for the copy; <c>Saved</c> is the same string without it, for database.json,
    /// which <see cref="Configured"/> fills from the sealed login. Null when the sealed login wouldn't put the same password
    /// back (none sealed, another login, or the mesh string holding a password of its own).</summary>
    public static (string Connection, string Saved)? ForMesh(Mesh.MeshConfig mesh, string? loginFile = null, Mesh.MeshSqlLogin.Protector? protector = null)
    {
        var b = new SqlConnectionStringBuilder(mesh.ConnectionString) { InitialCatalog = DefaultDatabase + "." + mesh.Machine };
        if (b.UserID.Length == 0 || b.Password.Length == 0) return null;
        var connection = b.ConnectionString;
        var saved = WithoutPassword(connection);
        var filled = Mesh.MeshSqlLogin.Fill(saved, loginFile, protector);
        return filled is not null && new SqlConnectionStringBuilder(filled).Password == b.Password ? (connection, saved) : null;
    }

    /// <summary><paramref name="connection"/> with no Password keyword, every other property kept.</summary>
    public static string WithoutPassword(string connection)
    {
        var b = new SqlConnectionStringBuilder(connection);
        b.Remove("Password");
        return b.ConnectionString;
    }

    /// <summary>The SQL Server connection string this store connects with.</summary>
    public string ConnectionString { get; } = connectionString;

    /// <summary>The server and database, for a message or a log line: never the connection string itself, which may hold a
    /// service principal's secret (M.ORCH-T1748).</summary>
    public string Describe()
    {
        try
        {
            var b = new SqlConnectionStringBuilder(ConnectionString);
            return $"{b.DataSource}/{b.InitialCatalog}";
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException) { return "a connection string that can't be read"; }
    }

    /// <summary><paramref name="connection"/> with its password (a SQL login's, or a service principal's secret) replaced by
    /// <c>***</c>, for anything that must show the string; one that can't be read is not shown at all (M.ORCH-T1748).</summary>
    public static string Redact(string connection)
    {
        try
        {
            var b = new SqlConnectionStringBuilder(connection);
            if (b.Password.Length > 0) b.Password = "***";
            return b.ConnectionString;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException) { return "(a connection string that can't be read)"; }
    }

    /// <summary>The host names Azure SQL Database's servers end in (the public cloud, then the sovereign ones).</summary>
    private static readonly string[] AzureHosts =
        [".database.windows.net", ".database.usgovcloudapi.net", ".database.chinacloudapi.cn", ".database.cloudapi.de"];

    private static (string? Connection, bool Azure) azureCached;

    /// <summary>Whether <paramref name="connection"/> names an Azure SQL Database server (M.ORCH-T1748), told from its host
    /// name alone (no round trip): there the database is provisioned ahead, there is no <c>master</c> to create it from, and
    /// nothing server-level (<c>sp_configure</c>) may run. False for none, for one that can't be read, and for localhost.</summary>
    public static bool IsAzure(string? connection)
    {
        if (string.IsNullOrWhiteSpace(connection)) return false;
        lock (CacheLock) if (azureCached.Connection == connection) return azureCached.Azure;
        bool azure;
        try
        {
            // "tcp:name.database.windows.net,1433": the host is what's between the protocol and the port or instance.
            var host = new SqlConnectionStringBuilder(connection).DataSource.Trim();
            var colon = host.IndexOf(':');
            if (colon >= 0) host = host[(colon + 1)..];
            var end = host.IndexOfAny([',', '\\']);
            if (end >= 0) host = host[..end];
            host = host.Trim();
            azure = AzureHosts.Any(suffix => host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException) { azure = false; }
        lock (CacheLock) azureCached = (connection, azure);
        return azure;
    }

    /// <summary>Whether the database this machine is configured for (<see cref="Configured"/>) is on Azure SQL Database.</summary>
    public static bool ConfiguredIsAzure() => IsAzure(Configured());

    private static (DateTime Stamp, string? Connection) cached = (DateTime.MinValue, null);
    private static readonly System.Threading.Lock CacheLock = new();

    /// <summary>The connection string configured for the live database, or null for SQLite alone. The file is read again
    /// whenever its time changes (one stat a call), so <c>orchestrator db migrate</c> (or <c>db back</c>) reaches every running
    /// process at its next write, none still writing the store it left.</summary>
    public static string? Configured()
    {
        if (Environment.GetEnvironmentVariable(EnvVar) is { Length: > 0 } env)
            return string.Equals(env, "off", StringComparison.OrdinalIgnoreCase) ? null : env;
        var stamp = File.GetLastWriteTimeUtc(ConfigFile); // 1601-01-01 when the file isn't there
        lock (CacheLock)
        {
            if (stamp == cached.Stamp) return cached.Connection;
            string? connection = null;
            try
            {
                connection = ReadConfig(ConfigFile);
            }
            // Mid-write: the setting it had stands, and the next call reads it again.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return cached.Connection; }
            cached = (stamp, connection);
            return connection;
        }
    }

    /// <summary>The <c>SqlServer</c> connection in <paramref name="file"/> (a database.json), its password filled from the sealed
    /// mesh login when it names that login and holds none (<see cref="Mesh.MeshSqlLogin.Fill"/>); null when there is none.</summary>
    public static string? ReadConfig(string file, string? loginFile = null, Mesh.MeshSqlLogin.Protector? protector = null)
    {
        if (!File.Exists(file)) return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        return doc.RootElement.TryGetProperty("SqlServer", out var s) && s.ValueKind == JsonValueKind.String && s.GetString() is { Length: > 0 } c
            ? Mesh.MeshSqlLogin.Fill(c, loginFile, protector)
            : null;
    }

    /// <summary>Forgets the cached setting, after <c>orchestrator db migrate</c> writes it.</summary>
    public static void Reload()
    {
        lock (CacheLock) cached = (DateTime.MinValue, null);
    }

    /// <summary>Saves <paramref name="connection"/> as this machine's setting (null removes it: SQLite alone); a test passes
    /// its own <paramref name="file"/>.</summary>
    public static void Configure(string? connection, string? file = null)
    {
        file ??= ConfigFile;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (connection is null) File.Delete(file);
        else
        {
            var temp = file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new Dictionary<string, string> { ["SqlServer"] = connection }, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, file, overwrite: true);
        }
        Reload();
    }

    private static (int ConnectTimeoutSeconds, int Retries) bounds = (OrchestratorSettings.DefaultOrchestratorSqlConnectTimeoutSeconds, 2);

    /// <summary>Takes <see cref="OrchestratorSettings.OrchestratorSqlConnectTimeoutSeconds"/> and
    /// <see cref="OrchestratorSettings.OrchestratorSqlRetries"/> from <paramref name="s"/> for every later <see cref="Open"/>
    /// (M.ORCH-T3222).</summary>
    public static void Apply(OrchestratorSettings s) => bounds = (Math.Max(1, s.OrchestratorSqlConnectTimeoutSeconds), Math.Max(0, s.OrchestratorSqlRetries));

    /// <summary>The SqlClient errors <see cref="Open"/> tries again after: a connection that timed out, was refused, dropped or
    /// couldn't resolve its host (the WAN to mindattic-01 blinking), and Azure's own transient ones.</summary>
    private static readonly int[] TransientErrors = [-2, 2, 20, 53, 64, 233, 4060, 10053, 10054, 10060, 10061, 11001, 40197, 40501, 40613, 49918, 49919, 49920];

    /// <summary><see cref="ConnectionString"/> with the configured connect timeout (M.ORCH-T3222).</summary>
    internal string BoundedConnectionString => new SqlConnectionStringBuilder(ConnectionString) { ConnectTimeout = bounds.ConnectTimeoutSeconds }.ConnectionString;

    /// <summary>Where the once-per-outage lines go; a test listens here.</summary>
    internal static Action<string> Report = line => OrchestratorLog.For("OrchestratorServer").Warning("{Line}", line);

    private static readonly HashSet<string> Down = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>An open connection (pooled), the schema brought up to date the first time in each process. Each attempt waits
    /// <see cref="OrchestratorSettings.OrchestratorSqlConnectTimeoutSeconds"/>, and a transient error is tried again
    /// <see cref="OrchestratorSettings.OrchestratorSqlRetries"/> times (M.ORCH-T3222); an unreachable server is logged once when it
    /// goes down and once when it is back, by server and database alone.</summary>
    public SqlConnection Open()
    {
        var (_, retries) = bounds;
        var connection = new SqlConnection(BoundedConnectionString);
        if (retries > 0)
            connection.RetryLogicProvider = SqlConfigurableRetryFactory.CreateFixedRetryProvider(new SqlRetryLogicOption
            {
                NumberOfTries = retries + 1,
                DeltaTime = TimeSpan.FromSeconds(1),
                MaxTimeInterval = TimeSpan.FromSeconds(1),
                TransientErrors = TransientErrors,
            });
        try
        {
            connection.Open();
        }
        catch (Exception ex) when (ex is SqlException or AggregateException)
        {
            connection.Dispose();
            bool first;
            lock (Down) first = Down.Add(Describe());
            if (first) Report($"The orchestrator's SQL Server store {Describe()} is unreachable ({Reason(ex)}); its next calls fail until it is back.");
            throw;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
        bool back;
        lock (Down) back = Down.Remove(Describe());
        if (back) Report($"The orchestrator's SQL Server store {Describe()} is reachable again.");
        try
        {
            EnsureSchema(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>The error's number, never its text, which may quote the server's own words.</summary>
    private static string Reason(Exception ex) => (ex as SqlException ?? ex.InnerException as SqlException ?? (ex as AggregateException)?.InnerExceptions.OfType<SqlException>().LastOrDefault()) is { } sql
        ? $"SqlClient error {sql.Number}"
        : ex.GetType().Name;

    /// <summary>Takes the database's one write lock for <paramref name="tx"/>, as SQLite's BEGIN IMMEDIATE did: the daemon, a
    /// dashboard and a CLI changing the same thing at once queue here, and none saves over what another added.</summary>
    public static void Lock(DbConnection connection, DbTransaction tx)
    {
        using var command = Sql.Command(connection, tx,
            "DECLARE @r int; EXEC @r = sp_getapplock @Resource = N'MindAttic.Orchestrator.write', @LockMode = N'Exclusive', " +
            "@LockOwner = N'Transaction', @LockTimeout = @timeout; SELECT @r;", ("@timeout", OrchestratorDb.BusyTimeoutMs));
        if (Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) < 0)
            throw new IOException("The orchestrator's SQL Server database stayed busy past its timeout.");
    }

    // ---- the schema ----

    private static readonly HashSet<string> Ready = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The tables the server keeps, in the column order SQLite's have after every step of <see cref="OrchestratorDb"/>'s
    /// migrations (a column added there needs adding here, as a new step: <c>OrchestratorServerTests</c> holds them alike), so
    /// <see cref="OrchestratorDb.Dump"/> writes the same text from either. Keys are <c>nvarchar(450)</c> (an index's limit);
    /// the database's binary collation compares and orders them as SQLite does.
    /// </summary>
    internal static readonly (string Table, string Columns, string? Index)[] Tables =
    [
        ("accounts", """
            id nvarchar(450) NOT NULL PRIMARY KEY, email nvarchar(max) NULL, org nvarchar(max) NULL, "plan" nvarchar(max) NULL,
            five_hour_percent float NULL, five_hour_reset float NULL, week_percent float NULL, week_reset float NULL,
            read_at float NULL, signed_in_at float NULL
            """, null),
        ("members", """
            email nvarchar(450) NOT NULL PRIMARY KEY, name nvarchar(max) NULL, role nvarchar(64) NOT NULL, tier nvarchar(64) NOT NULL,
            status nvarchar(64) NOT NULL, joined_at float NOT NULL, updated_at float NOT NULL, alias nvarchar(max) NULL,
            seat bigint NOT NULL DEFAULT 1
            """, null),
        ("usage_samples", """
            at nvarchar(64) NOT NULL, "percent" float NOT NULL, reset nvarchar(64) NOT NULL, window_fresh bigint NOT NULL,
            account nvarchar(386) NULL
            """, "CREATE INDEX usage_samples_key ON usage_samples (at, account);"),
        ("pace_ledger", """
            end_utc nvarchar(64) NOT NULL, account nvarchar(450) NULL, start_utc nvarchar(64) NOT NULL, grade nvarchar(64) NOT NULL,
            why nvarchar(max) NOT NULL, peak_percent float NULL, final_percent float NULL, fresh bigint NOT NULL, samples bigint NOT NULL,
            minutes_at_target float NOT NULL, limit_hit_utc nvarchar(64) NULL, weekly_hit_utc nvarchar(64) NULL, held bigint NOT NULL,
            held_minutes float NOT NULL, refused bigint NOT NULL, prompts_answered bigint NOT NULL, exempt bigint NOT NULL, gaps nvarchar(max) NOT NULL
            """, "CREATE INDEX pace_ledger_window ON pace_ledger (end_utc, account);"),
        ("usage_history", """
            day nvarchar(16) NOT NULL, repo nvarchar(450) NOT NULL, provider nvarchar(64) NOT NULL, account nvarchar(450) NULL,
            before_utc nvarchar(64) NULL, fresh bigint NOT NULL
            """, "CREATE INDEX usage_history_key ON usage_history (day, repo, provider);"),
        ("ticket_costs", """
            session_id nvarchar(450) NOT NULL PRIMARY KEY, ticket_id nvarchar(450) NOT NULL, type nvarchar(64) NULL, repo nvarchar(450) NOT NULL,
            fresh bigint NOT NULL, last_utc nvarchar(64) NOT NULL, own_share bigint NOT NULL, model nvarchar(128) NULL
            """, null),
        ("settings", "name nvarchar(450) NOT NULL PRIMARY KEY, value nvarchar(max) NOT NULL", null),
        ("assignments", """
            position bigint NOT NULL PRIMARY KEY, ticket_id nvarchar(450) NULL, repo nvarchar(450) NULL, directory nvarchar(max) NULL,
            provider nvarchar(64) NULL, started_utc nvarchar(64) NULL, worktree bigint NULL, pilot bigint NULL, pilot_started_utc nvarchar(64) NULL,
            log nvarchar(max) NULL, cli bigint NULL, cli_session nvarchar(450) NULL, model nvarchar(128) NULL, reviewed_utc nvarchar(64) NULL,
            account nvarchar(450) NULL, agent nvarchar(64) NULL, role nvarchar(128) NULL
            """, null),
        ("state", "name nvarchar(450) NOT NULL PRIMARY KEY, value nvarchar(max) NOT NULL, written_at float NOT NULL", null),
        // Organizations above people (M.ORCH-T655): each org, and each login's org and person (a login by its provider and itself).
        ("organizations", "id nvarchar(450) NOT NULL PRIMARY KEY, name nvarchar(max) NOT NULL, position bigint NOT NULL, created_utc nvarchar(64) NULL", null),
        ("org_members", """
            provider nvarchar(64) NOT NULL, login nvarchar(386) NOT NULL, org_id nvarchar(450) NOT NULL, person nvarchar(max) NOT NULL,
            added_utc nvarchar(64) NULL
            """, "ALTER TABLE org_members ADD CONSTRAINT org_members_key PRIMARY KEY (provider, login); CREATE INDEX org_members_org ON org_members (org_id);"),
        // The team gateway's viewing ACL and audit (M.ORCH-T934). The grant key's columns are sized to fit an index key (900 bytes).
        ("term_grants", """
            owner nvarchar(128) NOT NULL, viewer nvarchar(256) NOT NULL, session nvarchar(64) NOT NULL, level nvarchar(16) NOT NULL,
            expires_utc nvarchar(64) NULL, created_by nvarchar(256) NULL, created_utc nvarchar(64) NOT NULL
            """, "ALTER TABLE term_grants ADD CONSTRAINT term_grants_key PRIMARY KEY (owner, viewer, session);"),
        ("term_audit", """
            id nvarchar(64) NOT NULL PRIMARY KEY, at_utc nvarchar(64) NOT NULL, event nvarchar(16) NOT NULL, viewer nvarchar(256) NOT NULL,
            owner nvarchar(256) NULL, session nvarchar(64) NOT NULL, level nvarchar(16) NOT NULL, remote nvarchar(64) NULL,
            frames bigint NOT NULL, bytes bigint NOT NULL, detail nvarchar(max) NULL
            """, "CREATE INDEX term_audit_at ON term_audit (at_utc);"),
        // The resource ledger (M.ORCH-T1676). The key's columns are sized to fit an index key (900 bytes): a longer path is refused
        // by ResourceLedger.Normalize.
        ("resources", """
            machine nvarchar(64) NOT NULL, kind nvarchar(32) NOT NULL, path nvarchar(320) NOT NULL, owner nvarchar(450) NOT NULL,
            ticket nvarchar(128) NULL, created_utc nvarchar(64) NOT NULL, expires_utc nvarchar(64) NULL, released_utc nvarchar(64) NULL
            """, "ALTER TABLE resources ADD CONSTRAINT resources_key PRIMARY KEY (machine, kind, path); CREATE INDEX resources_owner ON resources (owner);"),
        // The reminders that nag (M.ORCH-T1932).
        ("reminders", """
            id nvarchar(64) NOT NULL PRIMARY KEY, message nvarchar(max) NOT NULL, every_minutes float NOT NULL, backoff float NOT NULL,
            max_every_minutes float NULL, until_ticket nvarchar(128) NULL, created_utc nvarchar(64) NOT NULL, next_utc nvarchar(64) NOT NULL,
            nags bigint NOT NULL, last_nag_utc nvarchar(64) NULL, ended_utc nvarchar(64) NULL, ended_why nvarchar(max) NULL
            """, null),
        // Roles and agents, the "who" (M.ORCH-T1742).
        ("roles", """
            name nvarchar(128) NOT NULL PRIMARY KEY, brief nvarchar(max) NOT NULL, model nvarchar(64) NULL, effort nvarchar(16) NULL,
            tools nvarchar(max) NULL, takes nvarchar(max) NULL, source nvarchar(max) NULL, updated_utc nvarchar(64) NOT NULL
            """, null),
        ("agents", """
            id nvarchar(64) NOT NULL PRIMARY KEY, role nvarchar(128) NOT NULL, owner nvarchar(256) NOT NULL, runtime nvarchar(32) NOT NULL,
            state nvarchar(16) NOT NULL, heartbeat_utc nvarchar(64) NULL, unit nvarchar(128) NULL, created_utc nvarchar(64) NOT NULL,
            state_utc nvarchar(64) NOT NULL
            """, "CREATE INDEX agents_owner ON agents (owner); CREATE INDEX agents_role ON agents (role);"),
    ];

    /// <summary>
    /// The tables of what one machine's processes share (M.ORCH-T5094), each row keyed by the <c>machine</c> it is on: SQLite's
    /// machine-local file's tables (<see cref="OrchestratorDb.LocalTables"/>) and the agent mailbox with a <c>machine</c> column,
    /// and <c>machine_state</c> for its <see cref="OrchestratorDb.Local"/> state rows. Neither copied by <c>orchestrator db
    /// migrate</c> nor dumped: each machine writes only its own. <c>OrchestratorServerTests</c> holds each alike to its SQLite
    /// table (<see cref="SqliteTable"/>) but for the <c>machine</c> column.
    /// </summary>
    internal static readonly (string Table, string Columns, string? Index)[] MachineTables =
    [
        ("leases", """
            machine nvarchar(64) NOT NULL, name nvarchar(386) NOT NULL, holder nvarchar(max) NOT NULL, pid bigint NOT NULL, started float NULL,
            taken_at float NOT NULL
            """, "ALTER TABLE leases ADD CONSTRAINT leases_key PRIMARY KEY (machine, name);"),
        ("gate_events", """
            machine nvarchar(64) NOT NULL, id bigint IDENTITY(1,1) NOT NULL PRIMARY KEY, at nvarchar(64) NOT NULL, decision nvarchar(64) NOT NULL,
            held float NOT NULL, tool nvarchar(max) NULL, "percent" float NULL, account nvarchar(450) NULL
            """, "CREATE INDEX gate_events_at ON gate_events (machine, at);"),
        ("subagent_slots", """
            machine nvarchar(64) NOT NULL, id bigint IDENTITY(1,1) NOT NULL PRIMARY KEY, cli nvarchar(128) NOT NULL, gate_pid bigint NOT NULL,
            taken_ns bigint NOT NULL, touched_at float NOT NULL
            """, "CREATE INDEX subagent_slots_cli ON subagent_slots (machine, cli);"),
        ("subagent_wants", """
            machine nvarchar(64) NOT NULL, cli nvarchar(128) NOT NULL, gate_pid bigint NOT NULL, touched_at float NOT NULL
            """, "ALTER TABLE subagent_wants ADD CONSTRAINT subagent_wants_key PRIMARY KEY (machine, cli, gate_pid);"),
        ("cli_marks", """
            machine nvarchar(64) NOT NULL, kind nvarchar(64) NOT NULL, pid bigint NOT NULL, value nvarchar(max) NOT NULL, written_at float NOT NULL,
            since float NULL
            """, "ALTER TABLE cli_marks ADD CONSTRAINT cli_marks_key PRIMARY KEY (machine, kind, pid);"),
        ("session_states", """
            machine nvarchar(64) NOT NULL, session_id nvarchar(386) NOT NULL, value nvarchar(max) NOT NULL, written_at float NOT NULL
            """, "ALTER TABLE session_states ADD CONSTRAINT session_states_key PRIMARY KEY (machine, session_id);"),
        ("machine_state", """
            machine nvarchar(64) NOT NULL, name nvarchar(386) NOT NULL, value nvarchar(max) NOT NULL, written_at float NOT NULL
            """, "ALTER TABLE machine_state ADD CONSTRAINT machine_state_key PRIMARY KEY (machine, name);"),
        // The agent mailbox (M.ORCH-T1745), each message the machine its agent's CLI runs on (M.ORCH-T5094).
        ("agent_messages", """
            id nvarchar(64) NOT NULL PRIMARY KEY, to_agent nvarchar(64) NOT NULL, from_agent nvarchar(256) NOT NULL, unit nvarchar(128) NULL,
            body nvarchar(max) NOT NULL, sent_utc nvarchar(64) NOT NULL, read_utc nvarchar(64) NULL, machine nvarchar(64) NOT NULL
            """, "CREATE INDEX agent_messages_to ON agent_messages (machine, to_agent, read_utc);"),
    ];

    /// <summary>The SQLite table <paramref name="table"/> (one of <see cref="MachineTables"/>) keeps the same rows as.</summary>
    internal static string SqliteTable(string table) => table == "machine_state" ? "state" : table;

    /// <summary>The schema's version: 1, the tables of SQLite's first ten steps; 2, <c>members</c> (M.ORCH-T670); 3,
    /// <c>assignments.account</c> (M.ORCH-T668); 4, <c>organizations</c> and <c>org_members</c> (M.ORCH-T655); 5, <c>term_grants</c>
    /// and <c>term_audit</c> (M.ORCH-T934); 6, <c>resources</c> (M.ORCH-T1676); 7, <c>reminders</c> (M.ORCH-T1932); 8, <c>roles</c> and
    /// <c>agents</c> (M.ORCH-T1742); 9, <c>assignments.agent</c> (M.ORCH-T1743); 10, <c>assignments.role</c> (M.ORCH-T1746);
    /// 11, <c>agent_messages</c> (M.ORCH-T1745); 12, <c>members.alias</c> (M.ORCH-T2221); 13, <c>usage_samples.account</c>, each
    /// reading keyed by its time and its login (M.ORCH-T3112); 14, the machine-keyed tables (<see cref="MachineTables"/>) and
    /// <c>agent_messages.machine</c> (M.ORCH-T5094); 15, <c>members.seat</c> (M.ORCH-T5366).</summary>
    public const int SchemaVersion = 15;

    /// <summary>The changes to tables already there, one step per version past 1, as SQLite's migrations add them: a column
    /// added to a table there is one more step here (an <c>ALTER TABLE ... ADD</c>, also added to its <see cref="Tables"/> row so
    /// a new database has it). A new table needs no statement: every table missing is created at any version change.</summary>
    private static readonly (string Table, string Sql)[] Steps =
    [
        ("members", ""), // 2: members, a new table (created with the rest below)
        ("assignments", "IF COL_LENGTH(N'assignments', N'account') IS NULL ALTER TABLE assignments ADD account nvarchar(450) NULL;"), // 3: the login each was dispatched on (M.ORCH-T668)
        ("organizations", ""), // 4: organizations and org_members, new tables (created with the rest below; M.ORCH-T655)
        ("term_grants", ""), // 5: term_grants and term_audit, new tables (created with the rest below; M.ORCH-T934)
        ("resources", ""), // 6: resources, the resource ledger, a new table (created with the rest below; M.ORCH-T1676)
        ("reminders", ""), // 7: reminders, the reminders that nag, a new table (created with the rest below; M.ORCH-T1932)
        ("roles", ""), // 8: roles and agents, new tables (created with the rest below; M.ORCH-T1742)
        ("assignments", "IF COL_LENGTH(N'assignments', N'agent') IS NULL ALTER TABLE assignments ADD agent nvarchar(64) NULL;"), // 9: the agent working each (M.ORCH-T1743)
        ("assignments", "IF COL_LENGTH(N'assignments', N'role') IS NULL ALTER TABLE assignments ADD role nvarchar(128) NULL;"), // 10: the role each is worked as (M.ORCH-T1746)
        ("agent_messages", ""), // 11: agent_messages, the agent mailbox, a new table (created with the rest below; M.ORCH-T1745)
        ("members", "IF COL_LENGTH(N'members', N'alias') IS NULL ALTER TABLE members ADD alias nvarchar(max) NULL;"), // 12: a member's alias (M.ORCH-T2221)
        // 13: which login each meter reading is for (M.ORCH-T3112; NULL: the global login), the key widened from the time alone
        // to (at, account): the old primary key (its name the server's own) dropped, the column added, the new index made.
        ("usage_samples", """
            IF COL_LENGTH(N'usage_samples', N'account') IS NULL
            BEGIN
                DECLARE @pk sysname = (SELECT name FROM sys.key_constraints WHERE parent_object_id = OBJECT_ID(N'usage_samples') AND type = 'PK');
                DECLARE @drop nvarchar(400) = N'ALTER TABLE usage_samples DROP CONSTRAINT ' + QUOTENAME(@pk);
                IF @pk IS NOT NULL EXEC (@drop);
                ALTER TABLE usage_samples ADD account nvarchar(386) NULL;
                EXEC (N'CREATE INDEX usage_samples_key ON usage_samples (at, account);');
            END
            """),
        // 14: the machine-keyed tables, new (created with the rest below), and the machine each mailed message is for
        // (M.ORCH-T5094): a message already there is no machine's (''), the mailbox having been each machine's SQLite file.
        ("agent_messages", """
            IF COL_LENGTH(N'agent_messages', N'machine') IS NULL
            BEGIN
                ALTER TABLE agent_messages ADD machine nvarchar(64) NOT NULL CONSTRAINT agent_messages_machine DEFAULT N'';
                DROP INDEX agent_messages_to ON agent_messages;
                EXEC (N'CREATE INDEX agent_messages_to ON agent_messages (machine, to_agent, read_utc);');
            END
            """),
        ("members", "IF COL_LENGTH(N'members', N'seat') IS NULL ALTER TABLE members ADD seat bigint NOT NULL DEFAULT 1;"), // 15: whether a member holds a Team seat (M.ORCH-T5366)
    ];

    private void EnsureSchema(SqlConnection connection)
    {
        lock (Ready) if (Ready.Contains(ConnectionString)) return;
        // A schema already current is seen without the write lock (M.ORCH-T3304): a process whose first call is a read (the
        // settings) never queues behind a writer holding it; only bringing the schema up to date takes it.
        if (InstalledVersion(connection, null) < SchemaVersion)
            using (var tx = connection.BeginTransaction())
            {
                Lock(connection, tx);
                Upgrade(connection, tx);
                tx.Commit();
            }
        KeepLogReusable(connection);
        lock (Ready) { Ready.Add(ConnectionString); CacheBound.Trim(Ready, ConnectionString); }
    }

    /// <summary>Puts a store in the SIMPLE recovery model (M.ORCH-T5525). Nothing backs a store's log up, so in FULL (model's
    /// default, which a restore keeps) its log is never reused: one grew to 1.6 TB and filled its disk. Only databases named as
    /// this app's stores are changed, so the shared Tickets and Mesh databases, which have log backups, stay FULL.</summary>
    public const string KeepLogReusableSql = """
        IF CONVERT(int, SERVERPROPERTY('EngineEdition')) <> 5 AND EXISTS (SELECT 1 FROM sys.databases
            WHERE database_id = DB_ID() AND recovery_model_desc <> N'SIMPLE'
              AND (name = N'MindAttic.Orchestrator' OR name LIKE N'MindAttic.Orchestrator.%'))
            ALTER DATABASE CURRENT SET RECOVERY SIMPLE;
        """;

    /// <summary>Runs <see cref="KeepLogReusableSql"/>. A refusal (a running backup, a login without the right) is reported and
    /// the store stays usable; the next process tries again.</summary>
    private void KeepLogReusable(SqlConnection connection)
    {
        try
        {
            using var command = Sql.Command(connection, null, KeepLogReusableSql);
            command.CommandTimeout = Math.Max(1, OrchestratorDb.BusyTimeoutMs / 1000);
            command.ExecuteNonQuery();
        }
        catch (SqlException ex)
        {
            Report($"The orchestrator's SQL Server store {Describe()} couldn't be put in the SIMPLE recovery model ({Reason(ex)}); its log grows until it is.");
        }
    }

    /// <summary>The schema version the database holds; 0 when it has none yet.</summary>
    private static int InstalledVersion(SqlConnection connection, DbTransaction? tx) =>
        Sql.Scalar(connection, tx, "IF OBJECT_ID(N'schema_version') IS NOT NULL SELECT MAX(version) FROM schema_version;") is { } v
            ? Convert.ToInt32(v, System.Globalization.CultureInfo.InvariantCulture) : 0;

    private static void Upgrade(SqlConnection connection, DbTransaction tx)
    {
        Sql.Run(connection, tx, "IF OBJECT_ID(N'schema_version') IS NULL CREATE TABLE schema_version (version int NOT NULL);");
        // Read again under the lock: another process may have brought it up to date meanwhile.
        var version = InstalledVersion(connection, tx);
        if (version >= SchemaVersion) return;
        // A database already at 1 or later has its tables' older columns: only the steps past its version alter them.
        // Created now, a table has every column its row lists, so no step runs on it.
        var created = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (table, columns, index) in Tables.Concat(MachineTables))
        {
            if (Sql.Scalar(connection, tx, $"SELECT OBJECT_ID(N'{table}');") is not (null or DBNull)) continue;
            Sql.Run(connection, tx, $"CREATE TABLE {table} ({columns});");
            if (index is not null) Sql.Run(connection, tx, index);
            created.Add(table);
        }
        if (version >= 1)
            for (var step = Math.Max(version, 1); step < SchemaVersion; step++)
                if (Steps[step - 1] is { Sql.Length: > 0 } change && !created.Contains(change.Table)) Sql.Run(connection, tx, change.Sql);
        Sql.Run(connection, tx, $"INSERT INTO schema_version (version) VALUES ({SchemaVersion});");
    }

    /// <summary>Creates the database on <paramref name="connection"/>'s server when it isn't there, with a binary collation so
    /// keys compare and sort as SQLite's do. Not on Azure SQL Database (M.ORCH-T1748): there it is provisioned ahead (with the
    /// same collation), and a login that is only a user of that database can't open <c>master</c> at all; a server found to be
    /// Azure's only once connected (engine edition 5, behind a name of its own) is left alone the same way. Nor when the database
    /// already opens, or <c>master</c> can't be opened (a mesh node's login, M.ORCH-T3221): the copy's own connection then says
    /// what is wrong.</summary>
    public static void CreateDatabase(string connection)
    {
        if (IsAzure(connection)) return;
        try
        {
            using var own = new SqlConnection(connection);
            own.Open();
            return;
        }
        catch (SqlException) { }
        var b = new SqlConnectionStringBuilder(connection);
        var name = b.InitialCatalog;
        b.InitialCatalog = "master";
        using var master = new SqlConnection(b.ConnectionString);
        try { master.Open(); }
        catch (SqlException) { return; }
        Sql.Run(master, null, "IF CONVERT(int, SERVERPROPERTY('EngineEdition')) <> 5 AND DB_ID(@name) IS NULL EXEC (N'CREATE DATABASE ' + @quoted + N' COLLATE Latin1_General_100_BIN2');",
            ("@name", name), ("@quoted", "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]"));
    }
}
