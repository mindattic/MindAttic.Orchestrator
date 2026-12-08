using System.Text;
using MindAttic.Orchestrator.Flow;
using MindAttic.Orchestrator.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T4117: what a served link pair carries shows per link and per channel kind in <see cref="MeshFlow.Report"/>.</summary>
public sealed class MeshFlowTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    [Test]
    public async Task BytesOverAServedLinkShowPerLinkAndPerChannel()
    {
        using var root = MeshChannelTests.Root();
        var one = MeshChannelTests.Node(root);
        var two = MeshChannelTests.Node(root);
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default, one, two);
        await using var acceptedLink = accepted;
        var server = new ChannelRegistry(ChannelOptions.Default);
        server.Register(ChannelKinds.Rpc, async (channel, cancel) =>
        {
            while (await channel.ReceiveAsync(cancel) is { } message) await channel.SendAsync(message, cancel);
        });
        _ = server.ServeAsync(accepted);

        var flow = new MeshFlow(new FlowRegistry(FlowOptions.Default), one.NodeId);
        await using var manager = new PeerConnectionManager(one, PeerLinkOptions.Default, flow: flow);
        var link = manager.Adopt(dialled);
        Assert.That(manager.Flow, Is.SameAs(flow));

        await using (var rpc = await manager.Channels.OpenAsync(link, ChannelKinds.Rpc).WaitAsync(Wait))
        {
            await rpc.SendAsync(Encoding.UTF8.GetBytes("ping"));
            Assert.That(await rpc.ReceiveAsync().AsTask().WaitAsync(Wait), Is.EqualTo(Encoding.UTF8.GetBytes("ping")));
        }

        var report = flow.Report(manager.Links);
        Assert.That(report, Has.Count.EqualTo(1));
        var reported = report[0];
        Assert.That(reported.NodeId, Is.EqualTo(two.NodeId));
        Assert.That(reported.Open, Is.True);
        Assert.That(reported.Flow.Id, Is.EqualTo($"mesh:{one.NodeId}>{two.NodeId}"));
        Assert.That(reported.Flow.BytesSent, Is.GreaterThanOrEqualTo(4), "the link counts what its streams carry, framing included");
        Assert.That(reported.Flow.BytesReceived, Is.GreaterThanOrEqualTo(4));

        Assert.That(reported.Channels.Select(c => c.Kind), Is.EqualTo(new[] { ChannelKinds.Rpc.Name }));
        var channelFlow = reported.Channels[0].Flow;
        Assert.That(channelFlow.Id, Is.EqualTo($"mesh-channel:{one.NodeId}>{two.NodeId}:rpc"));
        Assert.That((channelFlow.BytesSent, channelFlow.MessagesSent), Is.EqualTo((4L, 1L)));
        Assert.That((channelFlow.BytesReceived, channelFlow.MessagesReceived), Is.EqualTo((4L, 1L)));
        Assert.That(channelFlow.LastActivity, Is.Not.Null);
    }

    [Test]
    public void ANodeWithNoLinksReportsNone()
    {
        var flow = new MeshFlow(new FlowRegistry(FlowOptions.Default), "node-one");
        flow.ChannelTo("node-two", ChannelKinds.Rpc.Name).Sent(10);

        Assert.That(flow.Report([]), Is.Empty, "a peer's counters outlive its link, but only links are reported");
    }
}
