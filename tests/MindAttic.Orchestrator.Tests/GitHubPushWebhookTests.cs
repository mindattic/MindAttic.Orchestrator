using System.Net;
using System.Net.Http;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The GitHub push webhook receiver (M.ORCH-T3360): the signature check, what a signed delivery becomes, the repo-pushed
/// event it makes (source github-webhook, id the delivery's), and that the daemon raises it once.</summary>
public sealed class GitHubPushWebhookTests
{
    internal static readonly byte[] Secret = Encoding.UTF8.GetBytes("test-only-webhook-secret");
    internal const string Delivery = "3f2c1a9e-6d0b-4c8e-9a51-2b7d4e6f8a10";
    internal const string Before = "e5da9d92c0ffee00000000000000000000000000";
    internal const string After = "0dc21d45c0ffee00000000000000000000000000";

    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    internal static byte[] PushBody(string reference = "refs/heads/main", string after = After, bool deleted = false) => Encoding.UTF8.GetBytes(
        $$"""{"ref":"{{reference}}","before":"{{Before}}","after":"{{after}}","deleted":{{(deleted ? "true" : "false")}},"repository":{"full_name":"mindattic/MindAttic.Orchestrator"},"commits":[]}""");

    [Test]
    public void The_signature_is_the_bodys_HMAC_SHA256_under_the_secret()
    {
        var body = PushBody();
        Assert.That(GitHubPushWebhook.SignatureMatches(Secret, body, GitHubPushWebhook.Sign(Secret, body)), Is.True);
        Assert.That(GitHubPushWebhook.SignatureMatches(Secret, body, GitHubPushWebhook.Sign(Secret, body).ToUpperInvariant().Replace("SHA256=", "sha256=")), Is.True,
            "hex case doesn't matter");
    }

    [Test]
    public void A_missing_wrong_or_misshapen_signature_is_refused()
    {
        var body = PushBody();
        var good = GitHubPushWebhook.Sign(Secret, body);
        Assert.That(GitHubPushWebhook.SignatureMatches(Secret, body, null), Is.False);
        Assert.That(GitHubPushWebhook.SignatureMatches(Secret, body, ""), Is.False);
        Assert.That(GitHubPushWebhook.SignatureMatches(Secret, body, GitHubPushWebhook.Sign(Encoding.UTF8.GetBytes("another"), body)), Is.False);
        Assert.That(GitHubPushWebhook.SignatureMatches(Secret, PushBody(after: Before), good), Is.False, "another body");
        Assert.That(GitHubPushWebhook.SignatureMatches(Secret, body, "sha1=" + good["sha256=".Length..]), Is.False);
        Assert.That(GitHubPushWebhook.SignatureMatches(Secret, body, good[..^2]), Is.False, "short");
        Assert.That(GitHubPushWebhook.SignatureMatches(Secret, body, good[..^2] + "zz"), Is.False, "not hex");
        Assert.That(GitHubPushWebhook.SignatureMatches([], body, good), Is.False, "no secret");
    }

    [Test]
    public void A_branch_push_becomes_the_daemons_message()
    {
        var (push, outcome) = GitHubPushWebhook.Read("push", Delivery, PushBody("refs/heads/feature/x"));
        Assert.That(outcome, Is.EqualTo(GitHubPushWebhook.Outcome.Push));
        Assert.That(push, Is.EqualTo(new GitHubPushMessage
        {
            Delivery = Delivery, Repo = "mindattic/MindAttic.Orchestrator", Branch = "feature/x", Before = Before, After = After,
        }));
    }

    [Test]
    public void A_ping_a_tag_a_deletion_or_another_event_is_dropped()
    {
        Assert.That(GitHubPushWebhook.Read("ping", Delivery, "{}"u8), Is.EqualTo(((GitHubPushMessage?)null, GitHubPushWebhook.Outcome.Ping)));
        Assert.That(GitHubPushWebhook.Read("issues", Delivery, PushBody()).Outcome, Is.EqualTo(GitHubPushWebhook.Outcome.Ignored));
        Assert.That(GitHubPushWebhook.Read("push", Delivery, PushBody("refs/tags/v1")).Outcome, Is.EqualTo(GitHubPushWebhook.Outcome.Ignored));
        Assert.That(GitHubPushWebhook.Read("push", Delivery, PushBody(deleted: true)).Outcome, Is.EqualTo(GitHubPushWebhook.Outcome.Ignored));
        Assert.That(GitHubPushWebhook.Read("push", Delivery, PushBody(after: RepoPushedEvent.ZeroSha)).Outcome, Is.EqualTo(GitHubPushWebhook.Outcome.Ignored));
    }

