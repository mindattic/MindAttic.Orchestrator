using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// The hub's <c>store.org.snapshot</c> (M.ORCH-T5650, docs/contracts/HUB_STORE.md): the shared organization tables, whole, for any
/// member. An answer over <c>MeshHubMaxRequestKb</c> is refused as <c>too-large</c>, never cut short. And its <c>store.org.write</c>
/// (M.ORCH-T5651): one change to them (<see cref="MeshOrgWrites"/>), for the owner's own nodes only, so a kept node, or one the roster
/// can't say, is refused before any SQL.
/// </summary>
internal static class GatewayHubOrg
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IReadOnlyDictionary<string, HubStoreOp> Ops(Func<string, IMeshStore> store, MeshHubOptions options) => new Dictionary<string, HubStoreOp>
    {
        [HubMeshStore.OrgSnapshot] = new(false, async (machine, _) =>
        {
            var snapshot = await store(machine).OrgSnapshotAsync().ConfigureAwait(false);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, Json);
            if (bytes.Length > options.MaxRequestKb * 1024)
                throw new MeshStoreException(MeshStoreException.TooLarge, $"the organization tables pass the hub's MeshHubMaxRequestKb ({options.MaxRequestKb} KB)");
            return (JsonNode.Parse(bytes), snapshot.Count);
        }),
    };

    /// <summary><paramref name="write"/> runs a verb on a row as a machine; <paramref name="roster"/> says whether the machine is kept.</summary>
    public static IReadOnlyDictionary<string, HubStoreOp> WriteOps(Func<RosterBody?>? roster, Func<string, string, JsonObject, MeshOrgWrites.Written> write) => new Dictionary<string, HubStoreOp>
    {
        // Durable: an agent added again by a retry would be a second one.
        [HubMeshStore.OrgWrite] = new(true, (machine, args) =>
        {
            if (GatewayHubTicketScope.Keepers(roster?.Invoke(), machine) is not { } keepers)
                throw new MeshStoreException(MeshStoreException.Unavailable, "the hub can't tell whether this node is the owner's own");
            if (keepers.Count > 0) throw GatewayHubStore.Refused("a kept node can't change the organization");
            var verb = GatewayHubStore.Text(args, "verb", 64) ?? throw GatewayHubStore.Refused("no verb");
            var row = args["row"] as JsonObject ?? throw GatewayHubStore.Refused("row isn't an object");
            var written = write(machine, verb, row);
            return Task.FromResult<(JsonNode?, int)>((new JsonObject { ["ok"] = true, ["changed"] = written.Changed, ["row"] = written.Row }, written.Changed ? 1 : 0));
        }) { Durable = true },
    };
}
