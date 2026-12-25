using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// The hub's <c>store.databases.read</c> and <c>store.databases.upsert</c> (M.ORCH-T5645, docs/contracts/HUB_STORE.md), over the
/// store opened as the caller: whose rows a node may write is the <c>mesh_databases</c> owner trigger's to say.
/// </summary>
internal static class GatewayHubDatabases
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IReadOnlyDictionary<string, HubStoreOp> Ops(Func<string, IMeshStore> store) => new Dictionary<string, HubStoreOp>
    {
        [HubMeshStore.DatabasesRead] = new(false, async (machine, args) =>
        {
            var requireSchema = args["requireSchema"] is JsonValue v && v.TryGetValue<bool>(out var yes) && yes;
            var rows = await store(machine).DatabasesAsync(requireSchema).ConfigureAwait(false);
            return (JsonSerializer.SerializeToNode(rows, Json), rows.Count);
        }),
        [HubMeshStore.DatabasesUpsert] = new(true, async (machine, args) =>
        {
            var (name, db, kind) = (Required(args, "name", 128), Required(args, "db", 128), Required(args, "kind", 32));
            var host = args["host"] is null ? null : Required(args, "host", 128);
            await store(machine).DatabaseUpsertAsync(args["requestId"]!.GetValue<string>(), name, db, kind, host).ConfigureAwait(false);
            return (new JsonObject(), 1);
        }),
    };

    private static string Required(JsonObject args, string name, int max)
    {
        if (args[name] is not JsonValue v || !v.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text)) throw Refused($"{name} isn't text");
        return text.Length <= max ? text : throw Refused($"{name} is over {max} characters");
    }

    private static MeshStoreException Refused(string why) => new(MeshStoreException.Refused, why);
}
