using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// The hub's <c>store.members.*</c> writes and nonce checks, <c>store.now</c> and <c>store.peers.read</c> (M.ORCH-T5606,
/// docs/contracts/HUB_STORE.md), over the store opened as the caller. A gateway address and a nonce are written on the caller's own row;
/// spending a nonce names another machine's, whose owner trigger lets only the nonce be cleared.
/// </summary>
internal static class GatewayHubMembers
{
    private const int MachineMax = 128, NonceMax = 128, UrlMax = 256, PinMax = 64;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The operations over <paramref name="store"/>; the peers read, judged by the hub's own settings, over
    /// <paramref name="judged"/>.</summary>
    public static IReadOnlyDictionary<string, HubStoreOp> Ops(Func<string, IMeshStore> store, Func<string, IMeshStore> judged) => new Dictionary<string, HubStoreOp>
    {
        [HubMeshStore.MembersServe] = new(true, async (machine, args) =>
        {
            await store(machine).MemberServeAsync(Id(args), Required(args, "url", UrlMax), GatewayHubStore.Text(args, "pin", PinMax)).ConfigureAwait(false);
            return (new JsonObject(), 1);
        }),
        [HubMeshStore.MembersNonce] = new(true, async (machine, args) =>
            (new JsonObject { ["nonce"] = await store(machine).MemberNonceAsync(Id(args)).ConfigureAwait(false) }, 1)),
        [HubMeshStore.MembersNonceMatches] = new(false, async (machine, args) =>
            Ok(await store(machine).NonceMatchesAsync(Required(args, "machine", MachineMax), Required(args, "nonce", NonceMax), Window(args)).ConfigureAwait(false))),
        [HubMeshStore.MembersSpendNonce] = new(true, async (machine, args) =>
            Ok(await store(machine).SpendNonceAsync(Id(args), Required(args, "machine", MachineMax), Required(args, "nonce", NonceMax), Window(args)).ConfigureAwait(false)))
        {
            NamesAnother = true,
        },
        [HubMeshStore.Now] = new(false, async (machine, _) =>
            (new JsonObject { ["dbNow"] = await store(machine).NowAsync().ConfigureAwait(false) }, 1)),
        [HubMeshStore.PeersRead] = new(false, async (machine, _) =>
        {
            var snapshot = await judged(machine).PeersAsync().ConfigureAwait(false);
            return (JsonSerializer.SerializeToNode(snapshot, Json), snapshot.Peers.Count + snapshot.Orphans.Count);
        }),
    };

    private static (JsonNode? Result, int Rows) Ok(bool ok) => (new JsonObject { ["ok"] = ok }, ok ? 1 : 0);

    private static string Id(JsonObject args) => args["requestId"]!.GetValue<string>();

    private static int Window(JsonObject args) =>
        args["windowSec"] is JsonValue v && v.TryGetValue<int>(out var seconds) && seconds > 0 ? seconds : throw GatewayHubStore.Refused("windowSec isn't a number of seconds");

    private static string Required(JsonObject args, string name, int max) =>
        GatewayHubStore.Text(args, name, max) is { } text && !string.IsNullOrWhiteSpace(text) ? text : throw GatewayHubStore.Refused($"{name} is missing");
}
