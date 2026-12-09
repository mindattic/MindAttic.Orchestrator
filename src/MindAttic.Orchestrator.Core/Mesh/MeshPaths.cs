using System.Net.Http.Json;
using MindAttic.Orchestrator.Mesh.Transport;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Which path each peer is reached over and its latency, under the <c>mesh.transport</c> setting (M.ORCH-T3707,
/// docs/electron/mesh-transport.md section 12.1): a MindAttic transport link reports its own path (lan, direct, punched or relay, as
/// <see cref="PathSelector"/> chose it) and round trip; Tailscale reports <see cref="Tailscale"/> and its ping time. The CLI owns no
/// links, so it reads them from this machine's gateway at <see cref="Route"/> (loopback only).
/// </summary>
public static class MeshPaths
{
    /// <summary>The gateway route listing this machine's mesh links, answered on loopback only.</summary>
    public const string Route = "/mesh/paths";

    /// <summary>The path a peer reached over Tailscale reports.</summary>
    public const string Tailscale = "tailscale";

    /// <summary>One link as the gateway reports it: the peer's NodeId and machine, its path kind, round trip, whether it is up and
    /// the peer's address at the other end when the carrier knows it (M.ORCH-T4445).</summary>
    public sealed record Link(string NodeId, string Machine, string Path, double RttMs, bool Open, string? Remote = null);

    /// <summary>How a peer was reached: <see cref="Path"/> null when no selected transport reaches it.</summary>
    public sealed record PeerPath(string Machine, string? Path, double? LatencyMs)
    {
        /// <summary>"relay in 42 ms", "tailscale in 7 ms", or "unreachable".</summary>
        public string Label => Path is null ? "unreachable" : LatencyMs is { } ms ? $"{Path} in {ms:0} ms" : Path;

        /// <summary>"over relay in 42 ms", or "unreachable": what a mesh command adds to a peer's line (M.ORCH-T3892).</summary>
        public string Over => Path is null ? Label : "over " + Label;
    }

    /// <summary>Each peer's path for a mesh command (M.ORCH-T3892): machine to <see cref="For"/>, with the gateway's
    /// <paramref name="links"/> read once, and only when <paramref name="transport"/> selects the MindAttic transport, and
    /// <paramref name="ping"/> asked per machine only when Tailscale is reached.</summary>
    public static Func<string, PeerPath> Reader(string? transport, Func<IReadOnlyList<Link>?> links, Func<string, MeshDoctor.Pong?> ping)
    {
        var read = new Lazy<IReadOnlyList<Link>?>(() => UsesTransport(transport) ? links() : null);
        return machine => For(transport, machine, read.Value, () => ping(machine));
    }

    /// <summary>The real <see cref="Reader(string?, Func{IReadOnlyList{Link}?}, Func{string, MeshDoctor.Pong?})"/>: this machine's
    /// gateway's links and <c>tailscale ping</c>, under its <c>mesh.transport</c> setting.</summary>
    public static Func<string, PeerPath> Reader(Settings.OrchestratorSettings settings) =>
        Reader(settings.Gateway.MeshTransport, () => Fetch(settings.Gateway.Port, TimeSpan.FromSeconds(5)), machine => MeshDoctor.ParsePing(Term.TermTailscale.Ping(machine)));

    /// <summary>A link's <see cref="PeerLinkMetrics.Path"/> as reported: a WebSocket relay is a relay, and a link over the overlay
    /// network's address is Tailscale.</summary>
    public static string Kind(string linkPath) => linkPath switch
    {
        PeerPaths.RelayWs => PeerPaths.Relay,
        PeerPaths.Overlay => Tailscale,
        _ => linkPath,
    };

    /// <summary>The gateway's rows: each link with its peer's machine from <paramref name="peers"/> (the transport overlay's, whose
    /// <see cref="Term.MeshOverlayPeer.DnsName"/> is the NodeId), the NodeId itself when the roster doesn't name it.</summary>
    public static IReadOnlyList<Link> Of(IEnumerable<IPeerLink> links, IEnumerable<Term.MeshOverlayPeer>? peers)
    {
        var machines = (peers ?? []).GroupBy(p => p.DnsName, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Name, StringComparer.Ordinal);
        return [.. links.Select(l =>
        {
            var m = l.Metrics;
            return new Link(l.PeerNodeId, machines.GetValueOrDefault(l.PeerNodeId, l.PeerNodeId), Kind(m.Path), m.Rtt.TotalMilliseconds, l.IsOpen, l.Remote?.ToString());
        })];
    }

    /// <summary>How <paramref name="machine"/> is reached under <paramref name="transport"/>: each selected kind in the order
    /// <see cref="Term.MeshTransportChoice.Kinds"/> tries them, the first that reaches it wins: an open link in
    /// <paramref name="links"/> for the MindAttic transport, a pong from <paramref name="tailscale"/> (asked only when reached) for
    /// Tailscale.</summary>
    public static PeerPath For(string? transport, string machine, IReadOnlyList<Link>? links, Func<MeshDoctor.Pong?> tailscale)
    {
        foreach (var kind in Term.MeshTransportChoice.Kinds(transport))
        {
            if (kind == Term.MeshOverlayKind.MindAtticTransport
                && links?.FirstOrDefault(l => l.Open && string.Equals(l.Machine, machine, StringComparison.OrdinalIgnoreCase)) is { } link)
                return new(machine, link.Path, link.RttMs);
            if (kind == Term.MeshOverlayKind.Tailscale && tailscale() is { } pong)
                return new(machine, Tailscale, pong.Ms);
        }
        return new(machine, null, null);
    }

    /// <summary>Whether <paramref name="transport"/> selects Tailscale, so its own checks (the tailnet, ping, MagicDNS and the
    /// tailnet SQL firewall rule) apply.</summary>
    public static bool UsesTailscale(string? transport) => Term.MeshTransportChoice.Kinds(transport).Contains(Term.MeshOverlayKind.Tailscale);

    /// <summary>Whether <paramref name="transport"/> selects the MindAttic transport, so the gateway's links are read.</summary>
    public static bool UsesTransport(string? transport) => Term.MeshTransportChoice.Kinds(transport).Contains(Term.MeshOverlayKind.MindAtticTransport);

    /// <summary>This machine's links from its gateway on <paramref name="port"/>; null when the gateway doesn't answer or runs no
    /// links.</summary>
    public static IReadOnlyList<Link>? Fetch(int port, TimeSpan timeout)
    {
        try
        {
            using var http = new HttpClient { Timeout = timeout };
            using var response = http.GetAsync($"http://127.0.0.1:{port}{Route}").GetAwaiter().GetResult();
            return response.IsSuccessStatusCode ? response.Content.ReadFromJsonAsync<List<Link>>().GetAwaiter().GetResult() : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
