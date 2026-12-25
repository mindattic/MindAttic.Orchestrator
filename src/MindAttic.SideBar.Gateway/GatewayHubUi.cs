using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// The hub's <c>store.schema</c>, <c>store.ui.flush</c> and <c>store.ui.since</c> (M.ORCH-T5171, docs/contracts/HUB_STORE.md), over the
/// store opened as the caller. Any member may set any shared UI field; who set it is the caller's machine, stamped by the
/// database. Every edit is checked before the first is written, and a refusal never repeats a value.
/// </summary>
internal static class GatewayHubUi
{
    /// <summary>What an answer keeps free of rows for its envelope.</summary>
    private const int EnvelopeBytes = 1024;

    public static IReadOnlyDictionary<string, HubStoreOp> Ops(Func<string, IMeshStore> store, MeshHubOptions options) => new Dictionary<string, HubStoreOp>
    {
        [HubMeshStore.SchemaRead] = new(false, async (machine, _) =>
            (new JsonObject { ["version"] = await store(machine).SchemaVersionAsync().ConfigureAwait(false), ["current"] = MeshSchema.Version }, 1)),
        [HubMeshStore.UiFlush] = new(true, async (machine, args) =>
        {
            var edits = Edits(machine, args);
            var results = await store(machine).UiFlushAsync(args["requestId"]!.GetValue<string>(), edits).ConfigureAwait(false);
            return (JsonSerializer.SerializeToNode(results, MeshUiPage.Json), results.Count);
        }),
        [HubMeshStore.UiSince] = new(false, async (machine, args) =>
        {
            if (args["epochOnly"] is JsonValue only && only.TryGetValue<bool>(out var yes) && yes)
                return (new JsonObject { ["epoch"] = await store(machine).UiEpochAsync().ConfigureAwait(false) }, 0);
            var batch = await store(machine).UiSinceAsync(Number(args, "epoch"), Number(args, "rev")).ConfigureAwait(false);
            var page = MeshUiPage.Of(batch, options.MaxBatchRows, options.MaxRequestKb * 1024 - EnvelopeBytes);
            return (JsonSerializer.SerializeToNode(page, MeshUiPage.Json), page.Rows.Count);
        }),
    };

    private static List<MeshUiState.Edit> Edits(string machine, JsonObject args)
    {
        if (args["rows"] is not JsonArray rows) throw Refused("rows isn't a list");
        var edits = new List<MeshUiState.Edit>();
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i] is not JsonObject row) throw Refused($"row {i} isn't an object");
            if (row["machine"] is { } named && !(named is JsonValue v && v.TryGetValue<string>(out var name) && string.Equals(name, machine, StringComparison.OrdinalIgnoreCase)))
                throw Refused($"row {i}: a node writes only as itself");
            MeshUiState.Edit? edit;
            try { edit = row.Deserialize<MeshUiState.Edit>(MeshUiPage.Json); }
            catch (JsonException) { throw Refused($"row {i} isn't a UI edit"); }
            if (edit is not { Key.Length: > 0 and <= 400 } || !MeshUiKeys.IsShared(edit.Key)) throw Refused($"row {i}: not a shared UI key");
            if (edit.OpId == Guid.Empty) throw Refused($"row {i}: opId isn't a GUID");
            if (edit.Mode is not (MeshUiState.Edit.Lww or MeshUiState.Edit.IfUnchanged)) throw Refused($"row {i}: mode is lww or ifUnchanged");
            if (edit.By is { Length: > 128 }) throw Refused($"row {i}: by is over 128 characters");
            edits.Add(edit);
        }
        return edits;
    }

    private static long Number(JsonObject args, string name) =>
        args[name] is JsonValue v && v.TryGetValue<long>(out var number) ? number : throw Refused($"{name} isn't a number");

    private static MeshStoreException Refused(string why) => new(MeshStoreException.Refused, why);
}
