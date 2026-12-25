using System.Text.Json.Nodes;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Settings;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5165 (docs/contracts/HUB_STORE.md): MeshStoreAccess and MeshHubMachine choose the store, a spoke's calls go over
/// its link with the contract's errors, and the settings reach the Gateway as arguments.</summary>
public sealed class HubMeshStoreTests
{
    private static readonly MeshConfig Spoke = new("Server=unused", "omni");
    private static readonly OrchestratorSettings HubSettings = new() { MeshStoreAccess = "hub", MeshHubMachine = "SnowCrash" };

    private static HubMeshStore Store(Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>? link, OrchestratorSettings? settings = null) =>
        new(link, MeshHubOptions.From(settings ?? HubSettings));

    private static string? ReasonOf(AsyncTestDelegate call) => Assert.ThrowsAsync<MeshStoreException>(call)!.Reason;

    [Test]
    public void The_settings_choose_the_store()
    {
        Assert.That(Spoke.Store(new()), Is.InstanceOf<SqlMeshStore>(), "sql is the default");
        Assert.That(Spoke.Store(new() { MeshHubMachine = "SnowCrash" }), Is.InstanceOf<SqlMeshStore>(), "naming a hub alone changes nothing");
        Assert.That(Spoke.Store(HubSettings), Is.InstanceOf<HubMeshStore>());
        Assert.That((Spoke with { Machine = "snowcrash" }).Store(HubSettings), Is.InstanceOf<SqlMeshStore>(), "the hub keeps its own SQL");
        Assert.That(Spoke.Store(new() { MeshStoreAccess = "hub" }), Is.InstanceOf<HubMeshStore>(), "no hub named never falls back to SQL");
    }

    [Test]
    public async Task Members_are_read_from_the_hub()
    {
        var asked = new List<(string Method, string? Machine)>();
        var store = Spoke.Store(HubSettings, (method, args, _) =>
        {
            asked.Add((method, args?["machine"]?.GetValue<string>()));
            return Task.FromResult<JsonNode?>(new JsonArray(new JsonObject
            {
                ["machine"] = "snowcrash", ["protocol"] = 7, ["version"] = "v1", ["gatewayUrl"] = null, ["gatewayPin"] = null,
                ["lastSeen"] = "2026-12-24T10:00:00", ["joinNonceAt"] = null, ["displayName"] = "SnowCrash",
            }));
        });

        var member = (await store.MembersAsync()).Single();
        await store.MembersAsync("snowcrash");

        Assert.That((member.Machine, member.Protocol, member.DisplayName), Is.EqualTo(("snowcrash", 7, "SnowCrash")));
        Assert.That(member.LastSeen, Is.EqualTo(new DateTime(2026, 12, 24, 10, 0, 0)));
        Assert.That(asked, Is.EqualTo(new[] { (HubMeshStore.MembersRead, (string?)null), (HubMeshStore.MembersRead, "snowcrash") }));
    }

    [Test]
    public async Task A_heartbeat_carries_its_request_id_and_never_a_machine()
    {
        JsonNode? sent = null;
        await Store((_, args, _) => { sent = args; return Task.FromResult<JsonNode?>(new JsonObject()); }).HeartbeatAsync("r1", "v9");

        Assert.That(sent!["requestId"]!.GetValue<string>(), Is.EqualTo("r1"));
        Assert.That(sent["version"]!.GetValue<string>(), Is.EqualTo("v9"));
        Assert.That(sent["machine"], Is.Null, "the hub takes the machine from the link");
    }

    [Test]
    public void A_hub_that_cant_be_reached_is_unavailable()
    {
        Assert.That(ReasonOf(() => Store(null).MembersAsync()), Is.EqualTo(MeshStoreException.Unavailable));
        Assert.That(ReasonOf(() => Store((_, _, _) => throw new IOException("dropped")).MembersAsync()), Is.EqualTo(MeshStoreException.Unavailable));
        Assert.That(ReasonOf(() => Store((_, _, _) => throw new ChannelRefusedException("rpc", "not served")).MembersAsync()), Is.EqualTo(MeshStoreException.Unavailable));
        Assert.That(ReasonOf(() => Store(async (_, _, cancel) => { await Task.Delay(Timeout.Infinite, cancel); return null; },
            HubSettings with { MeshHubCallTimeoutSeconds = 1 }).MembersAsync()), Is.EqualTo(MeshStoreException.Unavailable));
    }

    [Test]
    public void The_callers_own_cancel_isnt_a_hub_down()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.That(async () => await Store((_, _, c) => Task.FromCanceled<JsonNode?>(c)).MembersAsync(cancel: cancel.Token),
            Throws.InstanceOf<OperationCanceledException>());
    }

    [Test]
    public void The_hubs_own_errors_come_through()
    {
        var busy = Assert.ThrowsAsync<MeshStoreException>(() =>
            Store((_, _, _) => throw new MeshStoreException(MeshStoreException.Busy, "slow down", 250)).MembersAsync())!;
        Assert.That((busy.Reason, busy.RetryAfterMs), Is.EqualTo((MeshStoreException.Busy, (int?)250)));
    }

    [Test]
    public void An_oversized_call_never_reaches_the_link()
    {
        var called = false;
        var store = Store((_, _, _) => { called = true; return Task.FromResult<JsonNode?>(null); }, HubSettings with { MeshHubMaxRequestKb = 16 });
        Assert.That(ReasonOf(() => store.HeartbeatAsync("r1", new string('x', 17 * 1024))), Is.EqualTo(MeshStoreException.TooLarge));
        Assert.That(called, Is.False);
    }

    [Test]
    public void The_daemon_passes_the_store_settings_to_the_gateway()
    {
        var hub = MeshHubOptions.From(HubSettings with { MeshHubMaxRequestKb = 128, MeshHubMaxBatchRows = 50, MeshHubCallsPerMinute = 60, MeshHubCallTimeoutSeconds = 5, MeshHubRequestKeepMinutes = 10 });
        Assert.That(new GatewaySettings { MeshHub = MeshHubOptions.Default }.Arguments(), Has.No.Member("--mesh-store-access"));
        var options = GatewayOptions.Parse(new GatewaySettings { MeshHub = hub }.Arguments(), out var error);
        Assert.That(error, Is.Empty);
        Assert.That(options!.MeshHub, Is.EqualTo(hub));
        Assert.That(GatewayOptions.Parse([], out _)!.MeshHub, Is.EqualTo(MeshHubOptions.Default));
        Assert.That(GatewayOptions.Parse(["serve", "--mesh-store-access", "carrier-pigeon"], out _), Is.Null);
        Assert.That(MeshHubOptions.From(new() { MeshHubMaxRequestKb = 4096, MeshChannelMessageKb = 1024 }).MaxRequestKb, Is.EqualTo(1024), "never past the channel's largest message");
    }
}
