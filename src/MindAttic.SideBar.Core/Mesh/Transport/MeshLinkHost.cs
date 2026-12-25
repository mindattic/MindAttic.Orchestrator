using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>
/// The link manager as a live node runs it (M.ORCH-T3787, docs/electron/mesh-transport.md sections 2 and 8): the Gateway starts it
/// with <see cref="StartAsync"/>, which does nothing on a node not enrolled in the mesh (no node key, certificate or root), so a
/// Tailscale-only node behaves as before. Enrolled, it proves this node's certificate and chain, refuses what the roster revokes,
/// listens for QUIC on <see cref="PeerLinkOptions.QuicPort"/>, answers the Gateway's <c>/mesh/link</c> (<see cref="AcceptWssAsync"/>)
/// and keeps a link to every roster member. A newer roster is applied by <see cref="ApplyRosterAsync"/>, which roster gossip
/// (M.ORCH-T3782) calls once it keeps one; until then the roster file is checked every <see cref="PeerLinkOptions.KeepAlive"/>.
/// </summary>
public sealed class MeshLinkHost : IAsyncDisposable
{
    private readonly PeerConnectionManager manager;
    private readonly RosterStore roster;
    private readonly Func<RosterMember, CancellationToken, Task<IPeerLink>> dial;
    private readonly Action<string> log;
    private readonly CancellationTokenSource stop = new();
    private readonly SemaphoreSlim applying = new(1, 1);
    private readonly HashSet<string> kept = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> refusedTold = new(StringComparer.Ordinal);
    private QuicPeerListener? listener;
    private MeshTraversal? paths;
    private Enrolled? enrolled;
    private long appliedVersion = -1;

    /// <summary>What LAN discovery signs and checks with: the mesh root, this node's key (in memory only, never logged) and its
    /// certificate.</summary>
    private sealed record Enrolled(X509Certificate2 Root, System.Security.Cryptography.ECDsa Key, X509Certificate2 Certificate) : IDisposable
    {
        public void Dispose()
        {
            Root.Dispose();
            Key.Dispose();
            Certificate.Dispose();
        }
    }

    private MeshLinkHost(PeerConnectionManager manager, RosterStore roster, Func<RosterMember, CancellationToken, Task<IPeerLink>>? dial, Action<string> log,
        int gatewayPort = 0)
    {
        this.manager = manager;
        this.roster = roster;
        this.log = log;
        var paths = dial ?? DialAsync;
        this.dial = gatewayPort > 0 ? (member, cancel) => WithGatewayAsync(paths, member, gatewayPort, cancel) : paths;
    }

    /// <summary>The member's link on <paramref name="paths"/>, else over its gateway's <c>/mesh/link</c> WebSocket (M.ORCH-T4836): TCP
    /// on the gateway port, which a VPN or a firewall that drops the QUIC port's UDP still lets through. The mesh certificates inside
    /// decide who the peer is, as on any link; Tailscale is still refused when it's forbidden.</summary>
    private async Task<IPeerLink> WithGatewayAsync(Func<RosterMember, CancellationToken, Task<IPeerLink>> paths, RosterMember member, int gatewayPort,
        CancellationToken cancel)
    {
        try { return await paths(member, cancel).ConfigureAwait(false); }
        catch (Exception first) when (!cancel.IsCancellationRequested && !string.IsNullOrWhiteSpace(member.Machine))
        {
            var addresses = await Dns.GetHostAddressesAsync(member.Machine, cancel).ConfigureAwait(false);
            if (addresses.Length == 0 || Candidates.Refused(addresses[0])) throw;
            IPeerLink fallback;
            try
            {
                fallback = await WssPeerLink.DialAsync(new UriBuilder("https", member.Machine, gatewayPort).Uri, member.NodeId, PeerPaths.Direct,
                    manager.Self, manager.Options, cancel).ConfigureAwait(false);
            }
            catch (Exception viaGateway) when (!cancel.IsCancellationRequested)
            {
                throw new IOException($"{first.Message}; then its gateway's /mesh/link: {viaGateway.Message}", first);
            }
            _ = UpgradeAsync(paths, member, fallback);
            return fallback;
        }
    }

