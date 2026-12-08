using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Mesh.Transport;

namespace MindAttic.Orchestrator.Gateway;

/// <summary>
/// The mesh commands on this machine reach a peer's gateway over its mesh link (M.ORCH-T4084, docs/electron/mesh-transport.md
/// section 12.1): the CLI owns no links, so it asks this gateway on loopback, which calls the peer's rpc channel
/// (<see cref="PeerRpc"/>). <c>GET /mesh/peers/{machine}/health</c> answers what the peer's own <c>GET /health</c> would. A machine
/// the roster doesn't name (or refuses) answers 404, no link or a failed call 502 with the reason.
/// </summary>
internal static class GatewayPeerRpc
{
    public const string HealthRoute = "/mesh/peers/{machine}/health";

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
    /// <c>/mesh/ui-live</c> answer a peer's token (M.ORCH-T4242). <paramref name="log"/> takes each capture, naming the peer as
    /// <paramref name="roster"/> does.</summary>
    public static void Register(ChannelRegistry channels, Func<RosterBody?>? roster = null, Action<string>? log = null) =>
        PeerRpc.Register(channels, new Dictionary<string, Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>>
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
            [PeerRpc.UiDump] = async (_, _, cancel) => TextAnswer(await TicketsRunner.RunUiDumpAsync(cancel).ConfigureAwait(false), channels.Options.MaxMessage),
            [PeerRpc.UiLive] = async (_, _, cancel) => TextAnswer(await TicketsRunner.RunUiReplicaAsync(cancel).ConfigureAwait(false), channels.Options.MaxMessage),
        });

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
        async (machine, method, cancel) =>
        {
            var body = roster();
            var now = DateTimeOffset.UtcNow;
            if (body?.Members.FirstOrDefault(m => string.Equals(m.Machine, machine, StringComparison.OrdinalIgnoreCase) && !body.Refuses(m.NodeId, now)) is not { } member)
                return (false, null);
            if (manager?.Link(member.NodeId) is not { } link) throw new NoPeerLinkException(machine);
            return (true, await PeerRpc.CallAsync(manager.Channels, link, method, null, cancel).ConfigureAwait(false));
        };

    /// <summary>Calls <paramref name="method"/> on <paramref name="machine"/> and answers its result. The caller has already
    /// checked who may.</summary>
    public static async Task<IResult> ServeAsync(GatewayServices g, string machine, string method, CancellationToken cancel)
    {
        if (g.PeerRpc is not { } call) return Results.NotFound();
        try
        {
            var (known, result) = await call(machine, method, cancel).ConfigureAwait(false);
            return known ? Results.Json(result) : Results.NotFound();
        }
        catch (Exception ex) when (ex is NoPeerLinkException or IOException or InvalidDataException)
        {
            return Results.Text(ex.Message, statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
