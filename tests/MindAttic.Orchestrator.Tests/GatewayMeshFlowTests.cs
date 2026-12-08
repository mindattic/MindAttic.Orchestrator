using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using MindAttic.Orchestrator.Flow;
using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary><c>GET /mesh/flow</c> (M.ORCH-T4117): from loopback with the owner's own token it answers this node's links with
/// their Flow counters and each channel's; anyone else gets nothing.</summary>
public sealed partial class GatewayTests
{
    private static readonly MeshFlow.Link[] FlowLinks =
    [
        new("node-omni", "direct", "quic", 12.5, true,
            new("mesh:node-self>node-omni", 4096, 2048, 12, 9, 1, new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero), 512, 256),
            [new("rpc", new("mesh-channel:node-self>node-omni:rpc", 400, 200, 4, 2, 0, null, 50, 25))]),
    ];

    [Test]
    public async Task Only_the_owners_own_token_from_loopback_reads_the_mesh_flow()
    {
        var asked = 0;
        await using var gateway = await StartFlowGateway(() => { asked++; return FlowLinks; });

        Assert.That((await GetFlow(gateway, IPAddress.Parse("100.64.0.7"), Owner, GatewayScopes.Interact)).Status, Is.EqualTo(StatusCodes.Status404NotFound));
        Assert.That((await GetFlow(gateway, null, Owner, GatewayScopes.Interact)).Status, Is.EqualTo(StatusCodes.Status404NotFound));
        Assert.That((await GetFlow(gateway, IPAddress.Loopback, null, GatewayScopes.Interact)).Status, Is.EqualTo(StatusCodes.Status401Unauthorized));
        Assert.That((await GetFlow(gateway, IPAddress.Loopback, Owner, GatewayScopes.Peer, Omni)).Status, Is.EqualTo(StatusCodes.Status403Forbidden));
        Assert.That((await GetFlow(gateway, IPAddress.Loopback, Member, GatewayScopes.Interact)).Status, Is.EqualTo(StatusCodes.Status403Forbidden));
        Assert.That(asked, Is.Zero, "the counters are read only for the owner");

        var (status, body) = await GetFlow(gateway, IPAddress.IPv6Loopback, Owner, GatewayScopes.Interact);
        Assert.That(status, Is.EqualTo(StatusCodes.Status200OK));
        Assert.That(asked, Is.EqualTo(1));
        using var answer = JsonDocument.Parse(body);
        var link = answer.RootElement.EnumerateArray().Single();
        Assert.That(link.GetProperty("nodeId").GetString(), Is.EqualTo("node-omni"));
        Assert.That(link.GetProperty("path").GetString(), Is.EqualTo("direct"));
        Assert.That(link.GetProperty("flow").GetProperty("bytesSent").GetInt64(), Is.EqualTo(4096));
        Assert.That(link.GetProperty("flow").GetProperty("bytesReceivedPerSecond").GetDouble(), Is.EqualTo(256));
        var channel = link.GetProperty("channels").EnumerateArray().Single();
        Assert.That(channel.GetProperty("kind").GetString(), Is.EqualTo("rpc"));
        Assert.That(channel.GetProperty("flow").GetProperty("messagesSent").GetInt64(), Is.EqualTo(4));
        Assert.That(body, Does.Not.Contain("Bearer").And.Not.Contain("token"), "counters only");
    }

    [Test]
    public async Task A_gateway_with_no_links_has_no_flow_route()
    {
        await using var gateway = await StartFlowGateway(null);

        Assert.That((await GetFlow(gateway, IPAddress.Loopback, Owner, GatewayScopes.Interact)).Status, Is.EqualTo(StatusCodes.Status404NotFound));
        Assert.That((await GetFlow(gateway, IPAddress.Loopback, null, GatewayScopes.Interact)).Status, Is.EqualTo(StatusCodes.Status401Unauthorized));
    }

    private static async Task<(int Status, string Body)> GetFlow(MirrorCheckGateway gateway, IPAddress? from, string? subject, string scope, string? peer = null)
    {
        var context = await gateway.App.GetTestServer().SendAsync(c =>
        {
            c.Connection.RemoteIpAddress = from;
            c.Request.Method = "GET";
            c.Request.Path = MeshFlow.Route;
            if (subject is not null) c.Request.Headers.Authorization = "Bearer " + gateway.Services.Tokens.Issue(subject, scope, TimeSpan.FromMinutes(5), peer).Token;
        });
        using var reader = new StreamReader(context.Response.Body);
        return (context.Response.StatusCode, await reader.ReadToEndAsync());
    }

    private static async Task<MirrorCheckGateway> StartFlowGateway(Func<IReadOnlyList<MeshFlow.Link>>? flow)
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
            MeshFlow = flow,
            ReadActivity = () => new Dictionary<string, TermActivityEntry>(),
        };
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        var app = GatewayApp.Build(builder, services);
        await app.StartAsync();
        return new(app, services);
    }
}