    [Test]
    public void A_push_missing_its_delivery_or_a_field_is_malformed()
    {
        Assert.That(GitHubPushWebhook.Read("push", null, PushBody()).Outcome, Is.EqualTo(GitHubPushWebhook.Outcome.Malformed));
        Assert.That(GitHubPushWebhook.Read("push", "not-a-guid", PushBody()).Outcome, Is.EqualTo(GitHubPushWebhook.Outcome.Malformed));
        Assert.That(GitHubPushWebhook.Read("push", Delivery, "not json"u8).Outcome, Is.EqualTo(GitHubPushWebhook.Outcome.Malformed));
        Assert.That(GitHubPushWebhook.Read("push", Delivery, """{"ref":"refs/heads/main","before":"a","after":"b"}"""u8).Outcome,
            Is.EqualTo(GitHubPushWebhook.Outcome.Malformed), "no repository");
    }

    [Test]
    public void The_event_is_from_github_webhook_and_keyed_by_the_delivery()
    {
        var (push, _) = GitHubPushWebhook.Read("push", Delivery, PushBody());
        var at = new DateTime(2026, 12, 6, 14, 0, 0, DateTimeKind.Utc);
        var e = RepoPushFanOut.FromGitHub(push!, at);

        Assert.That(e, Is.Not.Null);
        Assert.That(e!.EventId, Is.EqualTo(Guid.Parse(Delivery)));
        Assert.That(e.Source, Is.EqualTo(RepoPushSource.FromGitHubWebhook()));
        Assert.That((e.Repo, e.Branch, e.Before, e.After, e.PushedUtc), Is.EqualTo(("mindattic/MindAttic.Orchestrator", "main", Before, After, at)));
        Assert.That(RepoPushedEvent.Parse(e.ToJson()), Is.EqualTo(e), "it round-trips through the contract, as a peer reads it");
        Assert.That(RepoPushFanOut.FromGitHub(push! with { After = "not-a-sha" }, at), Is.Null);
        Assert.That(RepoPushFanOut.FromGitHub(push! with { Repo = "no-owner" }, at), Is.Null);
    }

    [Test]
    public async Task The_daemon_raises_a_webhook_push_once_however_often_GitHub_delivers_it()
    {
        var fanOut = new RepoPushFanOut(Path.Combine(temps.New(), MeshRepoPushWire.HeadsFileName));
        var received = new List<(RepoPushedEvent Event, string? From)>();
        fanOut.Received += (e, from) => received.Add((e, from));
        var e = RepoPushFanOut.FromGitHub(GitHubPushWebhook.Read("push", Delivery, PushBody()).Push!, DateTime.UtcNow)!;

        var send = fanOut.Announce(e, () => new OrchestratorSettings());
        Assert.That(send, Is.Not.Null);
        await send!;
        Assert.That(fanOut.Announce(e with { PushedUtc = DateTime.UtcNow }, () => new OrchestratorSettings()), Is.Null, "a redelivery dedupes");
        Assert.That(fanOut.Take(e.ToJson(), "omni"), Is.False, "a peer's copy of it dedupes too");

        Assert.That(received, Has.Count.EqualTo(1));
        Assert.That(received[0].Event, Is.EqualTo(e));
        Assert.That(received[0].From, Is.EqualTo("GitHub"));
        Assert.That(fanOut.Heads, Is.EqualTo(new[] { e }), "kept as its branch's last event, for a peer back from offline");
    }

