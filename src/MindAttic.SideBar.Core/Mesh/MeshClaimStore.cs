using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>A claim as its node asks for it: the holder is always the node itself, and <see cref="Protocol"/> the mesh protocol its own
/// build speaks, so the hub's skew guard judges the asker and not itself.</summary>
public sealed record ClaimAsk(string Ticket, string? Repo = null, int? Cli = null, string? Session = null, string? Login = null, int Protocol = MeshClaims.Protocol);

/// <summary>Who holds a ticket (<see cref="Machine"/> null: released).</summary>
public sealed record ClaimHolder(string? Machine, int? Cli, long Generation, DateTime? Expires);

/// <summary>The restore epoch and when it was last bumped (0 and null: never).</summary>
public sealed record ClaimEpoch(long Epoch, DateTime? Changed);

public partial interface IMeshStore
{
    /// <summary>The claims and leases (M.ORCH-T5168).</summary>
    IMeshClaimStore Claims { get; }
}

/// <summary>
/// The claims and leases of <see cref="IMeshStore"/> (M.ORCH-T5168, docs/contracts/HUB_STORE.md "Claims and leases"), the
/// <c>dump_commit</c> lease among them as a claim on its key. Both stores run <see cref="MeshClaims"/> on the shared database's clock:
/// <see cref="SqlMeshStore"/> here, <see cref="HubMeshStore"/> on the hub. Every operation acts as this node. An unreachable database
/// throws <c>SqlException</c> or <c>InvalidOperationException</c>, an unreachable hub <see cref="MeshStoreException"/>: no claim is made then.
/// </summary>
public interface IMeshClaimStore
{
    /// <summary><c>store.claim</c>. <paramref name="requestId"/> is a GUID, reused on a retry so a claim that did land keeps its generation.</summary>
    Task<MeshClaims.Grant> ClaimAsync(string requestId, ClaimAsk ask, CancellationToken cancel = default);

    /// <summary><c>store.renew</c>: false when the lease was lost.</summary>
    Task<bool> RenewAsync(string requestId, string ticket, long generation, CancellationToken cancel = default);

    /// <summary><c>store.release</c>: false when this node no longer held it at that generation.</summary>
    Task<bool> ReleaseAsync(string requestId, string ticket, long generation, CancellationToken cancel = default);

    /// <summary><c>store.mayClose</c>: whether this node may close the ticket at <paramref name="generation"/>.</summary>
    Task<bool> MayCloseAsync(string ticket, long generation, CancellationToken cancel = default);

    /// <summary><c>store.closeRefusal</c>: what stands against <paramref name="session"/> closing the ticket. Ask through
    /// <see cref="MeshClaimStoreExtensions.CloseRefusalAsync"/>, which judges on this machine whether the holding CLI still runs.</summary>
    Task<MeshClaims.CloseCheck?> CloseCheckAsync(string ticket, string? session, CancellationToken cancel = default);

    /// <summary><c>store.claims.read</c> <c>heldHere</c>: the claims this node holds.</summary>
    Task<IReadOnlyList<MeshClaims.Held>> HeldHereAsync(int freshSeconds = 0, CancellationToken cancel = default);

    /// <summary><c>store.claims.read</c> <c>holder</c>: null when the mesh never claimed the ticket.</summary>
    Task<ClaimHolder?> HolderAsync(string ticket, CancellationToken cancel = default);

    /// <summary><c>store.claims.read</c> <c>epoch</c>.</summary>
    Task<ClaimEpoch> EpochAsync(CancellationToken cancel = default);

    /// <summary><c>store.claims.read</c> <c>newestProtocol</c>, never older than this build's.</summary>
    Task<int> NewestProtocolAsync(CancellationToken cancel = default);

    /// <summary><c>store.recovered</c>: the shared data is back after an outage; call it once this node's own claims are renewed.</summary>
    Task RecoveredAsync(string requestId, CancellationToken cancel = default);
}

