using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary><c>GET /mesh/peers/{machine}/health</c> (M.ORCH-T4084): from loopback with the owner's own token it answers the peer's
/// health as its link's rpc channel gave it; a machine the roster doesn't name is 404, no link 502, anyone else gets nothing.</summary>
public sealed partial class GatewayTests
{
    [Test]
    public async Task Only_the_owners_own_token_from_loopback_asks_a_peers_health_over_its_link()
    {
        var asked = new List<string>();
        await using var gateway = await StartPeerRpcGateway((machine, method, _) =>
        {
            asked.Add($"{machine} {method}");
            return machine switch
            {
                "omni" => Task.FromResult<(bool, JsonNode?)>((true, new JsonObject { ["ok"] = true, ["version"] = "1.2.3", ["dashboard"] = true })),
                "gone" => Task.FromResult<(bool, JsonNode?)>((false, null)),
                _ => throw new ChannelRefusedException("rpc", "not served"),
            };
        });

        Assert.That((await GetPeerHealth(gateway, "omni", IPAddress.Parse("100.64.0.7"), Owner, GatewayScopes.Interact)).Status, Is.EqualTo(StatusCodes.Status404NotFound));
        Assert.That((await GetPeerHealth(gateway, "omni", IPAddress.Loopback, null, GatewayScopes.Interact)).Status, Is.EqualTo(StatusCodes.Status401Unauthorized));
        Assert.That((await GetPeerHealth(gateway, "omni", IPAddress.Loopback, Owner, GatewayScopes.Peer, Omni)).Status, Is.EqualTo(StatusCodes.Status403Forbidden));
        Assert.That((await GetPeerHealth(gateway, "omni", IPAddress.Loopback, Member, GatewayScopes.Interact)).Status, Is.EqualTo(StatusCodes.Status403Forbidden));
        Assert.That(asked, Is.Empty, "the peer is asked only for the owner");

        var (status, body) = await GetPeerHealth(gateway, "omni", IPAddress.Loopback, Owner, GatewayScopes.Interact);
        Assert.That(status, Is.EqualTo(StatusCodes.Status200OK));
        Assert.That(asked, Is.EqualTo(new[] { "omni " + PeerRpc.Health }));
        using var answer = JsonDocument.Parse(body);
        Assert.That(answer.RootElement.GetProperty("version").GetString(), Is.EqualTo("1.2.3"));
        Assert.That(answer.RootElement.GetProperty("dashboard").GetBoolean(), Is.True);

        Assert.That((await GetPeerHealth(gateway, "gone", IPAddress.Loopback, Owner, GatewayScopes.Interact)).Status, Is.EqualTo(StatusCodes.Status404NotFound));
        var old = await GetPeerHealth(gateway, "old", IPAddress.Loopback, Owner, GatewayScopes.Interact);
        Assert.That(old.Status, Is.EqualTo(StatusCodes.Status502BadGateway));
        Assert.That(old.Body, Does.Contain("refused the rpc channel"));
    }

    [Test]
    public async Task A_gateway_with_no_links_has_no_peer_health_route()
    {
        await using var gateway = await StartPeerRpcGateway(null);

        Assert.That((await GetPeerHealth(gateway, "omni", IPAddress.Loopback, Owner, GatewayScopes.Interact)).Status, Is.EqualTo(StatusCodes.Status404NotFound));
    }

    [Test]
    public async Task A_roster_member_with_no_link_is_a_bad_gateway_and_an_unnamed_machine_is_unknown()
    {
        var call = GatewayPeerRpc.For(null, () => null);
        Assert.That((await call("omni", PeerRpc.Health, CancellationToken.None)).Known, Is.False, "no roster names nobody");

        await using var gateway = await StartPeerRpcGateway((machine, _, _) => throw new NoPeerLinkException(machine));
        var (status, body) = await GetPeerHealth(gateway, "omni", IPAddress.Loopback, Owner, GatewayScopes.Interact);
        Assert.That(status, Is.EqualTo(StatusCodes.Status502BadGateway));
        Assert.That(body, Is.EqualTo("no mesh link to omni"));
    }

    private static async Task<(int Status, string Body)> GetPeerHealth(MirrorCheckGateway gateway, string machine, IPAddress? from, string? subject, string scope, string? peer = null)
    {
        var context = await gateway.App.GetTestServer().SendAsync(c =>
        {
            c.Connection.RemoteIpAddress = from;
            c.Request.Method = "GET";
            c.Request.Path = GatewayPeerRpc.HealthRoute.Replace("{machine}", machine);
            if (subject is not null) c.Request.Headers.Authorization = "Bearer " + gateway.Services.Tokens.Issue(subject, scope, TimeSpan.FromMinutes(5), peer).Token;
        });
        using var reader = new StreamReader(context.Response.Body);
        return (context.Response.StatusCode, await reader.ReadToEndAsync());
    }

    private static async Task<MirrorCheckGateway> StartPeerRpcGateway(Func<string, string, CancellationToken, Task<(bool Known, JsonNode? Result)>>? rpc)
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
            PeerRpc = rpc,
            ReadActivity = () => new Dictionary<string, TermActivityEntry>(),
        };
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        var app = GatewayApp.Build(builder, services);
        await app.StartAsync();
        return new(app, services);
    }
}