    /// <summary>While <paramref name="fallback"/> (the gateway WebSocket) is the member's link, retries its QUIC paths on the
    /// backoff and adopts the first QUIC link that opens, which replaces the fallback (M.ORCH-T4839).</summary>
    private async Task UpgradeAsync(Func<RosterMember, CancellationToken, Task<IPeerLink>> paths, RosterMember member, IPeerLink fallback)
    {
        var attempt = 0;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(PeerConnectionManager.Backoff(attempt++, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(10), Random.Shared.NextDouble()),
                    stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            if (!fallback.IsOpen || !ReferenceEquals(manager.Link(member.NodeId), fallback)) return;
            IPeerLink? quic = null;
            try
            {
                quic = await paths(member, stop.Token).ConfigureAwait(false);
                if (quic.Metrics.Carrier != "quic") { _ = quic.CloseAsync("not a QUIC link"); continue; }
                if (ReferenceEquals(manager.Adopt(quic), quic))
                {
                    log($"mesh links: {member.NodeId[..8]} moved from its gateway's WebSocket to QUIC via {quic.Metrics.Path}");
                    return;
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception) { if (quic is { IsOpen: true }) _ = quic.CloseAsync("upgrade failed"); }
        }
    }

    public PeerConnectionManager Manager => manager;

    /// <summary>How this node's last registration with its rendezvous went (M.ORCH-T5182); null when it uses none.</summary>
    public RendezvousStatus? Rendezvous => paths?.Status;

    /// <summary>Starts this node's links from its enrolment files; null, saying nothing, when the node isn't enrolled. Which paths a
    /// peer is dialled on is <paramref name="dial"/>'s; without one, NAT traversal's (<see cref="MeshTraversal"/>, M.ORCH-T3793)
    /// when <paramref name="traversal"/> names a rendezvous, which also runs LAN discovery when it is on; with no rendezvous and LAN
    /// discovery on, the member's LAN hint and then its overlay address (M.ORCH-T4475); otherwise the QUIC port at the member's
    /// machine name on the overlay. The manager's channel registry runs with <paramref name="channels"/> when given
    /// (M.ORCH-T3796). With <paramref name="flow"/> its links and channels count into it (M.ORCH-T3931).</summary>
    public static async Task<MeshLinkHost?> StartAsync(PeerLinkOptions options, Action<string> log,
        Func<RosterMember, CancellationToken, Task<IPeerLink>>? dial = null, string? rosterFile = null, MeshTraversalOptions? traversal = null,
        ChannelOptions? channels = null, Flow.FlowRegistry? flow = null, int gatewayPort = 0)
    {
        if (LoadSecurity(new RosterStore(rosterFile ?? RosterStore.DefaultFile)) is not var (security, store, enrolled)) return null;
        var counted = flow is null ? null : new Flow.MeshFlow(flow, security.NodeId);
        var manager = new PeerConnectionManager(security, options, log, channels is null ? null : new ChannelRegistry(channels, counted), counted);
        // M.ORCH-T5002: a kept node, or one whose certificate doesn't say, is on neither end of a link served as the owner's.
        var selfKept = NodeCertificate.ReadKeeper(enrolled.Certificate) is not (true, null);
        manager.Channels.Limited = node => selfKept || security.Validator.SeenKept(node) || store.Roster?.Member(node)?.Keeper is not null;
        manager.Channels.KeeperUnsettled = node => security.Validator.SeenKeeper(node) is { } seen && seen != store.Roster?.Member(node)?.Keeper;
        Term.MeshOverlayChoice.Register(TransportOverlay.For(manager, store));
        MeshLinkHost? started = null;
        MeshTraversal? paths = null;
        if (dial is null && traversal is not null && Term.MeshOverlayChoice.ForbidTailscale
            && MeshTraversalOptions.RendezvousEntries(traversal.Rendezvous) is var entries && entries.Any(Term.MeshOverlayChoice.IsTailscale))
        {
            log("mesh links: the rendezvous address is a Tailscale one and Tailscale is forbidden; it isn't used");
            traversal = traversal with { Rendezvous = string.Join(',', entries.Where(e => !Term.MeshOverlayChoice.IsTailscale(e))) };
        }
        if (dial is null && traversal is not null && !string.IsNullOrWhiteSpace(traversal.Rendezvous))
        {
            if (traversal.RendezvousUris is { Count: > 0 } rendezvous)
                paths = MeshTraversal.For(traversal, rendezvous, manager, store, enrolled.Root,
                    () => started?.ApplyRosterAsync() ?? Task.CompletedTask, log);
            else log("mesh links: the rendezvous address isn't a host or host:port, or a comma-separated list of them; peers are dialled on the overlay");
        }
        else if (dial is null && traversal is { LanDiscovery: true }) paths = MeshTraversal.LanOnly(traversal, manager, log);
        var host = started = new MeshLinkHost(manager, store, dial ?? (paths is null ? null : new Func<RosterMember, CancellationToken, Task<IPeerLink>>(paths.DialAsync)), log, gatewayPort) { paths = paths, enrolled = enrolled };
        if (QuicPlatform.Available && QuicPeerLink.IsSupported)
        {
            try
            {
                host.listener = await QuicPeerListener.ListenAsync(new IPEndPoint(IPAddress.IPv6Any, options.QuicPort), security, options).ConfigureAwait(false);
                _ = host.manager.ServeQuicAsync(host.listener, host.stop.Token);
            }
            catch (Exception e) { log($"mesh links: no QUIC listener on UDP {options.QuicPort} ({e.Message}); peers reach this node at /mesh/link"); }
        }
        else log("mesh links: QUIC isn't available here; peers reach this node at /mesh/link");
        if (paths is not null)
        {
            paths.Start(host.stop.Token);
            var lan = new LanDiscovery(enrolled.Root, enrolled.Key, enrolled.Certificate, store.Certificate, security.Validator);
            _ = lan.RunAsync(paths.Options.LanDiscovery, paths.Options.LanAnnounce, options.QuicPort, MeshTraversal.LocalAddresses, paths.Hint, host.stop.Token);
            log(paths.HasRendezvous
                ? $"mesh links: NAT traversal through the rendezvous at {string.Join(", then ", paths.Options.RendezvousUris.Select(u => u.Authority))}, LAN discovery {(paths.Options.LanDiscovery ? "on" : "off")}"
                : "mesh links: no rendezvous set, LAN discovery on; peers are dialled on their LAN hints, then the overlay");
        }
        log($"mesh links up as node {security.NodeId[..8]}");
        await host.ApplyRosterAsync().ConfigureAwait(false);
        _ = host.WatchRosterAsync(options.KeepAlive);
        return host;
    }

    /// <summary>Answers a peer's <c>/mesh/link</c> WebSocket; <paramref name="authenticated"/> runs once the peer proved a mesh
    /// certificate.</summary>
    public Task AcceptWssAsync(Stream carrier, Action? authenticated, CancellationToken cancel) => manager.AcceptWssAsync(carrier, cancel, authenticated);

    /// <summary>Applies the roster held now when it is newer than the one applied: keeps a link to each accepted member, forgets
    /// those gone or refused, and closes every link the roster now refuses.</summary>
    public async Task ApplyRosterAsync()
    {
        await applying.WaitAsync(stop.Token).ConfigureAwait(false);
        try
        {
            if (roster.Roster is not { } body) return;
            var now = DateTimeOffset.UtcNow;
            if (body.Version <= appliedVersion)
            {
                await RetireExpiredAsync(body, now).ConfigureAwait(false);
                return;
            }
            appliedVersion = body.Version;
            var wanted = body.Members.Where(m => m.Has(RosterMember.Node) && m.NodeId != manager.Self.NodeId && !body.Refuses(m.NodeId, now))
                .ToDictionary(m => m.NodeId, StringComparer.Ordinal);
            foreach (var gone in kept.Where(id => !wanted.ContainsKey(id)).ToList())
            {
                kept.Remove(gone);
                await manager.ForgetAsync(gone, "no longer in the roster").ConfigureAwait(false);
            }
            foreach (var member in wanted.Values)
                if (kept.Add(member.NodeId)) manager.Keep(member.NodeId, cancel => dial(member, cancel));
                else manager.Nudge(member.NodeId);
            await manager.CloseRefusedAsync().ConfigureAwait(false);
            log($"mesh links: roster v{body.Version}, keeping {kept.Count} peer link(s)");
        }
        finally { applying.Release(); }
    }

    /// <summary>
    /// The same roster, a later time (M.ORCH-T5469): a rotated key whose grace has run out is refused now though no newer roster
    /// came, so its link is closed and its node no longer kept or dialled. Off with <see cref="PeerLinkOptions.CloseRetiredKeys"/>,
    /// which keeps it until the roster changes. The caller holds <see cref="applying"/>.
    /// </summary>
    private async Task RetireExpiredAsync(RosterBody body, DateTimeOffset now)
    {
        if (!manager.Options.CloseRetiredKeys) return;
        var retired = kept.Where(id => body.Refuses(id, now)).ToList();
        if (retired.Count == 0) return;
        foreach (var id in retired)
        {
            kept.Remove(id);
            await manager.ForgetAsync(id, "its key's grace ran out").ConfigureAwait(false);
        }
        await manager.CloseRefusedAsync().ConfigureAwait(false);
        log($"mesh links: {retired.Count} peer key(s) past their rotation grace; their links closed, keeping {kept.Count}");
    }

    private async Task WatchRosterAsync(TimeSpan every)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(every, stop.Token).ConfigureAwait(false);
                await ApplyRosterAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e) { log($"mesh links: applying the roster failed: {e.Message}"); }
        }
    }

    private async Task<IPeerLink> DialAsync(RosterMember member, CancellationToken cancel)
    {
        var addresses = await Dns.GetHostAddressesAsync(member.Machine, cancel).ConfigureAwait(false);
        if (addresses.Length == 0) throw new IOException($"{member.Machine} has no address");
        if (Candidates.Refused(addresses[0]))
        {
            if (refusedTold.TryAdd(member.NodeId, 0)) log($"mesh links: Tailscale is forbidden; {member.Machine} resolves to a Tailscale address and isn't dialled");
            throw new IOException($"{member.Machine} resolves to a Tailscale address and Tailscale is forbidden");
        }
        if (!QuicPlatform.Available) throw new PlatformNotSupportedException("QUIC isn't available on this OS");
        return await QuicPeerLink.DialAsync(new IPEndPoint(addresses[0], manager.Options.QuicPort), member.NodeId, PeerPaths.Overlay,
            manager.Self, manager.Options, cancel).ConfigureAwait(false);
    }

    /// <summary>This node's link security from its enrolment files, or null when any is missing or unreadable. The private key
    /// stays in memory and is never logged.</summary>
    private static (PeerLinkSecurity, RosterStore, Enrolled)? LoadSecurity(RosterStore store)
    {
        if (!File.Exists(NodeKeys.NodeKeyFile) || !File.Exists(EnrolWire.NodeCertFile) || !File.Exists(MeshCa.RootCertFile)) return null;
        try
        {
            var key = NodeKeys.Load(NodeKeys.NodeKeyFile);
            if (key is null) return null;
            var cert = X509CertificateLoader.LoadCertificateFromFile(EnrolWire.NodeCertFile);
            if (NodeKeys.NodeId(cert) != NodeKeys.NodeId(key))
            {
                key.Dispose();
                cert.Dispose();
                return null;
            }
            var usable = NodeCertificate.ForTls(cert, key);
            var chain = new X509Certificate2Collection();
            if (File.Exists(EnrolWire.ChainFile)) chain.ImportFromPemFile(EnrolWire.ChainFile);
            var root = X509CertificateLoader.LoadCertificateFromFile(MeshCa.RootCertFile);
            return (PeerLinkSecurity.For(root, SslStreamCertificateContext.Create(usable, chain, offline: true), store), store, new Enrolled(root, key, cert));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { return null; }
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync().ConfigureAwait(false);
        if (QuicPlatform.Available && listener is not null) await listener.DisposeAsync().ConfigureAwait(false);
        await manager.DisposeAsync().ConfigureAwait(false);
        paths?.Dispose();
        enrolled?.Dispose();
        stop.Dispose();
    }
}
