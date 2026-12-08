using System.Net;
using System.Text.Json;
using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2589: <c>POST /mesh/join</c> admits a caller only when Tailscale whois puts it under this machine's own Tailscale
/// user and the admission (the nonce check) agrees; it answers the key minted for the joiner.</summary>
public sealed partial class GatewayTests
{
    private sealed class FakeMeshJoin(string? self, string? caller, int exit = 0, string output = TermPeerKeys.Prefix + "for-joiner") : IMeshJoin
    {
        public int Admitted { get; private set; }
        public string? Key { get; private set; }
        public string? SelfUser() => self;
        public string? UserOf(string address) => caller;
        public Task<(int ExitCode, string Output)> AdmitAsync(string machine, string nonce, string peerKeyForYou, CancellationToken ct)
        {
            Admitted++;
            Key = peerKeyForYou;
            return Task.FromResult((exit, output));
        }

        public List<string> Removed { get; } = [];
        public Task<bool> RemoveAsync(string machine, CancellationToken ct)
        {
            Removed.Add(machine);
            return Task.FromResult(true);
        }
    }

    private const string JoinBody = $$"""{"machine":"laptop","nonce":"ABCDEF0123","peerKeyForYou":"{{TermPeerKeys.Prefix}}for-you"}""";

    [Test]
    public async Task A_join_from_the_same_tailscale_user_with_a_good_nonce_gets_a_key()
    {
        var mesh = new FakeMeshJoin("42", "42");
        await using var gateway = await TestGateway.StartAsync(meshJoin: mesh);
        using var http = gateway.Server.CreateClient();
        var response = await http.PostAsync("/mesh/join", Json(JoinBody));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var key = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("peerKey").GetString();
        Assert.That(key, Is.EqualTo(TermPeerKeys.Prefix + "for-joiner"));
        Assert.That(mesh.Key, Is.EqualTo(TermPeerKeys.Prefix + "for-you"));
    }

    [Test]
    public async Task A_join_from_another_tailscale_user_is_refused_before_any_admission()
    {
        var mesh = new FakeMeshJoin("42", "77");
        await using var gateway = await TestGateway.StartAsync(meshJoin: mesh);
        using var http = gateway.Server.CreateClient();
        var response = await http.PostAsync("/mesh/join", Json(JoinBody));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(mesh.Admitted, Is.Zero);
    }

    [Test]
    public async Task A_join_from_outside_the_tailnet_or_with_tailscale_down_is_refused()
    {
        foreach (var mesh in new[] { new FakeMeshJoin("42", null), new FakeMeshJoin(null, "42") })
        {
            await using var gateway = await TestGateway.StartAsync(meshJoin: mesh);
            using var http = gateway.Server.CreateClient();
            Assert.That((await http.PostAsync("/mesh/join", Json(JoinBody))).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(mesh.Admitted, Is.Zero);
        }
    }

    [Test]
    public async Task A_refused_nonce_is_refused()
    {
        var mesh = new FakeMeshJoin("42", "42", exit: 2, output: "the nonce isn't the one on laptop's mesh_members row");
        await using var gateway = await TestGateway.StartAsync(meshJoin: mesh);
        using var http = gateway.Server.CreateClient();
        var response = await http.PostAsync("/mesh/join", Json(JoinBody));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("nonce"));
    }

    [Test]
    public async Task A_malformed_join_is_a_bad_request()
    {
        var mesh = new FakeMeshJoin("42", "42");
        await using var gateway = await TestGateway.StartAsync(meshJoin: mesh);
        using var http = gateway.Server.CreateClient();
        var response = await http.PostAsync("/mesh/join", Json("""{"machine":"lap top","nonce":"zz","peerKeyForYou":"nope"}"""));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(mesh.Admitted, Is.Zero);
    }

