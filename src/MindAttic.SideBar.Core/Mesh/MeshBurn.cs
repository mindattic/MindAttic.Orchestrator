using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// Each machine's per-login burn in the shared mesh database (M.ORCH-T2570, docs/MESH_ARCHITECTURE.md d): one <c>mesh_burn</c> row
/// per machine and login with its newest meter reading, tokens per minute, running subagents and demand, stamped on the database's
/// clock. Every peer reads all the rows and paces each login on their sum (<see cref="MeshPace"/>), so no machine answers for the
/// others.
/// </summary>
public sealed class MeshBurn(MeshConfig config, int connectTimeoutSeconds = 0)
{
    /// <summary>One machine's published burn on one login. <see cref="PublishedUtc"/> is the database's clock.</summary>
    public sealed record Row(string Machine, string Login, double? FiveHourPercent, DateTime? FiveHourResetUtc, double? WeekPercent,
        DateTime? WeekResetUtc, DateTime? ReadingUtc, double TokensPerMinute, int Subagents, int Demand, DateTime PublishedUtc = default);

    /// <summary>Every row read in one query, and the database's clock when it was read.</summary>
    public sealed record Snapshot(IReadOnlyList<Row> Rows, DateTime DbNowUtc);

    public string Machine => config.Machine;

    /// <summary>The hub's store on a spoke, which every read and write then goes through, no SQL opened (M.ORCH-T5604); null for this
    /// machine's own SQL.</summary>
    internal IMeshStore? Hub { get; init; }

    /// <summary>What this machine may publish when it is a member's own (M.ORCH-T5006); null on the owner's, where every row goes.</summary>
    internal KeptNode? Kept { get; init; }

