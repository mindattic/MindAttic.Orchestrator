using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh.Transport;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// The mesh commands on this machine reach a peer's gateway over its mesh link (M.ORCH-T4084, docs/electron/mesh-transport.md
/// section 12.1): the CLI owns no links, so it asks this gateway on loopback, which calls the peer's rpc channel
/// (<see cref="PeerRpc"/>). <c>GET /mesh/peers/{machine}/health</c> answers what the peer's own <c>GET /health</c> would. A machine
/// the roster doesn't name (or refuses) answers 404, no link or a failed call 502 with the reason.
/// </summary>
internal static class GatewayPeerRpc
{
    public const string HealthRoute = "/mesh/peers/{machine}/health";

    /// <summary><c>POST</c>: <c>orchestrator mesh join</c> asks the machine to admit this one over its link (M.ORCH-T4243), with
    /// <c>POST /mesh/join</c>'s body.</summary>
    public const string JoinRoute = "/mesh/peers/{machine}/join";

    /// <summary>Each loopback route and the rpc method it asks of the machine it names: the health, and what
    /// <c>orchestrator mesh compare</c> reads of a peer (M.ORCH-T4242).</summary>
    public static readonly IReadOnlyList<(string Route, string Method)> Routes =
    [
        (HealthRoute, PeerRpc.Health),
        ("/mesh/peers/{machine}/capture", PeerRpc.Capture),
        ("/mesh/peers/{machine}/ui-dump", PeerRpc.UiDump),
        ("/mesh/peers/{machine}/ui-live", PeerRpc.UiLive),
    ];

