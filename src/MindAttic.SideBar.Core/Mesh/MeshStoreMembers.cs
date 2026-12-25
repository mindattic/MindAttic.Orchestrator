using System.Text.Json.Nodes;

namespace MindAttic.SideBar.Mesh;

/// <summary>The members' gateway columns and join nonces, the database's clock and the combined peers read on the seam (M.ORCH-T5606,
/// docs/contracts/HUB_STORE.md): callers reach them through <see cref="MeshMembers"/> and <see cref="MeshPeers.Read"/>, which on a
/// spoke ask the hub. A store that doesn't serve them throws, so a fake names only what it answers.</summary>
public partial interface IMeshStore
{
    /// <summary><c>store.members.serve</c>: <see cref="MeshMembers.Serve"/>.</summary>
    Task MemberServeAsync(string requestId, string url, string? pin, CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.members.nonce</c>: <see cref="MeshMembers.NewJoinNonce"/>. The nonce goes to its caller only, never to a log.</summary>
    Task<string> MemberNonceAsync(string requestId, CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.members.nonceMatches</c>: <see cref="MeshMembers.NonceMatches(string, string?, int)"/>.</summary>
    Task<bool> NonceMatchesAsync(string machine, string nonce, int windowSeconds, CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.members.spendNonce</c>: <see cref="MeshMembers.SpendNonce(string, string?, int)"/>, the one write that names another machine's row.</summary>
    Task<bool> SpendNonceAsync(string requestId, string machine, string nonce, int windowSeconds, CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.now</c>: the database's clock, UTC.</summary>
    Task<DateTime> NowAsync(CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.peers.read</c>: <see cref="MeshPeers.Read"/>, the peers being every machine but the caller.</summary>
    Task<MeshPeers.Snapshot> PeersAsync(CancellationToken cancel = default) => throw new NotSupportedException();
}

public sealed partial class SqlMeshStore
{
    private MeshMembers Rows => new(config, connectTimeoutSeconds);

    public Task MemberServeAsync(string requestId, string url, string? pin, CancellationToken cancel = default)
    {
        Rows.Serve(url, pin);
        return Task.CompletedTask;
    }

    public Task<string> MemberNonceAsync(string requestId, CancellationToken cancel = default) => Task.FromResult(Rows.NewJoinNonce());

    public Task<bool> NonceMatchesAsync(string machine, string nonce, int windowSeconds, CancellationToken cancel = default) =>
        Task.FromResult(Rows.NonceMatches(machine, nonce, TimeSpan.FromSeconds(windowSeconds)));

    public Task<bool> SpendNonceAsync(string requestId, string machine, string nonce, int windowSeconds, CancellationToken cancel = default) =>
        Task.FromResult(Rows.SpendNonce(machine, nonce, TimeSpan.FromSeconds(windowSeconds)));

    public Task<DateTime> NowAsync(CancellationToken cancel = default) => Task.FromResult(DateTime.SpecifyKind(Rows.DbNow(), DateTimeKind.Utc));

    /// <summary>Judged with <see cref="ClaimSettings"/>' stale window and orphan grace, as the claims themselves are.</summary>
    public Task<MeshPeers.Snapshot> PeersAsync(CancellationToken cancel = default) =>
        Task.FromResult(MeshPeers.ReadSql(config, Rows.List(), ClaimSettings.MeshPeerStaleSeconds, ClaimSettings.ClaimOrphanGraceMinutes, connectTimeoutSeconds));
}

public sealed partial class HubMeshStore
{
    public const string MembersServe = "store.members.serve", MembersNonce = "store.members.nonce", MembersNonceMatches = "store.members.nonceMatches",
        MembersSpendNonce = "store.members.spendNonce", Now = "store.now", PeersRead = "store.peers.read";

    public Task MemberServeAsync(string requestId, string url, string? pin, CancellationToken cancel = default) =>
        CallAsync(MembersServe, new JsonObject { ["requestId"] = requestId, ["url"] = url, ["pin"] = pin }, cancel);

    public async Task<string> MemberNonceAsync(string requestId, CancellationToken cancel = default) =>
        Read<string>(MembersNonce, await CallAsync(MembersNonce, new JsonObject { ["requestId"] = requestId }, cancel).ConfigureAwait(false), "nonce", inside: true);

    public Task<bool> NonceMatchesAsync(string machine, string nonce, int windowSeconds, CancellationToken cancel = default) =>
        OkAsync(MembersNonceMatches, new JsonObject { ["machine"] = machine, ["nonce"] = nonce, ["windowSec"] = windowSeconds }, cancel);

    public Task<bool> SpendNonceAsync(string requestId, string machine, string nonce, int windowSeconds, CancellationToken cancel = default) =>
        OkAsync(MembersSpendNonce, new JsonObject { ["requestId"] = requestId, ["machine"] = machine, ["nonce"] = nonce, ["windowSec"] = windowSeconds }, cancel);

    public async Task<DateTime> NowAsync(CancellationToken cancel = default) =>
        Read<DateTime>(Now, await CallAsync(Now, [], cancel).ConfigureAwait(false), "dbNow", inside: true);

    public async Task<MeshPeers.Snapshot> PeersAsync(CancellationToken cancel = default) =>
        Read<MeshPeers.Snapshot>(PeersRead, await CallAsync(PeersRead, [], cancel).ConfigureAwait(false), "peers") is { Peers: not null, Orphans: not null } snapshot
            ? snapshot : throw NoAnswer(PeersRead);
}
