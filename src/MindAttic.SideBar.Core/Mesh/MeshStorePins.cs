using System.Text.Json;
using System.Text.Json.Nodes;

namespace MindAttic.SideBar.Mesh;

/// <summary>The pins on the seam (M.ORCH-T5712, docs/contracts/HUB_STORE.md): callers reach them through <see cref="MeshPins"/>, which on a
/// spoke asks the hub. A store that doesn't serve them throws, so a fake names only what it answers.</summary>
public partial interface IMeshStore
{
    /// <summary><c>store.pins.set</c>: <see cref="MeshPins.Set"/>, set by the caller.</summary>
    Task<MeshPins.Pin> PinSetAsync(string requestId, string target, string? machine, string? login, bool hard = true, int? forMinutes = null,
        CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.pins.clear</c>: <see cref="MeshPins.Clear"/>.</summary>
    Task<bool> PinClearAsync(string requestId, string target, CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.pins.read</c>, <c>all</c>: <see cref="MeshPins.All"/>.</summary>
    Task<IReadOnlyList<MeshPins.Pin>> PinsAsync(CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.pins.read</c>, <c>present</c>: <see cref="MeshPins.Present"/>.</summary>
    Task<MeshPins.Presence> PinPresenceAsync(CancellationToken cancel = default) => throw new NotSupportedException();
}

public sealed partial class SqlMeshStore
{
    /// <summary>On the hub, the node and operation a write is for: a pin write keeps its answer under them (<see cref="MeshPins.Keep"/>).</summary>
    public MeshHubAnswer? Asked { get; init; }

    private MeshPins Pins(string? requestId = null) => new(config, connectTimeoutSeconds, ClaimSettings.MeshPeerStaleSeconds)
    {
        Keep = Asked is { } asked && requestId is not null ? (Guid.Parse(requestId), asked) : null,
    };

    public Task<MeshPins.Pin> PinSetAsync(string requestId, string target, string? machine, string? login, bool hard = true, int? forMinutes = null,
        CancellationToken cancel = default) => Task.FromResult(Pins(requestId).Set(target, machine, login, hard, forMinutes));

    public Task<bool> PinClearAsync(string requestId, string target, CancellationToken cancel = default) => Task.FromResult(Pins(requestId).Clear(target));

    public Task<IReadOnlyList<MeshPins.Pin>> PinsAsync(CancellationToken cancel = default) => Task.FromResult(Pins().All());

    public Task<MeshPins.Presence> PinPresenceAsync(CancellationToken cancel = default) => Task.FromResult(Pins().Present());
}

public sealed partial class HubMeshStore
{
    public const string PinsSet = "store.pins.set", PinsClear = "store.pins.clear", PinsRead = "store.pins.read";

    /// <summary>What <see cref="PinsRead"/> reads.</summary>
    public const string PinsAll = "all", PinsPresent = "present";

    public async Task<MeshPins.Pin> PinSetAsync(string requestId, string target, string? machine, string? login, bool hard = true, int? forMinutes = null,
        CancellationToken cancel = default) =>
        Read<MeshPins.Pin>(PinsSet, await AgainAsync(PinsSet, new JsonObject
        {
            ["requestId"] = requestId, ["target"] = target, ["machine"] = machine, ["login"] = login, ["hard"] = hard, ["forMin"] = forMinutes,
        }, cancel).ConfigureAwait(false), "target");

    public async Task<bool> PinClearAsync(string requestId, string target, CancellationToken cancel = default) =>
        Read<bool>(PinsClear, await AgainAsync(PinsClear, new JsonObject { ["requestId"] = requestId, ["target"] = target }, cancel).ConfigureAwait(false), "ok", inside: true);

    public async Task<IReadOnlyList<MeshPins.Pin>> PinsAsync(CancellationToken cancel = default) =>
        Read<List<MeshPins.Pin>>(PinsRead, await CallAsync(PinsRead, new JsonObject { ["what"] = PinsAll }, cancel).ConfigureAwait(false), "pins", inside: true);

    public async Task<MeshPins.Presence> PinPresenceAsync(CancellationToken cancel = default)
    {
        var answer = await CallAsync(PinsRead, new JsonObject { ["what"] = PinsPresent }, cancel).ConfigureAwait(false);
        // The sets compare as MeshPins.Present's own do.
        return new(Read<List<string>>(PinsRead, answer, "machines", inside: true).ToHashSet(StringComparer.OrdinalIgnoreCase),
            Read<List<string>>(PinsRead, answer, "signedIn", inside: true).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>One write, sent again under its one request id while its answer is lost, <see cref="ClaimRetries"/> times at most.</summary>
    private async Task<JsonNode?> AgainAsync(string method, JsonObject args, CancellationToken cancel)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return await CallAsync(method, (JsonObject)args.DeepClone(), cancel).ConfigureAwait(false); }
            catch (MeshStoreException e) when (e.Reason == MeshStoreException.Unavailable && call is not null && attempt < ClaimRetries) { }
        }
    }
}
