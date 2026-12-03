using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Pins (M.ORCH-T2624): the owner pins a repo or a ticket to a machine and/or a login, and no other machine or login is ever
/// granted its work. One <c>mesh_pins</c> row per target (kind <c>repo</c> or <c>ticket</c>), with the machine and login it is
/// pinned to (either may be null: any), the machine that set it and when (the database's clock). A ticket's own pin overrides its
/// repo's. <see cref="MeshClaims.Claim"/> refuses a pinned ticket to anyone else, so every claim path is covered; /allocate's
/// selection skips them too, so it doesn't ask again for each.
/// The table is shared, with no row-ownership trigger (<see cref="MeshOwners"/>): a pin says where work goes, not what a machine
/// reports about itself, so any machine the owner sits at may set or clear any pin, and a pin to a machine that's away must stay
/// clearable from the others. On a shared database older than <see cref="SchemaVersion"/> there are no pins.
/// </summary>
public sealed partial class MeshPins(MeshConfig config, int connectTimeoutSeconds = 0)
{
    /// <summary>The schema version that has <c>mesh_pins</c>.</summary>
    public const int SchemaVersion = 3;

    public const string RepoKind = "repo";
    public const string TicketKind = "ticket";

    /// <summary>One pin: its target, the machine and login it's pinned to (null: any), who set it and when.</summary>
    public sealed record Pin(string Kind, string Target, string? Machine, string? Login, string SetBy, DateTime SetAt);

    public string Machine => config.Machine;

    internal string Key => config.ConnectionString;

