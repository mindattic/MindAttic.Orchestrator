using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard.Flow;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T4704: a peer's Flow summary pulled over its link's rpc channel and kept in the flow book.</summary>
public sealed class MeshFlowExchangeTests
{
    private string dir = "";

    [SetUp]
    public void SetUp() => dir = Directory.CreateTempSubdirectory("flow-exchange-").FullName;

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(dir, recursive: true); }
        catch (IOException) { }
    }

    [Test]
    public async Task ASummary_RoundTripsOverAServedLink()
    {
        var one = new FlowBook(Path.Combine(dir, "one"));
        var two = new FlowBook(Path.Combine(dir, "two"));
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        await using var dialledLink = dialled;
        await using var acceptedLink = accepted;
        var node = dialled.PeerNodeId;
        var edge = new FlowEdge($"mesh:m:{node}>m:other", "mesh", $"m:{node}", "m:other", null, "lan");
        FlowTopologySlice topology = new([new FlowNode($"m:{node}", "machine", null, "laptop")], [edge]);
        FlowMetricsSlice metrics = new(null, new Dictionary<string, FlowEdgeMetrics> { [edge.Id] = new(10, 20, 1, 2, 0, null, 0, 5) });
        two.WriteSelf(FlowPeers.Own(node, topology, metrics, 15, DateTime.UtcNow));
        var serving = new ChannelRegistry(ChannelOptions.Default);
        PeerRpc.Register(serving, new Dictionary<string, Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>>
        {
            [PeerRpc.Flow] = (_, _, _) => Task.FromResult(FlowExchange.Answer(two, DateTime.UtcNow)),
        });
        _ = serving.ServeAsync(accepted);
        using var puller = new FlowExchange(one);

        var theirs = await puller.PullAsync(new ChannelRegistry(ChannelOptions.Default), dialled).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.That(theirs?.NodeId, Is.EqualTo(node));
        var kept = one.Peers().Single();
        Assert.That(kept.NodeId, Is.EqualTo(node));
        Assert.That(kept.Summary.IntervalSeconds, Is.EqualTo(15));
        Assert.That(kept.Summary.Edges.Single(), Is.EqualTo(edge));
        Assert.That(kept.Summary.Metrics?[edge.Id].BytesSentPerSecond, Is.EqualTo(10));
        Assert.That(FlowPeers.Topology(new([], []), one.Peers()).Edges.Single().Id, Is.EqualTo(edge.Id));

        one.Forget(node);
        Assert.That(one.Peers(), Is.Empty);
    }

    [Test]
    public void AWatchingAsk_IsMarkedAndExpires()
    {
        var book = new FlowBook(dir);
        var now = DateTime.UtcNow;

        FlowExchange.Answer(book, now);
        Assert.That(book.Asked(now), Is.False);

        FlowExchange.Answer(book, now, FlowExchange.Watches(new JsonObject { ["watch"] = true }));
        Assert.That(book.Asked(now), Is.True);
        Assert.That(book.Asked(now + FlowBook.MarkWindow + TimeSpan.FromSeconds(1)), Is.False);
        Assert.That(FlowExchange.Watches(new JsonObject { ["watch"] = false }), Is.False);
        Assert.That(FlowExchange.Watches(null), Is.False);

        Assert.That(book.Watching(now), Is.False);
        book.MarkWatching(now);
        Assert.That(book.Watching(now), Is.True);
    }
}
