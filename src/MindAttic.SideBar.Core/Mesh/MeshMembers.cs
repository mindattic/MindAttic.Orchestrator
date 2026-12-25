using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// Each machine's row in <c>mesh_members</c> as a gateway the others pair with (docs/MESH_ARCHITECTURE.md b, M.ORCH-T2588): its
/// Tailscale gateway URL and certificate pin, and the join nonce it presents to every peer's <c>/mesh/join</c>. A machine writes only
/// its own row, with its own SQL login, so a peer that finds the nonce a caller presents in that caller's row knows the caller holds
/// that login. The URL and pin are optional (M.ORCH-T5188): a member with none is kept by its roster NodeId and reached over its
/// link (<see cref="MeshJoin.KeepMembers"/>). The rest of the row (protocol, build, last seen) is <see cref="MeshClaims.Heartbeat"/>'s.
/// </summary>
public sealed class MeshMembers(MeshConfig config, int connectTimeoutSeconds = 0)
{
    /// <summary>One machine of the mesh: where its gateway is, its pin, and when it was last seen and last asked to join (UTC).
    /// <see cref="RuntimeId"/> is the runtime identifier its heartbeat reports (win-x64, osx-arm64; M.ORCH-T4751), null from a node or
    /// schema older than <see cref="RuntimeIdVersion"/>.</summary>
    public sealed record Member(string Machine, int Protocol, string? Version, string? GatewayUrl, string? GatewayPin, DateTime LastSeen, DateTime? JoinNonceAt,
        string? DisplayName = null, string? RuntimeId = null);

    public string Machine => config.Machine;

    /// <summary>The hub's store on a spoke, which every read and write then goes through, no SQL opened (M.ORCH-T5606); null for this
    /// machine's own SQL.</summary>
    internal IMeshStore? Hub { get; init; }