    [Test]
    public async Task A_peer_token_names_its_peer_and_stops_the_moment_its_key_is_revoked()
    {
        var peers = new OnePeer(PeerKeyText, "laptop");
        await using var gateway = await TestGateway.StartAsync(peerKeys: peers);
        using var http = gateway.Server.CreateClient();
        var token = await MintAsync(http, $"{{\"peerKey\":\"{PeerKeyText}\"}}");
        Assert.That(gateway.Services.Tokens.Validate(token)?.Peer, Is.EqualTo("laptop"));
        http.DefaultRequestHeaders.Authorization = new("Bearer", token);
        Assert.That((await http.GetAsync("/sessions")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        peers.Revoked = true;
        Assert.That((await http.GetAsync("/sessions")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "not after its 60-minute token");
    }

    [Test]
    public async Task Mesh_remove_takes_the_owners_or_a_peers_token_only()
    {
        var mesh = new FakeMeshJoin("42", "42");
        await using var gateway = await TestGateway.StartAsync(meshJoin: mesh, peerKeys: new OnePeer(PeerKeyText, "laptop"));
        using var http = gateway.Server.CreateClient();
        var body = """{"machine":"desk"}""";
        Assert.That((await http.PostAsync("/mesh/remove", Json(body))).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        http.DefaultRequestHeaders.Authorization = new("Bearer", gateway.Token(GatewayScopes.Watch));
        Assert.That((await http.PostAsync("/mesh/remove", Json(body))).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        http.DefaultRequestHeaders.Authorization = new("Bearer", gateway.Services.Tokens.Issue(Owner, GatewayScopes.Peer, TimeSpan.FromMinutes(5), "laptop").Token);
        Assert.That((await http.PostAsync("/mesh/remove", Json(body))).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(mesh.Removed, Is.EqualTo(new[] { "desk" }));
    }

    [Test]
    public void The_drop_login_script_names_only_a_valid_machine()
    {
        Assert.That(MindAttic.Orchestrator.Mesh.MeshJoin.DropLoginSql("desk'; DROP DATABASE x; --"), Is.Null);
        var sql = MindAttic.Orchestrator.Mesh.MeshJoin.DropLoginSql("desk");
        Assert.That(sql, Does.Contain("DROP LOGIN [mesh_desk]"));
        Assert.That(sql, Does.Contain("USE [MindAttic.Mesh]").And.Contain("USE [MindAttic.Tickets]"));
        Assert.That(sql, Does.Not.Contain("\""), "it goes inside a double-quoted shell argument");
    }

    [Test]
    public async Task Outside_a_mesh_every_join_is_refused()
    {
        await using var gateway = await TestGateway.StartAsync();
        using var http = gateway.Server.CreateClient();
        Assert.That((await http.PostAsync("/mesh/join", Json(JoinBody))).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task Enrol_hands_the_body_to_the_cli_and_answers_its_json()
    {
        var calls = new List<(string Step, string From, string Body)>();
        await using var gateway = await TestGateway.StartAsync(meshEnrol: (step, from, body, _) =>
        {
            calls.Add((step, from, body));
            return Task.FromResult(step == GatewayMesh.EnrolSubmit
                ? (GatewayMesh.EnrolOk, """{"id":"abcdefgh","issuerMac":"AA==","expires":"2026-12-07T12:15:00+00:00"}""")
                : (GatewayMesh.EnrolWaiting, "noise\n{\"state\":\"pending\"}"));
        });
        using var http = gateway.Server.CreateClient();
        var submitted = await http.PostAsync("/mesh/enrol", Json("""{ "code": "x", "machine": "NEW-PC" }"""));
        Assert.That(submitted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(JsonDocument.Parse(await submitted.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString(), Is.EqualTo("abcdefgh"));
        var collected = await http.PostAsync("/mesh/enrol/collect", Json("""{"id":"abcdefgh","proof":"AA=="}"""));
        Assert.That(collected.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
        Assert.That(await collected.Content.ReadAsStringAsync(), Is.EqualTo("""{"state":"pending"}"""));
        Assert.That(calls.Select(c => c.Step), Is.EqualTo(new[] { GatewayMesh.EnrolSubmit, GatewayMesh.EnrolCollect }));
        Assert.That(calls[0].Body, Does.Not.Contain('\n'), "the body goes to the CLI as one line");
    }

    [Test]
    public async Task Enrol_refusals_are_403_and_malformed_bodies_never_reach_the_cli()
    {
        var called = 0;
        await using var gateway = await TestGateway.StartAsync(meshEnrol: (_, _, _, _) =>
        {
            called++;
            return Task.FromResult((GatewayMesh.EnrolRefused, """{"error":"the join code isn't valid"}"""));
        });
        using var http = gateway.Server.CreateClient();
        Assert.That((await http.PostAsync("/mesh/enrol", Json("not json"))).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(called, Is.Zero);
        var refused = await http.PostAsync("/mesh/enrol", Json("""{"code":"x"}"""));
        Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await refused.Content.ReadAsStringAsync(), Does.Contain("isn't valid"));
    }

    [Test]
    public async Task Rotate_hands_the_body_to_the_cli_rotate_step_and_refusals_are_403()
    {
        var calls = new List<(string Step, string Body)>();
        await using var gateway = await TestGateway.StartAsync(meshEnrol: (step, _, body, _) =>
        {
            calls.Add((step, body));
            return Task.FromResult(body.Contains("\"proof\":\"AAAA\"")
                ? (GatewayMesh.EnrolOk, """{"certificate":"AA==","chain":[],"roster":{"body":"{}","signer":"","signature":""}}""")
                : (GatewayMesh.EnrolRefused, """{"error":"the request isn't signed by the current key"}"""));
        });
        using var http = gateway.Server.CreateClient();
        var rotated = await http.PostAsync("/mesh/rotate", Json("""{ "oldCertificate": "AA==", "csr": "AA==", "proof": "AAAA" }"""));
        Assert.That(rotated.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(JsonDocument.Parse(await rotated.Content.ReadAsStringAsync()).RootElement.GetProperty("certificate").GetString(), Is.EqualTo("AA=="));
        var refused = await http.PostAsync("/mesh/rotate", Json("""{"oldCertificate":"AA==","csr":"AA==","proof":"BBBB"}"""));
        Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await refused.Content.ReadAsStringAsync(), Does.Contain("current key"));
        Assert.That((await http.PostAsync("/mesh/rotate", Json(new string('x', GatewayMesh.MaxEnrolBody + 1)))).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(calls.Select(c => c.Step), Is.EqualTo(new[] { GatewayMesh.EnrolRotate, GatewayMesh.EnrolRotate }));
        Assert.That(calls[0].Body, Does.Not.Contain('\n'), "the body goes to the CLI as one line");
    }

    [Test]
    public async Task Rotate_is_404_on_a_gateway_that_does_no_enrolment()
    {
        await using var gateway = await TestGateway.StartAsync();
        using var http = gateway.Server.CreateClient();
        Assert.That((await http.PostAsync("/mesh/rotate", Json("{}"))).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task Enrol_is_404_on_a_gateway_that_does_no_enrolment()
    {
        await using var gateway = await TestGateway.StartAsync();
        using var http = gateway.Server.CreateClient();
        Assert.That((await http.PostAsync("/mesh/enrol", Json("{}"))).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }
}
