using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary><c>POST /mesh/mirror-check</c> (M.ORCH-T3106): a peer's token runs the mirror check back against that peer and gets its
/// result, a failed check's too; the owner's own interact token and a member's are 403, and nothing runs for them.</summary>
public sealed partial class GatewayTests
{
    private const string MirrorResult = "{\"node\":\"omni\",\"ok\":false,\"steps\":[]}";

    [Test]
    public async Task A_peers_token_runs_the_mirror_check_back_against_that_peer_and_gets_its_result()
    {
        foreach (var exit in new[] { 0, 2 })
        {
            var ran = new List<string>();
            await using var gateway = await StartMirrorCheckGateway((peer, _) => { ran.Add(peer); return Task.FromResult((exit, MirrorResult + "\n")); });
            using var http = MirrorCheckHttp(gateway, Owner, GatewayScopes.Peer, Omni);

            var response = await http.PostAsync("/mesh/mirror-check", null);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), $"exit {exit}");
            Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/json"));
            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo(MirrorResult));
            Assert.That(ran, Is.EqualTo(new[] { Omni }), "the check runs back against the calling peer");
        }
    }

    [Test]
    public async Task A_check_that_could_not_run_is_503_with_why()
    {
        await using var gateway = await StartMirrorCheckGateway((_, _) => Task.FromResult((1, "No mesh machine named omni is known here")));
        using var http = MirrorCheckHttp(gateway, Owner, GatewayScopes.Peer, Omni);

        var response = await http.PostAsync("/mesh/mirror-check", null);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("No mesh machine named omni"));
    }

    [Test]
    public async Task Only_a_peers_token_may_ask_for_a_mirror_check()
    {
        var ran = 0;
        await using var gateway = await StartMirrorCheckGateway((_, _) => { ran++; return Task.FromResult((0, MirrorResult)); });

        using (var owner = MirrorCheckHttp(gateway, Owner, GatewayScopes.Interact))
            Assert.That((await owner.PostAsync("/mesh/mirror-check", null)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        using (var member = MirrorCheckHttp(gateway, Member, GatewayScopes.Interact))
            Assert.That((await member.PostAsync("/mesh/mirror-check", null)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        using (var none = gateway.App.GetTestServer().CreateClient())
            Assert.That((await none.PostAsync("/mesh/mirror-check", null)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(ran, Is.Zero);
    }

    private static System.Net.Http.HttpClient MirrorCheckHttp(MirrorCheckGateway gateway, string subject, string scope, string? peer = null)
    {
        var http = gateway.App.GetTestServer().CreateClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", gateway.Services.Tokens.Issue(subject, scope, TimeSpan.FromMinutes(5), peer).Token);
        return http;
    }

    private sealed record MirrorCheckGateway(WebApplication App, GatewayServices Services) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await App.StopAsync();
            await App.DisposeAsync();
        }
    }

    private static async Task<MirrorCheckGateway> StartMirrorCheckGateway(Func<string, CancellationToken, Task<(int ExitCode, string Output)>> check)
    {
        var services = new GatewayServices
        {
            Options = new GatewayOptions { Owner = Owner },
            Tokens = new GatewayTokens(SigningKey),
            OwnerKey = OwnerKey,
            Grants = new OwnerOnlyGrants(Owner),
            Sessions = new FixedSessions(),
            Pipes = new NamedPipeConnector(),
            Log = new GatewayLog(null),
            Audit = NoAudit.Instance,
            AuditInterval = TimeSpan.FromSeconds(10),
            Broadcast = new FixedBroadcast(new TermBroadcastSettings { ShareAll = true }),
            Watchers = new WatcherBoard(null, null),
            PeerKeys = new LivePeer(Omni),
            MeshJoin = NoMeshJoin.Instance,
            MirrorCheck = check,
            ReadActivity = () => new Dictionary<string, TermActivityEntry>(),
        };
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        var app = GatewayApp.Build(builder, services);
        await app.StartAsync();
        return new(app, services);
    }
}
