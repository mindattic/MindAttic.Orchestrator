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
    public async Task Outside_a_mesh_every_join_is_refused()
    {
        await using var gateway = await TestGateway.StartAsync();
        using var http = gateway.Server.CreateClient();
        Assert.That((await http.PostAsync("/mesh/join", Json(JoinBody))).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }
}
