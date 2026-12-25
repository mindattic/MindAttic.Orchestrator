using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh.Transport;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// A spoke's <see cref="IMeshStore"/> (M.ORCH-T5165, docs/contracts/HUB_STORE.md): each operation is a <c>store.*</c> rpc call to the
/// hub over this node's link, through <paramref name="call"/> (the method, its params, the cancel), bounded by the options'
/// <c>MeshHubCallTimeoutSeconds</c>. No link, a dropped channel or a timeout is <see cref="MeshStoreException.Unavailable"/>, the
/// hub-down path of decision 7; the hub's own error codes come through as it sent them.
/// </summary>
public sealed partial class HubMeshStore(Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>? call, MeshHubOptions options) : IMeshStore
{
    public const string MembersRead = "store.members.read", Heartbeat = "store.heartbeat";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The caller over <paramref name="manager"/>'s link to the hub, the roster member named by the options' hub machine
    /// that the roster doesn't refuse; null when there is no hub to name.</summary>
    public static Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>? Over(PeerConnectionManager manager, Func<RosterBody?> roster, MeshHubOptions options) =>
        options.HubMachine is not { } hub ? null : (method, args, cancel) =>
        {
            var body = roster();
            if (body?.Members.FirstOrDefault(m => string.Equals(m.Machine, hub, StringComparison.OrdinalIgnoreCase) && !body.Refuses(m.NodeId, DateTimeOffset.UtcNow)) is not { } member
                || manager.Link(member.NodeId) is not { } link)
                throw new MeshStoreException(MeshStoreException.Unavailable, $"no mesh link to the hub {hub}");
            return PeerRpc.CallAsync(manager.Channels, link, method, args, cancel);
        };

    public async Task<IReadOnlyList<MeshMembers.Member>> MembersAsync(string? machine = null, CancellationToken cancel = default) =>
        (await CallAsync(MembersRead, machine is null ? new JsonObject() : new JsonObject { ["machine"] = machine }, cancel).ConfigureAwait(false))
            .Deserialize<List<MeshMembers.Member>>(Json) ?? [];

    public Task HeartbeatAsync(string requestId, string? version, CancellationToken cancel = default)
    {
        var args = (JsonObject)JsonSerializer.SerializeToNode(MeshBeat.Here(version), Json)!;
        args["requestId"] = requestId;
        return CallAsync(Heartbeat, args, cancel);
    }

    /// <summary>One call to the hub: refused here with <see cref="MeshStoreException.TooLarge"/> when its params pass
    /// <c>MeshHubMaxRequestKb</c>, and answered within <c>MeshHubCallTimeoutSeconds</c> or <see cref="MeshStoreException.Unavailable"/>.</summary>
    public async Task<JsonNode?> CallAsync(string method, JsonObject args, CancellationToken cancel)
    {
        if (call is null) throw new MeshStoreException(MeshStoreException.Unavailable,
            options.HubMachine is { } hub ? $"this process has no mesh link to the hub {hub}" : "no hub named (the MeshHubMachine setting)");
        if (JsonSerializer.SerializeToUtf8Bytes(args).Length > options.MaxRequestKb * 1024)
            throw new MeshStoreException(MeshStoreException.TooLarge, $"{method}'s params pass MeshHubMaxRequestKb ({options.MaxRequestKb} KB)");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(options.CallTimeout);
        try { return await call(method, args, timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new MeshStoreException(MeshStoreException.Unavailable, $"the hub didn't answer {method} within {options.CallTimeoutSeconds} s");
        }
        catch (Exception e) when (e is IOException and not PeerRpcException or InvalidDataException)
        {
            throw new MeshStoreException(MeshStoreException.Unavailable, $"the hub couldn't be reached for {method}: {e.Message}");
        }
    }
}