    /// <summary>Built from this machine's mesh config, through the hub on a spoke, where each call throws
    /// <see cref="MeshStoreException"/> when the hub refuses it or can't answer; null when it isn't in a mesh.</summary>
    public static MeshMembers? For(OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is { } c ? new MeshMembers(c, settings.MeshConnectTimeoutSeconds)
            { Hub = c.Store(settings) as HubMeshStore } : null;

    /// <summary>The schema version that has <c>display_name</c> (M.ORCH-T2615).</summary>
    public const int DisplayNameVersion = 2;

    /// <summary>The schema version that has <c>runtime_id</c> (M.ORCH-T4751).</summary>
    public const int RuntimeIdVersion = 16;

    /// <summary>This computer's name in its own casing, "SnowCrash" (the DNS host name keeps it; Environment.MachineName is upper
    /// case): what its heartbeat writes to <c>display_name</c>.</summary>
    public static string HereDisplayName()
    {
        try
        {
            var host = System.Net.Dns.GetHostName();
            if (!string.IsNullOrWhiteSpace(host)) return host.Split('.')[0];
        }
        catch (System.Net.Sockets.SocketException) { }
        return Environment.MachineName;
    }

    internal const string Schema = """
        IF COL_LENGTH(N'dbo.mesh_members', N'display_name') IS NULL ALTER TABLE dbo.mesh_members ADD display_name NVARCHAR(128) NULL;
        IF COL_LENGTH(N'dbo.mesh_members', N'gateway_url') IS NULL ALTER TABLE dbo.mesh_members ADD gateway_url NVARCHAR(256) NULL;
        IF COL_LENGTH(N'dbo.mesh_members', N'gateway_pin') IS NULL ALTER TABLE dbo.mesh_members ADD gateway_pin NVARCHAR(64) NULL;
        IF COL_LENGTH(N'dbo.mesh_members', N'join_nonce') IS NULL ALTER TABLE dbo.mesh_members ADD join_nonce NVARCHAR(128) NULL;
        IF COL_LENGTH(N'dbo.mesh_members', N'join_nonce_at') IS NULL ALTER TABLE dbo.mesh_members ADD join_nonce_at DATETIME2 NULL;
        IF COL_LENGTH(N'dbo.mesh_members', N'runtime_id') IS NULL ALTER TABLE dbo.mesh_members ADD runtime_id NVARCHAR(32) NULL;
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

    /// <summary>Writes this machine's gateway URL and certificate pin on its own row (made when it has none yet).</summary>
    public void Serve(string gatewayUrl, string? pin)
    {
        if (Hub is { } hub)
        {
            MeshDatabases.AskHub(async () =>
            {
                await hub.MemberServeAsync(Guid.NewGuid().ToString(), gatewayUrl, pin).ConfigureAwait(false);
                return true;
            });
            return;
        }
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = Upsert("gateway_url = @u, gateway_pin = @pin", "gateway_url, gateway_pin", "@u, @pin");
        command.Parameters.AddWithValue("@m", config.Machine);
        command.Parameters.AddWithValue("@p", MeshClaims.Protocol);
        command.Parameters.AddWithValue("@u", gatewayUrl);
        command.Parameters.AddWithValue("@pin", (object?)pin ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    /// <summary>Writes a fresh join nonce on this machine's own row, stamped by the database's clock, and returns it.</summary>
    public string NewJoinNonce()
    {
        if (Hub is { } hub) return MeshDatabases.AskHub(() => hub.MemberNonceAsync(Guid.NewGuid().ToString()));
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = Upsert("join_nonce = @n, join_nonce_at = SYSUTCDATETIME()", "join_nonce, join_nonce_at", "@n, SYSUTCDATETIME()");
        command.Parameters.AddWithValue("@m", config.Machine);
        command.Parameters.AddWithValue("@p", MeshClaims.Protocol);
        command.Parameters.AddWithValue("@n", nonce);
        command.ExecuteNonQuery();
        return nonce;
    }

    /// <summary>Whether <paramref name="nonce"/> is the one on <paramref name="machine"/>'s row, written no more than
    /// <paramref name="windowMinutes"/> ago by the database's clock. Compared in constant time.</summary>
    public bool NonceMatches(string machine, string? nonce, int windowMinutes) => NonceMatches(machine, nonce, Window(windowMinutes));

    /// <inheritdoc cref="NonceMatches(string, string?, int)"/>
    internal bool NonceMatches(string machine, string? nonce, TimeSpan window)
    {
        if (string.IsNullOrWhiteSpace(nonce) || nonce.Length > 128) return false;
        if (Hub is { } hub) return MeshDatabases.AskHub(() => hub.NonceMatchesAsync(machine.Trim(), nonce.Trim(), Seconds(window)));
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT join_nonce FROM dbo.mesh_members
            WHERE machine = @m AND join_nonce IS NOT NULL AND join_nonce_at >= DATEADD(SECOND, -@w, SYSUTCDATETIME());
            """;
        command.Parameters.AddWithValue("@m", machine.Trim());
        command.Parameters.AddWithValue("@w", Seconds(window));
        if (command.ExecuteScalar() is not string stored) return false;
        var expected = Encoding.ASCII.GetBytes(stored);
        var given = Encoding.ASCII.GetBytes(nonce.Trim());
        return expected.Length == given.Length && CryptographicOperations.FixedTimeEquals(expected, given);
    }

    /// <summary>Spends <paramref name="nonce"/> (M.ORCH-T2600): true only when it <see cref="NonceMatches"/> and this call is the one
    /// that cleared it from <paramref name="machine"/>'s row while still within the window by the database's clock (M.ORCH-T2638), so a
    /// nonce admits once, a replayed one fails and one that lapsed between the check and the spend fails too. Clearing a nonce is the
    /// one change <see cref="MeshOwners"/> lets another machine's login make to a row.</summary>
    public bool SpendNonce(string machine, string? nonce, int windowMinutes) => SpendNonce(machine, nonce, Window(windowMinutes));

