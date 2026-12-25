using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// Pins (M.ORCH-T2624): the owner pins a repo or a ticket to a machine and/or a login, and no other machine or login is ever
/// granted its work. One <c>mesh_pins</c> row per target (kind <c>repo</c> or <c>ticket</c>), with the machine and login it is
/// pinned to (either may be null: any), the machine that set it and when (the database's clock). A ticket's own pin overrides its
/// repo's. <see cref="MeshClaims.Claim"/> refuses a pinned ticket to anyone else, so every claim path is covered; /allocate's
/// selection skips them too, so it doesn't ask again for each.
/// The table is shared, with no row-ownership trigger (<see cref="MeshOwners"/>): a pin says where work goes, not what a machine
/// reports about itself, so any machine the owner sits at may set or clear any pin, and a pin to a machine that's away must stay
/// clearable from the others. On a shared database older than <see cref="SchemaVersion"/> there are no pins.
/// A pin is hard (required, the default) or soft (preferred), and may expire (M.ORCH-T2641, after Kubernetes' required and
/// preferred node affinity): a hard pin refuses every other machine and login, and while its machine is away or its login signed in
/// nowhere live it shows as blocked, its work waiting; a soft pin refuses nothing, /allocate's selection only leaves its work to its
/// machine and login while they're there. An expired pin is ignored (it says nothing any more), and a version 3 database's pins
/// are all hard and never expire.
/// A spoke asks its hub for all of it, no SQL opened (M.ORCH-T5712). There a kept node sees only its keeper's org's repos' pins, and sets
/// and clears none: a pin on a repo steers every machine and login that could work it, the owner's too.
/// </summary>
public sealed partial class MeshPins(MeshConfig config, int connectTimeoutSeconds = 0, int peerStaleSeconds = 600)
{
    /// <summary>The schema version that has <c>mesh_pins</c>.</summary>
    public const int SchemaVersion = 3;

    /// <summary>The schema version that has <c>mesh_pins.hard</c> and <c>mesh_pins.expires</c>.</summary>
    public const int HardSoftVersion = 4;

    public const string RepoKind = "repo";
    public const string TicketKind = "ticket";

    /// <summary>One pin: its target, the machine and login it's pinned to (null: any), who set it and when, whether it's hard
    /// (required) or soft (preferred), and when it expires (null: never; the database's clock).</summary>
    public sealed record Pin(string Kind, string Target, string? Machine, string? Login, string SetBy, DateTime SetAt, bool Hard = true,
        DateTime? Expires = null);

    /// <summary>The mesh members seen within the stale window and the logins signed in on each (<see cref="MeshLogins.Grid.Key"/>).</summary>
    public sealed record Presence(IReadOnlySet<string> Machines, IReadOnlySet<string> SignedIn);

    public string Machine => config.Machine;

    internal string Key => config.ConnectionString;

    /// <summary>The hub's store on a spoke, which every read and write then goes through, no SQL opened (M.ORCH-T5712); null for this
    /// machine's own SQL.</summary>
    internal IMeshStore? Hub { get; init; }

    /// <summary>Whose machine this is, asked before a spoke sets or clears a pin.</summary>
    internal Func<NodeOwnership> Ownership { get; init; } = NodeOwnership.Here;

    /// <summary>On the hub, the request a write is for: its answer is kept in <c>mesh_hub_requests</c> in the write's own transaction,
    /// so a retry never sets or clears again over what came after it. Null everywhere else, and nothing is kept.</summary>
    internal (Guid RequestId, MeshHubAnswer Asked)? Keep { get; init; }