    /// <summary>Built from this machine's mesh config, through the hub on a spoke; null when it isn't in a mesh.</summary>
    public static MeshBurn? For(OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is { } c ? new MeshBurn(c, settings.MeshConnectTimeoutSeconds)
            { Hub = c.Store(settings) as HubMeshStore, Kept = KeptNode.Here() } : null;

    /// <summary>The mesh protocol the reader is on: this build's, or the spoke's whose call the hub is running.</summary>
    internal int Protocol { get; init; } = MeshClaims.Protocol;

    internal const string Schema = """
        IF OBJECT_ID(N'dbo.mesh_burn') IS NULL
            CREATE TABLE dbo.mesh_burn (
                machine NVARCHAR(128) NOT NULL,
                login NVARCHAR(256) NOT NULL,
                five_percent FLOAT NULL,
                five_reset DATETIME2 NULL,
                week_percent FLOAT NULL,
                week_reset DATETIME2 NULL,
                reading_utc DATETIME2 NULL,
                tokens_per_minute FLOAT NOT NULL,
                subagents INT NOT NULL,
                demand INT NOT NULL,
                published DATETIME2 NOT NULL,
                CONSTRAINT PK_mesh_burn PRIMARY KEY (machine, login));
        """;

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

    /// <summary>Writes this machine's rows (one per login it runs) and drops its rows for logins it no longer runs, then reads every
    /// machine's rows, all on one connection. Throws <see cref="SqlException"/> when the shared database can't be
    /// reached, and on a spoke <see cref="MeshStoreException"/> when the hub refuses it or can't answer.</summary>
    public Snapshot PublishAndRead(IReadOnlyList<Row> mine)
    {
        if (Kept is { } kept) mine = [.. mine.Where(r => kept.Lent(r.Login))];
        if (Hub is { } hub)
            return MeshDatabases.AskHub(() => hub.BurnPublishAndReadAsync(Guid.NewGuid().ToString(), [.. mine.Select(r => r with { Machine = config.Machine })], Protocol));
        using var connection = Open();
        using (var tx = connection.BeginTransaction())
        {
            foreach (var r in mine)
            {
                using var command = connection.CreateCommand();
                command.Transaction = tx;
                command.CommandText = """
                    UPDATE dbo.mesh_burn SET five_percent = @fp, five_reset = @fr, week_percent = @wp, week_reset = @wr, reading_utc = @at,
                        tokens_per_minute = @tpm, subagents = @sa, demand = @d, published = SYSUTCDATETIME()
                    WHERE machine = @m AND login = @l;
                    IF @@ROWCOUNT = 0
                        INSERT dbo.mesh_burn (machine, login, five_percent, five_reset, week_percent, week_reset, reading_utc, tokens_per_minute, subagents, demand, published)
                        VALUES (@m, @l, @fp, @fr, @wp, @wr, @at, @tpm, @sa, @d, SYSUTCDATETIME());
                    """;
                command.Parameters.AddWithValue("@m", config.Machine);
                command.Parameters.AddWithValue("@l", r.Login.ToLowerInvariant());
                command.Parameters.AddWithValue("@fp", (object?)r.FiveHourPercent ?? DBNull.Value);
                command.Parameters.AddWithValue("@fr", (object?)r.FiveHourResetUtc ?? DBNull.Value);
                command.Parameters.AddWithValue("@wp", (object?)r.WeekPercent ?? DBNull.Value);
                command.Parameters.AddWithValue("@wr", (object?)r.WeekResetUtc ?? DBNull.Value);
                command.Parameters.AddWithValue("@at", (object?)r.ReadingUtc ?? DBNull.Value);
                command.Parameters.AddWithValue("@tpm", r.TokensPerMinute);
                command.Parameters.AddWithValue("@sa", r.Subagents);
                command.Parameters.AddWithValue("@d", r.Demand);
                command.ExecuteNonQuery();
            }
            using (var prune = connection.CreateCommand())
            {
                prune.Transaction = tx;
                var names = mine.Select((r, i) => $"@k{i}").ToList();
                prune.CommandText = "DELETE dbo.mesh_burn WHERE machine = @m" + (names.Count > 0 ? $" AND login NOT IN ({string.Join(", ", names)});" : ";");
                prune.Parameters.AddWithValue("@m", config.Machine);
                for (var i = 0; i < mine.Count; i++) prune.Parameters.AddWithValue(names[i], mine[i].Login.ToLowerInvariant());
                prune.ExecuteNonQuery();
            }
            tx.Commit();
        }
        return Read(connection);
    }

    /// <summary>Every machine's rows and the database's clock, in one query. A machine on another mesh protocol (M.ORCH-T2568) is left
    /// out: pacing is refused across a version skew, so each side paces without the other's rows.</summary>
    public Snapshot Read()
    {
        if (Hub is { } hub) return MeshDatabases.AskHub(() => hub.BurnAsync(Protocol));
        using var connection = Open();
        return Read(connection);
    }

    private Snapshot Read(SqlConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT machine, login, five_percent, five_reset, week_percent, week_reset, reading_utc, tokens_per_minute, subagents, demand,
                published, SYSUTCDATETIME() FROM dbo.mesh_burn b
            WHERE NOT EXISTS (SELECT 1 FROM dbo.mesh_members m WHERE m.machine = b.machine AND m.protocol <> @p);
            """;
        command.Parameters.AddWithValue("@p", Protocol);
        var rows = new List<Row>();
        var now = DateTime.MinValue;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            double? D(int i) => reader.IsDBNull(i) ? null : reader.GetDouble(i);
            DateTime? T(int i) => reader.IsDBNull(i) ? null : DateTime.SpecifyKind(reader.GetDateTime(i), DateTimeKind.Utc);
            rows.Add(new(reader.GetString(0), reader.GetString(1), D(2), T(3), D(4), T(5), T(6), reader.GetDouble(7), reader.GetInt32(8),
                reader.GetInt32(9), DateTime.SpecifyKind(reader.GetDateTime(10), DateTimeKind.Utc)));
            now = DateTime.SpecifyKind(reader.GetDateTime(11), DateTimeKind.Utc);
        }
        if (rows.Count == 0)
        {
            reader.Close();
            using var clock = connection.CreateCommand();
            clock.CommandText = "SELECT SYSUTCDATETIME();";
            now = DateTime.SpecifyKind((DateTime)clock.ExecuteScalar()!, DateTimeKind.Utc);
        }
        return new(rows, now);
    }

    /// <summary>
    /// The pacer's side of <c>mesh_burn</c>: each pace tick reports this machine's rows, and a background pass publishes them and
    /// reads every machine's back, so the tick never waits on the shared database (each connect waits at most
    /// <c>MeshConnectTimeoutSeconds</c>). <see cref="View"/> hands the pacer the last good read, or says it's offline.
    /// </summary>
    public sealed class Keeper(Func<OrchestratorSettings, MeshBurn?>? meshFor = null)
    {
        private readonly object gate = new();
        private readonly Dictionary<string, Row> reported = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string[]> machinesSeen = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(string Login, string Machine), MeshPace.Peak> peaks = new(LoginMachine.Instance);
        private Snapshot? last;
        private DateTime lastReadUtc = DateTime.MinValue;
        private Task? pass;
        private string? machine;

        /// <summary>Why the last pass failed, or null when it read the database.</summary>
        public string? Down { get; private set; }

        /// <summary>Whether this machine is in a mesh, as of the last <see cref="Tick"/>.</summary>
        public bool InMesh => machine is not null;

        /// <summary>This machine's mesh name, as of the last <see cref="Tick"/>; null outside a mesh.</summary>
        public string? Machine => machine;

        /// <summary>Records this machine's burn on one login for the next pass.</summary>
        public void Report(Row row)
        {
            lock (gate) reported[row.Login] = row;
        }

        /// <summary>Starts a publish-and-read pass when none is running. Never waits on the shared database.</summary>
        public void Tick(OrchestratorSettings settings)
        {
            var mesh = (meshFor ?? (s => For(s)))(settings);
            machine = mesh?.Machine;
            if (mesh is null || (pass is not null && !pass.IsCompleted)) return;
            List<Row> rows;
            lock (gate)
            {
                rows = reported.Values.ToList();
                reported.Clear();
            }
            if (rows.Count == 0 && last is not null) return;
            pass = Task.Run(() => Pass(mesh, rows, settings.MeshPaceStaleSeconds));
        }

        /// <summary>Waits for a running pass (tests and shutdown).</summary>
        public void Wait() => pass?.Wait();

        /// <summary>One pass, run synchronously.</summary>
        public void Pass(MeshBurn mesh, IReadOnlyList<Row> rows, int staleSeconds)
        {
            try
            {
                var snapshot = mesh.PublishAndRead(rows);
                lock (gate)
                {
                    (last, lastReadUtc, Down) = (snapshot, DateTime.UtcNow, null);
                    foreach (var g in MeshPace.Fresh(snapshot, staleSeconds).GroupBy(r => r.Login, StringComparer.OrdinalIgnoreCase))
                    {
                        machinesSeen[g.Key] = [.. g.Select(r => r.Machine).Distinct(StringComparer.OrdinalIgnoreCase)];
                        // Each machine's peak burn in the login's running windows, for the offline margin (M.ORCH-T2636).
                        var reading = MeshPace.NewestReading(g);
                        foreach (var r in g)
                            peaks[(g.Key, r.Machine)] = MeshPace.Raise(peaks.GetValueOrDefault((g.Key, r.Machine)), r.Machine, r.TokensPerMinute,
                                reading?.FiveHour?.ResetUtc, reading?.Week?.ResetUtc);
                    }
                }
            }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException or MeshStoreException)
            {
                Down = ex.Message.Split('\n')[0].Trim();
            }
        }

        /// <summary>What the pacer knows of <paramref name="login"/> across the mesh: null outside a mesh; offline (with the machines
        /// last seen running it) when the last good read is older than <c>MeshPaceStaleSeconds</c>.</summary>
        public MeshPace.View? View(string login, OrchestratorSettings settings, DateTime nowUtc)
        {
            if (machine is not { } me) return null;
            lock (gate)
            {
                string[] machines = machinesSeen.TryGetValue(login, out var m) ? m : [];
                var seen = Math.Max(1, machines.Length);
                var loginPeaks = machines.Select(x => peaks.GetValueOrDefault((login, x))).OfType<MeshPace.Peak>().ToList();
                if (last is null || nowUtc - lastReadUtc > TimeSpan.FromSeconds(settings.MeshPaceStaleSeconds))
                    return new MeshPace.View(false, me, [], seen, loginPeaks);
                var others = MeshPace.Fresh(last, settings.MeshPaceStaleSeconds)
                    .Where(r => r.Login.Equals(login, StringComparison.OrdinalIgnoreCase) && !r.Machine.Equals(me, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                return new MeshPace.View(true, me, others, seen, loginPeaks);
            }
        }

        private sealed class LoginMachine : IEqualityComparer<(string Login, string Machine)>
        {
            public static readonly LoginMachine Instance = new();
            public bool Equals((string Login, string Machine) a, (string Login, string Machine) b) =>
                StringComparer.OrdinalIgnoreCase.Equals(a.Login, b.Login) && StringComparer.OrdinalIgnoreCase.Equals(a.Machine, b.Machine);
            public int GetHashCode((string Login, string Machine) k) =>
                HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(k.Login), StringComparer.OrdinalIgnoreCase.GetHashCode(k.Machine));
        }
    }
}
