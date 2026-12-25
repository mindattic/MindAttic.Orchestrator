using System.Text.Json.Nodes;

namespace MindAttic.SideBar.Mesh;

/// <summary>The recorded repo pushes on the seam (M.ORCH-T5713, docs/contracts/HUB_STORE.md): callers reach them through
/// <see cref="MeshRepoPushes"/>, which on a spoke asks the hub. A store that doesn't serve them throws, so a fake names only what it
/// answers.</summary>
public partial interface IMeshStore
{
    /// <summary><c>store.pushes.record</c>: <see cref="MeshRepoPushes.Record"/>, as the caller's row.</summary>
    Task<bool> PushRecordAsync(string requestId, RepoPushedEvent pushed, CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.pushes.latest</c>: <see cref="MeshRepoPushes.Latest"/>.</summary>
    Task<IReadOnlyList<RepoPushedEvent>> PushesAsync(CancellationToken cancel = default) => throw new NotSupportedException();
}

public sealed partial class SqlMeshStore
{
    public Task<bool> PushRecordAsync(string requestId, RepoPushedEvent pushed, CancellationToken cancel = default) =>
        Task.FromResult(new MeshRepoPushes(config, connectTimeoutSeconds).Record(pushed));

    public Task<IReadOnlyList<RepoPushedEvent>> PushesAsync(CancellationToken cancel = default) =>
        Task.FromResult(new MeshRepoPushes(config, connectTimeoutSeconds).Latest());
}

public sealed partial class HubMeshStore
{
    public const string PushesRecord = "store.pushes.record", PushesLatest = "store.pushes.latest";

    public async Task<bool> PushRecordAsync(string requestId, RepoPushedEvent pushed, CancellationToken cancel = default) =>
        Read<bool>(PushesRecord, await AgainAsync(PushesRecord, new JsonObject { ["requestId"] = requestId, ["event"] = JsonNode.Parse(pushed.ToJson()) }, cancel)
            .ConfigureAwait(false), "ok", inside: true);

    /// <summary>Page by page while there are <c>more</c>, each asked for after the last one's repo and branch.</summary>
    public async Task<IReadOnlyList<RepoPushedEvent>> PushesAsync(CancellationToken cancel = default)
    {
        var all = new List<RepoPushedEvent>();
        for (JsonObject? after = null; ;)
        {
            var answer = await CallAsync(PushesLatest, after is null ? [] : new JsonObject { ["after"] = after }, cancel).ConfigureAwait(false);
            var page = Read<List<JsonObject>>(PushesLatest, answer, "events", inside: true);
            // One this build can't read is skipped, as a row that isn't a valid event is.
            var read = page.Select(e => RepoPushedEvent.Parse(e.ToJsonString())).ToList();
            all.AddRange(read.OfType<RepoPushedEvent>());
            if (!Read<bool>(PushesLatest, answer, "more", inside: true)) return all;
            if (read.LastOrDefault() is not { } last || (last.Repo == (string?)after?["repo"] && last.Branch == (string?)after?["branch"])) throw NoAnswer(PushesLatest);
            after = new() { ["repo"] = last.Repo, ["branch"] = last.Branch };
        }
    }
}