    [Test]
    public void The_secret_reader_reads_the_vault_again_only_once_a_minute()
    {
        var now = new DateTime(2026, 12, 6, 14, 0, 0, DateTimeKind.Utc);
        string? stored = null;
        var reads = 0;
        var secret = GitHubWebhookSecretReader.Cached(() => { reads++; return stored; }, () => now);

        Assert.That(secret(), Is.Null, "none stored: the receiver is off");
        stored = "  test-only-webhook-secret  ";
        Assert.That(secret(), Is.Null, "reused within the minute");
        now += GitHubWebhookSecretReader.Reuse;
        Assert.That(secret(), Is.EqualTo(Secret), "trimmed");
        Assert.That(reads, Is.EqualTo(2));
        Assert.That(GitHubWebhookSecretReader.Read(() => throw new IOException("locked")), Is.Null);
    }
}

/// <summary><c>POST /github/push</c> (M.ORCH-T3360): off (404) while no secret is stored; an unsigned or wrongly signed delivery is
/// 401 and handed to nothing; a signed branch push is 202 and handed to the daemon once; a signed ping is 200.</summary>
public sealed partial class GatewayTests
{
    [Test]
    public async Task The_github_receiver_is_off_while_no_secret_is_stored()
    {
        var handed = new List<GitHubPushMessage>();
        await using var gateway = await StartGitHubGateway(null, handed);
        using var http = gateway.App.GetTestServer().CreateClient();

        var response = await http.SendAsync(GitHubDelivery("push", GitHubPushWebhookTests.PushBody(), sign: true));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(handed, Is.Empty);
    }

    [Test]
    public async Task An_unsigned_or_wrongly_signed_github_delivery_is_refused()
    {
        var handed = new List<GitHubPushMessage>();
        await using var gateway = await StartGitHubGateway(GitHubPushWebhookTests.Secret, handed);
        using var http = gateway.App.GetTestServer().CreateClient();
        var body = GitHubPushWebhookTests.PushBody();

        var unsigned = await http.SendAsync(GitHubDelivery("push", body, sign: false));
        var wrong = GitHubDelivery("push", body, sign: false);
        wrong.Headers.Add(GitHubPushWebhook.SignatureHeader, GitHubPushWebhook.Sign(Encoding.UTF8.GetBytes("another"), body));
        var wronglySigned = await http.SendAsync(wrong);

        Assert.That(unsigned.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(wronglySigned.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(handed, Is.Empty);
    }

    [Test]
    public async Task A_signed_github_push_is_handed_to_the_daemon_and_a_ping_is_answered()
    {
        var handed = new List<GitHubPushMessage>();
        await using var gateway = await StartGitHubGateway(GitHubPushWebhookTests.Secret, handed);
        using var http = gateway.App.GetTestServer().CreateClient();

        var ping = await http.SendAsync(GitHubDelivery("ping", "{\"zen\":\"x\"}"u8.ToArray(), sign: true));
        var push = await http.SendAsync(GitHubDelivery("push", GitHubPushWebhookTests.PushBody(), sign: true));
        var tag = await http.SendAsync(GitHubDelivery("push", GitHubPushWebhookTests.PushBody("refs/tags/v1"), sign: true));

        Assert.That(ping.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(push.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
        Assert.That(tag.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(handed, Has.Count.EqualTo(1));
        Assert.That(handed[0].Delivery, Is.EqualTo(GitHubPushWebhookTests.Delivery));
        Assert.That(handed[0].Branch, Is.EqualTo("main"));
    }

    private static HttpRequestMessage GitHubDelivery(string eventName, byte[] body, bool sign)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, GitHubPushWebhook.Route) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.Add(GitHubPushWebhook.EventHeader, eventName);
        request.Headers.Add(GitHubPushWebhook.DeliveryHeader, GitHubPushWebhookTests.Delivery);
        if (sign) request.Headers.Add(GitHubPushWebhook.SignatureHeader, GitHubPushWebhook.Sign(GitHubPushWebhookTests.Secret, body));
        return request;
    }

    private static async Task<MirrorCheckGateway> StartGitHubGateway(byte[]? secret, List<GitHubPushMessage> handed)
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
            ReadActivity = () => new Dictionary<string, TermActivityEntry>(),
            GitHubWebhookSecret = () => secret,
            GitHubPushed = m => { lock (handed) handed.Add(m); return true; },
        };
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        var app = GatewayApp.Build(builder, services);
        await app.StartAsync();
        return new(app, services);
    }
}
