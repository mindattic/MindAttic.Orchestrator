using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Settings;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T3793: the rendezvous address setting and its Gateway arguments; with fakes for the rendezvous and the dial, a
/// member is dialled on its LAN hint first, a registration carries the echo's view of the punch port, a punch signal from the other
/// side is answered and adopted, and the roster is kept from or offered to the rendezvous, whichever is newer (M.ORCH-T3792).</summary>
public sealed class MeshTraversalTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    [TestCase("", null)]
    [TestCase("rdv.example.com", "https://rdv.example.com:7446/")]
    [TestCase("rdv.example.com:9000", "https://rdv.example.com:9000/")]
    [TestCase("https://rdv.example.com:443", "https://rdv.example.com/")]
    [TestCase("203.0.113.4", "https://203.0.113.4:7446/")]
    [TestCase("http://rdv.example.com", null)]
    [TestCase("rdv.example.com/path", null)]
    [TestCase("bad host", null)]
    public void RendezvousAddressIsHostOrHostAndPort(string text, string? expected) =>
        Assert.That(MeshTraversalOptions.RendezvousAddress(text, 7446)?.ToString(), Is.EqualTo(expected));

    [TestCase("", "")]
    [TestCase("a.example.com", "https://a.example.com:7446/")]
    [TestCase(" a.example.com, b.example.com:9000 ,a.example.com:7446,", "https://a.example.com:7446/ https://b.example.com:9000/")]
    [TestCase("a.example.com,bad host", "")]
    public void RendezvousAddressesAreInOrderOrNoneWhenOneIsBad(string text, string expected) =>
        Assert.That(string.Join(' ', MeshTraversalOptions.RendezvousAddresses(text, 7446)), Is.EqualTo(expected));

    [Test]
    public async Task TheNextRendezvousIsUsedWhenOneFailsAndTheEarlierWhenItIsBack()
    {
        FakeRendezvous first = new() { Down = true }, second = new();
        using var list = new RendezvousList([new(new Uri("https://a:7446/"), first), new(new Uri("https://b:7446/"), second)],
            TimeSpan.FromSeconds(1), TimeSpan.Zero, _ => { });
        var polling = list.SignalsAsync(TimeSpan.FromMinutes(1));

        await list.RegisterAsync([], null);
        Assert.That(list.Address.Host, Is.EqualTo("b"));
        await list.PunchAsync("PEER");
        Assert.That(second.Punched, Is.EqualTo(new[] { "PEER" }));

        await list.RegisterAsync([], null);
        Assert.That(list.Address.Host, Is.EqualTo("b"), "the first is still down");

        first.Down = false;
        first.Signals.Enqueue(new PunchSignal("session-1", "PEER", [], null, DateTimeOffset.UtcNow));
        await list.RegisterAsync([], null);
        Assert.That(list.Address.Host, Is.EqualTo("a"));
        Assert.That((await polling.WaitAsync(Wait)).Single().PeerNodeId, Is.EqualTo("PEER"), "a waiting poll follows the node");
    }

    [Test]
    public void WithEveryRendezvousDownRegisteringFailsNamingEach()
    {
        using var list = new RendezvousList([new(new Uri("https://a:7446/"), new FakeRendezvous { Down = true }), new(new Uri("https://b:7446/"), new FakeRendezvous { Down = true })],
            TimeSpan.FromSeconds(1), TimeSpan.Zero, _ => { });
        Assert.That(async () => await list.RegisterAsync([], null), Throws.InstanceOf<IOException>().With.Message.Contains("a:7446").And.Message.Contains("b:7446"));
        Assert.That(list.Address.Host, Is.EqualTo("a"));
    }

    [Test]
    public void TheDaemonPassesTraversalSettingsToTheGateway()
    {
        var settings = new OrchestratorSettings { MeshRendezvous = "rdv.example.com:7500", MeshRendezvousRegisterSeconds = 30, MeshRendezvousAnswerSeconds = 4, MeshRendezvousReturnSeconds = 90, MeshLanDiscovery = false, MeshPunchPort = 7600 };
        var traversal = MeshTraversalOptions.From(settings);
        Assert.That(new GatewaySettings().Arguments(), Has.No.Member("--mesh-rendezvous"));
        Assert.That(new GatewaySettings { MeshTraversal = MeshTraversalOptions.Default }.Arguments(), Has.No.Member("--mesh-rendezvous-port"));
        var args = new GatewaySettings { MeshTraversal = traversal }.Arguments();
        var options = GatewayOptions.Parse(args, out var error);
        Assert.That(error, Is.Empty);
        Assert.That(options!.MeshTraversal, Is.EqualTo(traversal));
        Assert.That(options.MeshTraversal.RendezvousUris.Select(u => u.ToString()), Is.EqualTo(new[] { "https://rdv.example.com:7500/" }));
        Assert.That(GatewayOptions.Parse(["serve", "--mesh-rendezvous", "not a host"], out _), Is.Null);
    }

    [Test]
    public async Task AMemberIsDialledOnItsLanHintFirst()
    {
        var rendezvous = new FakeRendezvous();
        var dialled = new ConcurrentQueue<PeerCandidate>();
        var traversal = Make(rendezvous, dial: c =>
        {
            dialled.Enqueue(c);
            return c.Path == PeerPaths.Lan ? new FakeLink(c.Path) : throw new IOException("no route");
        });
        traversal.Hint(new LanPeerHint("PEER", [IPAddress.Parse("10.0.0.5")], 7445, new byte[32], DateTimeOffset.UtcNow));

        var link = await traversal.DialAsync(Member(), CancellationToken.None);

        Assert.That(link.Metrics.Path, Is.EqualTo(PeerPaths.Lan));
        Assert.That(dialled.First().EndPoint, Is.EqualTo(IPEndPoint.Parse("10.0.0.5:7445")));
        Assert.That(rendezvous.Punched, Is.EqualTo(new[] { "PEER" }));
    }

    [Test]
    public async Task AStaleLanHintIsDropped()
    {
        var traversal = Make(new FakeRendezvous());
        traversal.Hint(new LanPeerHint("PEER", [IPAddress.Parse("10.0.0.5")], 7445, new byte[32], DateTimeOffset.UtcNow - LanDiscovery.MaxAge - TimeSpan.FromSeconds(1)));
        Assert.That(traversal.HintFor("PEER"), Is.Null);
        var candidates = await traversal.CandidatesAsync(Member(), CancellationToken.None);
        Assert.That(candidates.Select(c => c.Path), Is.EqualTo(new[] { PeerPaths.Overlay }));
    }

    [Test]
    public async Task ARegistrationCarriesTheEchoedPunchAddress()
    {
        var rendezvous = new FakeRendezvous();
        var traversal = Make(rendezvous, observe: IPEndPoint.Parse("203.0.113.9:40000"));

        var reflexive = await traversal.RegisterOnceAsync(null, CancellationToken.None);

        Assert.That(reflexive, Is.EqualTo(IPEndPoint.Parse("203.0.113.9:40000")));
        Assert.That(rendezvous.Registrations, Has.Count.EqualTo(2));
        Assert.That(rendezvous.Registrations[0].Select(c => c.Addr), Is.EqualTo(new[] { "192.168.1.20:7445" }));
        Assert.That(rendezvous.Registrations[1].Select(c => c.Addr), Is.EquivalentTo(new[] { "192.168.1.20:7445", "203.0.113.9:7445", "203.0.113.9:40000" }));

        await traversal.RegisterOnceAsync(reflexive, CancellationToken.None);
        Assert.That(rendezvous.Registrations, Has.Count.EqualTo(3), "an unchanged echo isn't registered twice");
        Assert.That(traversal.Status, Has.Property("Registered").True.And.Property("Reflexive").EqualTo("203.0.113.9:40000"));

        rendezvous.Down = true;
        Assert.That(async () => await traversal.RegisterOnceAsync(reflexive, CancellationToken.None), Throws.InstanceOf<HttpRequestException>());
        Assert.That(traversal.Status, Has.Property("Registered").False.And.Property("Problem").EqualTo("down"));
    }

    [Test]
    public async Task APunchSignalFromTheOtherSideIsAnsweredAndAdopted()
    {
        var rendezvous = new FakeRendezvous();
        rendezvous.Signals.Enqueue(new PunchSignal("session-1", "PEER", [new RendezvousCandidate("public", "198.51.100.7:7445")], null, DateTimeOffset.UtcNow));
        var adopted = new TaskCompletionSource<IPeerLink>(TaskCreationOptions.RunContinuationsAsynchronously);
        var traversal = Make(rendezvous, dial: c => c.Path == PeerPaths.Direct ? new FakeLink(c.Path) : throw new IOException("no"),
            adopt: l => adopted.TrySetResult(l));
        using var stop = new CancellationTokenSource();

        traversal.Start(stop.Token);
        var link = await adopted.Task.WaitAsync(Wait);
        await stop.CancelAsync();

        Assert.That(link.Metrics.Path, Is.EqualTo(PeerPaths.Direct));
    }

    [Test]
    public async Task ANewerRosterAtTheRendezvousIsKeptHere()
    {
        var rendezvous = new FakeRendezvous { Roster = Roster(5) };
        RevocationList? kept = null;
        var applied = 0;
        var traversal = Make(rendezvous, held: Roster(3), keep: r => { kept = r; return null; }, rosterKept: () => { applied++; return Task.CompletedTask; });

        await traversal.SyncRosterAsync(CancellationToken.None);

        Assert.That(kept?.Read()?.Version, Is.EqualTo(5));
        Assert.That(applied, Is.EqualTo(1));
        Assert.That(rendezvous.Offered, Is.Empty);
    }

    [Test]
    public async Task ANewerRosterHereIsOfferedToTheRendezvous()
    {
        var rendezvous = new FakeRendezvous { Roster = Roster(2) };
        var traversal = Make(rendezvous, held: Roster(4), keep: _ => throw new AssertionException("nothing to keep"));

        await traversal.SyncRosterAsync(CancellationToken.None);
        rendezvous.Roster = null;
        await traversal.SyncRosterAsync(CancellationToken.None);
        rendezvous.Roster = Roster(4);
        await traversal.SyncRosterAsync(CancellationToken.None);

        Assert.That(rendezvous.Offered.Select(r => r.Read()?.Version), Is.EqualTo(new long?[] { 4, 4 }));
    }

    private static RosterMember Member() => new("PEER", "peer-machine", [RosterMember.Node], "", DateTimeOffset.UtcNow, "test");

    private static RevocationList Roster(long version) =>
        new(JsonSerializer.Serialize(new RosterBody("mesh", version, [], []), new JsonSerializerOptions(JsonSerializerDefaults.Web)), "signer", "signature");

    private static MeshTraversal Make(FakeRendezvous rendezvous, Func<PeerCandidate, IPeerLink>? dial = null, Action<IPeerLink>? adopt = null,
        IPEndPoint? observe = null, RevocationList? held = null, Func<RevocationList, string?>? keep = null, Func<Task>? rosterKept = null)
    {
        var options = MeshTraversalOptions.Default with
        {
            Register = TimeSpan.FromSeconds(5),
            Paths = PathOptions.Default with { PunchTimeout = TimeSpan.FromSeconds(2) },
        };
        return new MeshTraversal(options, 7445, rendezvous,
            _ => (candidate, _) => Task.FromResult((dial ?? (c => throw new IOException($"no {c.Path}")))(candidate)),
            _ => null,
            adopt ?? (_ => { }),
            _ => Task.FromResult(observe),
            () => [IPAddress.Parse("192.168.1.20")],
            (_, _) => Task.FromResult<IReadOnlyList<IPEndPoint>>([IPEndPoint.Parse("100.64.0.9:7445")]),
            () => held,
            keep ?? (_ => "not kept"),
            rosterKept ?? (() => Task.CompletedTask),
            _ => { });
    }

    private sealed class FakeRendezvous : IRendezvousClient
    {
        public bool Down { get; set; }
        public List<IReadOnlyList<RendezvousCandidate>> Registrations { get; } = [];
        public ConcurrentQueue<string> Punched { get; } = new();
        public ConcurrentQueue<PunchSignal> Signals { get; } = new();
        public List<RevocationList> Offered { get; } = [];
        public X509Certificate2? ServerCertificate => null;
        public RevocationList? Roster { get; set; }

        public Task<IPEndPoint?> RegisterAsync(IReadOnlyList<RendezvousCandidate> candidates, string? natHint, CancellationToken cancel = default)
        {
            if (Down) throw new HttpRequestException("down");
            Registrations.Add(candidates);
            return Task.FromResult<IPEndPoint?>(null);
        }

        public Task<string?> OfferRosterAsync(RevocationList roster, CancellationToken cancel = default)
        {
            Offered.Add(roster);
            return Task.FromResult<string?>(null);
        }

        public Task<PunchSignal?> PunchAsync(string peerNodeId, CancellationToken cancel = default)
        {
            Punched.Enqueue(peerNodeId);
            return Task.FromResult<PunchSignal?>(null);
        }

        public async Task<IReadOnlyList<PunchSignal>> SignalsAsync(TimeSpan wait, CancellationToken cancel = default)
        {
            if (Signals.TryDequeue(out var signal)) return [signal];
            await Task.Delay(wait, cancel);
            return [];
        }

        public void Dispose() { }
    }

    private sealed class FakeLink(string path) : PeerLink("PEER", "SELF", "fake", path, TimeSpan.Zero)
    {
        public override ValueTask<Stream> OpenStreamAsync(CancellationToken cancel = default) => throw new NotSupportedException();
        public override ValueTask<Stream> AcceptStreamAsync(CancellationToken cancel = default) => throw new NotSupportedException();

        public override ValueTask CloseAsync(string reason)
        {
            MarkClosed(reason);
            return ValueTask.CompletedTask;
        }
    }
}
