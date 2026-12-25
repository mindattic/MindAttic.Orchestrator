using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Budget;

namespace MindAttic.SideBar.Mesh;

/// <summary>Each node's own accounts, builds, burn (M.ORCH-T5604), logins, agents, resources and stats rows (M.ORCH-T5605) on the seam
/// (docs/contracts/HUB_STORE.md): callers reach them through <see cref="MeshAccounts"/>, <see cref="MeshBuilds"/>, <see cref="MeshBurn"/>,
/// <see cref="MeshLogins"/>, <see cref="MeshAgents"/>, <see cref="MeshResources"/> and <see cref="MeshStats"/>, which on a spoke ask the
/// hub. A publish writes only the caller's rows. A store that doesn't serve them throws, so a fake names only what it answers.</summary>
public partial interface IMeshStore
{
    /// <summary><c>store.accounts.publish</c>: <see cref="MeshAccounts.Publish"/>.</summary>
    Task<bool> AccountsPublishAsync(string requestId, IReadOnlyList<AccountRow> rows, CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.accounts.read</c>: <see cref="MeshAccounts.Read"/>.</summary>
    Task<IReadOnlyList<MeshAccounts.Row>> AccountsAsync(CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.builds.report</c>: <see cref="MeshBuilds.Report"/>.</summary>
    Task<bool> BuildReportAsync(string requestId, string app, string commit, string? label, bool dirty, DateTime? publishedAt, CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.builds.read</c>: <see cref="MeshBuilds.List"/>.</summary>
    Task<IReadOnlyList<MeshBuilds.Row>> BuildsAsync(CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.burn.publishAndRead</c>: <see cref="MeshBurn.PublishAndRead"/>, the rows read being those of the machines on
    /// <paramref name="protocol"/>, the caller's own mesh protocol.</summary>
    Task<MeshBurn.Snapshot> BurnPublishAndReadAsync(string requestId, IReadOnlyList<MeshBurn.Row> rows, int protocol, CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.burn.read</c>: <see cref="MeshBurn.Read()"/>, as <see cref="BurnPublishAndReadAsync"/> reads it.</summary>
    Task<MeshBurn.Snapshot> BurnAsync(int protocol, CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.logins.publish</c>: <see cref="MeshLogins.Publish"/>.</summary>
    Task LoginsPublishAsync(string requestId, IReadOnlyList<MeshLogins.Local> rows, int rosterSeconds, CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.logins.usage</c>: <see cref="MeshLogins.PublishUsage"/>.</summary>
    Task<bool> LoginsUsageAsync(string requestId, IReadOnlyList<MeshLogins.LocalUsage> rows, CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.logins.read</c>: <see cref="MeshLogins.Read"/>.</summary>
    Task<IReadOnlyList<MeshLogins.Row>> LoginsAsync(CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.agents.publish</c>: <see cref="MeshAgents.Publish"/>, null while the hub's schema has no <c>mesh_agents</c>.</summary>
    Task<IReadOnlyList<string>?> AgentsPublishAsync(string requestId, IReadOnlyList<MeshAgents.Local> upsert, IReadOnlyList<string> delete, CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.agents.read</c>: the rows <paramref name="by"/> (<see cref="MeshAgents.ByAll"/> and the others)
    /// <paramref name="key"/>, of <paramref name="machine"/> alone when given with all or folder.</summary>
    Task<IReadOnlyList<MeshAgents.Row>> AgentsAsync(string by, string? key = null, string? machine = null, CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.resources.publish</c>: <see cref="MeshResources.Publish"/>.</summary>
    Task<bool> ResourcesPublishAsync(string requestId, MeshResources.Reading reading, CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.resources.read</c>: <see cref="MeshResources.Read"/>.</summary>
    Task<IReadOnlyList<MeshResources.Row>> ResourcesAsync(CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.stats.publish</c>: <see cref="MeshStats.Publish"/>.</summary>
    Task<bool> StatsPublishAsync(string requestId, IReadOnlyList<MeshStats.Drive> drives, long ramUsed, long ramTotal, CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.stats.read</c>: <see cref="MeshStats.Read"/>.</summary>
    Task<IReadOnlyList<MeshStats.Row>> StatsAsync(CancellationToken cancel = default) => throw new NotSupportedException();
}

public sealed partial class SqlMeshStore
{
    public Task<bool> AccountsPublishAsync(string requestId, IReadOnlyList<AccountRow> rows, CancellationToken cancel = default) =>
        Task.FromResult(new MeshAccounts(config, connectTimeoutSeconds).Publish(rows));

    public Task<IReadOnlyList<MeshAccounts.Row>> AccountsAsync(CancellationToken cancel = default) =>
        Task.FromResult(new MeshAccounts(config, connectTimeoutSeconds).Read());

    public Task<bool> BuildReportAsync(string requestId, string app, string commit, string? label, bool dirty, DateTime? publishedAt, CancellationToken cancel = default) =>
        Task.FromResult(new MeshBuilds(config, connectTimeoutSeconds).Report(app, commit, label, dirty, publishedAt));

    public Task<IReadOnlyList<MeshBuilds.Row>> BuildsAsync(CancellationToken cancel = default) =>
        Task.FromResult(new MeshBuilds(config, connectTimeoutSeconds).List());

    public Task<MeshBurn.Snapshot> BurnPublishAndReadAsync(string requestId, IReadOnlyList<MeshBurn.Row> rows, int protocol, CancellationToken cancel = default) =>
        Task.FromResult(new MeshBurn(config, connectTimeoutSeconds) { Protocol = protocol }.PublishAndRead(rows));

    public Task<MeshBurn.Snapshot> BurnAsync(int protocol, CancellationToken cancel = default) =>
        Task.FromResult(new MeshBurn(config, connectTimeoutSeconds) { Protocol = protocol }.Read());

    public Task LoginsPublishAsync(string requestId, IReadOnlyList<MeshLogins.Local> rows, int rosterSeconds, CancellationToken cancel = default)
    {
        new MeshLogins(config, connectTimeoutSeconds).Publish(rows, rosterSeconds);
        return Task.CompletedTask;
    }

    public Task<bool> LoginsUsageAsync(string requestId, IReadOnlyList<MeshLogins.LocalUsage> rows, CancellationToken cancel = default) =>
        Task.FromResult(new MeshLogins(config, connectTimeoutSeconds).PublishUsage(rows));

    public Task<IReadOnlyList<MeshLogins.Row>> LoginsAsync(CancellationToken cancel = default) =>
        Task.FromResult(new MeshLogins(config, connectTimeoutSeconds).Read());

    public Task<IReadOnlyList<string>?> AgentsPublishAsync(string requestId, IReadOnlyList<MeshAgents.Local> upsert, IReadOnlyList<string> delete, CancellationToken cancel = default) =>
        Task.FromResult(new MeshAgents(config, connectTimeoutSeconds).Publish(upsert, delete));

    public Task<IReadOnlyList<MeshAgents.Row>> AgentsAsync(string by, string? key = null, string? machine = null, CancellationToken cancel = default)
    {
        var agents = new MeshAgents(config, connectTimeoutSeconds);
        return Task.FromResult<IReadOnlyList<MeshAgents.Row>>(by switch
        {
            MeshAgents.ByAll => agents.List(machine),
            MeshAgents.ByAgentId => agents.ByAgent(key ?? ""),
            MeshAgents.ByFolderName => agents.ByFolder(key ?? "", machine),
            MeshAgents.BySessionId => agents.BySession(key ?? "") is { } row ? [row] : [],
            _ => throw new ArgumentException($"no agents read by {by}", nameof(by)),
        });
    }

    public Task<bool> ResourcesPublishAsync(string requestId, MeshResources.Reading reading, CancellationToken cancel = default) =>
        Task.FromResult(new MeshResources(config, connectTimeoutSeconds).Publish(reading));

    public Task<IReadOnlyList<MeshResources.Row>> ResourcesAsync(CancellationToken cancel = default) =>
        Task.FromResult(new MeshResources(config, connectTimeoutSeconds).Read());

    public Task<bool> StatsPublishAsync(string requestId, IReadOnlyList<MeshStats.Drive> drives, long ramUsed, long ramTotal, CancellationToken cancel = default) =>
        Task.FromResult(new MeshStats(config, connectTimeoutSeconds).Publish(drives, ramUsed, ramTotal));

    public Task<IReadOnlyList<MeshStats.Row>> StatsAsync(CancellationToken cancel = default) =>
        Task.FromResult(new MeshStats(config, connectTimeoutSeconds).Read());
}

public sealed partial class HubMeshStore
{
    public const string AccountsPublish = "store.accounts.publish", AccountsRead = "store.accounts.read", BuildsReport = "store.builds.report",
        BuildsRead = "store.builds.read", BurnPublishAndRead = "store.burn.publishAndRead", BurnRead = "store.burn.read",
        LoginsPublish = "store.logins.publish", LoginsUsage = "store.logins.usage", LoginsRead = "store.logins.read",
        AgentsPublish = "store.agents.publish", AgentsRead = "store.agents.read", ResourcesPublish = "store.resources.publish",
        ResourcesRead = "store.resources.read", StatsPublish = "store.stats.publish", StatsRead = "store.stats.read";

    public async Task<bool> AccountsPublishAsync(string requestId, IReadOnlyList<AccountRow> rows, CancellationToken cancel = default) =>
        Ok(AccountsPublish, await CallAsync(AccountsPublish, new JsonObject { ["requestId"] = requestId, ["rows"] = JsonSerializer.SerializeToNode(rows, Json) }, cancel).ConfigureAwait(false));

    public async Task<IReadOnlyList<MeshAccounts.Row>> AccountsAsync(CancellationToken cancel = default) =>
        (await CallAsync(AccountsRead, [], cancel).ConfigureAwait(false)).Deserialize<List<MeshAccounts.Row>>(Json) ?? throw NoAnswer(AccountsRead);

    public async Task<bool> BuildReportAsync(string requestId, string app, string commit, string? label, bool dirty, DateTime? publishedAt, CancellationToken cancel = default) =>
        Ok(BuildsReport, await CallAsync(BuildsReport, new JsonObject
        {
            ["requestId"] = requestId, ["app"] = app, ["commit"] = commit, ["label"] = label, ["dirty"] = dirty, ["at"] = publishedAt?.ToUniversalTime(),
        }, cancel).ConfigureAwait(false));

    public async Task<IReadOnlyList<MeshBuilds.Row>> BuildsAsync(CancellationToken cancel = default) =>
        (await CallAsync(BuildsRead, [], cancel).ConfigureAwait(false)).Deserialize<List<MeshBuilds.Row>>(Json) ?? throw NoAnswer(BuildsRead);

    public async Task<MeshBurn.Snapshot> BurnPublishAndReadAsync(string requestId, IReadOnlyList<MeshBurn.Row> rows, int protocol, CancellationToken cancel = default) =>
        Burn(BurnPublishAndRead, await CallAsync(BurnPublishAndRead, new JsonObject
        {
            ["requestId"] = requestId, ["rows"] = JsonSerializer.SerializeToNode(rows, Json), ["protocol"] = protocol,
        }, cancel).ConfigureAwait(false));

    public async Task<MeshBurn.Snapshot> BurnAsync(int protocol, CancellationToken cancel = default) =>
        Burn(BurnRead, await CallAsync(BurnRead, new JsonObject { ["protocol"] = protocol }, cancel).ConfigureAwait(false));

    public Task LoginsPublishAsync(string requestId, IReadOnlyList<MeshLogins.Local> rows, int rosterSeconds, CancellationToken cancel = default) =>
        CallAsync(LoginsPublish, new JsonObject { ["requestId"] = requestId, ["rows"] = JsonSerializer.SerializeToNode(rows, Json), ["rosterSeconds"] = rosterSeconds }, cancel);

    public async Task<bool> LoginsUsageAsync(string requestId, IReadOnlyList<MeshLogins.LocalUsage> rows, CancellationToken cancel = default) =>
        Ok(LoginsUsage, await CallAsync(LoginsUsage, new JsonObject { ["requestId"] = requestId, ["rows"] = JsonSerializer.SerializeToNode(rows, Json) }, cancel).ConfigureAwait(false));

    public async Task<IReadOnlyList<MeshLogins.Row>> LoginsAsync(CancellationToken cancel = default) =>
        (await CallAsync(LoginsRead, [], cancel).ConfigureAwait(false)).Deserialize<List<MeshLogins.Row>>(Json) ?? throw NoAnswer(LoginsRead);

    public async Task<IReadOnlyList<string>?> AgentsPublishAsync(string requestId, IReadOnlyList<MeshAgents.Local> upsert, IReadOnlyList<string> delete, CancellationToken cancel = default) =>
        await CallAsync(AgentsPublish, new JsonObject
        {
            ["requestId"] = requestId, ["upsert"] = JsonSerializer.SerializeToNode(upsert, Json), ["delete"] = JsonSerializer.SerializeToNode(delete, Json),
        }, cancel).ConfigureAwait(false) is JsonObject answer && answer.ContainsKey("sessions")
            ? answer["sessions"].Deserialize<List<string>>(Json) : throw NoAnswer(AgentsPublish);

    public async Task<IReadOnlyList<MeshAgents.Row>> AgentsAsync(string by, string? key = null, string? machine = null, CancellationToken cancel = default) =>
        (await CallAsync(AgentsRead, new JsonObject { ["by"] = by, ["key"] = key, ["machine"] = machine }, cancel).ConfigureAwait(false))
            .Deserialize<List<MeshAgents.Row>>(Json) ?? throw NoAnswer(AgentsRead);

    public async Task<bool> ResourcesPublishAsync(string requestId, MeshResources.Reading reading, CancellationToken cancel = default) =>
        Ok(ResourcesPublish, await CallAsync(ResourcesPublish, new JsonObject { ["requestId"] = requestId, ["reading"] = JsonSerializer.SerializeToNode(reading, Json) }, cancel).ConfigureAwait(false));

    public async Task<IReadOnlyList<MeshResources.Row>> ResourcesAsync(CancellationToken cancel = default) =>
        (await CallAsync(ResourcesRead, [], cancel).ConfigureAwait(false)).Deserialize<List<MeshResources.Row>>(Json) ?? throw NoAnswer(ResourcesRead);

    public async Task<bool> StatsPublishAsync(string requestId, IReadOnlyList<MeshStats.Drive> drives, long ramUsed, long ramTotal, CancellationToken cancel = default) =>
        Ok(StatsPublish, await CallAsync(StatsPublish, new JsonObject
        {
            ["requestId"] = requestId, ["drives"] = JsonSerializer.SerializeToNode(drives, Json), ["ramUsed"] = ramUsed, ["ramTotal"] = ramTotal,
        }, cancel).ConfigureAwait(false));

    public async Task<IReadOnlyList<MeshStats.Row>> StatsAsync(CancellationToken cancel = default) =>
        (await CallAsync(StatsRead, [], cancel).ConfigureAwait(false)).Deserialize<List<MeshStats.Row>>(Json) ?? throw NoAnswer(StatsRead);

    private static bool Ok(string method, JsonNode? answer) =>
        (answer as JsonObject)?["ok"] is JsonValue v && v.TryGetValue<bool>(out var ok) ? ok : throw NoAnswer(method);

    private static MeshBurn.Snapshot Burn(string method, JsonNode? answer) =>
        answer.Deserialize<MeshBurn.Snapshot>(Json) is { Rows: not null } snapshot ? snapshot : throw NoAnswer(method);
}
