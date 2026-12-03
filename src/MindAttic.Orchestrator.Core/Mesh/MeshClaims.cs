using Microsoft.Data.SqlClient;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Exactly-once ticket claims across machines (M.ORCH-T2565, docs/MESH_ARCHITECTURE.md f). A claim is a row in <c>mesh_claims</c>
/// in the shared mesh database, granted by one atomic conditional UPDATE on the database's own clock, so two machines (or two
/// CLIs) asking at once can't both win and no machine's clock matters. Every grant to a new holder bumps the row's lease
/// generation; renewals and releases name the generation they hold, so a holder whose lease was re-granted (a laptop that slept
/// past the grace) is fenced: it can't renew, release or close over the newer holder.
/// A lapsed lease frees the ticket only after <see cref="GraceMinutes"/> more, counted from the later of the lease's expiry and
/// <c>recovered_at</c> (set when the database comes back after an outage, when no holder could have renewed).
/// </summary>
public sealed class MeshClaims(MeshConfig config, int leaseMinutes, int graceMinutes, int connectTimeoutSeconds = 0, int peerStaleSeconds = 600)
{
    /// <summary>The mesh protocol this build speaks, recorded on <c>mesh_members</c> (M.ORCH-T2568 refuses claims across a skew).</summary>
    public const int Protocol = Term.TermGateway.MeshProtocol;

    /// <summary>A grant: <see cref="Granted"/> with its lease <see cref="Generation"/>, or who holds it (<see cref="Holder"/>).</summary>
    public sealed record Grant(bool Granted, long Generation, string? Holder, int? HolderCli, DateTime? Expires, string? Refused = null);

    /// <summary>One claim row this machine holds; <see cref="Fresh"/> when it was granted within the window
    /// <see cref="HeldHere"/> was asked about, by the database's clock.</summary>
    public sealed record Held(string Ticket, int? Cli, string? Session, long Generation, DateTime? Expires, bool Fresh = false);

    public string Machine => config.Machine;
    public int LeaseMinutes { get; } = Math.Max(1, leaseMinutes);
    public int GraceMinutes { get; } = Math.Max(0, graceMinutes);

