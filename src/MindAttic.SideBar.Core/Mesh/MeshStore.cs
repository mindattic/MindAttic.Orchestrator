using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// The seam between a node and the shared mesh data (M.ORCH-T5165, docs/contracts/HUB_STORE.md section 4): <see cref="SqlMeshStore"/>
/// runs today's SQL, the hub's path and every node's under <c>MeshStoreAccess=sql</c>; <see cref="HubMeshStore"/> asks the hub's
/// Gateway over the mesh link. Callers move onto it one operation at a time; the members read is the first.
/// </summary>
public partial interface IMeshStore
{
    /// <summary><c>store.members.read</c>: every member row, or only <paramref name="machine"/>'s.</summary>
    Task<IReadOnlyList<MeshMembers.Member>> MembersAsync(string? machine = null, CancellationToken cancel = default);

    /// <summary><c>store.heartbeat</c>: stamps the caller's own member row with <paramref name="version"/>.</summary>
    Task HeartbeatAsync(string requestId, string? version, CancellationToken cancel = default);
}

/// <summary>A hub store error (HUB_STORE.md section 2): <see cref="Reason"/> is the <c>error.data.code</c> (<see cref="Refused"/>,
/// <see cref="Fenced"/> and the rest), <see cref="RetryAfterMs"/> set with <see cref="Busy"/>.</summary>
public sealed class MeshStoreException(string reason, string message, int? retryAfterMs = null) : PeerRpcException(ErrorCode, message)
{
    public const int ErrorCode = -32000;
    public const string Refused = "refused", Fenced = "fenced", Conflict = "conflict", TooLarge = "too-large", Busy = "busy",
        Schema = "schema", Unavailable = "unavailable";

    public string Reason { get; } = reason;
    public int? RetryAfterMs { get; } = retryAfterMs;
}

/// <summary>The store settings (HUB_STORE.md decision 5): this node's <see cref="Access"/> (<c>sql</c> or <c>hub</c>), the hub's
/// roster machine, and the caps each side checks.</summary>
public sealed record MeshHubOptions(string Access, string? HubMachine, int MaxRequestKb, int MaxBatchRows, int CallsPerMinute,
    int CallTimeoutSeconds, int RequestKeepMinutes)
{
    public const string Sql = "sql", Hub = "hub";

    public static MeshHubOptions From(OrchestratorSettings s) => new(NormalizeAccess(s.MeshStoreAccess) ?? Sql,
        string.IsNullOrWhiteSpace(s.MeshHubMachine) ? null : s.MeshHubMachine.Trim(), Math.Min(s.MeshHubMaxRequestKb, s.MeshChannelMessageKb), s.MeshHubMaxBatchRows,
        s.MeshHubCallsPerMinute, s.MeshHubCallTimeoutSeconds, s.MeshHubRequestKeepMinutes);

    public static MeshHubOptions Default { get; } = From(new OrchestratorSettings());

    public static string? NormalizeAccess(string? access) => access?.Trim().ToLowerInvariant() is Sql or Hub ? access.Trim().ToLowerInvariant() : null;

    /// <summary>Whether <paramref name="machine"/> is the hub this names.</summary>
    public bool IsHub(string machine) => HubMachine is { } h && string.Equals(h, machine, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="machine"/> reads and writes through the hub: <c>hub</c> access, and not the hub itself.
    /// With no hub named every call says so, rather than going to SQL unasked.</summary>
    public bool IsSpoke(string machine) => Access == Hub && !IsHub(machine);

    /// <summary>One line naming how <paramref name="machine"/> reaches the shared data and which machine is the hub (M.ORCH-T5172).</summary>
    public string Describe(string machine) => $"Store access: {Access}. " + (IsSpoke(machine)
        ? HubMachine is { } hub ? $"{machine} reads and writes the shared data through the hub {hub}." : "No hub is named (MeshHubMachine)."
        : Access == Hub ? $"{machine} is the hub, on its own SQL Server."
        : $"{machine} opens the shared database itself" + (HubMachine is { } named ? $"; the hub is {named}." : "; no hub is named."));

    /// <summary>What a command that edits or checks <paramref name="machine"/>'s own SQL connection says on a spoke, where
    /// <paramref name="what"/> ("The SQL login") doesn't apply (M.ORCH-T5172); null when it does.</summary>
    public string? NotOnSpoke(string machine, string what) => !IsSpoke(machine) ? null
        : $"{what} doesn't apply on a spoke: {machine} opens no SQL connection, it reaches the shared data through " +
          $"{(HubMachine is { } hub ? $"the hub {hub}" : "the hub (none is named: set MeshHubMachine)")} (MeshStoreAccess is hub). Nothing was changed.";

    public TimeSpan CallTimeout => TimeSpan.FromSeconds(Math.Max(1, CallTimeoutSeconds));
}

/// <summary>What a node's heartbeat records of itself (<c>store.heartbeat</c>, M.ORCH-T5166): its build, mesh protocol, display name and
/// runtime id.</summary>
public sealed record MeshBeat(string? Version, int Protocol, string? DisplayName = null, string? RuntimeId = null)
{
    /// <summary>This node's.</summary>
    public static MeshBeat Here(string? version) => new(version, MeshClaims.Protocol, MeshMembers.HereDisplayName(), Platform.Os.CurrentRuntimeId);
}

/// <summary>Today's SQL behind <see cref="IMeshStore"/>, unchanged.</summary>
public sealed partial class SqlMeshStore(MeshConfig config, int connectTimeoutSeconds = 0) : IMeshStore
{
    public MeshConfig Config => config;

    public Task<IReadOnlyList<MeshMembers.Member>> MembersAsync(string? machine = null, CancellationToken cancel = default)
    {
        var members = new MeshMembers(config, connectTimeoutSeconds);
        return Task.FromResult<IReadOnlyList<MeshMembers.Member>>(machine is null ? members.List() : members.Find(machine) is { } m ? [m] : []);
    }

    public Task HeartbeatAsync(string requestId, string? version, CancellationToken cancel = default) => HeartbeatAsync(MeshBeat.Here(version));

    /// <summary>The heartbeat of the node this store's config names, with that node's own facts: the hub's for a spoke.</summary>
    public Task HeartbeatAsync(MeshBeat beat)
    {
        new MeshClaims(config, 1, 0, connectTimeoutSeconds).Heartbeat(beat);
        return Task.CompletedTask;
    }
}
