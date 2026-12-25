using Microsoft.Data.SqlClient;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// Exactly-once ticket claims across machines (M.ORCH-T2565, docs/MESH_ARCHITECTURE.md f). A claim is a row in <c>mesh_claims</c>
/// in the shared mesh database, granted by one atomic conditional UPDATE on the database's own clock, so two machines (or two
/// CLIs) asking at once can't both win and no machine's clock matters. Every grant to a new holder bumps the row's lease
/// generation; renewals and releases name the generation they hold, so a holder whose lease was re-granted (a laptop that slept
/// past the grace) is fenced: it can't renew, release or close over the newer holder.
/// A lapsed lease frees the ticket only after <see cref="GraceMinutes"/> more, counted from the later of the lease's expiry and
/// <c>recovered_at</c> (set when the database comes back after an outage, when no holder could have renewed).
/// A restore of the database rewinds the generations, so a holder granted one in the lost window could match again; the restore
/// runbook therefore bumps the restore epoch (<c>mesh_meta</c>, <see cref="BumpEpoch"/>, M.ORCH-T2631) and every generation
/// carries its epoch in its high bits (<see cref="EpochShift"/>): a claim, renewal, release or close names one number holding
/// (epoch, generation), every grant after a bump starts at the new epoch's floor, and a claim made before the bump renews,
/// releases and closes nothing until its holder claims it again [Kleppmann 2016; Chubby 2006].
/// A claim whose answer was lost (a timeout after the request went out) is retried with the same client request ID, which the
/// database recognises as the same holder's, so the retry doesn't bump the generation (M.ORCH-T2637).
/// </summary>
public sealed class MeshClaims(MeshConfig config, int leaseMinutes, int graceMinutes, int connectTimeoutSeconds = 0, int peerStaleSeconds = 600,
    int claimRetries = 0) : INodeClaims
{
    /// <summary>Whether a claim's CLI (its pid on this machine) is still running; a claim whose CLI is gone doesn't refuse a close
    /// (M.ORCH-T2904). Tests swap it.</summary>
    internal Func<int, bool> IsCliAlive { get; init; } = Sessions.ContextCycler.IsClaude;

    /// <summary>Whether the process now running as <c>pid</c> started after the claim was granted (UTC), so it's another Claude that
    /// reused a dead CLI's pid and the claim's CLI is gone (M.ORCH-T3162). A process whose start can't be read isn't judged reused.</summary>
    internal Func<int, DateTime, bool> PidReusedSince { get; init; } = StartedAfter;

    private static bool StartedAfter(int pid, DateTime grantedUtc)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return p.StartTime.ToUniversalTime() > grantedUtc + TimeSpan.FromMinutes(1);
        }
        catch (Exception) { return false; }
    }

    /// <summary>Whether the CLI <paramref name="pid"/> a claim was granted to is gone from this machine: not running, or its pid reused
    /// since <paramref name="grantedUtc"/>.</summary>
    public static bool CliGoneHere(int pid, DateTime? grantedUtc) =>
        !Sessions.ContextCycler.IsClaude(pid) || (grantedUtc is { } at && StartedAfter(pid, at));

    /// <summary>The mesh protocol the claiming node speaks: this build's, or a spoke's own when the hub runs its claim (M.ORCH-T5168).</summary>
    public int Speaks { get; init; } = Protocol;

    /// <summary>The mesh protocol this build speaks, recorded on <c>mesh_members</c> (M.ORCH-T2568 refuses claims across a skew).</summary>
    public const int Protocol = Term.TermGateway.MeshProtocol;

    /// <summary>The schema version with <c>mesh_meta</c>'s restore epoch and <c>mesh_claims.request_id</c>.</summary>
    public const int EpochVersion = 4;

    /// <summary>A generation's low bits count grants within its epoch; the epoch sits above them.</summary>
    public const int EpochShift = 32;

    /// <summary>The <c>mesh_meta</c> row holding the restore epoch.</summary>
    public const string EpochRow = "restore_epoch";

    /// <summary>The restore epoch <paramref name="generation"/> was granted in.</summary>
    public static long EpochOf(long generation) => generation >> EpochShift;

    /// <summary>The lowest generation granted in <paramref name="epoch"/>.</summary>
    public static long FloorOf(long epoch) => epoch << EpochShift;

    /// <summary>A grant: <see cref="Granted"/> with its lease <see cref="Generation"/>, or who holds it (<see cref="Holder"/>).</summary>
    public sealed record Grant(bool Granted, long Generation, string? Holder, int? HolderCli, DateTime? Expires, string? Refused = null)
    {
        public long Epoch => EpochOf(Generation);
    }

    public int ClaimRetries { get; } = Math.Max(0, claimRetries);

    /// <summary>One claim row this machine holds; <see cref="Fresh"/> when it was granted within the window
    /// <see cref="HeldHere"/> was asked about, by the database's clock.</summary>
    public sealed record Held(string Ticket, int? Cli, string? Session, long Generation, DateTime? Expires, bool Fresh = false);

    public string Machine => config.Machine;
    public int LeaseMinutes { get; } = Math.Max(1, leaseMinutes);
    public int GraceMinutes { get; } = Math.Max(0, graceMinutes);

    /// <summary>Built from this machine's mesh config and its Vault settings; null when it isn't in a mesh.</summary>
    public static MeshClaims? For(Settings.OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is { } c
            ? new MeshClaims(c, settings.ClaimLeaseMinutes, settings.ClaimOrphanGraceMinutes, settings.MeshConnectTimeoutSeconds, settings.MeshPeerStaleSeconds,
                settings.MeshClaimRetries)
            : null;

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

    internal const string Schema = """
        IF OBJECT_ID(N'dbo.mesh_claims') IS NULL
            CREATE TABLE dbo.mesh_claims (
                ticket NVARCHAR(64) NOT NULL PRIMARY KEY,
                holder NVARCHAR(128) NULL,
                cli INT NULL,
                session NVARCHAR(128) NULL,
                login NVARCHAR(256) NULL,
                repo NVARCHAR(256) NULL,
                generation BIGINT NOT NULL DEFAULT 0,
                granted DATETIME2 NULL,
                renewed DATETIME2 NULL,
                expires DATETIME2 NULL);
        IF OBJECT_ID(N'dbo.mesh_members') IS NULL
            CREATE TABLE dbo.mesh_members (
                machine NVARCHAR(128) NOT NULL PRIMARY KEY,
                protocol INT NOT NULL,
                version NVARCHAR(64) NULL,
                key_fingerprint NVARCHAR(128) NULL,
                joined DATETIME2 NOT NULL,
                last_seen DATETIME2 NOT NULL);
        IF OBJECT_ID(N'dbo.mesh_state') IS NULL
            CREATE TABLE dbo.mesh_state (
                name NVARCHAR(64) NOT NULL PRIMARY KEY,
                value_utc DATETIME2 NULL);
        IF COL_LENGTH(N'dbo.mesh_claims', N'request_id') IS NULL
            ALTER TABLE dbo.mesh_claims ADD request_id NVARCHAR(64) NULL;
        IF OBJECT_ID(N'dbo.mesh_meta') IS NULL
            CREATE TABLE dbo.mesh_meta (
                name NVARCHAR(64) NOT NULL PRIMARY KEY,
                value BIGINT NOT NULL,
                changed DATETIME2 NOT NULL);
        """;

    /// <summary>Declares <c>@floor</c>, the current restore epoch's lowest generation (0 on a database older than
    /// <see cref="EpochVersion"/>).</summary>
    private string FloorSql => MeshSchema.Has(config.ConnectionString, EpochVersion)
        ? $"DECLARE @floor BIGINT = ISNULL((SELECT value FROM dbo.mesh_meta WHERE name = N'{EpochRow}'), 0) * {FloorOf(1)};"
        : "DECLARE @floor BIGINT = 0;";

    /// <summary>Claims <paramref name="ticket"/> for this machine's CLI <paramref name="cli"/>. Granted when nobody holds it, when
    /// this machine already does (its own claims are settled under its local assignments lock first), or when the holder's lease
    /// lapsed more than the grace ago; a grant to a new holder bumps the generation. Throws <see cref="SqlException"/> when the
    /// shared database can't be reached: no claim is made then. A row granted before the current restore epoch counts as nobody's
    /// lease to keep: its holder's claim gets the new epoch's next generation. When the answer is lost after the request went out,
    /// the claim is sent again up to <see cref="ClaimRetries"/> times under <paramref name="requestId"/> (a fresh one when null),
    /// which the database takes as this same holder's, so a retry of a claim that did land keeps its generation.</summary>
    public Grant Claim(string ticket, string? repo, int? cli, string? session, string? login, string? requestId = null)
    {
        requestId ??= Guid.NewGuid().ToString("N");
        for (var attempt = 0; ; attempt++)
        {
            var sent = false;
            try { return ClaimOnce(ticket, repo, cli, session, login, requestId, ref sent); }
            catch (SqlException) when (sent && attempt < ClaimRetries) { }
        }
    }

    private Grant ClaimOnce(string ticket, string? repo, int? cli, string? session, string? login, string requestId, ref bool sent)
    {
        using var connection = Open();
        if (MeshCompat.ClaimRefusal(config.Machine, Speaks, NewestProtocol(connection)) is { } refused)
            return new(false, 0, null, null, null, refused);
        // M.ORCH-T2624: a ticket pinned (itself or by its repo) to another machine or login is never granted here.
        if (MeshPins.RefusalOn(connection, config.ConnectionString, ticket, repo, config.Machine, login) is { } pinned)
            return new(false, 0, null, null, null, pinned);
        var requests = MeshSchema.Has(config.ConnectionString, EpochVersion);
        var same = "holder = @m AND ((@cli IS NOT NULL AND cli = @cli) OR (@s IS NOT NULL AND session = @s)"
            + (requests ? " OR request_id = @rid)" : ")");
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            DECLARE @now DATETIME2 = SYSUTCDATETIME();
            DECLARE @recovered DATETIME2 = (SELECT value_utc FROM dbo.mesh_state WHERE name = N'recovered_at');
            {FloorSql}
            IF NOT EXISTS (SELECT 1 FROM dbo.mesh_claims WHERE ticket = @t)
            BEGIN TRY
                INSERT dbo.mesh_claims (ticket, generation) VALUES (@t, @floor);
            END TRY
            BEGIN CATCH
                IF ERROR_NUMBER() NOT IN (2601, 2627) THROW;
            END CATCH;
            UPDATE dbo.mesh_claims SET
                generation = CASE WHEN generation < @floor THEN @floor + 1 WHEN {same} THEN generation ELSE generation + 1 END,
                granted = CASE WHEN generation >= @floor AND {same} THEN granted ELSE @now END,
                holder = @m, cli = @cli, session = @s, login = @login, repo = @repo,{(requests ? " request_id = @rid," : "")}
                renewed = @now, expires = DATEADD(MINUTE, @lease, @now)
            OUTPUT inserted.generation, inserted.expires
            WHERE ticket = @t AND (holder IS NULL OR holder = @m OR
                DATEADD(MINUTE, @grace, CASE WHEN @recovered > expires THEN @recovered ELSE expires END) < @now);
            """;
        Add(command, ticket, cli, session);
        command.Parameters.AddWithValue("@login", (object?)login ?? DBNull.Value);
        command.Parameters.AddWithValue("@repo", (object?)repo ?? DBNull.Value);
        command.Parameters.AddWithValue("@lease", LeaseMinutes);
        command.Parameters.AddWithValue("@grace", GraceMinutes);
        command.Parameters.AddWithValue("@rid", requestId);
        sent = true;
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read()) return new(true, reader.GetInt64(0), config.Machine, cli, reader.IsDBNull(1) ? null : reader.GetDateTime(1));
        }
        var holder = HolderOf(connection, ticket);
        return new(false, holder?.Generation ?? 0, holder?.Machine, holder?.Cli, holder?.Expires);
    }

    /// <summary>Extends this machine's lease on <paramref name="ticket"/> at <paramref name="generation"/>; false when the lease
    /// was lost (re-granted to another holder, or granted before the current restore epoch, so this one must stop or claim it
    /// again: it can't close the ticket).</summary>
    public bool Renew(string ticket, long generation) => Affected("""
        UPDATE dbo.mesh_claims SET renewed = SYSUTCDATETIME(), expires = DATEADD(MINUTE, @lease, SYSUTCDATETIME())
        WHERE ticket = @t AND holder = @m AND generation = @g AND @g >= @floor;
        """, ticket, generation) > 0;

    /// <summary>Gives up this machine's claim on <paramref name="ticket"/> at <paramref name="generation"/> (its CLI is gone, the
    /// ticket closed, or <c>orchestrator release</c>). The generation stays, so an older holder stays fenced; a claim from before
    /// the current restore epoch isn't released (it lapses).</summary>
    public bool Release(string ticket, long generation) => Affected("""
        UPDATE dbo.mesh_claims SET holder = NULL, cli = NULL, session = NULL, login = NULL, expires = NULL, renewed = SYSUTCDATETIME()
        WHERE ticket = @t AND holder = @m AND generation = @g AND @g >= @floor;
        """, ticket, generation) > 0;

    /// <summary>Whether a holder at <paramref name="generation"/> may close <paramref name="ticket"/>: true when the mesh never
    /// claimed it, or when that generation is still the newest, of the current restore epoch, and nobody else holds it. A stale
    /// generation never closes.</summary>
    public bool MayClose(string ticket, long generation)
    {
        using var connection = Open();
        var row = HolderOf(connection, ticket);
        if (row is null) return true;
        return row.Generation == generation && generation >= FloorOf(Epoch(connection).Epoch)
            && (row.Machine is null || string.Equals(row.Machine, config.Machine, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The current restore epoch and when it was last bumped (0 and null: never, or a database older than
    /// <see cref="EpochVersion"/>).</summary>
    public (long Epoch, DateTime? Changed) Epoch()
    {
        using var connection = Open();
        return Epoch(connection);
    }

    private (long Epoch, DateTime? Changed) Epoch(SqlConnection connection)
    {
        if (!MeshSchema.Has(config.ConnectionString, EpochVersion)) return (0, null);
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT value, changed FROM dbo.mesh_meta WHERE name = N'{EpochRow}';";
        using var reader = command.ExecuteReader();
        return reader.Read() ? (reader.GetInt64(0), reader.GetDateTime(1)) : (0, null);
    }

    /// <summary>The restore runbook's step after a restore (<c>orchestrator mesh restore-epoch --bump</c>): bumps the restore epoch
    /// and sets <c>recovered_at</c>, so every claim made before it renews, releases and closes nothing until its holder claims it
    /// again (the daemon's next pass does, for the work still running there), and a lapsed one waits the grace before it requeues.
    /// Returns the new epoch. Throws <see cref="MeshSchemaException"/> on a database older than <see cref="EpochVersion"/>.</summary>
    public long BumpEpoch()
    {
        using var connection = Open();
        if (!MeshSchema.Has(config.ConnectionString, EpochVersion))
            throw new MeshSchemaException(MeshSchema.Behind(config.ConnectionString) + "; the restore epoch needs schema version " + EpochVersion);
        Exec(connection, $"""
            UPDATE dbo.mesh_meta SET value = value + 1, changed = SYSUTCDATETIME() WHERE name = N'{EpochRow}';
            IF @@ROWCOUNT = 0
            BEGIN TRY
                INSERT dbo.mesh_meta (name, value, changed) VALUES (N'{EpochRow}', 1, SYSUTCDATETIME());
            END TRY
            BEGIN CATCH
                IF ERROR_NUMBER() NOT IN (2601, 2627) THROW;
                UPDATE dbo.mesh_meta SET value = value + 1, changed = SYSUTCDATETIME() WHERE name = N'{EpochRow}';
            END CATCH;
            """);
        MarkRecovered(connection);
        return Epoch(connection).Epoch;
    }

    /// <summary>Why the Claude session <paramref name="session"/> on this machine may not close <paramref name="ticket"/>, or null
    /// when it may (M.ORCH-T2585, the commit gate's close check): refused while another machine holds the claim, or another CLI
    /// here does (its session differs). Never claimed, released, or no session to compare: null.</summary>
    public string? CloseRefusal(string ticket, string? session) => CheckClose(ticket, session)?.RefusalHere(
        (pid, granted) => !IsCliAlive(pid) || (granted is { } at && PidReusedSince(pid, at)));

    /// <summary>What stands against a close: <see cref="Refusal"/>, which counts only while the CLI <see cref="UnlessCliGone"/> (when
    /// set, a pid on the asking machine, granted its claim at <see cref="Granted"/>, UTC) still runs there.</summary>
    public sealed record CloseCheck(string? Refusal, int? UnlessCliGone = null, DateTime? Granted = null)
    {
        /// <summary>The refusal as it stands on the asking machine, <paramref name="cliGone"/> saying whether that CLI is gone.</summary>
        public string? RefusalHere(Func<int, DateTime?, bool> cliGone) => UnlessCliGone is { } pid && cliGone(pid, Granted) ? null : Refusal;
    }

    /// <summary><see cref="CloseRefusal"/> as the database alone can answer it, without looking at any process: the hub asks it for a
    /// spoke, whose CLIs it can't see (M.ORCH-T5168).</summary>
    public CloseCheck? CheckClose(string ticket, string? session)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = FloorSql + "\nSELECT holder, cli, session, CASE WHEN generation < @floor THEN 1 ELSE 0 END, granted FROM dbo.mesh_claims WHERE ticket = @t;";
        command.Parameters.AddWithValue("@t", ticket.ToUpperInvariant());
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.IsDBNull(0)) return null;
        var holder = reader.GetString(0);
        var cli = reader.IsDBNull(1) ? (int?)null : reader.GetInt32(1);
        var held = reader.IsDBNull(2) ? null : reader.GetString(2);
        var grantedAt = reader.IsDBNull(4) ? (DateTime?)null : DateTime.SpecifyKind(reader.GetDateTime(4), DateTimeKind.Utc);
        var who = cli is { } c ? $" (CLI {c})" : "";
        if (!string.Equals(holder, config.Machine, StringComparison.OrdinalIgnoreCase))
            return new($"{ticket.ToUpperInvariant()} is claimed on {holder}{who}; only the machine holding the claim closes it");
        if (reader.GetInt32(3) == 1)
            return new($"{ticket.ToUpperInvariant()}'s claim predates the database's last restore (restore epoch); the daemon's next pass " +
                "claims it again for the CLI still working it, then it closes");
        // A claim here whose CLI is gone (a crash, a kill) is orphaned: the CLI resumed after it gets a new session id, so refusing
        // on the session alone would leave its landed tickets unclosable (M.ORCH-T2904).
        if (session is { Length: > 0 } && held is { Length: > 0 } && !string.Equals(session, held, StringComparison.OrdinalIgnoreCase))
            return new($"{ticket.ToUpperInvariant()} is claimed by another CLI on this machine{who}, session {held}; only that CLI closes it", cli, grantedAt);
        return null;
    }

    /// <summary>Every claim this machine holds, for its daemon to renew or release; each granted within the last
    /// <paramref name="freshSeconds"/> (the database's clock) is marked <see cref="Held.Fresh"/>. A claim made before the current
    /// restore epoch isn't listed: the daemon claims it again for the CLI still working it, and the rest lapse.</summary>
    public IReadOnlyList<Held> HeldHere(int freshSeconds = 0)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            {FloorSql}
            SELECT ticket, cli, session, generation, expires,
                CASE WHEN granted >= DATEADD(SECOND, -@fresh, SYSUTCDATETIME()) THEN 1 ELSE 0 END
            FROM dbo.mesh_claims WHERE holder = @m AND generation >= @floor;
            """;
        command.Parameters.AddWithValue("@m", config.Machine);
        command.Parameters.AddWithValue("@fresh", Math.Max(0, freshSeconds));
        var rows = new List<Held>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            rows.Add(new(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetInt64(3), reader.IsDBNull(4) ? null : reader.GetDateTime(4), freshSeconds > 0 && reader.GetInt32(5) == 1));
        return rows;
    }

    /// <summary>Who holds <paramref name="ticket"/> now (machine null: released), or null when the mesh never claimed it.</summary>
    public (string? Machine, int? Cli, long Generation, DateTime? Expires)? Holder(string ticket)
    {
        using var connection = Open();
        return HolderOf(connection, ticket) is { } h ? (h.Machine, h.Cli, h.Generation, h.Expires) : null;
    }

    /// <summary>The newest mesh protocol any member seen within the stale window speaks (<see cref="MeshCompat"/>); this build's own
    /// when none is newer.</summary>
    public int NewestProtocol()
    {
        using var connection = Open();
        return NewestProtocol(connection);
    }

    private int NewestProtocol(SqlConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT MAX(protocol) FROM dbo.mesh_members WHERE last_seen >= DATEADD(SECOND, -@s, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@s", Math.Max(1, peerStaleSeconds));
        return command.ExecuteScalar() is int newest && newest > Speaks ? newest : Speaks;
    }

    /// <summary>Records this machine on <c>mesh_members</c> with its protocol and build, when it was last seen, and its display
    /// name in its own casing (M.ORCH-T2615) and runtime identifier (M.ORCH-T4751), each skipped while the shared schema is older
    /// than it.</summary>
    public void Heartbeat(string? version) => Heartbeat(MeshBeat.Here(version));

    /// <summary>The same with the node's own facts given (M.ORCH-T5166): the hub writes a spoke's, never its own name or runtime on
    /// the spoke's row. A display name or runtime id not given leaves the row's as it is.</summary>
    public void Heartbeat(MeshBeat beat)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var named = MeshSchema.Has(config.ConnectionString, MeshMembers.DisplayNameVersion);
        var (set, columns, values) = named ? (", display_name = COALESCE(@d, display_name)", ", display_name", ", @d") : ("", "", "");
        var rid = MeshSchema.Has(config.ConnectionString, MeshMembers.RuntimeIdVersion);
        if (rid) (set, columns, values) = (set + ", runtime_id = COALESCE(@r, runtime_id)", columns + ", runtime_id", values + ", @r");
        command.CommandText = $"""
            UPDATE dbo.mesh_members SET protocol = @p, version = @v, last_seen = SYSUTCDATETIME(){set} WHERE machine = @m;
            IF @@ROWCOUNT = 0
            BEGIN TRY
                INSERT dbo.mesh_members (machine, protocol, version, joined, last_seen{columns}) VALUES (@m, @p, @v, SYSUTCDATETIME(), SYSUTCDATETIME(){values});
            END TRY
            BEGIN CATCH
                IF ERROR_NUMBER() NOT IN (2601, 2627) THROW;
            END CATCH;
            """;
        command.Parameters.AddWithValue("@m", config.Machine);
        command.Parameters.AddWithValue("@p", beat.Protocol);
        command.Parameters.AddWithValue("@v", (object?)beat.Version ?? DBNull.Value);
        if (named) command.Parameters.AddWithValue("@d", (object?)beat.DisplayName ?? DBNull.Value);
        if (rid) command.Parameters.AddWithValue("@r", (object?)beat.RuntimeId ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    /// <summary>Marks the shared database as back after an outage (call once this machine's own claims are renewed): no lapsed
    /// claim requeues until the grace has run again from now, since during the outage no holder could renew.</summary>
    public void MarkRecovered()
    {
        using var connection = Open();
        MarkRecovered(connection);
    }

    private static void MarkRecovered(SqlConnection connection)
    {
        Exec(connection, """
            UPDATE dbo.mesh_state SET value_utc = SYSUTCDATETIME() WHERE name = N'recovered_at';
            IF @@ROWCOUNT = 0
            BEGIN TRY
                INSERT dbo.mesh_state (name, value_utc) VALUES (N'recovered_at', SYSUTCDATETIME());
            END TRY
            BEGIN CATCH
                IF ERROR_NUMBER() NOT IN (2601, 2627) THROW;
            END CATCH;
            """);
    }

    private sealed record Row(string? Machine, int? Cli, long Generation, DateTime? Expires);

    private static Row? HolderOf(SqlConnection connection, string ticket)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT holder, cli, generation, expires FROM dbo.mesh_claims WHERE ticket = @t;";
        command.Parameters.AddWithValue("@t", ticket.ToUpperInvariant());
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new(reader.IsDBNull(0) ? null : reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetInt32(1), reader.GetInt64(2),
                reader.IsDBNull(3) ? null : reader.GetDateTime(3))
            : null;
    }

    private int Affected(string sql, string ticket, long generation)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = FloorSql + "\n" + sql;
        command.Parameters.AddWithValue("@t", ticket.ToUpperInvariant());
        command.Parameters.AddWithValue("@m", config.Machine);
        command.Parameters.AddWithValue("@g", generation);
        command.Parameters.AddWithValue("@lease", LeaseMinutes);
        return command.ExecuteNonQuery();
    }

    private void Add(SqlCommand command, string ticket, int? cli, string? session)
    {
        command.Parameters.AddWithValue("@t", ticket.ToUpperInvariant());
        command.Parameters.AddWithValue("@m", config.Machine);
        command.Parameters.AddWithValue("@cli", (object?)cli ?? DBNull.Value);
        command.Parameters.AddWithValue("@s", (object?)session ?? DBNull.Value);
    }

    private static void Exec(SqlConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
