using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Mesh;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// The hub's <c>store.accounts.*</c>, <c>store.builds.*</c>, <c>store.burn.*</c> (M.ORCH-T5604), <c>store.logins.*</c>,
/// <c>store.agents.*</c>, <c>store.resources.*</c> and <c>store.stats.*</c> (M.ORCH-T5605, docs/contracts/HUB_STORE.md), over the store opened as the caller: a write is always the caller's own rows, and every row is checked before the first is written.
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
        [HubMeshStore.LoginsPublish] = new(true, async (machine, args) =>
        {
            var rows = Rows<MeshLogins.Local>(args, r => r.Login is { Length: > 0 and <= 256 });
            if (args["rosterSeconds"] is not JsonValue v || !v.TryGetValue<int>(out var rosterSeconds) || rosterSeconds < 0)
                throw GatewayHubStore.Refused("rosterSeconds isn't a number of seconds");
            await store(machine).LoginsPublishAsync(Id(args), rows, rosterSeconds).ConfigureAwait(false);
            return (new JsonObject(), rows.Count);
        }),
        [HubMeshStore.LoginsUsage] = new(true, async (machine, args) =>
        {
            var rows = Rows<MeshLogins.LocalUsage>(args, r => r.Login is { Length: > 0 and <= 256 })
                .ConvertAll(r => r with { WeeklyResetsUtc = Utc(r.WeeklyResetsUtc), FiveHourResetsUtc = Utc(r.FiveHourResetsUtc) });
            var ok = await store(machine).LoginsUsageAsync(Id(args), rows).ConfigureAwait(false);
            return (new JsonObject { ["ok"] = ok }, ok ? rows.Count : 0);
        }),
        [HubMeshStore.LoginsRead] = new(false, async (machine, _) =>
        {
            var rows = await store(machine).LoginsAsync().ConfigureAwait(false);
            return (JsonSerializer.SerializeToNode(rows, Json), rows.Count);
        }),
        [HubMeshStore.AgentsPublish] = new(true, async (machine, args) =>
        {
            var upsert = Rows<MeshAgents.Local>(args, r => r.SessionId is { Length: > 0 and <= 128 } && r.AgentId is not { Length: > 64 }
                    && r.Product is not { Length: > 32 } && r.Folder is not { Length: > 260 } && r.Login is not { Length: > 256 }, "upsert")
                .ConvertAll(r => r with { StartedUtc = Utc(r.StartedUtc) });
            var delete = Rows<string>(args, s => s.Length is > 0 and <= 128, "delete");
            var sessions = await store(machine).AgentsPublishAsync(Id(args), upsert, delete).ConfigureAwait(false);
            return (new JsonObject { ["sessions"] = JsonSerializer.SerializeToNode(sessions, Json) }, sessions is null ? 0 : upsert.Count + delete.Count);
        }),
        [HubMeshStore.AgentsRead] = new(false, async (machine, args) =>
        {
            var by = Required(args, "by", 16);
            if (by is not (MeshAgents.ByAll or MeshAgents.ByAgentId or MeshAgents.ByFolderName or MeshAgents.BySessionId))
                throw GatewayHubStore.Refused("by isn't all, agent, folder or session");
            var key = by == MeshAgents.ByAll ? null : Required(args, "key", 260);
            var rows = await store(machine).AgentsAsync(by, key, GatewayHubStore.Text(args, "machine", 128)).ConfigureAwait(false);
            return (JsonSerializer.SerializeToNode(rows, Json), rows.Count);
        }),
        [HubMeshStore.ResourcesPublish] = new(true, async (machine, args) =>
        {
            MeshResources.Reading? reading;
            try { reading = args["reading"].Deserialize<MeshResources.Reading>(Json); }
            catch (JsonException) { throw GatewayHubStore.Refused("reading isn't as the contract has it"); }
            if (reading is not { Volumes: not null } || reading.Volumes.Any(v => v is not { Letter: not null, Id: not null, Aliases: not null }))
                throw GatewayHubStore.Refused("reading or one of its volumes is missing");
            var ok = await store(machine).ResourcesPublishAsync(Id(args), reading).ConfigureAwait(false);
            return (new JsonObject { ["ok"] = ok }, ok ? 1 : 0);
        }),
        [HubMeshStore.ResourcesRead] = new(false, async (machine, _) =>
        {
            var rows = await store(machine).ResourcesAsync().ConfigureAwait(false);
            return (JsonSerializer.SerializeToNode(rows, Json), rows.Count);
        }),
        [HubMeshStore.StatsPublish] = new(true, async (machine, args) =>
        {
            var drives = Rows<MeshStats.Drive>(args, d => d.Letter is { Length: > 0 }, "drives");
            var ok = await store(machine).StatsPublishAsync(Id(args), drives, Bytes(args, "ramUsed"), Bytes(args, "ramTotal")).ConfigureAwait(false);
            return (new JsonObject { ["ok"] = ok }, ok ? 1 : 0);
        }),
        [HubMeshStore.StatsRead] = new(false, async (machine, _) =>
        {
            var rows = await store(machine).StatsAsync().ConfigureAwait(false);
            return (JsonSerializer.SerializeToNode(rows, Json), rows.Count);
        }),
    };

    /// <summary>The call's list <paramref name="name"/>, each one <paramref name="valid"/>; a refusal never repeats a value.</summary>
    private static List<T> Rows<T>(JsonObject args, Func<T, bool> valid, string name = "rows") where T : class
    {
        if (args[name] is not JsonArray given) throw GatewayHubStore.Refused($"{name} isn't a list");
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

    private static long Bytes(JsonObject args, string name) =>
        args[name] is JsonValue v && v.TryGetValue<long>(out var bytes) ? bytes : throw GatewayHubStore.Refused($"{name} isn't a number");

    private static string Required(JsonObject args, string name, int max) =>
        GatewayHubStore.Text(args, name, max) is { } text && !string.IsNullOrWhiteSpace(text) ? text : throw GatewayHubStore.Refused($"{name} is missing");
}
