using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// The hub's <c>store.org.snapshot</c> (M.ORCH-T5650, docs/contracts/HUB_STORE.md): the shared organization tables, whole, for any
/// member. An answer over <c>MeshHubMaxRequestKb</c> is refused as <c>too-large</c>, never cut short.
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
}
