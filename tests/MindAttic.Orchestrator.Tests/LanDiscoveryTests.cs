using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MindAttic.Orchestrator.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3699: nodes announce {mesh, NodeId, port, certificate fingerprint, addresses, time} signed with their node key;
/// a receiver keeps only fresh, newer announcements a member signed, and the dialled peer must still prove at TLS that it is the
/// NodeId announced.</summary>
public sealed class LanDiscoveryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly IPAddress Source = IPAddress.Parse("192.168.1.20");

    private sealed class Node(Mesh mesh, string machine)
    {
        public readonly ECDsa Key = NodeKeys.Create();
        public X509Certificate2 Cert => cert ??= NodeCertificate.Issue(mesh.Issuer, new PublicKey(Key), machine, mesh.MeshId, Now);
        private X509Certificate2? cert;
        public string NodeId => NodeKeys.NodeId(Key);
    }

    private sealed class Mesh
    {
        public readonly X509Certificate2 Root, Issuer;
        public readonly string MeshId;
        public readonly Dictionary<string, X509Certificate2> Members = new();

        public Mesh()
        {
            using var rootKey = NodeKeys.Create();
            using var issuerKey = NodeKeys.Create();
            Root = MeshCa.CreateRoot(rootKey, Now);
            Issuer = MeshCa.CreateIssuer(Root, issuerKey, "ISSUER", Now);
            MeshId = MeshCa.MeshId(Root);
        }

        public Node Join(string machine)
        {
            var node = new Node(this, machine);
            Members[node.NodeId] = node.Cert;
            return node;
        }

        public LanDiscovery Discovery(Node self) =>
            new(Root, self.Key, self.Cert, id => Members.GetValueOrDefault(id), new PeerValidator(Root));
    }

    [Test]
    public void An_announcement_round_trips_through_its_bytes()
    {
        var mesh = new Mesh();
        var a = mesh.Join("A");
        var addresses = new[] { IPAddress.Parse("192.168.1.20"), IPAddress.Parse("fe80::1") };
        var parsed = LanDiscovery.Parse(mesh.Discovery(a).Announce(7445, addresses, Now));

        Assert.That(parsed, Is.Not.Null);
        Assert.That(parsed!.NodeId, Is.EqualTo(a.NodeId));
        Assert.That(parsed.Port, Is.EqualTo(7445));
        Assert.That(parsed.CertFingerprint, Is.EqualTo(LanDiscovery.Fingerprint(a.Cert)));
        Assert.That(parsed.Addresses, Is.EqualTo(addresses));
        Assert.That(parsed.UnixTime, Is.EqualTo(Now.ToUnixTimeSeconds()));
        Assert.That(parsed.MeshTag, Is.EqualTo(Convert.FromHexString(mesh.MeshId)));
    }

    [Test]
    public void Other_traffic_and_cut_or_padded_packets_dont_parse()
    {
        var mesh = new Mesh();
        var packet = mesh.Discovery(mesh.Join("A")).Announce(7445, [Source], Now);

        Assert.That(LanDiscovery.Parse("hello"u8), Is.Null);
        Assert.That(LanDiscovery.Parse(packet.AsSpan(0, packet.Length - 1)), Is.Null);
        Assert.That(LanDiscovery.Parse([.. packet[..^64], 0, .. packet[^64..]]), Is.Null);
    }

    [Test]
    public void A_members_fresh_announcement_becomes_a_hint_with_its_source_first()
    {
        var mesh = new Mesh();
        Node a = mesh.Join("A"), b = mesh.Join("B");
        var packet = mesh.Discovery(a).Announce(7445, [IPAddress.Parse("10.0.0.5")], Now);

        var hint = mesh.Discovery(b).Receive(packet, Source, Now.AddSeconds(3));

        Assert.That(hint, Is.Not.Null);
        Assert.That(hint!.NodeId, Is.EqualTo(a.NodeId));
        Assert.That(hint.Port, Is.EqualTo(7445));
        Assert.That(hint.Addresses, Is.EqualTo(new[] { Source, IPAddress.Parse("10.0.0.5") }));
    }

    [Test]
    public void A_tampered_announcement_fails_its_signature()
    {
        var mesh = new Mesh();
        Node a = mesh.Join("A"), b = mesh.Join("B");
        var packet = mesh.Discovery(a).Announce(7445, [Source], Now);
        var portAt = 4 + 1 + 8 + 1 + a.NodeId.Length;
        packet[portAt + 1] ^= 1;

        Assert.That(mesh.Discovery(b).Verify(LanDiscovery.Parse(packet)!, Now), Is.EqualTo("bad signature"));
    }

    [Test]
    public void Another_meshes_a_non_members_and_ones_own_announcements_are_dropped()
    {
        var mesh = new Mesh();
        var other = new Mesh();
        Node a = mesh.Join("A"), b = mesh.Join("B");
        var stranger = new Node(mesh, "STRANGER");
        var receiver = mesh.Discovery(b);

        Assert.That(receiver.Verify(LanDiscovery.Parse(other.Discovery(other.Join("X")).Announce(7445, [], Now))!, Now), Is.EqualTo("another mesh"));
        Assert.That(receiver.Verify(LanDiscovery.Parse(mesh.Discovery(stranger).Announce(7445, [], Now))!, Now), Is.EqualTo("not a member"));
        Assert.That(receiver.Verify(LanDiscovery.Parse(receiver.Announce(7445, [], Now))!, Now), Is.EqualTo("this node's own"));
        Assert.That(receiver.Verify(LanDiscovery.Parse(mesh.Discovery(a).Announce(7445, [], Now))!, Now), Is.Null);
    }

    [Test]
    public void A_key_that_isnt_the_members_cant_sign_for_it()
    {
        var mesh = new Mesh();
        Node a = mesh.Join("A"), b = mesh.Join("B");
        using var forger = NodeKeys.Create();
        var forged = LanDiscovery.Encode(Convert.FromHexString(mesh.MeshId), forger, 7445, LanDiscovery.Fingerprint(a.Cert), [], Now.ToUnixTimeSeconds());
        var parsed = LanDiscovery.Parse(forged)!;
        var claimingA = parsed with { NodeId = a.NodeId };

        Assert.That(mesh.Discovery(b).Verify(parsed, Now), Is.EqualTo("not a member"));
        Assert.That(mesh.Discovery(b).Verify(claimingA, Now), Is.EqualTo("bad signature"));
    }

    [Test]
    public void Stale_future_and_replayed_announcements_are_dropped()
    {
        var mesh = new Mesh();
        Node a = mesh.Join("A"), b = mesh.Join("B");
        var sender = mesh.Discovery(a);
        var receiver = mesh.Discovery(b);
        var first = LanDiscovery.Parse(sender.Announce(7445, [], Now))!;

        Assert.That(receiver.Verify(first, Now + LanDiscovery.MaxAge + TimeSpan.FromSeconds(1)), Is.EqualTo("too old or from the future"));
        Assert.That(receiver.Verify(first, Now - LanDiscovery.MaxAge - TimeSpan.FromSeconds(1)), Is.EqualTo("too old or from the future"));
        Assert.That(receiver.Verify(first, Now), Is.Null);
        Assert.That(receiver.Verify(first, Now.AddSeconds(5)), Is.EqualTo("not newer than the last"));
        Assert.That(receiver.Verify(LanDiscovery.Parse(sender.Announce(7445, [], Now.AddSeconds(5)))!, Now.AddSeconds(5)), Is.Null);
    }

    [Test]
    public void The_announced_member_passes_at_TLS_connect()
    {
        var mesh = new Mesh();
        Node a = mesh.Join("A"), b = mesh.Join("B");
        var receiver = mesh.Discovery(b);
        var hint = receiver.Receive(mesh.Discovery(a).Announce(7445, [], Now), Source, Now)!;

        Assert.That(receiver.CheckAtConnect(hint, a.Cert, [mesh.Issuer], Now).Ok, Is.True);
    }

    [Test]
    public void A_spoofed_announcement_fails_at_TLS()
    {
        var mesh = new Mesh();
        Node a = mesh.Join("A"), b = mesh.Join("B"), c = mesh.Join("C");
        var receiver = mesh.Discovery(b);
        // A's genuine announcement, relayed by an attacker so B dials the attacker's address instead of A's.
        var hint = receiver.Receive(mesh.Discovery(a).Announce(7445, [], Now), IPAddress.Parse("192.168.1.66"), Now)!;
        Assert.That(hint, Is.Not.Null);

        var outsider = new Mesh();
        var selfMade = outsider.Join("A");
        var outsiderCheck = receiver.CheckAtConnect(hint, selfMade.Cert, [outsider.Issuer], Now);
        Assert.That(outsiderCheck.Ok, Is.False);

        var otherMember = receiver.CheckAtConnect(hint, c.Cert, [mesh.Issuer], Now);
        Assert.That(otherMember.Ok, Is.False);
        Assert.That(otherMember.Reason, Is.EqualTo("the peer isn't the node that was dialled"));

        var reissuedA = NodeCertificate.Issue(mesh.Issuer, new PublicKey(a.Key), "A", mesh.MeshId, Now.AddMinutes(1));
        var stale = receiver.CheckAtConnect(hint, reissuedA, [mesh.Issuer], Now.AddMinutes(1));
        Assert.That(stale.Ok, Is.False);
        Assert.That(stale.Reason, Is.EqualTo("the certificate isn't the one announced"));
    }

    [Test]
    public void The_TLS_callback_refuses_a_spoofed_peer()
    {
        var mesh = new Mesh();
        Node a = mesh.Join("A"), b = mesh.Join("B"), c = mesh.Join("C");
        var receiver = mesh.Discovery(b);
        var hint = receiver.Receive(mesh.Discovery(a).Announce(7445, [], Now), Source, Now)!;
        var callback = receiver.ValidationCallback(hint);

        Assert.That(callback(this, c.Cert, null, System.Net.Security.SslPolicyErrors.None), Is.False);
        Assert.That(callback(this, null, null, System.Net.Security.SslPolicyErrors.RemoteCertificateNotAvailable), Is.False);
    }

    [Test]
    public async Task Turned_off_it_sends_and_listens_to_nothing()
    {
        var mesh = new Mesh();
        var a = mesh.Join("A");
        var found = 0;
        var run = mesh.Discovery(a).RunAsync(false, TimeSpan.FromSeconds(5), 7445, () => [], _ => found++, CancellationToken.None);

        Assert.That(run.IsCompleted, Is.True);
        await run;
        Assert.That(found, Is.Zero);
    }
}
