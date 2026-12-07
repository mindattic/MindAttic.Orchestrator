using System.Net;
using System.Text.Json;
using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// Mesh peer keys (docs/MESH_ARCHITECTURE.md b, M.ORCH-T2556): a peer key mints a token whose subject is the owner and whose scope
/// is peer; that token lists, watches and types like interact, but never reaches /branches or /tickets; a revoked or replaced key
/// mints nothing.
/// </summary>
public sealed partial class GatewayTests
{
    private sealed class OnePeer(string key, string peer) : IPeerKeys
    {
        public bool Revoked { get; set; }
        public string? Match(string? presented) => presented == key && !Revoked ? peer : null;
        public (string Peer, bool Superseded)? Find(string? presented) => presented == key && !Revoked ? (peer, false) : null;
        public bool IsLive(string name) => name == peer && !Revoked;
    }

    private const string PeerKeyText = TermPeerKeys.Prefix + "laptop-key";

    private static async Task<string?> MintAsync(System.Net.Http.HttpClient http, string body)
    {
        var response = await http.PostAsync("/auth/token", Json(body));
        return response.StatusCode == HttpStatusCode.OK
            ? JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("token").GetString()
            : null;
    }

    [Test]
    public async Task A_peer_key_mints_an_owner_token_with_the_peer_scope_whatever_scope_it_asks_for()
    {
        await using var gateway = await StartPeerGatewayAsync();
        using var http = gateway.Server.CreateClient();
        var token = await MintAsync(http, $"{{\"peerKey\":\"{PeerKeyText}\",\"scope\":\"interact\",\"minutes\":60}}");
        var who = gateway.Services.Tokens.Validate(token);
        Assert.That(who?.Subject, Is.EqualTo(Owner));
        Assert.That(who?.Scope, Is.EqualTo(GatewayScopes.Peer));
        Assert.That(who!.ExpiresUtc - DateTime.UtcNow, Is.GreaterThan(TimeSpan.FromMinutes(55)), "a 60-minute token, renewed before it lapses");
    }

