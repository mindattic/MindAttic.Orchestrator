using System.Diagnostics;
using System.Net;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3706: the <c>mesh.transport</c> setting, peer resolution per mode, and the transport as an overlay.</summary>
[Category("Mesh")]
public sealed class MeshTransportChoiceTests
{
    private sealed class FakeOverlay(MeshOverlayKind kind, params MeshOverlayPeer[] peers) : IMeshOverlay
    {
        public MeshOverlayKind Kind => kind;
        public IReadOnlyList<IPAddress> SelfAddresses => [];
        public IReadOnlyList<MeshOverlayPeer> Peers() => peers;
        public Task<IPAddress?> ResolveAsync(string name, CancellationToken ct = default) => Task.FromResult<IPAddress?>(null);
        public bool IsOverlayAddress(IPAddress ip) => false;
        public MeshOverlayHealth Health => MeshOverlayHealth.Up;
        public string? SelfDnsName => null;
        public string RemoteSelfAddressCommand => "";
        public ProcessStartInfo? SshStart(string user, string host, string remoteCommand) => null;
        public ProcessStartInfo? SendFilesStart(string peer, IReadOnlyList<string> files) => null;
    }

    private sealed class FakeLink(string peer, string path) : PeerLink(peer, "self", "quic", path, TimeSpan.FromSeconds(5))
    {
        public override ValueTask<Stream> OpenStreamAsync(CancellationToken cancel = default) => throw new NotSupportedException();
        public override ValueTask<Stream> AcceptStreamAsync(CancellationToken cancel = default) => throw new NotSupportedException();
        public override ValueTask CloseAsync(string reason) => ValueTask.CompletedTask;
    }

    private static MeshOverlayPeer Peer(string name, bool online) => new(name, name + ".example", [], online, null, null, name.ToUpperInvariant());

    private static readonly FakeOverlay Tailscale = new(MeshOverlayKind.Tailscale, Peer("omni", true));
    private static readonly FakeOverlay Transport = new(MeshOverlayKind.MindAtticTransport, Peer("omni", true));

    private static IMeshOverlay? Of(MeshOverlayKind kind) =>
        kind == MeshOverlayKind.Tailscale ? Tailscale : kind == MeshOverlayKind.MindAtticTransport ? Transport : null;

    [TestCase(null, "tailscale")]
    [TestCase("", "tailscale")]
    [TestCase(" MindAttic ", "mindattic")]
    [TestCase("both", "both")]
    [TestCase("ts", "tailscale")]
    [TestCase("wireguard", null)]
    public void Normalize_names_each_value(string? value, string? expected) =>
        Assert.That(MeshTransportChoice.Normalize(value), Is.EqualTo(expected));

    [Test]
    public void Default_stays_tailscale()
    {
        Assert.That(MeshTransportChoice.Default, Is.EqualTo(MeshTransportChoice.Tailscale));
        Assert.That(new Settings.GatewaySettings().MeshTransport, Is.EqualTo("tailscale"));
    }

    [TestCase("tailscale", new[] { MeshOverlayKind.Tailscale })]
    [TestCase("mindattic", new[] { MeshOverlayKind.MindAtticTransport })]
    [TestCase("both", new[] { MeshOverlayKind.MindAtticTransport, MeshOverlayKind.Tailscale })]
    [TestCase("nonsense", new[] { MeshOverlayKind.Tailscale })]
    public void Routes_follow_the_mode(string transport, MeshOverlayKind[] expected) =>
        Assert.That(MeshPeers.Routes(transport, "omni", Of).Select(r => r.Via), Is.EqualTo(expected));

    [Test]
    public void Routes_match_the_host_name_and_skip_unknown_peers()
    {
        Assert.That(MeshPeers.Routes("both", "OMNI", Of), Has.Count.EqualTo(2));
        Assert.That(MeshPeers.Routes("both", "desk", Of), Is.Empty);
    }

    [Test]
    public void Both_prefers_an_online_route()
    {
        var offline = new FakeOverlay(MeshOverlayKind.MindAtticTransport, Peer("omni", false));
        var routes = MeshPeers.Routes("both", "omni", k => k == MeshOverlayKind.Tailscale ? Tailscale : offline);
        Assert.That(routes.Select(r => r.Via), Is.EqualTo(new[] { MeshOverlayKind.Tailscale, MeshOverlayKind.MindAtticTransport }));
    }

    [Test]
    public void Mindattic_without_the_transport_registered_has_no_route() =>
        Assert.That(MeshPeers.Routes("mindattic", "omni", k => k == MeshOverlayKind.Tailscale ? Tailscale : null), Is.Empty);

    private static RosterMember Member(string nodeId, string machine) =>
        new(nodeId, machine, [RosterMember.Node], "", DateTimeOffset.UtcNow, "issuer");

    [Test]
    public void Transport_overlay_lists_roster_members_with_link_state()
    {
        var roster = new RosterBody("mesh", 2, [Member("self", "SNOWCRASH"), Member("a", "OMNI"), Member("b", "DESK"), Member("c", "OLD")],
            [new RosterRevocation("c", "lost", DateTimeOffset.UtcNow, "issuer")]);
        IReadOnlyList<IPeerLink> links = [new FakeLink("a", PeerPaths.Direct)];
        var overlay = new TransportOverlay("self", () => roster, () => links);

        var peers = overlay.Peers();
        Assert.That(peers.Select(p => (p.Name, p.DnsName, p.Online)), Is.EqualTo(new[] { ("OMNI", "a", true), ("DESK", "b", false) }));
        Assert.That(overlay.Kind, Is.EqualTo(MeshOverlayKind.MindAtticTransport));
        Assert.That(overlay.SelfAddresses, Is.Empty);
        Assert.That(overlay.IsOverlayAddress(IPAddress.Parse("100.64.0.1")), Is.False);
        Assert.That(overlay.Health, Is.EqualTo(MeshOverlayHealth.Up));
    }

    [Test]
    public void Transport_overlay_health_follows_its_links()
    {
        IReadOnlyList<IPeerLink> links = [];
        var overlay = new TransportOverlay("self", () => null, () => links);
        Assert.That(overlay.Health, Is.EqualTo(MeshOverlayHealth.Down));
        Assert.That(overlay.Peers(), Is.Empty);
        links = [new FakeLink("a", PeerPaths.Relay)];
        Assert.That(overlay.Health, Is.EqualTo(MeshOverlayHealth.Degraded));
    }
}
