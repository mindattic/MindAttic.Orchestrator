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