    /// <summary>Serves this node's rpc methods to its peers: <see cref="PeerRpc.Health"/>, and <see cref="PeerRpc.Capture"/>,
    /// <see cref="PeerRpc.UiDump"/> and <see cref="PeerRpc.UiLive"/> as <c>GET /mesh/capture</c>, <c>/mesh/ui-dump</c> and
    /// <c>/mesh/ui-live</c> answer a peer's token (M.ORCH-T4242), and <see cref="PeerRpc.Flow"/>, this node's Flow summary from
    /// <paramref name="flow"/> (M.ORCH-T4704), a caller that says it watches marked there (M.ORCH-T4706). <paramref name="log"/> takes each capture, naming the peer as
    /// <paramref name="roster"/> does. <paramref name="throttle"/> and <paramref name="refused"/> are <see cref="JoinAsync"/>'s. <paramref name="cli"/>
    /// answers a peer's peek, answer or reply to one of this node's CLIs: the peer's machine, the method and its params (M.ORCH-T5480).
    /// <paramref name="store"/> is <see cref="GatewayHubStore.Methods"/>, the hub's <c>store.*</c> (M.ORCH-T5166). <paramref name="memberCli"/>
    /// answers a peek instead of <paramref name="cli"/> over a link with a kept node on it (M.ORCH-T5004).</summary>
    public static void Register(ChannelRegistry channels, Func<RosterBody?>? roster = null, Action<string>? log = null, IMeshJoin? join = null,
        LoginThrottle? throttle = null, Action<string, string>? refused = null, FlowBook? flow = null,
        Func<string, string, JsonNode?, CancellationToken, Task<JsonNode?>>? cli = null,
        IReadOnlyDictionary<string, Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>>? store = null,
        Func<string, string, JsonNode?, CancellationToken, Task<JsonNode?>>? memberCli = null) =>
        PeerRpc.Register(channels, new Dictionary<string, Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>>(store ?? new Dictionary<string, Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>>())
        {
            [PeerRpc.Health] = (_, _, _) => Task.FromResult(JsonSerializer.SerializeToNode(GatewayApp.Health())),
            [PeerRpc.Capture] = async (nodeId, _, cancel) =>
            {
                var file = Path.Combine(Path.GetTempPath(), "MindAttic", "MeshCapture", Guid.NewGuid().ToString("N") + ".png");
                try
                {
                    var (code, output) = await TicketsRunner.RunMeshCaptureAsync(file, cancel).ConfigureAwait(false);
                    log?.Invoke($"dashboard capture for peer {roster?.Invoke()?.Member(nodeId)?.Machine ?? nodeId} over its link: {(code == 0 ? "sent" : $"exit {code}")}");
                    return CaptureAnswer(code, output, code == 0 && File.Exists(file) ? await File.ReadAllBytesAsync(file, cancel).ConfigureAwait(false) : null, channels.Options.MaxMessage);
                }
                finally
                {
                    try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            },
            [PeerRpc.Join] = (nodeId, args, cancel) => JoinAsync(join ?? NoMeshJoin.Instance, roster?.Invoke(), nodeId, args, log, cancel, throttle, refused),
            [PeerRpc.UiDump] = async (_, _, cancel) => TextAnswer(await TicketsRunner.RunUiDumpAsync(cancel).ConfigureAwait(false), channels.Options.MaxMessage),
            [PeerRpc.UiLive] = async (_, _, cancel) => TextAnswer(await TicketsRunner.RunUiReplicaAsync(cancel).ConfigureAwait(false), channels.Options.MaxMessage),
            [PeerRpc.Flow] = (_, args, _) => Task.FromResult(FlowExchange.Answer(flow ?? FlowBook.Default, DateTime.UtcNow, FlowExchange.Watches(args))),
            [PeerRpc.CliPeek] = (nodeId, args, cancel) => CliAsync(!channels.Limited(nodeId) ? cli : channels.KeeperUnsettled(nodeId) ? null : memberCli,roster?.Invoke(), nodeId, PeerRpc.CliPeek, args, cancel),
            [PeerRpc.CliAnswer] = (nodeId, args, cancel) => CliAsync(cli, roster?.Invoke(), nodeId, PeerRpc.CliAnswer, args, cancel),
            [PeerRpc.CliReply] = (nodeId, args, cancel) => CliAsync(cli, roster?.Invoke(), nodeId, PeerRpc.CliReply, args, cancel),
        });

    /// <summary>A peer's call about one of this node's CLIs (M.ORCH-T5480), <paramref name="cli"/>'s answer to the machine the roster
    /// names for <paramref name="nodeId"/>; a node it doesn't name, or refuses, is told nothing.</summary>
    internal static Task<JsonNode?> CliAsync(Func<string, string, JsonNode?, CancellationToken, Task<JsonNode?>>? cli, RosterBody? roster, string nodeId,
        string method, JsonNode? args, CancellationToken cancel) =>
        cli is null || roster?.Member(nodeId) is not { } member || roster.Refuses(nodeId, DateTimeOffset.UtcNow)
            ? Task.FromResult<JsonNode?>(new JsonObject { ["error"] = "it doesn't take that from this machine" })
            : cli(member.Machine, method, args, cancel);

    /// <summary>Room the rpc answer's own JSON takes around what it carries.</summary>
    private const int Envelope = 1024;

    /// <summary><see cref="PeerRpc.Capture"/>'s answer from <c>orchestrator mesh capture</c>'s exit code, output and file: the PNG as
    /// base64 and the sidebar's rectangle, or the error when there's no capture or it doesn't fit a channel message of
    /// <paramref name="maxMessage"/> bytes.</summary>
    public static JsonNode CaptureAnswer(int code, string output, byte[]? png, int maxMessage)
    {
        if (code != 0 || png is null) return Failed(output, code);
        if ((png.Length + 2) / 3 * 4 + Envelope > maxMessage)
            return new JsonObject { ["error"] = $"its capture ({png.Length / 1024} KB) doesn't fit one mesh channel message ({maxMessage / 1024} KB, the MeshChannelMessageKb setting)" };
        var sidebar = output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("sidebar ", StringComparison.Ordinal));
        return new JsonObject { ["png"] = Convert.ToBase64String(png), ["sidebar"] = sidebar?["sidebar ".Length..] };
    }

