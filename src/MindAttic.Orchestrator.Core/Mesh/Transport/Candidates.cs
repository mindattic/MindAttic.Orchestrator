using System.Net;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>One way to reach a peer: the <see cref="Path"/> it takes (<see cref="PeerPaths"/>), the address to dial for the
/// direct ones, and the rendezvous's punch <see cref="Signal"/> for the punched and relayed ones (its session id names the relay
/// session, its peer candidates are the punch targets).</summary>
public sealed record PeerCandidate(string Path, IPEndPoint? EndPoint = null, PunchSignal? Signal = null);

/// <summary>
/// Gathers and orders a peer's candidates (M.ORCH-T3701, docs/electron/mesh-transport.md section 8): LAN, direct public,
/// punched, overlay, relay over QUIC, relay over WebSocket. LAN addresses come from a <see cref="LanDiscovery"/> hint and the
/// peer's registered <c>lan</c> candidates; its registered <c>public</c> address (the one the rendezvous observed) is tried
/// first as a direct dial and then punched; the relay needs a punch signal for its session.
/// </summary>
public static class Candidates
{
    /// <summary>A path's place in the order; lower is tried and preferred first.</summary>
    public static int Rank(string path) => path switch
    {
        PeerPaths.Lan => 0,
        PeerPaths.Direct => 1,
        PeerPaths.Punched => 2,
        PeerPaths.Overlay => 3,
        PeerPaths.Relay => 4,
        PeerPaths.RelayWs => 5,
        _ => 6,
    };

    /// <summary>Whether the path reaches the peer without the relay.</summary>
    public static bool IsDirect(string path) => Rank(path) < Rank(PeerPaths.Relay);

    /// <summary>Whether <paramref name="address"/> may not be used: it is a Tailscale address while this node forbids Tailscale
    /// (M.ORCH-T4440).</summary>
    public static bool Refused(IPAddress address) => Term.MeshOverlayChoice.ForbidTailscale && Term.MeshOverlayChoice.IsTailscale(address);

    /// <summary>Whether ordering would drop anything of the peer's for <see cref="Refused"/>: a Tailscale address in its LAN hint, its
    /// registered candidates or its overlay addresses, or the overlay at all while Tailscale is forbidden.</summary>
    public static bool RefusesAny(LanPeerHint? lan, PunchSignal? signal, IEnumerable<IPEndPoint>? overlay) =>
        Term.MeshOverlayChoice.ForbidTailscale
        && ((lan?.Addresses ?? []).Any(Refused)
            || (signal?.Candidates ?? []).Any(c => Parse(c.Addr) is { } at && Refused(at.Address))
            || (overlay ?? []).Any());

    /// <summary>The candidates to dial a peer by, in path order, duplicates dropped and at most <paramref name="max"/> direct ones.
    /// The relay (over WebSocket, the one the rendezvous splices) is offered only with a <paramref name="signal"/>. While Tailscale is
    /// forbidden, no candidate is at a Tailscale address and the overlay is left out.</summary>
    public static IReadOnlyList<PeerCandidate> Order(LanPeerHint? lan, PunchSignal? signal, IEnumerable<IPEndPoint>? overlay, int max)
    {
        var found = new List<PeerCandidate>();
        if (lan is not null)
            found.AddRange(lan.Addresses.Where(a => !Refused(a)).Select(a => new PeerCandidate(PeerPaths.Lan, new IPEndPoint(a, lan.Port))));
        var registered = signal?.Candidates ?? [];
        foreach (var c in registered)
            if (Parse(c.Addr) is { } at && !Refused(at.Address))
                switch (c.Kind)
                {
                    case "lan": found.Add(new PeerCandidate(PeerPaths.Lan, at)); break;
                    case "public": found.Add(new PeerCandidate(PeerPaths.Direct, at)); break;
                }
        if (signal is not null && PunchTargets(signal).Count > 0) found.Add(new PeerCandidate(PeerPaths.Punched, null, signal));
        if (!Term.MeshOverlayChoice.ForbidTailscale) found.AddRange((overlay ?? []).Select(a => new PeerCandidate(PeerPaths.Overlay, a)));
        var ordered = found
            .DistinctBy(c => (c.Path, c.EndPoint?.ToString()))
            .Select((c, i) => (c, i))
            .OrderBy(x => Rank(x.c.Path)).ThenBy(x => x.i)
            .Select(x => x.c)
            .Take(Math.Max(1, max))
            .ToList();
        if (signal is not null) ordered.Add(new PeerCandidate(PeerPaths.RelayWs, null, signal));
        return ordered;
    }

    /// <summary>The addresses a punch aims at: the peer's registered public and LAN addresses.</summary>
    public static IReadOnlyList<IPEndPoint> PunchTargets(PunchSignal signal) =>
        signal.Candidates.Where(c => c.Kind is "public" or "lan").Select(c => Parse(c.Addr)).OfType<IPEndPoint>().Where(a => !Refused(a.Address)).Distinct().ToList();

    /// <summary>What this node registers: its LAN addresses at its QUIC port, its public address at its QUIC port (reachable when
    /// the machine is on the internet or its router forwards the port) and the public address the rendezvous's echo saw its punch
    /// port at (the punch target). The public addresses are tried both ways; the wrong one simply gets no answer.</summary>
    public static IReadOnlyList<RendezvousCandidate> Registration(IEnumerable<IPAddress> lanAddresses, int quicPort, IPEndPoint? reflexive)
    {
        var list = lanAddresses.Where(a => !IPAddress.IsLoopback(a) && !Refused(a)).Select(a => new RendezvousCandidate("lan", new IPEndPoint(a, quicPort).ToString())).ToList();
        if (reflexive is not null && !Refused(reflexive.Address))
        {
            list.Add(new RendezvousCandidate("public", new IPEndPoint(reflexive.Address, quicPort).ToString()));
            list.Add(new RendezvousCandidate("public", reflexive.ToString()));
        }
        return list.Distinct().TakeLast(RendezvousRegistry.MaxCandidates).ToList();
    }

    /// <summary>A registered <c>host:port</c> as an address, or null when it isn't one.</summary>
    public static IPEndPoint? Parse(string? addr) =>
        IPEndPoint.TryParse(addr ?? "", out var at) && at.Port > 0 ? at : null;
}
