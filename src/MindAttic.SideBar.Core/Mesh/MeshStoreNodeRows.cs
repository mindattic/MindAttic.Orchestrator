using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Budget;

namespace MindAttic.SideBar.Mesh;

/// <summary>Each node's own accounts, builds and burn rows on the seam (M.ORCH-T5604, docs/contracts/HUB_STORE.md): callers reach them
/// through <see cref="MeshAccounts"/>, <see cref="MeshBuilds"/> and <see cref="MeshBurn"/>, which on a spoke ask the hub. A publish
/// writes only the caller's rows. A store that doesn't serve them throws, so a fake names only what it answers.</summary>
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
}

public sealed partial class HubMeshStore
{
    public const string AccountsPublish = "store.accounts.publish", AccountsRead = "store.accounts.read", BuildsReport = "store.builds.report",
        BuildsRead = "store.builds.read", BurnPublishAndRead = "store.burn.publishAndRead", BurnRead = "store.burn.read";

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

    private static bool Ok(string method, JsonNode? answer) =>
        (answer as JsonObject)?["ok"] is JsonValue v && v.TryGetValue<bool>(out var ok) ? ok : throw NoAnswer(method);

    private static MeshBurn.Snapshot Burn(string method, JsonNode? answer) =>
        answer.Deserialize<MeshBurn.Snapshot>(Json) is { Rows: not null } snapshot ? snapshot : throw NoAnswer(method);
}
