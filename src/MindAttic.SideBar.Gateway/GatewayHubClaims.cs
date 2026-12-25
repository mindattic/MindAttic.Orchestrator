using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// The claims and leases the hub serves (M.ORCH-T5168, docs/contracts/HUB_STORE.md "Claims and leases"), each run by the caller's own
/// <see cref="IMeshClaimStore"/>: the holder is the link's roster machine, never anything the params say. The lease and the grace are
/// the hub's settings, the clock its database's.
/// </summary>
internal static class GatewayHubClaims
{
    // The columns' own lengths.
    private const int TicketMax = 64, RepoMax = 256, SessionMax = 128, LoginMax = 256;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The operations, over the store <paramref name="storeFor"/> gives for a caller's machine.</summary>
    public static IEnumerable<KeyValuePair<string, HubStoreOp>> Ops(Func<string, IMeshClaimStore> storeFor)
    {
        yield return new(HubMeshStore.Claim, new(true, async (machine, args) =>
        {
            var ask = new ClaimAsk(Ticket(args), GatewayHubStore.Text(args, "repo", RepoMax), (int?)Number(args, "cli", int.MinValue, int.MaxValue),
                GatewayHubStore.Text(args, "session", SessionMax), GatewayHubStore.Text(args, "login", LoginMax),
                (int)Needed(args, "protocol", 0, int.MaxValue));
            var grant = await storeFor(machine).ClaimAsync(RequestId(args), ask).ConfigureAwait(false);
            return (JsonSerializer.SerializeToNode(grant, Json), grant.Granted ? 1 : 0);
        }));
        yield return new(HubMeshStore.Renew, new(true, async (machine, args) =>
            Ok(await storeFor(machine).RenewAsync(RequestId(args), Ticket(args), Generation(args)).ConfigureAwait(false))));
        yield return new(HubMeshStore.Release, new(true, async (machine, args) =>
            Ok(await storeFor(machine).ReleaseAsync(RequestId(args), Ticket(args), Generation(args)).ConfigureAwait(false))));
        yield return new(HubMeshStore.Recovered, new(true, async (machine, args) =>
        {
            await storeFor(machine).RecoveredAsync(RequestId(args)).ConfigureAwait(false);
            return (new JsonObject(), 1);
        }));
        yield return new(HubMeshStore.MayClose, new(false, async (machine, args) =>
            Ok(await storeFor(machine).MayCloseAsync(Ticket(args), Generation(args)).ConfigureAwait(false))));
        yield return new(HubMeshStore.CloseRefusal, new(false, async (machine, args) =>
        {
            var check = await storeFor(machine).CloseCheckAsync(Ticket(args), GatewayHubStore.Text(args, "session", SessionMax)).ConfigureAwait(false);
            return (check is null ? new JsonObject { ["refusal"] = null } : JsonSerializer.SerializeToNode(check, Json), 1);
        }));
        yield return new(HubMeshStore.ClaimsRead, new(false, async (machine, args) =>
        {
            var store = storeFor(machine);
            switch (GatewayHubStore.Text(args, "what", 32))
            {
                case "epoch":
                    return (JsonSerializer.SerializeToNode(await store.EpochAsync().ConfigureAwait(false), Json), 1);
                case "heldHere":
                    var held = await store.HeldHereAsync((int)(Number(args, "freshSec", 0, int.MaxValue) ?? 0)).ConfigureAwait(false);
                    return (new JsonObject { ["held"] = JsonSerializer.SerializeToNode(held, Json) }, held.Count);
                case "holder":
                    return (new JsonObject { ["holder"] = JsonSerializer.SerializeToNode(await store.HolderAsync(Ticket(args)).ConfigureAwait(false), Json) }, 1);
                case "newestProtocol":
                    return (new JsonObject { ["protocol"] = await store.NewestProtocolAsync().ConfigureAwait(false) }, 1);
                default:
                    throw GatewayHubStore.Refused("what isn't epoch, heldHere, holder or newestProtocol");
            }
        }));
    }

    private static (JsonNode? Result, int Rows) Ok(bool ok) => (new JsonObject { ["ok"] = ok }, ok ? 1 : 0);

    /// <summary>The request id as <c>mesh_claims.request_id</c> keeps it; <see cref="GatewayHubStore"/> has checked it is a GUID.</summary>
    private static string RequestId(JsonObject args) => Guid.Parse(GatewayHubStore.Text(args, "requestId", 64)!).ToString("N");

    private static string Ticket(JsonObject args) =>
        GatewayHubStore.Text(args, "ticket", TicketMax) is { } t && !string.IsNullOrWhiteSpace(t) ? t : throw GatewayHubStore.Refused("no ticket given");

    private static long Generation(JsonObject args) => Needed(args, "generation", 0, long.MaxValue);

    private static long Needed(JsonObject args, string name, long min, long max) => Number(args, name, min, max) ?? throw GatewayHubStore.Refused($"no {name} given");

    private static long? Number(JsonObject args, string name, long min, long max)
    {
        if (args[name] is not { } value) return null;
        // A param read off the wire is a JsonElement and one made in this process its own type; both read as a long through their text.
        return value is JsonValue && value.GetValueKind() == JsonValueKind.Number && long.TryParse(value.ToJsonString(), out var n) && n >= min && n <= max
            ? n : throw GatewayHubStore.Refused($"{name} isn't a number in range");
    }
}
