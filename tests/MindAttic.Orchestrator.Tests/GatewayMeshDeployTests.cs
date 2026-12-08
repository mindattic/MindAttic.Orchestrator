using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary><c>POST /mesh/deploy</c> (M.ORCH-T3798): from loopback with the owner's own token it ships a build over the named node's
/// mesh link, and answers "no link" without sending anything when the roster or the link manager has none for it.</summary>
public sealed partial class GatewayTests
{
    private const string DeployCommit = "1a2b3c4d5e6f";

    [Test]
    public async Task A_deploy_to_a_node_with_no_link_answers_no_link_and_sends_nothing()
    {
        var folder = Directory.CreateTempSubdirectory("mesh-deploy-route-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "app.exe"), "build");
            var asked = new List<string>();
            var member = new RosterMember("node-omni", Omni, [RosterMember.Node], "", DateTimeOffset.UtcNow, "test");
            foreach (var roster in new RosterBody?[] { null, new RosterBody("mesh", 1, [member], []) })
            {
                await using var gateway = await StartDeployGateway(GatewayMeshDeploy.For(new ChannelRegistry(ChannelOptions.Default),
                    id => { asked.Add(id); return null; }, () => roster, DeployOptions.Default));

                var (status, body) = await PostDeploy(gateway, IPAddress.Loopback, Owner, GatewayScopes.Interact, DeployBody(Omni.ToUpperInvariant(), folder));

                Assert.That(status, Is.EqualTo(StatusCodes.Status200OK));
                using var answer = JsonDocument.Parse(body);
                Assert.That(answer.RootElement.GetProperty("ok").GetBoolean(), Is.False);
                Assert.That(answer.RootElement.GetProperty("overLink").GetBoolean(), Is.False);
                Assert.That(answer.RootElement.GetProperty("reason").GetString(), Is.EqualTo(GatewayMeshDeploy.NoLink));
            }
            Assert.That(asked, Is.EqualTo(new[] { "node-omni" }), "the node is looked up by its roster NodeId, whatever the name's case");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Test]
    public async Task Only_the_owners_own_token_from_loopback_may_deploy()
    {
        var folder = Directory.CreateTempSubdirectory("mesh-deploy-route-").FullName;
        try
        {
            var ran = 0;
            await using var gateway = await StartDeployGateway((_, _) => { ran++; return Task.FromResult(new DeployResult(true, 0, null)); });
            var body = DeployBody(Omni, folder);

            Assert.That((await PostDeploy(gateway, IPAddress.Parse("100.64.0.7"), Owner, GatewayScopes.Interact, body)).Status, Is.EqualTo(StatusCodes.Status404NotFound));
            Assert.That((await PostDeploy(gateway, null, Owner, GatewayScopes.Interact, body)).Status, Is.EqualTo(StatusCodes.Status404NotFound));
            Assert.That((await PostDeploy(gateway, IPAddress.Loopback, null, GatewayScopes.Interact, body)).Status, Is.EqualTo(StatusCodes.Status401Unauthorized));
            Assert.That((await PostDeploy(gateway, IPAddress.Loopback, Owner, GatewayScopes.Peer, body, Omni)).Status, Is.EqualTo(StatusCodes.Status403Forbidden));
            Assert.That((await PostDeploy(gateway, IPAddress.Loopback, Member, GatewayScopes.Interact, body)).Status, Is.EqualTo(StatusCodes.Status403Forbidden));
            Assert.That((await PostDeploy(gateway, IPAddress.Loopback, Owner, GatewayScopes.Interact, DeployBody(Omni, folder, app: "MindAttic.Web"))).Status, Is.EqualTo(StatusCodes.Status400BadRequest));
            Assert.That((await PostDeploy(gateway, IPAddress.Loopback, Owner, GatewayScopes.Interact, DeployBody(Omni, Path.Combine(folder, "missing")))).Status, Is.EqualTo(StatusCodes.Status400BadRequest));
            Assert.That(ran, Is.Zero);

            var (status, answer) = await PostDeploy(gateway, IPAddress.IPv6Loopback, Owner, GatewayScopes.Interact, body);
            Assert.That(status, Is.EqualTo(StatusCodes.Status200OK));
            Assert.That(JsonDocument.Parse(answer).RootElement.GetProperty("overLink").GetBoolean(), Is.True);
            Assert.That(ran, Is.EqualTo(1));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Test]
    public async Task A_gateway_with_no_link_manager_has_no_deploy_route()
    {
        await using var gateway = await StartDeployGateway(null);

        Assert.That((await PostDeploy(gateway, IPAddress.Loopback, Owner, GatewayScopes.Interact, DeployBody(Omni, Path.GetTempPath()))).Status, Is.EqualTo(StatusCodes.Status404NotFound));
    }

    private static string DeployBody(string node, string folder, string app = "MindAttic.Tickets") =>
        JsonSerializer.Serialize(new { node, app, commit = DeployCommit, version = 7, folder });

    private static async Task<(int Status, string Body)> PostDeploy(MirrorCheckGateway gateway, IPAddress? from, string? subject, string scope, string body, string? peer = null)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var context = await gateway.App.GetTestServer().SendAsync(c =>
        {
            c.Connection.RemoteIpAddress = from;
            c.Request.Method = "POST";
            c.Request.Path = GatewayMeshDeploy.Route;
            c.Request.ContentType = "application/json";
            c.Request.ContentLength = bytes.Length;
            c.Request.Body = new MemoryStream(bytes);
            if (subject is not null) c.Request.Headers.Authorization = "Bearer " + gateway.Services.Tokens.Issue(subject, scope, TimeSpan.FromMinutes(5), peer).Token;
        });
        using var reader = new StreamReader(context.Response.Body);
        return (context.Response.StatusCode, await reader.ReadToEndAsync());
    }

    private static async Task<MirrorCheckGateway> StartDeployGateway(Func<MeshDeployRequest, CancellationToken, Task<DeployResult>>? deploy)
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
            MeshDeploy = deploy,
            ReadActivity = () => new Dictionary<string, TermActivityEntry>(),
        };
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        var app = GatewayApp.Build(builder, services);
        await app.StartAsync();
        return new(app, services);
    }
}
