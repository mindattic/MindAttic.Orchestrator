using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2589: the admission behind <c>/mesh/join</c>. The nonce must be the joiner's own, fresh; then each side ends
/// with the other as a peer remote, pinned from the other's own <c>mesh_members</c> row, holding a key the other minted.</summary>
[Category("Mesh")]
public sealed class MeshJoinTests
{
    private static readonly string AlphaPin = new('A', 64), BetaPin = new('B', 64);
    private MeshConfig? alpha;
    private string? database;

    [OneTimeSetUp]
    public void OneTimeSetUp() => alpha = MeshTestDb.Create("alpha", out database!);

    [OneTimeTearDown]
    public void OneTimeTearDown() => MeshTestDb.Drop(alpha, database);

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mesh-join-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
    }

    private MeshMembers Alpha => new(alpha!);
    private MeshMembers Beta => new(alpha! with { Machine = "beta" });

    [SetUp]
    public void SetUp()
    {
        Alpha.List();
        MeshTestDb.Exec(alpha!, "DELETE dbo.mesh_members;");
        Alpha.Serve("https://100.64.0.1:7443", AlphaPin);
        Beta.Serve("https://100.64.0.2:7443", BetaPin);
    }

    [Test]
    public void Both_sides_end_with_a_peer_remote()
    {
        using var alphaGateway = new TempDir();
        using var betaGateway = new TempDir();
        var nonce = Beta.NewJoinNonce();
        var keyForAlpha = TermPeerKeys.Mint("alpha", DateTime.UtcNow, betaGateway.Path);

        var refusal = MeshJoin.Admit(Alpha, "beta", nonce, keyForAlpha, 10, alphaGateway.Path, DateTime.UtcNow, out var keyForBeta, out var betaOnAlpha);
        Assert.That(refusal, Is.Null);
        Assert.That(keyForBeta, Does.StartWith(TermPeerKeys.Prefix));
        TermPeerKeys.TryRead(alphaGateway.Path, out var alphaKeys);
        Assert.That(TermPeerKeys.Match(alphaKeys, keyForBeta), Is.EqualTo("beta"), "alpha's gateway takes the key it minted for beta");
        Assert.That(betaOnAlpha!.Name, Is.EqualTo("beta"));
        Assert.That(betaOnAlpha.Url, Is.EqualTo("https://100.64.0.2:7443"));
        Assert.That(betaOnAlpha.CertSha256, Is.EqualTo(BetaPin), "the pin beta wrote on its own row");
        Assert.That(GatewayRemotes.PeerKey(betaOnAlpha), Is.EqualTo(keyForAlpha));

        var alphaOnBeta = MeshJoin.PeerRemote(Beta.Find("alpha")!, keyForBeta!);
        Assert.That(alphaOnBeta.CertSha256, Is.EqualTo(AlphaPin));
        Assert.That(GatewayRemotes.PeerKey(alphaOnBeta), Is.EqualTo(keyForBeta));
        TermPeerKeys.TryRead(betaGateway.Path, out var betaKeys);
        Assert.That(TermPeerKeys.Match(betaKeys, GatewayRemotes.PeerKey(betaOnAlpha)), Is.EqualTo("alpha"));
    }

    [Test]
    public void A_nonce_admits_once_and_a_fresh_one_replaces_the_key()
    {
        using var gateway = new TempDir();
        var nonce = Beta.NewJoinNonce();
        Assert.That(MeshJoin.Admit(Alpha, "beta", nonce, TermPeerKeys.Prefix + "x", 10, gateway.Path, DateTime.UtcNow, out var first, out _), Is.Null);
        Assert.That(MeshJoin.Admit(Alpha, "beta", nonce, TermPeerKeys.Prefix + "y", 10, gateway.Path, DateTime.UtcNow, out var replayed, out _),
            Does.Contain("nonce"), "a spent nonce is refused");
        Assert.That(replayed, Is.Null);

        Assert.That(MeshJoin.Admit(Alpha, "beta", Beta.NewJoinNonce(), TermPeerKeys.Prefix + "z", 10, gateway.Path, DateTime.UtcNow, out var second, out _), Is.Null,
            "a machine that proves itself with a fresh nonce pairs again (reinstall, stale key)");
        TermPeerKeys.TryRead(gateway.Path, out var keys);
        Assert.That(TermPeerKeys.Match(keys, second), Is.EqualTo("beta"));
        Assert.That(TermPeerKeys.Match(keys, first), Is.Null, "the key it held before is replaced");
    }

    [Test]
    public void Of_two_unpaired_machines_the_lower_name_pairs_and_the_other_waits_its_yield()
    {
        var at = new DateTime(2026, 12, 2, 12, 0, 0);
        var pairer = new MeshLeases.Pairer(_ => { });
        Assert.That(pairer.Initiates("alpha", "beta", at, 900), Is.True);
        Assert.That(pairer.Initiates("beta", "alpha", at, 900), Is.False);
        Assert.That(pairer.Initiates("beta", "alpha", at.AddSeconds(899), 900), Is.False);
        Assert.That(pairer.Initiates("beta", "alpha", at.AddSeconds(900), 900), Is.True, "alpha never came, so beta pairs itself");
    }

    [Test]
    public void A_mismatched_nonce_is_refused_and_mints_nothing()
    {
        using var gateway = new TempDir();
        Beta.NewJoinNonce();
        var refusal = MeshJoin.Admit(Alpha, "beta", new string('0', 64), TermPeerKeys.Prefix + "x", 10, gateway.Path, DateTime.UtcNow, out var key, out var remote);
        Assert.That(refusal, Does.Contain("nonce"));
        Assert.That(key, Is.Null);
        Assert.That(remote, Is.Null);
        Assert.That(TermPeerKeys.List(gateway.Path), Is.Empty);
    }

    [Test]
    public void A_stale_nonce_is_refused()
    {
        using var gateway = new TempDir();
        var nonce = Beta.NewJoinNonce();
        MeshTestDb.Exec(alpha!, "UPDATE dbo.mesh_members SET join_nonce_at = DATEADD(MINUTE, -11, SYSUTCDATETIME()) WHERE machine = N'beta';");
        Assert.That(MeshJoin.Admit(Alpha, "beta", nonce, TermPeerKeys.Prefix + "x", 10, gateway.Path, DateTime.UtcNow, out _, out _), Does.Contain("nonce"));
    }

    [Test]
    public void Another_machines_nonce_is_refused()
    {
        using var gateway = new TempDir();
        var alphaNonce = Alpha.NewJoinNonce();
        Assert.That(MeshJoin.Admit(Alpha, "beta", alphaNonce, TermPeerKeys.Prefix + "x", 10, gateway.Path, DateTime.UtcNow, out _, out _), Is.Not.Null);
    }

    /// <summary>A join call that runs <paramref name="host"/>'s admission directly, as its gateway's /mesh/join would.</summary>
    private static MeshJoin.JoinCall Direct(MeshMembers host, string hostGateway, List<GatewayRemote> hostRemotes) => (peer, machine, nonce, key, _) =>
    {
        var refusal = MeshJoin.Admit(host, machine, nonce, key, 10, hostGateway, DateTime.UtcNow, out var minted, out var remote);
        if (remote is not null) hostRemotes.Add(remote);
        return Task.FromResult((minted, refusal));
    };

    [Test]
    public async Task Join_pairs_both_ways_and_running_it_again_changes_nothing()
    {
        using var alphaGateway = new TempDir();
        using var betaGateway = new TempDir();
        List<GatewayRemote> onAlpha = [], onBeta = [];
        var results = await MeshJoin.PairAsync(Beta, onBeta, false, Direct(Alpha, alphaGateway.Path, onAlpha), onBeta.Add, betaGateway.Path, CancellationToken.None);
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].Ok, Is.True, results[0].Problem);
        Assert.That(onBeta.Single().Name, Is.EqualTo("alpha"));
        Assert.That(onAlpha.Single().Name, Is.EqualTo("beta"));
        TermPeerKeys.TryRead(alphaGateway.Path, out var alphaKeys);
        Assert.That(TermPeerKeys.Match(alphaKeys, GatewayRemotes.PeerKey(onBeta[0])), Is.EqualTo("beta"));
        TermPeerKeys.TryRead(betaGateway.Path, out var betaKeys);
        Assert.That(TermPeerKeys.Match(betaKeys, GatewayRemotes.PeerKey(onAlpha[0])), Is.EqualTo("alpha"));

        var again = await MeshJoin.PairAsync(Beta, onBeta, false, Direct(Alpha, alphaGateway.Path, onAlpha), onBeta.Add, betaGateway.Path, CancellationToken.None);
        Assert.That(again, Is.Empty);
        Assert.That(onBeta, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task A_refused_join_keeps_nothing_and_revokes_the_fresh_key()
    {
        using var gateway = new TempDir();
        List<GatewayRemote> kept = [];
        MeshJoin.JoinCall refuse = (_, _, _, _, _) => Task.FromResult<(string?, string?)>((null, "403: refused"));
        var results = await MeshJoin.PairAsync(Beta, kept, false, refuse, kept.Add, gateway.Path, CancellationToken.None);
        Assert.That(results.Single().Ok, Is.False);
        Assert.That(kept, Is.Empty);
        Assert.That(TermPeerKeys.List(gateway.Path).All(k => !k.IsLive), Is.True);
    }

    [Test]
    public async Task The_daemons_pairer_pairs_with_a_new_live_member_and_logs_a_lost_one()
    {
        using var alphaGateway = new TempDir();
        using var betaGateway = new TempDir();
        new MeshMembers(alpha! with { Machine = "gamma" }).Serve("https://100.64.0.3:7443", null);
        MeshTestDb.Exec(alpha!, "UPDATE dbo.mesh_members SET last_seen = DATEADD(SECOND, -700, SYSUTCDATETIME()) WHERE machine = N'gamma';");
        List<GatewayRemote> onAlpha = [], onBeta = [];
        var pairer = new MeshLeases.Pairer(onBeta.Add, gatewayDirectory: betaGateway.Path);

        var lines = await pairer.Pass(Beta, onBeta, Direct(Alpha, alphaGateway.Path, onAlpha), 600);
        Assert.That(onBeta.Select(r => r.Name), Is.EqualTo(new[] { "alpha" }), "M.ORCH-T2592: the live member is paired, the lost one isn't");
        Assert.That(lines.Select(l => l.Line), Has.Some.StartsWith("mesh: GAMMA unreachable since "));
        Assert.That(lines.Select(l => l.Line), Has.Some.EqualTo("mesh: paired with alpha; its CLIs show on the Team Wall"));

        var again = await pairer.Pass(Beta, onBeta, Direct(Alpha, alphaGateway.Path, onAlpha), 600);
        Assert.That(again, Is.Empty, "nothing new: no pairing, and the lost member is logged once");
    }

    [Test]
    public async Task A_peer_that_refused_this_machines_key_is_paired_again_at_most_once_per_repair_window()
    {
        using var alphaGateway = new TempDir();
        using var betaGateway = new TempDir();
        List<GatewayRemote> onAlpha = [], onBeta = [];
        await MeshJoin.PairAsync(Beta, onBeta, false, Direct(Alpha, alphaGateway.Path, onAlpha), onBeta.Add, betaGateway.Path, CancellationToken.None);
        var stale = onBeta.Single();
        List<string> refusing = ["alpha"], cleared = [];
        var pairer = new MeshLeases.Pairer(onBeta.Add, gatewayDirectory: betaGateway.Path, refusedPeers: () => refusing, repairedPeer: cleared.Add);

        var lines = await pairer.Pass(Beta, [stale], Direct(Alpha, alphaGateway.Path, onAlpha), 600, yieldSeconds: 900, repairMinutes: 30);
        Assert.That(lines.Select(l => l.Line), Has.Some.EqualTo("mesh: paired with alpha again; it had refused this machine's peer key"),
            "M.ORCH-T2602: beta sorts above alpha, yet the refused side pairs again at once");
        Assert.That(cleared, Is.EqualTo(new[] { "alpha" }));
        Assert.That(GatewayRemotes.PeerKey(onBeta.Last()), Is.Not.EqualTo(GatewayRemotes.PeerKey(stale)), "a fresh key from alpha");

        var again = await pairer.Pass(Beta, [stale], Direct(Alpha, alphaGateway.Path, onAlpha), 600, yieldSeconds: 900, repairMinutes: 30);
        Assert.That(again, Is.Empty, "within MeshRepairMinutes the same peer isn't paired again");
        Assert.That(onBeta, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task A_refusal_is_not_believed_while_the_key_held_here_still_works()
    {
        using var alphaGateway = new TempDir();
        using var betaGateway = new TempDir();
        List<GatewayRemote> onAlpha = [], onBeta = [];
        await MeshJoin.PairAsync(Beta, onBeta, false, Direct(Alpha, alphaGateway.Path, onAlpha), onBeta.Add, betaGateway.Path, CancellationToken.None);
        var held = onBeta.Single();
        List<string> refusing = ["alpha"], cleared = [];
        List<GatewayRemote> asked = [];
        var pairer = new MeshLeases.Pairer(onBeta.Add, gatewayDirectory: betaGateway.Path, refusedPeers: () => refusing, repairedPeer: cleared.Add,
            keyWorks: r => { asked.Add(r); return Task.FromResult(true); });

        var lines = await pairer.Pass(Beta, [held], Direct(Alpha, alphaGateway.Path, onAlpha), 600, yieldSeconds: 900, repairMinutes: 30);
        Assert.That(asked.Select(r => r.Name), Is.EqualTo(new[] { "alpha" }), "M.ORCH-T2821: the key held here is the one tried");
        Assert.That(onBeta, Has.Count.EqualTo(1), "a stale client's refusal never re-keys the peer");
        Assert.That(cleared, Is.EqualTo(new[] { "alpha" }));
        Assert.That(lines.Select(l => l.Line), Has.Some.StartsWith("mesh: alpha still takes this machine's peer key"));
    }

    [Test]
    public async Task A_member_on_another_protocol_is_neither_paired_nor_admitted()
    {
        using var gateway = new TempDir();
        MeshTestDb.Exec(alpha!, $"UPDATE dbo.mesh_members SET protocol = {MeshClaims.Protocol + 1} WHERE machine = N'alpha';");
        List<GatewayRemote> kept = [];
        Assert.That(await MeshJoin.PairAsync(Beta, kept, false, Direct(Alpha, gateway.Path, []), kept.Add, gateway.Path, CancellationToken.None), Is.Empty);

        var nonce = Alpha.NewJoinNonce();
        Assert.That(MeshJoin.Admit(Beta, "alpha", nonce, TermPeerKeys.Prefix + "x", 10, gateway.Path, DateTime.UtcNow, out _, out _),
            Does.StartWith("ALPHA needs update"), "M.ORCH-T2568");
    }

    [Test]
    public void WithRemote_replaces_a_remote_of_the_same_name()
    {
        var first = new GatewayRemote { Name = "beta", Url = "https://100.64.0.2:7443" };
        var second = first with { Url = "https://100.64.0.9:7443" };
        var settings = MeshJoin.WithRemote(MeshJoin.WithRemote(new GatewaySettings(), first), second);
        Assert.That(settings.Remotes, Has.Count.EqualTo(1));
        Assert.That(settings.Remotes[0].Url, Is.EqualTo("https://100.64.0.9:7443"));
    }
}