    /// <summary>Built from this machine's mesh config, through the hub on a spoke; null when it isn't in a mesh.</summary>
    public static MeshPins? For(OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is { } c ? new MeshPins(c, settings.MeshConnectTimeoutSeconds, settings.MeshPeerStaleSeconds)
            { Hub = c.Store(settings) as HubMeshStore } : null;

    /// <summary>A write on a spoke; <see cref="MeshStoreException"/> when this is a kept node, or the hub refuses it or can't answer.</summary>
    private T Write<T>(Func<Task<T>> ask) => Ownership().Refusal("pins set or cleared from it, since they steer the owner's machines and logins too") is { } why
        ? throw new MeshStoreException(MeshStoreException.Refused, why) : MeshDatabases.AskHub(ask);

    /// <summary>A read on a spoke. One the hub refuses or can't answer is an <see cref="InvalidOperationException"/>, which every reader
    /// of the pins takes as a store that can't be read now: the claim checks them again, on the hub.</summary>
    private static T Ask<T>(Func<Task<T>> ask)
    {
        try { return MeshDatabases.AskHub(ask); }
        catch (MeshStoreException e) { throw new InvalidOperationException($"The pins can't be read: {e.Message}", e); }
    }

    internal const string Schema = """
        IF OBJECT_ID(N'dbo.mesh_pins') IS NULL
            CREATE TABLE dbo.mesh_pins (
                kind NVARCHAR(16) NOT NULL,
                target NVARCHAR(256) NOT NULL,
                machine NVARCHAR(128) NULL,
                login NVARCHAR(256) NULL,
                set_by NVARCHAR(128) NOT NULL,
                set_at DATETIME2 NOT NULL,
                CONSTRAINT PK_mesh_pins PRIMARY KEY (kind, target));
        IF COL_LENGTH(N'dbo.mesh_pins', N'hard') IS NULL
            ALTER TABLE dbo.mesh_pins ADD hard BIT NULL;
        IF COL_LENGTH(N'dbo.mesh_pins', N'expires') IS NULL
            ALTER TABLE dbo.mesh_pins ADD expires DATETIME2 NULL;
        """;

    [GeneratedRegex(@"^(?:[A-Z]\.)?[A-Z][A-Z0-9]*-T\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TicketId();

    /// <summary>A ticket ID (M.ORCH-T123, MAT-T5) is a ticket pin's target; anything else names a repo.</summary>
    public static (string Kind, string Target) TargetOf(string target)
    {
        var t = target.Trim();
        return TicketId().IsMatch(t) ? (TicketKind, t.ToUpperInvariant()) : (RepoKind, t);
    }

    /// <summary>The pin governing <paramref name="ticket"/> in <paramref name="repo"/>: its own, else its repo's, else null.</summary>
    public static Pin? Governing(IEnumerable<Pin> pins, string ticket, string? repo)
    {
        Pin? onRepo = null;
        foreach (var p in pins)
        {
            if (p.Kind == TicketKind && string.Equals(p.Target, ticket, StringComparison.OrdinalIgnoreCase)) return p;
            if (p.Kind == RepoKind && repo is not null && string.Equals(p.Target, repo, StringComparison.OrdinalIgnoreCase)) onRepo = p;
        }
        return onRepo;
    }

    /// <summary>Why <paramref name="pin"/> keeps its work from <paramref name="machine"/> and <paramref name="login"/>, or null when
    /// it doesn't. A pin naming a login refuses a claim whose login isn't known. A soft pin refuses nothing.</summary>
    public static string? Refusal(Pin? pin, string ticket, string machine, string? login)
    {
        if (pin is null || !pin.Hard || !Elsewhere(pin, machine, login)) return null;
        var what = pin.Kind == TicketKind ? ticket : $"{ticket}'s repo {pin.Target}";
        return $"{what} is pinned to {Describe(pin)} (orchestrator pin); it's never worked anywhere else";
    }

    /// <summary>Whether <paramref name="pin"/> names another machine or login than <paramref name="machine"/>'s
    /// <paramref name="login"/>, hard or soft.</summary>
    public static bool Elsewhere(Pin pin, string machine, string? login) =>
        (pin.Machine is { } m && !string.Equals(m, machine, StringComparison.OrdinalIgnoreCase))
        || (pin.Login is { } l && !string.Equals(l, login?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a machine <paramref name="presence"/> counts as there may work <paramref name="pin"/>'s target: its machine
    /// (any, when it names none) is live and its login (any, when it names none) is signed in there.</summary>
    public static bool Available(Pin pin, Presence presence) => presence.Machines.Any(m =>
        (pin.Machine is null || string.Equals(pin.Machine, m, StringComparison.OrdinalIgnoreCase))
        && (pin.Login is null || presence.SignedIn.Contains(MeshLogins.Grid.Key(m, pin.Login))));

    /// <summary>Who of <paramref name="there"/> could work one of <paramref name="pins"/>, naming no other machine or login: what a kept
    /// node is told (M.ORCH-T5712). A machine is in it when a pin names it or a login a pin names is signed in on it.</summary>
    public static Presence Among(Presence there, IEnumerable<Pin> pins)
    {
        var (machines, signedIn) = (new HashSet<string>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.Ordinal));
        foreach (var pin in pins)
            foreach (var machine in there.Machines.Where(m => pin.Machine is null || string.Equals(pin.Machine, m, StringComparison.OrdinalIgnoreCase)))
            {
                var on = pin.Login is { } login && MeshLogins.Grid.Key(machine, login) is var key && there.SignedIn.Contains(key) ? key : null;
                if (on is not null) signedIn.Add(on);
                if (pin.Machine is not null || on is not null) machines.Add(machine);
            }
        return new(machines, signedIn);
    }

    /// <summary>Why <paramref name="pin"/>'s work can't run anywhere now (a hard pin whose machine is away or whose login is signed
    /// in on none of its live machines), or null when it can or the pin is soft.</summary>
    public static string? Blocked(Pin pin, Presence presence)
    {
        if (!pin.Hard || Available(pin, presence)) return null;
        var machineAway = pin.Machine is { } m && !presence.Machines.Contains(m);
        return machineAway ? $"blocked: waiting for machine {pin.Machine}" : $"blocked: waiting for login {pin.Login} to sign in" +
            (pin.Machine is { } on ? $" on {on}" : "");
    }

    /// <summary>A pin's state for <c>orchestrator pins</c> and the Pin to... menu: blocked (with what it waits for), or hard or soft,
    /// and when it expires.</summary>
    public static string State(Pin pin, Presence presence)
    {
        var state = Blocked(pin, presence) ?? (pin.Hard ? "hard" : Available(pin, presence) ? "soft" : "soft: away, open to any");
        return pin.Expires is { } x ? $"{state}, until {x.ToLocalTime():yyyy-MM-dd HH:mm}" : state;
    }

    /// <summary>Why a CLI may not start in <paramref name="repo"/> on <paramref name="machine"/>'s <paramref name="login"/>
    /// (M.ORCH-T2616, a start another mesh machine asked for): the repo's pin names another machine or login. Null when it doesn't.</summary>
    public static string? StartRefusal(IEnumerable<Pin> pins, string repo, string machine, string? login)
    {
        var pin = pins.FirstOrDefault(p => p.Kind == RepoKind && string.Equals(p.Target, repo, StringComparison.OrdinalIgnoreCase));
        if (pin is null || !pin.Hard) return null;
        return Elsewhere(pin, machine, login) ? $"{pin.Target} is pinned to {Describe(pin)} (orchestrator pin); no CLI starts in it anywhere else" : null;
    }

    /// <summary>"machine X, login Y", or whichever of them the pin names.</summary>
    public static string Describe(Pin pin) => string.Join(", ", new[]
    {
        pin.Machine is { } m ? $"machine {m}" : null,
        pin.Login is { } l ? $"login {l}" : null,
    }.OfType<string>());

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

    /// <summary>Pins <paramref name="target"/> (a repo name or ticket ID) to <paramref name="machine"/> and/or
    /// <paramref name="login"/>, replacing its pin: hard (required) unless <paramref name="hard"/> is false, expiring
    /// <paramref name="forMinutes"/> from now by the database's clock when given. Throws <see cref="MeshSchemaException"/> while
    /// the shared schema is older than <see cref="SchemaVersion"/> (or <see cref="HardSoftVersion"/>, for a soft or expiring pin),
    /// <see cref="SqlException"/> when the database can't be reached, and on a spoke <see cref="MeshStoreException"/> when the hub
    /// refuses it or can't answer.</summary>
    public Pin Set(string target, string? machine, string? login, bool hard = true, int? forMinutes = null)
    {
        if (Hub is { } hub) return Write(() => hub.PinSetAsync(Guid.NewGuid().ToString(), target, machine, login, hard, forMinutes));
        using var connection = Open();
        Require();
        var extended = MeshSchema.Has(config.ConnectionString, HardSoftVersion);
        if (!extended && (!hard || forMinutes is not null))
            throw new MeshSchemaException(MeshSchema.Behind(config.ConnectionString) + "; soft and expiring pins need schema version " + HardSoftVersion);
        var (kind, key) = TargetOf(target);
        machine = string.IsNullOrWhiteSpace(machine) ? null : machine.Trim();
        login = string.IsNullOrWhiteSpace(login) ? null : login.Trim();
        var (set, columns, values, read) = extended
            ? (", hard = @h, expires = @x", ", hard, expires", ", @h, @x", "set_at, expires")
            : ("", "", "", "set_at, NULL");
        using var transaction = Keep is null ? null : connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            DECLARE @x DATETIME2 = CASE WHEN @for IS NULL THEN NULL ELSE DATEADD(MINUTE, @for, SYSUTCDATETIME()) END;
            UPDATE dbo.mesh_pins SET machine = @m, login = @l, set_by = @by, set_at = SYSUTCDATETIME(){set} WHERE kind = @k AND target = @t;
            IF @@ROWCOUNT = 0
            BEGIN TRY
                INSERT dbo.mesh_pins (kind, target, machine, login, set_by, set_at{columns}) VALUES (@k, @t, @m, @l, @by, SYSUTCDATETIME(){values});
            END TRY
            BEGIN CATCH
                IF ERROR_NUMBER() NOT IN (2601, 2627) THROW;
                UPDATE dbo.mesh_pins SET machine = @m, login = @l, set_by = @by, set_at = SYSUTCDATETIME(){set} WHERE kind = @k AND target = @t;
            END CATCH;
            SELECT {read} FROM dbo.mesh_pins WHERE kind = @k AND target = @t;
            """;
        command.Parameters.AddWithValue("@k", kind);
        command.Parameters.AddWithValue("@t", key);
        command.Parameters.AddWithValue("@m", (object?)machine ?? DBNull.Value);
        command.Parameters.AddWithValue("@l", (object?)login ?? DBNull.Value);
        command.Parameters.AddWithValue("@by", config.Machine);
        command.Parameters.AddWithValue("@h", hard);
        // Typed: a bare DBNull.Value is sent as nvarchar, which DATEADD rejects as its number argument.
        command.Parameters.Add("@for", System.Data.SqlDbType.Int).Value = forMinutes is { } f ? Math.Max(1, f) : DBNull.Value;
        DateTime at = DateTime.UtcNow;
        DateTime? expires = null;
        using (var reader = command.ExecuteReader())
            if (reader.Read())
            {
                at = reader.GetDateTime(0);
                expires = reader.IsDBNull(1) ? null : reader.GetDateTime(1);
            }
        var pin = new Pin(kind, key, machine, login, config.Machine, at, hard, expires);
        Finish(connection, transaction, AnswerOf(pin));
        return pin;
    }

    /// <summary>Clears <paramref name="target"/>'s pin; false when it had none. On a spoke it throws as <see cref="Set"/> does.</summary>
    public bool Clear(string target)
    {
        if (Hub is { } hub) return Write(() => hub.PinClearAsync(Guid.NewGuid().ToString(), target));
        using var connection = Open();
        Require();
        var (kind, key) = TargetOf(target);
        using var transaction = Keep is null ? null : connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE dbo.mesh_pins WHERE kind = @k AND target = @t;";
        command.Parameters.AddWithValue("@k", kind);
        command.Parameters.AddWithValue("@t", key);
        var cleared = command.ExecuteNonQuery() > 0;
        Finish(connection, transaction, AnswerOf(cleared));
        return cleared;
    }

    /// <summary>What the hub answers a set and a clear, and keeps for its retry.</summary>
    public static JsonNode AnswerOf(Pin pin) => JsonSerializer.SerializeToNode(pin, JsonSerializerOptions.Web)!;

    /// <inheritdoc cref="AnswerOf(Pin)"/>
    public static JsonNode AnswerOf(bool cleared) => new JsonObject { ["ok"] = cleared };

    /// <summary>Keeps the request's answer and commits, on the hub; nothing without a transaction.</summary>
    private void Finish(SqlConnection connection, SqlTransaction? transaction, JsonNode answer)
    {
        if (transaction is null || Keep is not { } keep) return;
        MeshHubRequests.Keep(connection, transaction, keep.RequestId, keep.Asked with { Answer = answer.ToJsonString() });
        transaction.Commit();
    }

    /// <summary>Every pin, repos first; empty while the shared schema is older than <see cref="SchemaVersion"/>. On a kept node only
    /// those of its keeper's org's repos.</summary>
    public IReadOnlyList<Pin> All()
    {
        if (Hub is { } hub) return Ask(() => hub.PinsAsync());
        using var connection = Open();
        return Read(connection, config.ConnectionString);
    }

    internal static IReadOnlyList<Pin> Read(SqlConnection connection, string key)
    {
        if (!MeshSchema.Has(key, SchemaVersion)) return [];
        using var command = connection.CreateCommand();
        command.CommandText = Select(key, "1 = 1") + " ORDER BY kind, target;";
        return Rows(command);
    }

    /// <summary>The pins matching <paramref name="where"/>, unexpired, with their hard flag and expiry where the schema has them
    /// (a version 3 database's pins are all hard and never expire).</summary>
    private static string Select(string key, string where) => MeshSchema.Has(key, HardSoftVersion)
        ? $"SELECT kind, target, machine, login, set_by, set_at, ISNULL(hard, CAST(1 AS BIT)), expires FROM dbo.mesh_pins WHERE ({where}) AND (expires IS NULL OR expires > SYSUTCDATETIME())"
        : $"SELECT kind, target, machine, login, set_by, set_at, CAST(1 AS BIT), CAST(NULL AS DATETIME2) FROM dbo.mesh_pins WHERE ({where})";

    private static List<Pin> Rows(SqlCommand command)
    {
        var rows = new List<Pin>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            rows.Add(new(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(4), reader.GetDateTime(5), reader.GetBoolean(6),
                reader.IsDBNull(7) ? null : reader.GetDateTime(7)));
        return rows;
    }

    /// <summary>Who is there to work a pin's target now: the members seen within the stale window and the logins signed in on
    /// them (<see cref="Blocked"/>).</summary>
    public Presence Present()
    {
        if (Hub is { } hub) return Ask(() => hub.PinPresenceAsync());
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT machine FROM dbo.mesh_members WHERE last_seen >= DATEADD(SECOND, -@s, SYSUTCDATETIME());
            SELECT l.machine, l.login FROM dbo.mesh_logins l JOIN dbo.mesh_members m ON m.machine = l.machine
            WHERE l.signed_in = 1 AND m.last_seen >= DATEADD(SECOND, -@s, SYSUTCDATETIME());
            """;
        command.Parameters.AddWithValue("@s", Math.Max(1, peerStaleSeconds));
        var machines = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var signedIn = new HashSet<string>(StringComparer.Ordinal);
        using var reader = command.ExecuteReader();
        while (reader.Read()) machines.Add(reader.GetString(0));
        reader.NextResult();
        while (reader.Read()) signedIn.Add(MeshLogins.Grid.Key(reader.GetString(0), reader.GetString(1)));
        return new(machines, signedIn);
    }

    /// <summary>The claim's check, on its own connection: why <paramref name="ticket"/> may not be granted to
    /// <paramref name="machine"/>'s <paramref name="login"/>, or null. Only the ticket's and its repo's pins are read.</summary>
    internal static string? RefusalOn(SqlConnection connection, string key, string ticket, string? repo, string machine, string? login)
    {
        if (!MeshSchema.Has(key, SchemaVersion)) return null;
        using var command = connection.CreateCommand();
        command.CommandText = Select(key, "(kind = N'ticket' AND target = @t) OR (kind = N'repo' AND @r IS NOT NULL AND target = @r)") + ";";
        command.Parameters.AddWithValue("@t", ticket.ToUpperInvariant());
        command.Parameters.AddWithValue("@r", (object?)repo ?? DBNull.Value);
        return Refusal(Governing(Rows(command), ticket, repo), ticket.ToUpperInvariant(), machine, login);
    }

    /// <summary>For /allocate's selection: true for a ticket hard-pinned away from this machine or <paramref name="login"/>, or
    /// soft-pinned away while its machine and login are there to take it; read once per call. Null when this machine isn't in a
    /// mesh, has no pins, or the database can't be read (the claim checks again).</summary>
    public static Func<QueueItem, bool>? ElsewhereFor(OrchestratorSettings settings, string? login, MeshConfig? config = null)
    {
        if (For(settings, config) is not { } mesh) return null;
        try
        {
            var pins = mesh.All();
            if (pins.Count == 0) return null;
            var presence = pins.Any(p => !p.Hard) ? mesh.Present() : null;
            return q => Governing(pins, q.Id, q.Repo) is { } pin && Elsewhere(pin, mesh.Machine, login)
                && (pin.Hard || Available(pin, presence!));
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException) { return null; }
    }

    /// <summary>The pin governing <paramref name="ticket"/> in <paramref name="repo"/> and this machine's mesh name, for a dispatch;
    /// null when this machine isn't in a mesh, nothing pins it, or the database can't be read.</summary>
    public static (Pin Pin, string Machine)? PinOf(OrchestratorSettings settings, string ticket, string? repo, MeshConfig? config = null)
    {
        if (For(settings, config) is not { } mesh) return null;
        try { return Governing(mesh.All(), ticket, repo) is { } pin ? (pin, mesh.Machine) : null; }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException) { return null; }
    }

    private void Require()
    {
        if (!MeshSchema.Has(config.ConnectionString, SchemaVersion))
            throw new MeshSchemaException(MeshSchema.Behind(config.ConnectionString) + "; pins need schema version " + SchemaVersion);
    }
}