    /// <summary><see cref="PeerRpc.UiDump"/>'s and <see cref="PeerRpc.UiLive"/>'s answer from the CLI's exit code and output.</summary>
    public static JsonNode TextAnswer((int ExitCode, string Output) ran, int maxMessage)
    {
        if (ran.ExitCode != 0) return Failed(ran.Output, ran.ExitCode);
        var json = ran.Output.Trim();
        return System.Text.Encoding.UTF8.GetByteCount(json) * 2 + Envelope > maxMessage
            ? new JsonObject { ["error"] = $"its answer doesn't fit one mesh channel message ({maxMessage / 1024} KB, the MeshChannelMessageKb setting)" }
            : new JsonObject { ["json"] = json };
    }

    private static JsonObject Failed(string output, int code) => new() { ["error"] = output.Trim() is { Length: > 0 } why ? why : $"exit {code}" };

    /// <summary>The routes' caller on a node enrolled in the mesh: <paramref name="manager"/>'s link to the machine, named through
    /// the roster's members that aren't refused.</summary>
    public static Func<string, string, CancellationToken, Task<(bool Known, JsonNode? Result)>> For(PeerConnectionManager manager)
    {
        var roster = new RosterStore(RosterStore.DefaultFile);
        return For(manager, () => roster.Roster);
    }

    public static Func<string, string, CancellationToken, Task<(bool Known, JsonNode? Result)>> For(PeerConnectionManager? manager, Func<RosterBody?> roster) =>
        (machine, method, cancel) => CallAsync(manager, roster, machine, method, null, cancel);

    /// <summary><see cref="JoinRoute"/>'s caller (M.ORCH-T4243): the machine and the join's params to <see cref="PeerRpc.Join"/>'s
    /// answer over that machine's link.</summary>
    public static Func<string, JsonNode, CancellationToken, Task<(bool Known, JsonNode? Result)>> JoinFor(PeerConnectionManager manager)
    {
        var roster = new RosterStore(RosterStore.DefaultFile);
        return JoinFor(manager, () => roster.Roster);
    }

    public static Func<string, JsonNode, CancellationToken, Task<(bool Known, JsonNode? Result)>> JoinFor(PeerConnectionManager? manager, Func<RosterBody?> roster) =>
        (machine, args, cancel) => CallAsync(manager, roster, machine, PeerRpc.Join, args, cancel);

    internal static async Task<(bool Known, JsonNode? Result)> CallAsync(PeerConnectionManager? manager, Func<RosterBody?> roster, string machine, string method,
        JsonNode? args, CancellationToken cancel)
    {
        var body = roster();
        var now = DateTimeOffset.UtcNow;
        if (body?.Members.FirstOrDefault(m => string.Equals(m.Machine, machine, StringComparison.OrdinalIgnoreCase) && !body.Refuses(m.NodeId, now)) is not { } member)
            return (false, null);
        if (manager?.Link(member.NodeId) is not { } link) throw new NoPeerLinkException(machine);
        return (true, await PeerRpc.CallAsync(manager.Channels, link, method, args, cancel).ConfigureAwait(false));
    }

