using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.TestHost;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary><c>POST /mesh/send</c> (M.ORCH-T5189): from loopback with the owner's own token it sends a file to the named machine over
/// its mesh link, into that machine's inbox, where <see cref="FileTransfer.Collect"/> takes it from.</summary>
public sealed partial class GatewayTests
{
    [Test]
    public async Task Only_the_owners_own_token_from_loopback_may_send_a_file()
    {
        var file = Path.GetTempFileName();
        try
        {
            var ran = 0;
            await using var gateway = await StartSendGateway((_, _) => { ran++; return Task.FromResult<(bool, FileTransferResult?)>((true, new(true, null, 0))); });
            var body = SendBody(Omni, file);

            Assert.That((await PostSend(gateway, IPAddress.Parse("100.64.0.7"), Owner, GatewayScopes.Interact, body)).Status, Is.EqualTo(StatusCodes.Status404NotFound));
            Assert.That((await PostSend(gateway, IPAddress.Loopback, null, GatewayScopes.Interact, body)).Status, Is.EqualTo(StatusCodes.Status401Unauthorized));
            Assert.That((await PostSend(gateway, IPAddress.Loopback, Owner, GatewayScopes.Peer, body, Omni)).Status, Is.EqualTo(StatusCodes.Status403Forbidden), "a peer's token");
            Assert.That((await PostSend(gateway, IPAddress.Loopback, Member, GatewayScopes.Interact, body)).Status, Is.EqualTo(StatusCodes.Status403Forbidden));
            Assert.That((await PostSend(gateway, IPAddress.Loopback, Owner, GatewayScopes.Interact, SendBody(Omni, file + ".missing"))).Status, Is.EqualTo(StatusCodes.Status400BadRequest));
            Assert.That(ran, Is.Zero);

            var (status, answer) = await PostSend(gateway, IPAddress.Loopback, Owner, GatewayScopes.Interact, body);
            Assert.That(status, Is.EqualTo(StatusCodes.Status200OK), answer);
            Assert.That(GatewayClient.SendFileAnswer((HttpStatusCode)status, answer).Outcome, Is.EqualTo(MeshSendOutcome.Sent));
            Assert.That(ran, Is.EqualTo(1));
        }
        finally { File.Delete(file); }
    }

    [Test]
    public async Task A_file_to_an_unknown_machine_is_a_404_and_to_one_with_no_link_a_502()
    {
        var file = Path.GetTempFileName();
        try
        {
            var member = new RosterMember("node-omni", Omni, [RosterMember.Node], "", DateTimeOffset.UtcNow, "test");
            await using var gateway = await StartSendGateway(GatewayPeerFile.For(new ChannelRegistry(ChannelOptions.Default), _ => null,
                () => new RosterBody("mesh", 1, [member], []), FileTransferOptions.Default));

            var (unknown, why) = await PostSend(gateway, IPAddress.Loopback, Owner, GatewayScopes.Interact, SendBody("nobody", file));
            Assert.That(unknown, Is.EqualTo(StatusCodes.Status404NotFound));
            Assert.That(GatewayClient.SendFileAnswer((HttpStatusCode)unknown, why).Outcome, Is.EqualTo(MeshSendOutcome.UnknownMachine));

            var (unlinked, reason) = await PostSend(gateway, IPAddress.Loopback, Owner, GatewayScopes.Interact, SendBody(Omni.ToUpperInvariant(), file));
            Assert.That(unlinked, Is.EqualTo(StatusCodes.Status502BadGateway), reason);
            Assert.That(GatewayClient.SendFileAnswer((HttpStatusCode)unlinked, reason).Outcome, Is.EqualTo(MeshSendOutcome.Unreachable));
        }
        finally { File.Delete(file); }
    }

    [Test]
    public async Task A_gateway_with_no_link_manager_has_no_send_route()
    {
        await using var gateway = await StartSendGateway(null);

        var (status, body) = await PostSend(gateway, IPAddress.Loopback, Owner, GatewayScopes.Interact, SendBody(Omni, Path.GetTempPath()));

        Assert.That(status, Is.EqualTo(StatusCodes.Status404NotFound));
        Assert.That(GatewayClient.SendFileAnswer((HttpStatusCode)status, body).Outcome, Is.EqualTo(MeshSendOutcome.Unreachable), "no route isn't an unknown machine");
    }

    [Test]
    public void Collecting_moves_finished_files_out_of_every_peers_folder_and_leaves_partial_ones()
    {
        var root = Directory.CreateTempSubdirectory("mesh-collect-").FullName;
        try
        {
            string Put(string path, string text, DateTime when)
            {
                var file = Path.Combine(root, "inbox", path);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, text);
                File.SetLastWriteTimeUtc(file, when);
                return file;
            }
            var now = DateTime.UtcNow;
            Put(Path.Combine("aaaaaaaa", "counts.txt"), "newer", now);
            Put(Path.Combine("bbbbbbbb", "counts.txt"), "older", now.AddMinutes(-5));
            Put(Path.Combine("bbbbbbbb", "log.trn"), "log", now);
            var partial = Put(Path.Combine("aaaaaaaa", FileTransfer.PartialFolder, "abc.part"), "half", now);
            var folder = Path.Combine(root, "out");

            var (moved, failed) = FileTransfer.Collect(Path.Combine(root, "inbox"), folder);

            Assert.That(failed, Is.Empty);
            Assert.That(moved, Is.EquivalentTo(new[] { "counts.txt", "counts.txt", "log.trn" }));
            Assert.That(File.ReadAllText(Path.Combine(folder, "counts.txt")), Is.EqualTo("newer"));
            Assert.That(File.Exists(partial), Is.True);
            Assert.That(FileTransfer.Collect(Path.Combine(root, "none"), folder).Moved, Is.Empty);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static string SendBody(string machine, string file) => JsonSerializer.Serialize(new { machine, file });

    private static async Task<(int Status, string Body)> PostSend(MirrorCheckGateway gateway, IPAddress from, string? subject, string scope, string body, string? peer = null)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var context = await gateway.App.GetTestServer().SendAsync(c =>
        {
            c.Connection.RemoteIpAddress = from;
            c.Request.Method = "POST";
            c.Request.Path = GatewayPeerFile.Route;
            c.Request.ContentType = "application/json";
            c.Request.ContentLength = bytes.Length;
            c.Request.Body = new MemoryStream(bytes);
            c.Features.Set<IHttpRequestBodyDetectionFeature>(HasBody.Instance);
            if (subject is not null) c.Request.Headers.Authorization = "Bearer " + gateway.Services.Tokens.Issue(subject, scope, TimeSpan.FromMinutes(5), peer).Token;
        });
        using var reader = new StreamReader(context.Response.Body);
        return (context.Response.StatusCode, await reader.ReadToEndAsync());
    }

    private static async Task<MirrorCheckGateway> StartSendGateway(Func<MeshSendRequest, CancellationToken, Task<(bool Known, FileTransferResult? Result)>>? send)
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
            MeshSend = send,
            ReadActivity = () => new Dictionary<string, TermActivityEntry>(),
        };
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        var app = GatewayApp.Build(builder, services);
        await app.StartAsync();
        return new(app, services);
    }
}
