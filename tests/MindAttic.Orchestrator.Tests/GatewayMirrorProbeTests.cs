using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// Mirror probes end to end (M.ORCH-T2835, story M.ORCH-T2784): a real TermHost's echo shell started through
/// <c>POST /mesh/mirror-probe</c>, attached through <c>/sessions/{id}/stream</c>, typed into, then ended through
/// <c>DELETE /mesh/mirror-probe/{id}</c> with its scratch folder gone; a member's token is refused, and <c>GET /sessions</c>
/// never lists a probe.
/// </summary>
public sealed partial class GatewayTests
{
    private const string Member = "member@example.com";

    [Test]
    public async Task A_mirror_probe_starts_for_the_owner_echoes_what_is_typed_ends_with_its_folder_gone_and_is_never_listed()
    {
        if ((GatewayTermHost.Find() ?? TermLauncher.FindHost()) is not { } exe) { Assert.Ignore("No TermHost built or installed here."); return; }
        var temp = new TempDirs();
        try
        {
            var root = temp.New();
            using var probes = new TermHostMirrorProbes(() => exe, TimeSpan.FromMinutes(5), root: () => root);
            await using var gateway = await MirrorProbeGateway.StartAsync(probes);
            using var http = gateway.Http(GatewayScopes.Interact, Owner);

            // A member's token is refused, and starts nothing.
            using (var member = gateway.Http(GatewayScopes.Interact, Member))
                Assert.That((await member.PostAsync("/mesh/mirror-probe", Json("{}"))).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(Directory.EnumerateDirectories(root), Is.Empty, "a refused probe makes no folder");

            var started = await http.PostAsync("/mesh/mirror-probe", Json("{}"));
            var body = await started.Content.ReadAsStringAsync();
            Assert.That(started.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
            var id = SessionIdOf(body);
            Assert.That(id, Is.Not.Null.And.Not.Empty, body);
            var folder = Path.Combine(root, TermProtocol.Sanitize(id!));
            Assert.That(Directory.Exists(folder), Is.True, "the probe runs in its own scratch folder");

            // Unlisted: GET /sessions never shows it.
            Assert.That(await http.GetStringAsync("/sessions"), Does.Not.Contain(id!));

            // Attach, type, and see it come back.
            var client = gateway.Server.CreateWebSocketClient();
            var token = gateway.Token(GatewayScopes.Interact, Owner);
            client.ConfigureRequest = request => request.Headers.Authorization = "Bearer " + token;
            using (var socket = await client.ConnectAsync(new Uri($"ws://localhost/sessions/{id}/stream"), Timeout()))
            {
                await Send(socket, TermProtocol.Frame(TermFrameKind.Hello, TermProtocol.Hello(TermProtocol.Version, 100, 25)));
                var nonce = "mirror" + Guid.NewGuid().ToString("N")[..12];
                await Send(socket, TermProtocol.Frame(TermFrameKind.Input, Encoding.UTF8.GetBytes("echo " + nonce + "\r")));
                Assert.That(await ReadUntil(socket, nonce, TimeSpan.FromSeconds(30)), Is.True, "the typed input came back through the stream");
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", Timeout());
            }

            // A member can't end it either.
            using (var member = gateway.Http(GatewayScopes.Interact, Member))
                Assert.That((await member.DeleteAsync($"/mesh/mirror-probe/{id}")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(probes.Get(id!), Is.Not.Null, "still running after the member's refused delete");

            var ended = await http.DeleteAsync($"/mesh/mirror-probe/{id}");
            Assert.That(ended.IsSuccessStatusCode, Is.True, await ended.Content.ReadAsStringAsync());
            Assert.That(Directory.Exists(folder), Is.False, "ending the probe removes its scratch folder");
            Assert.That(probes.Get(id!), Is.Null);
            Assert.That(await http.GetStringAsync("/sessions"), Does.Not.Contain(id!));
        }
        finally { temp.DeleteAll(); }
    }

    /// <summary>The probe's session id from <c>POST /mesh/mirror-probe</c>'s <c>{ session }</c> body.</summary>
    private static string? SessionIdOf(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("session", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    /// <summary>Reads the stream's frames until an Output or Replay frame's text, gathered, holds <paramref name="text"/>.</summary>
    private static async Task<bool> ReadUntil(WebSocket socket, string text, TimeSpan within)
    {
        var seen = new StringBuilder();
        using var cts = new CancellationTokenSource(within);
        var buffer = new byte[64 * 1024];
        try
        {
            while (true)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer, cts.Token);
                    if (result.MessageType == WebSocketMessageType.Close) return false;
                    message.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);
                var (kind, payload) = await TermProtocol.ReadFrameAsync(new MemoryStream(message.ToArray()), cts.Token);
                if (kind is TermFrameKind.Output or TermFrameKind.Replay) seen.Append(Encoding.UTF8.GetString(payload));
                if (seen.ToString().Contains(text, StringComparison.Ordinal)) return true;
            }
        }
        catch (OperationCanceledException) { return false; }
    }

    /// <summary>A gateway on a TestServer with no listed sessions, real named pipes, and <paramref name="probes"/>.</summary>
    private sealed class MirrorProbeGateway : IAsyncDisposable
    {
        private WebApplication app = null!;
        public GatewayServices Services { get; private set; } = null!;
        public TestServer Server => app.GetTestServer();

        public static async Task<MirrorProbeGateway> StartAsync(IMirrorProbes probes)
        {
            var gateway = new MirrorProbeGateway();
            gateway.Services = new GatewayServices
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
                PeerKeys = NoPeerKeys.Instance,
                MeshJoin = NoMeshJoin.Instance,
                MirrorProbes = probes,
                ReadActivity = () => new Dictionary<string, TermActivityEntry>(),
            };
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            gateway.app = GatewayApp.Build(builder, gateway.Services);
            await gateway.app.StartAsync();
            return gateway;
        }

        public string Token(string scope, string subject) => Services.Tokens.Issue(subject, scope, TimeSpan.FromMinutes(5)).Token;

        public System.Net.Http.HttpClient Http(string scope, string subject)
        {
            var http = Server.CreateClient();
            http.DefaultRequestHeaders.Authorization = new("Bearer", Token(scope, subject));
            return http;
        }

        public async ValueTask DisposeAsync()
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