    /// <summary><see cref="PeerRpc.Join"/>'s answer to the peer whose link proved <paramref name="nodeId"/> (M.ORCH-T4243), as
    /// <c>POST /mesh/join</c> admits: the link's node has to be the machine the params name on <paramref name="roster"/>, in place
    /// of the Tailscale whois check, and <see cref="IMeshJoin.AdmitAsync"/> still checks the nonce. <c>{ peerKey }</c>, or
    /// <c>{ error }</c> saying why not. Neither key is logged. Throttled as <c>POST /mesh/join</c> is (M.ORCH-T4285), by
    /// <paramref name="throttle"/> counting the link's node (<see cref="LinkId"/>) where the route counts the address: a join
    /// that isn't admitted counts against it, and a node at the limit is answered <see cref="Throttled"/> with nothing checked.
    /// <paramref name="refused"/> takes each refusal the route audits, as that id and the reason.</summary>
    public static async Task<JsonNode?> JoinAsync(IMeshJoin join, RosterBody? roster, string nodeId, JsonNode? args, Action<string>? log, CancellationToken cancel,
        LoginThrottle? throttle = null, Action<string, string>? refused = null)
    {
        var from = LinkId(nodeId);
        var attempt = default(LoginThrottle.Attempt);
        if (throttle is not null && !throttle.TryBegin(from, out attempt)) return new JsonObject { ["error"] = Throttled };
        MeshJoinRequest? request;
        try { request = args.Deserialize<MeshJoinRequest>(); }
        catch (JsonException) { request = null; }
        if (GatewayMesh.Malformed(request) is { } bad) { log?.Invoke($"mesh join over a link from {nodeId} refused: {bad}"); return new JsonObject { ["error"] = bad }; }
        string? why = null;
        if (roster?.Member(nodeId) is not { } member || roster.Refuses(nodeId, DateTimeOffset.UtcNow) || !string.Equals(member.Machine, request!.Machine, StringComparison.OrdinalIgnoreCase))
            why = $"the link it came over isn't {request!.Machine}'s on this machine's roster";
        else
        {
            var (exit, output) = await join.AdmitAsync(request.Machine!, request.Nonce!, request.PeerKeyForYou!, cancel).ConfigureAwait(false);
            if (exit == 0 && GatewayMesh.MintedKey(output) is { } key)
            {
                throttle?.Succeeded(from, attempt);
                log?.Invoke($"mesh peer {request.Machine} admitted over its link");
                return new JsonObject { ["peerKey"] = key };
            }
            why = output.Trim() is { Length: > 0 } o ? o.Split('\n')[^1].Trim() : $"exit {exit}";
        }
        log?.Invoke($"mesh join of {request.Machine} over a link from {nodeId} refused: {why}");
        refused?.Invoke(from, "mesh join: " + why);
        return new JsonObject { ["error"] = why };
    }

    /// <summary>What a join over a link answers a node <see cref="LoginThrottle"/> has blocked, where the route answers 429.</summary>
    public const string Throttled = "too many joins over this link were refused; try again later";

    /// <summary>A link's node as <see cref="LoginThrottle"/> counts it and the audit's remote names it, where a request has an address.</summary>
    public static string LinkId(string nodeId) => "link:" + nodeId;

    /// <summary>Calls <paramref name="method"/> on <paramref name="machine"/> and answers its result. The caller has already
    /// checked who may.</summary>
    public static Task<IResult> ServeAsync(GatewayServices g, string machine, string method, CancellationToken cancel) =>
        ServeAsync(g.PeerRpc is { } call ? () => call(machine, method, cancel) : null);

    /// <summary>Asks <paramref name="machine"/> to admit this machine (M.ORCH-T4243) and answers its <c>{ peerKey }</c> or
    /// <c>{ error }</c>. The caller has already checked who may.</summary>
    public static Task<IResult> ServeJoinAsync(GatewayServices g, string machine, MeshJoinRequest request, CancellationToken cancel) =>
        ServeAsync(g.PeerJoin is { } call && JsonSerializer.SerializeToNode(request) is { } args ? () => call(machine, args, cancel) : null);

    /// <summary>Asks <paramref name="machine"/> <paramref name="method"/> about one of its CLIs (M.ORCH-T5480) and answers its result. The
    /// caller has already checked who may. 502 when the call never reached the peer, 504 when the link failed with it under way.</summary>
    public static Task<IResult> ServeCliAsync(GatewayServices g, string machine, string method, JsonNode args, CancellationToken cancel) =>
        ServeAsync(g.PeerCli is { } call ? () => call(machine, method, args, cancel) : null, StatusCodes.Status504GatewayTimeout);

    private static async Task<IResult> ServeAsync(Func<Task<(bool Known, JsonNode? Result)>>? call, int lost = StatusCodes.Status502BadGateway)
    {
        if (call is null) return Results.NotFound();
        try
        {
            var (known, result) = await call().ConfigureAwait(false);
            return known ? Results.Json(result) : Results.NotFound();
        }
        catch (Exception ex) when (ex is NoPeerLinkException or IOException or InvalidDataException)
        {
            return Results.Text(ex.Message, statusCode: ex is NoPeerLinkException or ChannelRefusedException ? StatusCodes.Status502BadGateway : lost);
        }
    }
}
