using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;
using static MindAttic.Orchestrator.Mesh.MeshDoctor;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3707: the mesh commands report the path each peer was reached over (lan, direct, punched, relay, tailscale)
/// and its latency, honouring the <c>mesh.transport</c> setting.</summary>
[TestFixture]
public sealed class MeshPathsTests
{
    private const string TailscalePong = "pong from rig (100.64.0.7) via 192.0.2.4:41641 in 3ms";

    private static Probes Probes(Func<OrchestratorSettings, IReadOnlyList<MeshPaths.Link>?> links, Func<string, string?>? ping = null) => new()
    {
        Config = () => new MeshConfig("Server=db;Database=Mesh;", "pc"),
        TicketsConnection = () => "Server=db;Database=Tickets;",
        TailscaleState = () => "Running",
        SelfIpv4 = () => "100.64.0.8",
        Members = _ => [new MeshMembers.Member("pc", 1, "1", null, null, DateTime.UtcNow, null), new MeshMembers.Member("rig", 1, "1", null, null, DateTime.UtcNow, null)],
        Ping = ping ?? (_ => TailscalePong),
        Health = _ => new(true, false, "Answered in 9 ms"),
        LinkHealth = _ => new(true, false, "Answered in 9 ms over its mesh link", Via: ViaLink),
        Open = _ => TimeSpan.FromMilliseconds(40),
        TailscaleIp = _ => "100.64.0.7",
        Resolve = _ => ["100.64.0.7"],
        IsWindows = false,
        ClockSkew = _ => TimeSpan.Zero,
        Links = links,
    };

    private static OrchestratorSettings With(string transport) => new() { Gateway = new GatewaySettings { MeshTransport = transport } };

    private static MeshPaths.Link Link(string path, double ms, bool open = true) => new("NODE-RIG", "rig", path, ms, open);

    [TestCase(PeerPaths.Lan, Verdict.Ok)]
    [TestCase(PeerPaths.Direct, Verdict.Ok)]
    [TestCase(PeerPaths.Punched, Verdict.Ok)]
    [TestCase(PeerPaths.Relay, Verdict.Warn)]
    public void Doctor_MindAttic_ListsThePathAndLatencyPerPeer_AndSkipsTailscale(string path, Verdict verdict)
    {
        var pinged = false;
        var checks = Run(Probes(_ => [Link(path, 12.4)], _ => { pinged = true; return TailscalePong; }), With(MeshTransportChoice.MindAttic));

        var check = checks.Single(c => c.Name == "path rig");
        Assert.That(check.Verdict, Is.EqualTo(verdict));
        Assert.That(check.Detail, Does.Contain($"{path} in 12 ms"));
        Assert.That(checks.Select(c => c.Name), Has.None.StartsWith("tailscale").And.None.StartsWith("ping ").And.None.StartsWith("dns ").And.None.EqualTo("firewall"));
        Assert.That(pinged, Is.False);
    }

    [Test]
    public void Doctor_Tailscale_ReportsTailscaleAndItsPing_WithoutAskingTheGateway()
    {
        var asked = false;
        var checks = Run(Probes(_ => { asked = true; return [Link(PeerPaths.Lan, 1)]; }), new OrchestratorSettings());

        Assert.That(checks.Single(c => c.Name == "path rig").Detail, Does.Contain("tailscale in 3 ms"));
        Assert.That(checks.Select(c => c.Name), Does.Contain("tailscale").And.Contain("ping rig"));
        Assert.That(asked, Is.False);
    }

    [Test]
    public void Doctor_Both_PrefersAnOpenLink_AndFallsBackToTailscaleWhenTheLinkIsDown()
    {
        var up = Run(Probes(_ => [Link(PeerPaths.Direct, 5)]), With(MeshTransportChoice.Both));
        Assert.That(up.Single(c => c.Name == "path rig").Detail, Does.Contain("direct in 5 ms"));
        Assert.That(up.Select(c => c.Name), Does.Contain("ping rig"));

        var down = Run(Probes(_ => [Link(PeerPaths.Direct, 5, open: false)]), With(MeshTransportChoice.Both));
        Assert.That(down.Single(c => c.Name == "path rig").Detail, Does.Contain("tailscale in 3 ms"));
    }

    [Test]
    public void Doctor_MindAttic_NoLinkOrNoGateway_FailsThePath()
    {
        var checks = Run(Probes(_ => null), With(MeshTransportChoice.MindAttic));
        var check = checks.Single(c => c.Name == "path rig");
        Assert.That(check.Verdict, Is.EqualTo(Verdict.Fail));
        Assert.That(ExitCode(checks), Is.EqualTo(2));
    }

    [Test]
    public void For_WalksTheSelectedKindsInOrder()
    {
        MeshDoctor.Pong pong = new("100.64.0.7", "192.0.2.4:41641", 7);
        IReadOnlyList<MeshPaths.Link> links = [Link(PeerPaths.Relay, 42)];

        Assert.That(MeshPaths.For(MeshTransportChoice.Tailscale, "RIG", links, () => pong), Is.EqualTo(new MeshPaths.PeerPath("RIG", MeshPaths.Tailscale, 7)));
        Assert.That(MeshPaths.For(MeshTransportChoice.MindAttic, "RIG", links, () => pong).Label, Is.EqualTo("relay in 42 ms"));
        Assert.That(MeshPaths.For(MeshTransportChoice.Both, "rig", links, () => pong).Path, Is.EqualTo(PeerPaths.Relay));
        Assert.That(MeshPaths.For(MeshTransportChoice.MindAttic, "other", links, () => pong).Label, Is.EqualTo("unreachable"));
    }

    [Test]
    public void Of_NamesEachLinkByTheTransportOverlaysMachine_AndReportsItsPathKindAndRtt()
    {
        var link = new FakeLink("NODE-RIG", PeerPaths.RelayWs, TimeSpan.FromMilliseconds(31));
        var unnamed = new FakeLink("NODE-NEW", PeerPaths.Overlay, TimeSpan.FromMilliseconds(4));
        var rows = MeshPaths.Of([link, unnamed], [new MeshOverlayPeer("rig", "NODE-RIG", [], true, null, null, "rig")]);

        Assert.That(rows, Is.EqualTo(new[]
        {
            new MeshPaths.Link("NODE-RIG", "rig", PeerPaths.Relay, 31, true),
            new MeshPaths.Link("NODE-NEW", "NODE-NEW", MeshPaths.Tailscale, 4, true),
        }));
    }

    private sealed class FakeLink(string peer, string path, TimeSpan rtt) : IPeerLink
    {
        public string PeerNodeId => peer;
        public string DialledBy => peer;
        public bool IsOpen => true;
        public Task<string> Closed => new TaskCompletionSource<string>().Task;
        public PeerLinkMetrics Metrics => new(rtt, 0, 0, "fake", path);
        public ValueTask<Stream> OpenStreamAsync(CancellationToken cancel = default) => throw new NotSupportedException();
        public ValueTask<Stream> AcceptStreamAsync(CancellationToken cancel = default) => throw new NotSupportedException();
        public void ReportRtt(TimeSpan rtt) { }
        public ValueTask CloseAsync(string reason) => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
