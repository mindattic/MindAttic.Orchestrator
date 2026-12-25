namespace MindAttic.SideBar.Mesh;

/// <summary>
/// This node's claims and leases as the daemon's keeper and the claim commands use them (M.ORCH-T5649): <see cref="MeshClaims"/> on
/// the shared database's SQL, or <see cref="HubClaims"/> on a spoke, where no SQL is opened. <see cref="MeshLeases.For"/> picks.
/// Every call throws when the shared data can't be asked; <see cref="MeshLeases.IsOutage"/> says whether that is an outage.
/// </summary>
public interface INodeClaims
{
    string Machine { get; }
    int LeaseMinutes { get; }

    /// <inheritdoc cref="MeshClaims.Claim"/>
    MeshClaims.Grant Claim(string ticket, string? repo, int? cli, string? session, string? login, string? requestId = null);

    /// <inheritdoc cref="MeshClaims.Renew"/>
    bool Renew(string ticket, long generation);

    /// <inheritdoc cref="MeshClaims.Release"/>
    bool Release(string ticket, long generation);

    /// <inheritdoc cref="MeshClaims.HeldHere"/>
    IReadOnlyList<MeshClaims.Held> HeldHere(int freshSeconds = 0);

    /// <inheritdoc cref="MeshClaims.Holder"/>
    (string? Machine, int? Cli, long Generation, DateTime? Expires)? Holder(string ticket);

    /// <inheritdoc cref="MeshClaims.CloseRefusal"/>
    string? CloseRefusal(string ticket, string? session);

    /// <inheritdoc cref="MeshClaims.Heartbeat(string?)"/>
    void Heartbeat(string? version);

    /// <inheritdoc cref="MeshClaims.MarkRecovered()"/>
    void MarkRecovered();
}

/// <summary>A spoke's claims through the hub's store (docs/contracts/HUB_STORE.md "Claims and leases"), each write under a request id
/// of its own. The hub's errors come through as <see cref="MeshStoreException"/>, but <c>fenced</c> is a lost lease. The calls block, off
/// the caller's own context; the lease length the hub grants is the hub's, <paramref name="leaseMinutes"/> only paces the keeper.</summary>
public sealed class HubClaims(IMeshStore store, string machine, int leaseMinutes) : INodeClaims
{
    public string Machine => machine;
    public int LeaseMinutes { get; } = Math.Max(1, leaseMinutes);

    private static string NewId() => Guid.NewGuid().ToString("N");

    private static T Ask<T>(Func<Task<T>> ask) => Task.Run(ask).GetAwaiter().GetResult();

    private static bool Held(Func<Task<bool>> ask)
    {
        try { return Ask(ask); }
        catch (MeshStoreException e) when (e.Reason == MeshStoreException.Fenced) { return false; }
    }

    public MeshClaims.Grant Claim(string ticket, string? repo, int? cli, string? session, string? login, string? requestId = null) =>
        Ask(() => store.Claims.ClaimAsync(requestId ?? NewId(), new(ticket, repo, cli, session, login)));

    public bool Renew(string ticket, long generation) => Held(() => store.Claims.RenewAsync(NewId(), ticket, generation));

    public bool Release(string ticket, long generation) => Held(() => store.Claims.ReleaseAsync(NewId(), ticket, generation));

    public IReadOnlyList<MeshClaims.Held> HeldHere(int freshSeconds = 0) => Ask(() => store.Claims.HeldHereAsync(freshSeconds));

    public (string? Machine, int? Cli, long Generation, DateTime? Expires)? Holder(string ticket) =>
        Ask(() => store.Claims.HolderAsync(ticket)) is { } h ? (h.Machine, h.Cli, h.Generation, h.Expires) : null;

    public string? CloseRefusal(string ticket, string? session) => Ask(() => store.Claims.CloseRefusalAsync(ticket, session));

    public void Heartbeat(string? version) => Task.Run(() => store.HeartbeatAsync(NewId(), version)).GetAwaiter().GetResult();

    public void MarkRecovered() => Task.Run(() => store.Claims.RecoveredAsync(NewId())).GetAwaiter().GetResult();
}