public static class MeshClaimStoreExtensions
{
    /// <summary>Why <paramref name="session"/> on this machine may not close <paramref name="ticket"/>, or null. The hub can't see a
    /// spoke's processes, so whether a holding CLI here is gone (<paramref name="cliGone"/>) is judged in this process.</summary>
    public static async Task<string?> CloseRefusalAsync(this IMeshClaimStore store, string ticket, string? session,
        Func<int, DateTime?, bool>? cliGone = null, CancellationToken cancel = default) =>
        (await store.CloseCheckAsync(ticket, session, cancel).ConfigureAwait(false))?.RefusalHere(cliGone ?? MeshClaims.CliGoneHere);
}

public sealed partial class SqlMeshStore : IMeshClaimStore
{
    IMeshClaimStore IMeshStore.Claims => this;

    /// <summary>Where the lease, the orphan grace, the stale window and the claim retries come from.</summary>
    public OrchestratorSettings ClaimSettings { get; init; } = new();

    private MeshClaims Local(int protocol = MeshClaims.Protocol) => new(config, ClaimSettings.ClaimLeaseMinutes, ClaimSettings.ClaimOrphanGraceMinutes,
        connectTimeoutSeconds, ClaimSettings.MeshPeerStaleSeconds, ClaimSettings.MeshClaimRetries) { Speaks = protocol };

    public Task<MeshClaims.Grant> ClaimAsync(string requestId, ClaimAsk ask, CancellationToken cancel = default) =>
        Task.FromResult(Local(ask.Protocol).Claim(ask.Ticket, ask.Repo, ask.Cli, ask.Session, ask.Login, requestId));

    public Task<bool> RenewAsync(string requestId, string ticket, long generation, CancellationToken cancel = default) =>
        Task.FromResult(Local().Renew(ticket, generation));

    public Task<bool> ReleaseAsync(string requestId, string ticket, long generation, CancellationToken cancel = default) =>
        Task.FromResult(Local().Release(ticket, generation));

    public Task<bool> MayCloseAsync(string ticket, long generation, CancellationToken cancel = default) =>
        Task.FromResult(Local().MayClose(ticket, generation));

    public Task<MeshClaims.CloseCheck?> CloseCheckAsync(string ticket, string? session, CancellationToken cancel = default) =>
        Task.FromResult(Local().CheckClose(ticket, session));

    public Task<IReadOnlyList<MeshClaims.Held>> HeldHereAsync(int freshSeconds = 0, CancellationToken cancel = default) =>
        Task.FromResult(Local().HeldHere(freshSeconds));

    public Task<ClaimHolder?> HolderAsync(string ticket, CancellationToken cancel = default) =>
        Task.FromResult(Local().Holder(ticket) is { } h ? new ClaimHolder(h.Machine, h.Cli, h.Generation, h.Expires) : null);

    public Task<ClaimEpoch> EpochAsync(CancellationToken cancel = default)
    {
        var (epoch, changed) = Local().Epoch();
        return Task.FromResult(new ClaimEpoch(epoch, changed));
    }

    public Task<int> NewestProtocolAsync(CancellationToken cancel = default) => Task.FromResult(Local().NewestProtocol());

    public Task RecoveredAsync(string requestId, CancellationToken cancel = default)
    {
        Local().MarkRecovered();
        return Task.CompletedTask;
    }
}

public sealed partial class HubMeshStore : IMeshClaimStore
{
    IMeshClaimStore IMeshStore.Claims => this;

    public const string Claim = "store.claim", Renew = "store.renew", Release = "store.release", MayClose = "store.mayClose",
        CloseRefusal = "store.closeRefusal", ClaimsRead = "store.claims.read", Recovered = "store.recovered";

    /// <summary>How often a claim whose answer was lost is sent again, under its one request id (<c>MeshClaimRetries</c>).</summary>
    public int ClaimRetries { get; init; }

