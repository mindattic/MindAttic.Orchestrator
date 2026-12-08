using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;
using NUnit.Framework;
using static MindAttic.Orchestrator.Mesh.MeshDoctor;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T4084: mesh handshake's gateway step and mesh doctor's health check reach a peer over its MindAttic link when
/// <c>mesh.transport</c> selects it, fall back to Tailscale under both, and change nothing under tailscale; the rpc channel that
/// carries the call.</summary>
public sealed class MeshLinkHealthTests
{
    private static MeshMembers.Member Member(string machine, string? url = "https://100.64.0.7:7443", string? pin = "AB") =>
        new(machine, 1, "1", url, pin, DateTime.UtcNow, null);

    private static readonly MeshDoctor.Health OverLink = Answered("""{"ok":true,"version":"1.2.3","protocol":7,"dashboard":true}""", 12, ViaLink);
    private static readonly MeshDoctor.Health OverTailscale = new(true, false, "Answered in 9 ms", false, MeshPaths.Tailscale);

    [Test]
    public void Under_mindattic_the_link_carries_the_health_and_tailscale_is_never_asked()
    {
        var tailscale = 0;
        var health = HealthOver("mindattic", Member("rig", url: null), _ => OverLink, _ => { tailscale++; return OverTailscale; });

        Assert.That(health!.Ok, Is.True);
        Assert.That(health.Via, Is.EqualTo(ViaLink));
        Assert.That(health.Dashboard, Is.True, "the dashboard flag comes from the peer's own answer");
        Assert.That(health.Detail, Does.Contain("over its mesh link").And.Contain("version 1.2.3").And.Contain("protocol 7"));
        Assert.That(tailscale, Is.Zero);
        Assert.That(GatewayHealth(Member("rig", url: null, pin: null), health).Verdict, Is.EqualTo(Verdict.Ok), "no pin is needed over the link");
    }

    [Test]
    public void Under_mindattic_a_link_that_fails_is_the_failure()
    {
        var tailscale = 0;
        var health = HealthOver("mindattic", Member("rig"), _ => new(false, false, "no mesh link to rig", Via: ViaLink), _ => { tailscale++; return OverTailscale; });

        Assert.That(health!.Ok, Is.False);
        Assert.That(tailscale, Is.Zero);
        var check = GatewayHealth(Member("rig"), health);
        Assert.That(check.Verdict, Is.EqualTo(Verdict.Fail));
        Assert.That(check.Detail, Does.Contain("no mesh link to rig"));
    }

    [Test]
    public void Under_both_the_link_goes_first_and_tailscale_takes_over_when_it_fails()
    {
        var first = HealthOver("both", Member("rig"), _ => OverLink, _ => throw new InvalidOperationException("the link answered"));
        Assert.That(first!.Via, Is.EqualTo(ViaLink));

        var fallen = HealthOver("both", Member("rig"), _ => new(false, false, "no mesh link to rig", Via: ViaLink), _ => OverTailscale);
        Assert.That(fallen, Is.EqualTo(OverTailscale));

        var neither = HealthOver("both", Member("rig"), _ => new(false, false, "no mesh link to rig", Via: ViaLink), _ => new(false, true, "ssl"));
        Assert.That(neither!.Ok, Is.False);
        Assert.That(neither.PinRefused, Is.True);
        Assert.That(neither.Detail, Does.Contain("ssl").And.Contain("no mesh link to rig"));

        var unrecorded = HealthOver("both", Member("rig", url: null), _ => new(false, false, "no mesh link to rig", Via: ViaLink), _ => throw new InvalidOperationException("no URL to ask"));
        Assert.That(unrecorded!.Ok, Is.False);
    }

    [Test]
    public void Under_tailscale_nothing_changes()
    {
        var link = 0;
        MeshDoctor.Health Link(MeshMembers.Member _) { link++; return OverLink; }

        Assert.That(HealthOver("tailscale", Member("rig"), Link, _ => OverTailscale), Is.EqualTo(OverTailscale));
        Assert.That(HealthOver(null, Member("rig"), Link, _ => OverTailscale), Is.EqualTo(OverTailscale));
        Assert.That(HealthOver("tailscale", Member("rig", url: null), Link, _ => OverTailscale), Is.Null, "no gateway recorded, as before");
        Assert.That(link, Is.Zero);
        Assert.That(GatewayHealth(Member("rig", pin: null), OverTailscale).Verdict, Is.EqualTo(Verdict.Warn), "the pin still matters over Tailscale");
    }

    [Test]
    public async Task A_peer_answers_an_rpc_call_over_the_link_and_refuses_a_method_it_lacks()
    {
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        await using var dialledLink = dialled;
        await using var acceptedLink = accepted;
        var serving = new ChannelRegistry(ChannelOptions.Default);
        string? caller = null;
        PeerRpc.Register(serving, new Dictionary<string, Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>>
        {
            [PeerRpc.Health] = (peer, _, _) => { caller = peer; return Task.FromResult<JsonNode?>(new JsonObject { ["ok"] = true, ["version"] = "1.2.3" }); },
        });
        _ = serving.ServeAsync(accepted);
        var calling = new ChannelRegistry(ChannelOptions.Default);

        var result = await PeerRpc.CallAsync(calling, dialled, PeerRpc.Health).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.That(result!["version"]!.GetValue<string>(), Is.EqualTo("1.2.3"));
        Assert.That(caller, Is.EqualTo(accepted.PeerNodeId), "the method is told which peer called");
        var refused = Assert.ThrowsAsync<PeerRpcException>(() => PeerRpc.CallAsync(calling, dialled, "nope").WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.That(refused!.Code, Is.EqualTo(PeerRpc.MethodNotFound));
    }

    [Test]
    public async Task A_peer_that_serves_no_rpc_refuses_the_channel()
    {
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        await using var dialledLink = dialled;
        await using var acceptedLink = accepted;
        _ = new ChannelRegistry(ChannelOptions.Default).ServeAsync(accepted);

        Assert.ThrowsAsync<ChannelRefusedException>(() =>
            PeerRpc.CallAsync(new ChannelRegistry(ChannelOptions.Default), dialled, PeerRpc.Health).WaitAsync(TimeSpan.FromSeconds(20)));
    }
}