    /// <summary>Built from this machine's mesh config; null when it isn't in a mesh.</summary>
    public static MeshPins? For(OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is { } c ? new MeshPins(c, settings.MeshConnectTimeoutSeconds) : null;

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
    /// it doesn't. A pin naming a login refuses a claim whose login isn't known.</summary>
    public static string? Refusal(Pin? pin, string ticket, string machine, string? login)
    {
        if (pin is null) return null;
        var wrongMachine = pin.Machine is { } m && !string.Equals(m, machine, StringComparison.OrdinalIgnoreCase);
        var wrongLogin = pin.Login is { } l && !string.Equals(l, login?.Trim(), StringComparison.OrdinalIgnoreCase);
        if (!wrongMachine && !wrongLogin) return null;
        var what = pin.Kind == TicketKind ? ticket : $"{ticket}'s repo {pin.Target}";
        return $"{what} is pinned to {Describe(pin)} (orchestrator pin); it's never worked anywhere else";
    }

    /// <summary>Why a CLI may not start in <paramref name="repo"/> on <paramref name="machine"/>'s <paramref name="login"/>
    /// (M.ORCH-T2616, a start another mesh machine asked for): the repo's pin names another machine or login. Null when it doesn't.</summary>
    public static string? StartRefusal(IEnumerable<Pin> pins, string repo, string machine, string? login)
    {
        var pin = pins.FirstOrDefault(p => p.Kind == RepoKind && string.Equals(p.Target, repo, StringComparison.OrdinalIgnoreCase));
        if (pin is null) return null;
        var wrongMachine = pin.Machine is { } m && !string.Equals(m, machine, StringComparison.OrdinalIgnoreCase);
        var wrongLogin = pin.Login is { } l && !string.Equals(l, login?.Trim(), StringComparison.OrdinalIgnoreCase);
        return wrongMachine || wrongLogin ? $"{pin.Target} is pinned to {Describe(pin)} (orchestrator pin); no CLI starts in it anywhere else" : null;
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
    /// <paramref name="login"/>, replacing its pin. Throws <see cref="MeshSchemaException"/> while the shared schema is older than
    /// <see cref="SchemaVersion"/>, <see cref="SqlException"/> when the database can't be reached.</summary>
    public Pin Set(string target, string? machine, string? login)
    {
        using var connection = Open();
        Require();
        var (kind, key) = TargetOf(target);
        machine = string.IsNullOrWhiteSpace(machine) ? null : machine.Trim();
        login = string.IsNullOrWhiteSpace(login) ? null : login.Trim();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE dbo.mesh_pins SET machine = @m, login = @l, set_by = @by, set_at = SYSUTCDATETIME() WHERE kind = @k AND target = @t;
            IF @@ROWCOUNT = 0
            BEGIN TRY
                INSERT dbo.mesh_pins (kind, target, machine, login, set_by, set_at) VALUES (@k, @t, @m, @l, @by, SYSUTCDATETIME());
            END TRY
            BEGIN CATCH
                IF ERROR_NUMBER() NOT IN (2601, 2627) THROW;
                UPDATE dbo.mesh_pins SET machine = @m, login = @l, set_by = @by, set_at = SYSUTCDATETIME() WHERE kind = @k AND target = @t;
            END CATCH;
            SELECT set_at FROM dbo.mesh_pins WHERE kind = @k AND target = @t;
            """;
        command.Parameters.AddWithValue("@k", kind);
        command.Parameters.AddWithValue("@t", key);
        command.Parameters.AddWithValue("@m", (object?)machine ?? DBNull.Value);
        command.Parameters.AddWithValue("@l", (object?)login ?? DBNull.Value);
        command.Parameters.AddWithValue("@by", config.Machine);
        var at = command.ExecuteScalar() is DateTime d ? d : DateTime.UtcNow;
        return new(kind, key, machine, login, config.Machine, at);
    }

    /// <summary>Clears <paramref name="target"/>'s pin; false when it had none.</summary>
    public bool Clear(string target)
    {
        using var connection = Open();
        Require();
        var (kind, key) = TargetOf(target);
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE dbo.mesh_pins WHERE kind = @k AND target = @t;";
        command.Parameters.AddWithValue("@k", kind);
        command.Parameters.AddWithValue("@t", key);
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>Every pin, repos first; empty while the shared schema is older than <see cref="SchemaVersion"/>.</summary>
    public IReadOnlyList<Pin> All()
    {
        using var connection = Open();
        return Read(connection, config.ConnectionString);
    }

    internal static IReadOnlyList<Pin> Read(SqlConnection connection, string key)
    {
        if (!MeshSchema.Has(key, SchemaVersion)) return [];
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT kind, target, machine, login, set_by, set_at FROM dbo.mesh_pins ORDER BY kind, target;";
        var rows = new List<Pin>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            rows.Add(new(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(4), reader.GetDateTime(5)));
        return rows;
    }

    /// <summary>The claim's check, on its own connection: why <paramref name="ticket"/> may not be granted to
    /// <paramref name="machine"/>'s <paramref name="login"/>, or null. Only the ticket's and its repo's pins are read.</summary>
    internal static string? RefusalOn(SqlConnection connection, string key, string ticket, string? repo, string machine, string? login)
    {
        if (!MeshSchema.Has(key, SchemaVersion)) return null;
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT kind, target, machine, login, set_by, set_at FROM dbo.mesh_pins
            WHERE (kind = N'ticket' AND target = @t) OR (kind = N'repo' AND @r IS NOT NULL AND target = @r);
            """;
        command.Parameters.AddWithValue("@t", ticket.ToUpperInvariant());
        command.Parameters.AddWithValue("@r", (object?)repo ?? DBNull.Value);
        var rows = new List<Pin>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
                rows.Add(new(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(4), reader.GetDateTime(5)));
        }
        return Refusal(Governing(rows, ticket, repo), ticket.ToUpperInvariant(), machine, login);
    }

    /// <summary>For /allocate's selection: true for a ticket pinned away from this machine or <paramref name="login"/>, read once per
    /// call. Null when this machine isn't in a mesh, has no pins, or the database can't be read (the claim checks again).</summary>
    public static Func<QueueItem, bool>? ElsewhereFor(OrchestratorSettings settings, string? login, MeshConfig? config = null)
    {
        if (For(settings, config) is not { } mesh) return null;
        try
        {
            var pins = mesh.All();
            if (pins.Count == 0) return null;
            return q => Refusal(Governing(pins, q.Id, q.Repo), q.Id, mesh.Machine, login) is not null;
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