    public async Task<MeshClaims.Grant> ClaimAsync(string requestId, ClaimAsk ask, CancellationToken cancel = default)
    {
        for (var attempt = 0; ; attempt++)
        {
            var args = (JsonObject)JsonSerializer.SerializeToNode(ask, Json)!;
            args["requestId"] = requestId;
            try
            {
                var answer = await CallAsync(Claim, args, cancel).ConfigureAwait(false);
                return Read<MeshClaims.Grant>(Claim, answer, "granted");
            }
            catch (MeshStoreException e) when (e.Reason == MeshStoreException.Unavailable && call is not null && attempt < ClaimRetries) { }
        }
    }

    public Task<bool> RenewAsync(string requestId, string ticket, long generation, CancellationToken cancel = default) =>
        OkAsync(Renew, new() { ["requestId"] = requestId, ["ticket"] = ticket, ["generation"] = generation }, cancel);

    public Task<bool> ReleaseAsync(string requestId, string ticket, long generation, CancellationToken cancel = default) =>
        OkAsync(Release, new() { ["requestId"] = requestId, ["ticket"] = ticket, ["generation"] = generation }, cancel);

    public Task<bool> MayCloseAsync(string ticket, long generation, CancellationToken cancel = default) =>
        OkAsync(MayClose, new() { ["ticket"] = ticket, ["generation"] = generation }, cancel);

    public async Task<MeshClaims.CloseCheck?> CloseCheckAsync(string ticket, string? session, CancellationToken cancel = default)
    {
        var answer = await CallAsync(CloseRefusal, new() { ["ticket"] = ticket, ["session"] = session }, cancel).ConfigureAwait(false);
        var check = Read<MeshClaims.CloseCheck>(CloseRefusal, answer, "refusal");
        return check.Refusal is null ? null : check;
    }

    public async Task<IReadOnlyList<MeshClaims.Held>> HeldHereAsync(int freshSeconds = 0, CancellationToken cancel = default) =>
        Read<List<MeshClaims.Held>>(ClaimsRead, await ReadAsync(new() { ["what"] = "heldHere", ["freshSec"] = freshSeconds }, cancel).ConfigureAwait(false), "held", inside: true);

    public async Task<ClaimHolder?> HolderAsync(string ticket, CancellationToken cancel = default)
    {
        var answer = await ReadAsync(new() { ["what"] = "holder", ["ticket"] = ticket }, cancel).ConfigureAwait(false);
        return answer is JsonObject o && o.ContainsKey("holder") && o["holder"] is null ? null : Read<ClaimHolder>(ClaimsRead, answer, "holder", inside: true);
    }

    public async Task<ClaimEpoch> EpochAsync(CancellationToken cancel = default) =>
        Read<ClaimEpoch>(ClaimsRead, await ReadAsync(new() { ["what"] = "epoch" }, cancel).ConfigureAwait(false), "epoch");

    public async Task<int> NewestProtocolAsync(CancellationToken cancel = default) => Math.Max(MeshClaims.Protocol,
        Read<int>(ClaimsRead, await ReadAsync(new() { ["what"] = "newestProtocol" }, cancel).ConfigureAwait(false), "protocol", inside: true));

    public Task RecoveredAsync(string requestId, CancellationToken cancel = default) =>
        CallAsync(Recovered, new() { ["requestId"] = requestId }, cancel);

    private Task<JsonNode?> ReadAsync(JsonObject args, CancellationToken cancel) => CallAsync(ClaimsRead, args, cancel);

    private async Task<bool> OkAsync(string method, JsonObject args, CancellationToken cancel) =>
        Read<bool>(method, await CallAsync(method, args, cancel).ConfigureAwait(false), "ok", inside: true);

    /// <summary>The answer, or its <paramref name="field"/> when <paramref name="inside"/>. One without that field, or that can't be
    /// read, is unavailable: a claim, a renewal or a close never goes ahead on an answer that doesn't say so.</summary>
    private static T Read<T>(string method, JsonNode? answer, string field, bool inside = false)
    {
        try
        {
            if (answer is JsonObject o && o.ContainsKey(field) && (inside ? o[field] : o).Deserialize<T>(Json) is { } value) return value;
        }
        catch (JsonException) { }
        throw new MeshStoreException(MeshStoreException.Unavailable, $"the hub's answer to {method} can't be read");
    }
}