    /// <inheritdoc cref="SpendNonce(string, string?, int)"/>
    internal bool SpendNonce(string machine, string? nonce, TimeSpan window)
    {
        if (string.IsNullOrWhiteSpace(nonce) || nonce.Length > 128) return false;
        if (Hub is { } hub) return MeshDatabases.AskHub(() => hub.SpendNonceAsync(Guid.NewGuid().ToString(), machine.Trim(), nonce.Trim(), Seconds(window)));
        if (!NonceMatches(machine, nonce, window)) return false;
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE dbo.mesh_members SET join_nonce = NULL, join_nonce_at = NULL
            WHERE machine = @m AND join_nonce = @n AND join_nonce_at >= DATEADD(SECOND, -@w, SYSUTCDATETIME());
            """;
        command.Parameters.AddWithValue("@m", machine.Trim());
        command.Parameters.AddWithValue("@n", nonce.Trim());
        command.Parameters.AddWithValue("@w", Seconds(window));
        return command.ExecuteNonQuery() == 1;
    }

    private static TimeSpan Window(int minutes) => TimeSpan.FromMinutes(Math.Max(1, minutes));

    private static int Seconds(TimeSpan window) => (int)Math.Clamp(window.TotalSeconds, 1, int.MaxValue);

    /// <summary><paramref name="machine"/>'s row, or null when it isn't a member.</summary>
    public Member? Find(string machine) => Read("WHERE machine = @m", machine.Trim()).FirstOrDefault();

    /// <summary>Every member, this machine included, by name.</summary>
    public IReadOnlyList<Member> List() => Read("", null);

    /// <summary>The database's clock (UTC, unspecified kind as <c>last_seen</c> reads): what staleness is judged against, so no
    /// machine's own clock or its own last heartbeat matters.</summary>
    public DateTime DbNow()
    {
        if (Hub is { } hub) return DateTime.SpecifyKind(MeshDatabases.AskHub(() => hub.NowAsync()), DateTimeKind.Unspecified);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT SYSUTCDATETIME();";
        return (DateTime)command.ExecuteScalar()!;
    }

    /// <summary>Deletes <paramref name="machine"/>'s row; false when it had none. The owner's act on the hub, so refused on a spoke.</summary>
    public bool Remove(string machine)
    {
        if (Hub is not null) throw new MeshStoreException(MeshStoreException.Refused, "a member is removed on the mesh's hub, not from a spoke");
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE dbo.mesh_members WHERE machine = @m;";
        command.Parameters.AddWithValue("@m", machine.Trim());
        return command.ExecuteNonQuery() > 0;
    }

    private IReadOnlyList<Member> Read(string where, string? machine)
    {
        if (Hub is { } hub) return MeshDatabases.AskHub(() => hub.MembersAsync(machine));
        using var connection = Open();
        using var command = connection.CreateCommand();
        var displayName = MeshSchema.Has(config.ConnectionString, DisplayNameVersion) ? "display_name" : "CAST(NULL AS NVARCHAR(128))";
        var runtimeId = MeshSchema.Has(config.ConnectionString, RuntimeIdVersion) ? "runtime_id" : "CAST(NULL AS NVARCHAR(32))";
        command.CommandText = $"SELECT machine, protocol, version, gateway_url, gateway_pin, last_seen, join_nonce_at, {displayName}, {runtimeId} FROM dbo.mesh_members {where} ORDER BY machine;";
        if (machine is not null) command.Parameters.AddWithValue("@m", machine);
        var rows = new List<Member>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            rows.Add(new(reader.GetString(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetDateTime(5), reader.IsDBNull(6) ? null : reader.GetDateTime(6),
                reader.IsDBNull(7) ? null : reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8)));
        return rows;
    }

    private static string Upsert(string set, string columns, string values) => $"""
        UPDATE dbo.mesh_members SET {set}, last_seen = SYSUTCDATETIME() WHERE machine = @m;
        IF @@ROWCOUNT = 0
        BEGIN TRY
            INSERT dbo.mesh_members (machine, protocol, joined, last_seen, {columns}) VALUES (@m, @p, SYSUTCDATETIME(), SYSUTCDATETIME(), {values});
        END TRY
        BEGIN CATCH
            IF ERROR_NUMBER() NOT IN (2601, 2627) THROW;
        END CATCH;
        """;
}
