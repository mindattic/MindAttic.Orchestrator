using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Term;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>A member's own machine starts nothing for another machine (M.ORCH-T5007): its own gateway refuses, whoever asks.</summary>
public sealed partial class GatewayTests
{
    private static async Task<MirrorCheckGateway> StartOwnedGateway(NodeOwnership ownership)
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
            Broadcast = new FixedBroadcast(new TermBroadcastSettings { ShareAll = true }),
            Watchers = new WatcherBoard(null, null),
            PeerKeys = new LivePeer(Omni),
            MeshJoin = NoMeshJoin.Instance,
            ReadActivity = () => new Dictionary<string, TermActivityEntry>(),
            Ownership = () => ownership,
        };
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        var app = GatewayApp.Build(builder, services);
        await app.StartAsync();
        return new(app, services);
    }

    private static async Task<HttpStatusCode> Post(MirrorCheckGateway gateway, string path, string? scope, string? peer = null)
    {
        using var client = gateway.App.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(new { }) };
        if (scope is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", gateway.Services.Tokens.Issue(Owner, scope, TimeSpan.FromMinutes(5), peer).Token);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    [Test]
    public async Task A_kept_node_starts_nothing_for_anyone_and_neither_does_one_that_cant_say()
    {
        foreach (var ownership in new NodeOwnership[] { new(true, "erin@example.com"), new(false, null) })
        {
            await using var gateway = await StartOwnedGateway(ownership);
            foreach (var route in GatewayApp.StartingRoutes.Keys)
            {
                var path = route.Replace("{id}", "abc", StringComparison.Ordinal);
                Assert.That(await Post(gateway, path, GatewayScopes.Peer, Omni), Is.EqualTo(HttpStatusCode.Forbidden), $"{path} for a peer");
                Assert.That(await Post(gateway, path, GatewayScopes.Interact), Is.EqualTo(HttpStatusCode.Forbidden), $"{path} with the owner's token");
                Assert.That(await Post(gateway, path.ToUpperInvariant() + "/", GatewayScopes.Peer, Omni), Is.EqualTo(HttpStatusCode.Forbidden), $"{path} spelt another way");
                Assert.That(await Post(gateway, path, null), Is.EqualTo(HttpStatusCode.Unauthorized), $"{path} with no token isn't told whose it is");
            }
        }
    }

    [Test]
    public async Task The_owners_own_node_answers_as_before()
    {
        await using var gateway = await StartOwnedGateway(new(true, null));
        Assert.That(await Post(gateway, "/sessions", GatewayScopes.Peer, Omni), Is.EqualTo(HttpStatusCode.BadRequest), "it got to the route, which wants a repo");
        Assert.That(await Post(gateway, "/sessions/abc/restart", GatewayScopes.Peer, Omni), Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task Every_starting_route_is_one_the_gateway_maps()
    {
        await using var gateway = await StartOwnedGateway(new(true, null));
        var mapped = gateway.App.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("POST") == true).Select(e => e.RoutePattern.RawText).ToList();
        foreach (var route in GatewayApp.StartingRoutes.Keys) Assert.That(mapped, Does.Contain(route));
    }
}