    /// <summary>Built from this machine's mesh config and its Vault settings; null when it isn't in a mesh.</summary>
    public static MeshClaims? For(Settings.OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is { } c
            ? new MeshClaims(c, settings.ClaimLeaseMinutes, settings.ClaimOrphanGraceMinutes, settings.MeshConnectTimeoutSeconds, settings.MeshPeerStaleSeconds)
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
        """;

    /// <summary>Claims <paramref name="ticket"/> for this machine's CLI <paramref name="cli"/>. Granted when nobody holds it, when
    /// this machine already does (its own claims are settled under its local assignments lock first), or when the holder's lease
    /// lapsed more than the grace ago; a grant to a new holder bumps the generation. Throws <see cref="SqlException"/> when the
    /// shared database can't be reached: no claim is made then.</summary>
    public Grant Claim(string ticket, string? repo, int? cli, string? session, string? login)
    {
        using var connection = Open();
        if (MeshCompat.ClaimRefusal(config.Machine, Protocol, NewestProtocol(connection)) is { } refused)
            return new(false, 0, null, null, null, refused);
        // M.ORCH-T2624: a ticket pinned (itself or by its repo) to another machine or login is never granted here.
        if (MeshPins.RefusalOn(connection, config.ConnectionString, ticket, repo, config.Machine, login) is { } pinned)
            return new(false, 0, null, null, null, pinned);
        using var command = connection.CreateCommand();
        command.CommandText = """
            DECLARE @now DATETIME2 = SYSUTCDATETIME();
            DECLARE @recovered DATETIME2 = (SELECT value_utc FROM dbo.mesh_state WHERE name = N'recovered_at');
            IF NOT EXISTS (SELECT 1 FROM dbo.mesh_claims WHERE ticket = @t)
            BEGIN TRY
                INSERT dbo.mesh_claims (ticket, generation) VALUES (@t, 0);
            END TRY
            BEGIN CATCH
                IF ERROR_NUMBER() NOT IN (2601, 2627) THROW;
            END CATCH;
            UPDATE dbo.mesh_claims SET
                generation = CASE WHEN holder = @m AND ((@cli IS NOT NULL AND cli = @cli) OR (@s IS NOT NULL AND session = @s))
                    THEN generation ELSE generation + 1 END,
                granted = CASE WHEN holder = @m AND ((@cli IS NOT NULL AND cli = @cli) OR (@s IS NOT NULL AND session = @s))
                    THEN granted ELSE @now END,
                holder = @m, cli = @cli, session = @s, login = @login, repo = @repo,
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
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read()) return new(true, reader.GetInt64(0), config.Machine, cli, reader.IsDBNull(1) ? null : reader.GetDateTime(1));
        }
        var holder = HolderOf(connection, ticket);
        return new(false, holder?.Generation ?? 0, holder?.Machine, holder?.Cli, holder?.Expires);
    }

    /// <summary>Extends this machine's lease on <paramref name="ticket"/> at <paramref name="generation"/>; false when the lease
    /// was lost (re-granted to another holder, so this one must stop: it can't close the ticket).</summary>
    public bool Renew(string ticket, long generation) => Affected("""
        UPDATE dbo.mesh_claims SET renewed = SYSUTCDATETIME(), expires = DATEADD(MINUTE, @lease, SYSUTCDATETIME())
        WHERE ticket = @t AND holder = @m AND generation = @g;
        """, ticket, generation) > 0;

    /// <summary>Gives up this machine's claim on <paramref name="ticket"/> at <paramref name="generation"/> (its CLI is gone, the
    /// ticket closed, or <c>orchestrator release</c>). The generation stays, so an older holder stays fenced.</summary>
    public bool Release(string ticket, long generation) => Affected("""
        UPDATE dbo.mesh_claims SET holder = NULL, cli = NULL, session = NULL, login = NULL, expires = NULL, renewed = SYSUTCDATETIME()
        WHERE ticket = @t AND holder = @m AND generation = @g;
        """, ticket, generation) > 0;

    /// <summary>Whether a holder at <paramref name="generation"/> may close <paramref name="ticket"/>: true when the mesh never
    /// claimed it, or when that generation is still the newest and nobody else holds it. A stale generation never closes.</summary>
    public bool MayClose(string ticket, long generation)
    {
        using var connection = Open();
        var row = HolderOf(connection, ticket);
        if (row is null) return true;
        return row.Generation == generation && (row.Machine is null || string.Equals(row.Machine, config.Machine, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Why the Claude session <paramref name="session"/> on this machine may not close <paramref name="ticket"/>, or null
    /// when it may (M.ORCH-T2585, the commit gate's close check): refused while another machine holds the claim, or another CLI
    /// here does (its session differs). Never claimed, released, or no session to compare: null.</summary>
    public string? CloseRefusal(string ticket, string? session)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT holder, cli, session FROM dbo.mesh_claims WHERE ticket = @t;";
        command.Parameters.AddWithValue("@t", ticket.ToUpperInvariant());
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.IsDBNull(0)) return null;
        var holder = reader.GetString(0);
        var cli = reader.IsDBNull(1) ? (int?)null : reader.GetInt32(1);
        var held = reader.IsDBNull(2) ? null : reader.GetString(2);
        var who = cli is { } c ? $" (CLI {c})" : "";
        if (!string.Equals(holder, config.Machine, StringComparison.OrdinalIgnoreCase))
            return $"{ticket.ToUpperInvariant()} is claimed on {holder}{who}; only the machine holding the claim closes it";
        if (session is { Length: > 0 } && held is { Length: > 0 } && !string.Equals(session, held, StringComparison.OrdinalIgnoreCase))
            return $"{ticket.ToUpperInvariant()} is claimed by another CLI on this machine{who}, session {held}; only that CLI closes it";
        return null;
    }

    /// <summary>Every claim this machine holds, for its daemon to renew or release; each granted within the last
    /// <paramref name="freshSeconds"/> (the database's clock) is marked <see cref="Held.Fresh"/>.</summary>
    public IReadOnlyList<Held> HeldHere(int freshSeconds = 0)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ticket, cli, session, generation, expires,
                CASE WHEN granted >= DATEADD(SECOND, -@fresh, SYSUTCDATETIME()) THEN 1 ELSE 0 END
            FROM dbo.mesh_claims WHERE holder = @m;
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
        return command.ExecuteScalar() is int newest && newest > Protocol ? newest : Protocol;
    }

    /// <summary>Records this machine on <c>mesh_members</c> with its protocol and build, when it was last seen, and its display
    /// name in its own casing (M.ORCH-T2615; skipped while the shared schema is older than that).</summary>
    public void Heartbeat(string? version)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var named = MeshSchema.Has(config.ConnectionString, MeshMembers.DisplayNameVersion);
        var (set, columns, values) = named ? (", display_name = @d", ", display_name", ", @d") : ("", "", "");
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
        command.Parameters.AddWithValue("@p", Protocol);
        command.Parameters.AddWithValue("@v", (object?)version ?? DBNull.Value);
        if (named) command.Parameters.AddWithValue("@d", MeshMembers.HereDisplayName());
        command.ExecuteNonQuery();
    }

    /// <summary>Marks the shared database as back after an outage (call once this machine's own claims are renewed): no lapsed
    /// claim requeues until the grace has run again from now, since during the outage no holder could renew.</summary>
    public void MarkRecovered()
    {
        using var connection = Open();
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
        command.CommandText = sql;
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
