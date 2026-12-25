using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Mesh;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// The hub's <c>store.accounts.*</c>, <c>store.builds.*</c> and <c>store.burn.*</c> (M.ORCH-T5604, docs/contracts/HUB_STORE.md), over
/// the store opened as the caller: a write is always the caller's own rows, and every row is checked before the first is written.
/// Burn is read on the caller's mesh protocol, so the version-skew rule judges the spoke and not the hub.
/// </summary>
internal static class GatewayHubNodeRows
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IReadOnlyDictionary<string, HubStoreOp> Ops(Func<string, IMeshStore> store) => new Dictionary<string, HubStoreOp>
    {
        [HubMeshStore.AccountsPublish] = new(true, async (machine, args) =>
        {
            var rows = Rows<AccountRow>(args, r => r.Account is { Length: > 0 and <= 200 } && r.Email is not { Length: > 256 })
                .ConvertAll(r => r with { FiveHourResetUtc = Utc(r.FiveHourResetUtc), WeekResetUtc = Utc(r.WeekResetUtc), ReadUtc = Utc(r.ReadUtc) });
            var ok = await store(machine).AccountsPublishAsync(Id(args), rows).ConfigureAwait(false);
            return (new JsonObject { ["ok"] = ok }, ok ? rows.Count : 0);
        }),
        [HubMeshStore.AccountsRead] = new(false, async (machine, _) =>
        {
            var rows = await store(machine).AccountsAsync().ConfigureAwait(false);
            return (JsonSerializer.SerializeToNode(rows, Json), rows.Count);
        }),
        [HubMeshStore.BuildsReport] = new(true, async (machine, args) =>
        {
            var (app, commit, label) = (Required(args, "app", 128), Required(args, "commit", 64), GatewayHubStore.Text(args, "label", 64));
            if (args["dirty"] is not JsonValue d || !d.TryGetValue<bool>(out var dirty)) throw GatewayHubStore.Refused("dirty isn't true or false");
            DateTime? at;
            try { at = args["at"].Deserialize<DateTime?>(Json); }
            catch (JsonException) { throw GatewayHubStore.Refused("at isn't a time"); }
            var ok = await store(machine).BuildReportAsync(Id(args), app, commit, label, dirty, Utc(at)).ConfigureAwait(false);
            return (new JsonObject { ["ok"] = ok }, ok ? 1 : 0);
        }),
        [HubMeshStore.BuildsRead] = new(false, async (machine, _) =>
        {
            var rows = await store(machine).BuildsAsync().ConfigureAwait(false);
            return (JsonSerializer.SerializeToNode(rows, Json), rows.Count);
        }),
        [HubMeshStore.BurnPublishAndRead] = new(true, async (machine, args) =>
        {
            var protocol = Protocol(args);
            var rows = Rows<MeshBurn.Row>(args, r => r.Login is { Length: > 0 and <= 256 }).ConvertAll(r => r with
            {
                Machine = machine, FiveHourResetUtc = Utc(r.FiveHourResetUtc), WeekResetUtc = Utc(r.WeekResetUtc), ReadingUtc = Utc(r.ReadingUtc),
            });
            var snapshot = await store(machine).BurnPublishAndReadAsync(Id(args), rows, protocol).ConfigureAwait(false);
            return (JsonSerializer.SerializeToNode(snapshot, Json), rows.Count);
        }),
        [HubMeshStore.BurnRead] = new(false, async (machine, args) =>
        {
            var snapshot = await store(machine).BurnAsync(Protocol(args)).ConfigureAwait(false);
            return (JsonSerializer.SerializeToNode(snapshot, Json), snapshot.Rows.Count);
        }),
    };

    /// <summary>The call's <c>rows</c>, each one <paramref name="valid"/>; a refusal never repeats a value.</summary>
    private static List<T> Rows<T>(JsonObject args, Func<T, bool> valid) where T : class
    {
        if (args["rows"] is not JsonArray given) throw GatewayHubStore.Refused("rows isn't a list");
        var rows = new List<T>();
        for (var i = 0; i < given.Count; i++)
        {
            T? row;
            try { row = given[i].Deserialize<T>(Json); }
            catch (JsonException) { throw GatewayHubStore.Refused($"row {i} isn't as the contract has it"); }
            rows.Add(row is not null && valid(row) ? row : throw GatewayHubStore.Refused($"row {i}: a name is missing or too long"));
        }
        return rows;
    }

    /// <summary>A time given with an offset, which reads as this machine's local time, back in UTC.</summary>
    private static DateTime? Utc(DateTime? at) => at is { Kind: DateTimeKind.Local } local ? local.ToUniversalTime() : at;

    private static string Id(JsonObject args) => args["requestId"]!.GetValue<string>();

    private static int Protocol(JsonObject args) =>
        args["protocol"] is JsonValue v && v.TryGetValue<int>(out var protocol) ? protocol : throw GatewayHubStore.Refused("protocol isn't a number");

    private static string Required(JsonObject args, string name, int max) =>
        GatewayHubStore.Text(args, name, max) is { } text && !string.IsNullOrWhiteSpace(text) ? text : throw GatewayHubStore.Refused($"{name} is missing");
}
