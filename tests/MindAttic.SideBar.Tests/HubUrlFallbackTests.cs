using System.Net;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Settings;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5167 (docs/contracts/HUB_STORE.md decision 6): a call goes to the hub's URL only under <c>both</c> and only when
/// its link didn't carry it.</summary>
public sealed class HubUrlFallbackTests
{
    private readonly List<string> posted = [];
    private readonly List<string> log = [];

    [SetUp]
    public void SetUp() { posted.Clear(); log.Clear(); }

    private Task<JsonNode?> CallAsync(string transport, Func<Task<JsonNode?>> link, bool linked = true)
    {
        var settings = new OrchestratorSettings
        {
            Gateway = new GatewaySettings { MeshTransport = transport, Remotes = [new GatewayRemote { Name = "snowcrash", Url = "https://hub.example:1", SealedPeerKey = "sealed" }] },
        };
        return HubUrlFallback.Wrap((_, _, _) => link(), "SnowCrash", () => linked, () => settings, log.Add, (remote, method, _, _) =>
        {
            posted.Add(remote.Name + " " + method);
            return Task.FromResult<JsonNode?>("url");
        })!(HubMeshStore.MembersRead, new JsonObject { ["machine"] = "a-value" }, default);
    }

    private static Task<JsonNode?> NoLink() => throw new MeshStoreException(MeshStoreException.Unavailable, "no mesh link to the hub");

    [Test]
    public async Task With_the_link_down_both_uses_the_url_and_logs_it()
    {
        Assert.That((await CallAsync("both", NoLink, linked: false))!.GetValue<string>(), Is.EqualTo("url"));
        await CallAsync("both", () => throw new IOException("dropped"));
        Assert.That(posted, Is.EqualTo(new[] { "snowcrash " + HubMeshStore.MembersRead, "snowcrash " + HubMeshStore.MembersRead }));
        Assert.That(log, Has.Count.EqualTo(2));
        Assert.That(log[0], Does.Contain("URL").And.Not.Contain("a-value"));
    }

    [Test]
    public void With_the_link_down_mindattic_never_uses_the_url()
    {
        Assert.That(Assert.ThrowsAsync<MeshStoreException>(() => CallAsync("mindattic", NoLink, linked: false))!.Reason, Is.EqualTo(MeshStoreException.Unavailable));
        Assert.That(posted, Is.Empty);
    }

    [Test]
    public async Task A_link_that_answers_or_refuses_is_the_only_way_asked()
    {
        Assert.That((await CallAsync("both", () => Task.FromResult<JsonNode?>("link")))!.GetValue<string>(), Is.EqualTo("link"));
        Assert.That(log.Single(), Does.Contain("mesh link"));
        Assert.ThrowsAsync<MeshStoreException>(() => CallAsync("both", () => throw new MeshStoreException(MeshStoreException.Unavailable, "its SQL is down")));
        Assert.That(posted, Is.Empty);
    }

    [Test]
    public void The_urls_errors_keep_the_contracts_codes()
    {
        var busy = Assert.Throws<MeshStoreException>(() => HubUrlFallback.Answer("store.x", 429, "{\"code\":\"busy\",\"error\":\"wait\",\"retryAfterMs\":50}"))!;
        Assert.That((busy.Reason, busy.RetryAfterMs), Is.EqualTo((MeshStoreException.Busy, (int?)50)));
        Assert.That(Assert.Throws<MeshStoreException>(() => HubUrlFallback.Answer("store.x", 404, ""))!.Reason, Is.EqualTo(MeshStoreException.Unavailable));
        Assert.That(HubUrlFallback.Answer("store.x", 200, "null"), Is.Null);
    }
}

/// <summary>M.ORCH-T5167: <c>POST /mesh/hub/{op}</c> takes a peer's token alone and runs as that token's machine.</summary>
public sealed partial class GatewayTests
{
    private static readonly RosterBody HubRoster = new("mesh", 1,
    [
        new("node-hub", "snowcrash", [RosterMember.Node], "", DateTimeOffset.UtcNow, "test"),
        new("node-laptop", "laptop", [RosterMember.Node], "", DateTimeOffset.UtcNow, "test"),
    ], []);

    private static GatewayHubHttp HubHttp(List<string> ran, List<string> log) => new(new GatewayHubStore(() => HubRoster, "node-hub",
        MeshHubOptions.Default with { HubMachine = "snowcrash" }, new Dictionary<string, HubStoreOp>
        {
            ["store.test.write"] = new(true, (machine, _) => { ran.Add(machine); return Task.FromResult<(JsonNode?, int)>((new JsonObject(), 1)); }),
        }, log.Add), () => HubRoster, 16);

    [Test]
    public async Task A_hub_store_call_takes_only_a_peer_token()
    {
        await using var gateway = await StartPeerGatewayAsync();
        using var http = gateway.Server.CreateClient();
        Assert.That((await http.PostAsync("/mesh/hub/test.write", Json("{}"))).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        http.DefaultRequestHeaders.Authorization = new("Bearer", gateway.Token(GatewayScopes.Interact));
        Assert.That((await http.PostAsync("/mesh/hub/test.write", Json("{}"))).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [TestCase("laptop", "{}", 200)]
    [TestCase("laptop", "{\"machine\":\"snowcrash\"}", 403)]
    [TestCase("laptop", "{\"rows\":[{\"machine\":\"snowcrash\"}]}", 403)]
    [TestCase("stranger", "{}", 403)]
    public async Task A_hub_store_call_runs_as_the_tokens_machine(string peer, string args, int status)
    {
        List<string> ran = [], log = [];
        var body = (JsonObject)JsonNode.Parse(args)!;
        body["requestId"] = Guid.NewGuid().ToString();
        var result = await HubHttp(ran, log).ServeAsync("test.write", peer, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body.ToJsonString())), default);
        Assert.That((result as Microsoft.AspNetCore.Http.IStatusCodeHttpResult)?.StatusCode ?? 200, Is.EqualTo(status));
        Assert.That(ran, Is.EqualTo(status == 200 ? new[] { "laptop" } : []));
        Assert.That(log, Has.Count.EqualTo(peer == "laptop" ? 1 : 0));
    }
}