    [Test]
    public async Task An_unknown_peer_key_is_refused()
    {
        await using var gateway = await StartPeerGatewayAsync();
        using var http = gateway.Server.CreateClient();
        var response = await http.PostAsync("/auth/token", Json($"{{\"peerKey\":\"{TermPeerKeys.Prefix}other\"}}"));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task A_peer_token_lists_sessions_as_interact()
    {
        await using var gateway = await StartPeerGatewayAsync();
        using var http = gateway.Server.CreateClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", gateway.Token(GatewayScopes.Peer));
        var body = await http.GetStringAsync("/sessions");
        Assert.That(body, Does.Contain("\"access\":\"interact\""));
    }

    [Test]
    public async Task A_peer_lists_every_session_with_share_all_off_but_one_unshared_by_itself()
    {
        await using var gateway = await StartPeerGatewayAsync();
        gateway.Broadcast.Current = new TermBroadcastSettings();
        using var peer = gateway.Server.CreateClient();
        peer.DefaultRequestHeaders.Authorization = new("Bearer", gateway.Services.Tokens.Issue(Owner, GatewayScopes.Peer, TimeSpan.FromMinutes(5), "laptop").Token);
        using var viewer = gateway.Server.CreateClient();
        viewer.DefaultRequestHeaders.Authorization = new("Bearer", gateway.Token(GatewayScopes.Interact));

        Assert.That(await peer.GetStringAsync("/sessions"), Does.Contain("\"s1\""), "a paired machine sees a session nobody shared or unshared");
        Assert.That(await viewer.GetStringAsync("/sessions"), Is.EqualTo("[]"), "anyone else still sees only what's shared");

        gateway.Broadcast.Current = new TermBroadcastSettings().Share("s1", false);
        Assert.That(await peer.GetStringAsync("/sessions"), Is.EqualTo("[]"), "a session the owner unshared by itself stays hidden from peers too");
    }

    [Test]
    public void A_mesh_peer_follows_a_sessions_own_choice_and_otherwise_sees_it()
    {
        var none = new TermBroadcastSettings();
        Assert.That(none.IsSharedWith("a", meshPeer: true), Is.True);
        Assert.That(none.IsSharedWith("a", meshPeer: false), Is.False);
        Assert.That(none.Share("a", false).IsSharedWith("a", meshPeer: true), Is.False);
        Assert.That(none.Share("a", true).IsSharedWith("a", meshPeer: false), Is.True);
        Assert.That((none with { ShareAll = true }).IsSharedWith("a", meshPeer: false), Is.True);
    }

    [Test]
    public async Task A_peer_token_never_reaches_branches_or_tickets()
    {
        await using var gateway = await StartPeerGatewayAsync();
        using var http = gateway.Server.CreateClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", gateway.Token(GatewayScopes.Peer));
        var branches = await http.PostAsync("/branches", Json("{\"args\":[\"branches\"]}"));
        var tickets = await http.PostAsync("/tickets", Json("{\"args\":[\"ticket\",\"list\"]}"));
        Assert.That(branches.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(tickets.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public void The_peer_scope_types_like_interact()
    {
        Assert.That(GatewayScopes.IsValid(GatewayScopes.Peer), Is.True);
        Assert.That(GatewayScopes.CanInteract(GatewayScopes.Peer), Is.True);
        Assert.That(GatewayScopes.ToAccess(GatewayScopes.Peer), Is.EqualTo(GatewayAccess.Interact));
        Assert.That(GatewayScopes.CanInteract(GatewayScopes.Watch), Is.False);
    }

    [Test]
    public void A_superseded_peer_key_matches_only_inside_its_grace()
    {
        using var dir = new TempDir();
        var first = TermPeerKeys.Mint("laptop", Now, dir.Path);
        var second = TermPeerKeys.Mint("laptop", Now.AddMinutes(1), dir.Path, TimeSpan.FromMinutes(15));
        Assert.That(TermPeerKeys.TryRead(dir.Path, out var file), Is.True);
        Assert.That(TermPeerKeys.Find(file, first, Now.AddMinutes(10)), Is.EqualTo(("laptop", true)), "the old key still works, marked superseded");
        Assert.That(TermPeerKeys.Find(file, second, Now.AddMinutes(10)), Is.EqualTo(("laptop", false)));
        Assert.That(TermPeerKeys.Match(file, first, Now.AddMinutes(17)), Is.Null, "past its grace it matches nothing");
        Assert.That(TermPeerKeys.Match(file, second, Now.AddMinutes(17)), Is.EqualTo("laptop"));
        Assert.That(TermPeerKeys.Revoke("laptop", Now.AddMinutes(5), dir.Path), Is.True);
        TermPeerKeys.TryRead(dir.Path, out file);
        Assert.That(TermPeerKeys.Match(file, first, Now.AddMinutes(6)), Is.Null, "revoking takes the key in its grace too");
    }

    [Test]
    public void A_minted_peer_key_matches_until_it_is_revoked_or_replaced()
    {
        using var dir = new TempDir();
        var first = TermPeerKeys.Mint("LAPTOP", Now, dir.Path);
        Assert.That(first, Does.StartWith(TermPeerKeys.Prefix));
        var peers = new PeerKeysFile(dir.Path);
        Assert.That(peers.Match(first), Is.EqualTo("laptop"));
        Assert.That(File.ReadAllText(TermPeerKeys.KeysPath(dir.Path)), Does.Not.Contain(first), "only the key's hash is kept");

        var second = TermPeerKeys.Mint("laptop", Now.AddMinutes(1), dir.Path);
        Assert.That(TermPeerKeys.TryRead(dir.Path, out var file), Is.True);
        Assert.That(TermPeerKeys.Match(file, first), Is.Null, "minting again replaces the older key");
        Assert.That(TermPeerKeys.Match(file, second), Is.EqualTo("laptop"));

        Assert.That(TermPeerKeys.Revoke("laptop", Now.AddMinutes(2), dir.Path), Is.True);
        TermPeerKeys.TryRead(dir.Path, out file);
        Assert.That(TermPeerKeys.Match(file, second), Is.Null);
        Assert.That(TermPeerKeys.Revoke("laptop", Now.AddMinutes(3), dir.Path), Is.False);
    }

    [Test]
    public void A_member_or_owner_key_is_never_taken_for_a_peer_key()
    {
        using var dir = new TempDir();
        TermPeerKeys.Mint("laptop", Now, dir.Path);
        TermPeerKeys.TryRead(dir.Path, out var file);
        Assert.That(TermPeerKeys.Match(file, TermMemberKeys.Prefix + "x"), Is.Null);
        Assert.That(TermPeerKeys.Match(file, ""), Is.Null);
    }

    private static Task<TestGateway> StartPeerGatewayAsync() => TestGateway.StartAsync(peerKeys: new OnePeer(PeerKeyText, "laptop"));
}
