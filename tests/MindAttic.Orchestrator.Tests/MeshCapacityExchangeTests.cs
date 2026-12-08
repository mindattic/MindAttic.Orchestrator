using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3800: each node's capacity published over its links on the capacity channel, and placement preferring a fresh
/// link reading over the mesh_resources row, falling back to the row once the link reading is stale.</summary>
public sealed class MeshCapacityExchangeTests
{
    private string dir = "";

    [SetUp]
    public void SetUp() => dir = Directory.CreateTempSubdirectory("capacity-exchange-").FullName;

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(dir, recursive: true); }
        catch (IOException) { }
    }

    private CapacityBook Book(string name) => new(Path.Combine(dir, name));

    private static CapacityReading Reading(string machine, double ramFreeGb, int slots) =>
        new(machine, ramFreeGb, 20, slots, MemoryLevel.Ok, DateTime.UtcNow, 30);

    [Test]
    public async Task TwoLinkedNodes_ExchangeTheirCapacity()
    {
        var one = Book("one");
        var two = Book("two");
        one.WriteSelf(Reading("desk", 12, 3));
        two.WriteSelf(Reading("laptop", 6, 1));
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        await using var dialledLink = dialled;
        await using var acceptedLink = accepted;
        var serving = new ChannelRegistry(ChannelOptions.Default);
        using var answerer = new CapacityExchange(two);
        answerer.Register(serving);
        _ = serving.ServeAsync(accepted);
        using var opener = new CapacityExchange(one);

        var theirs = await opener.OpenAsync(new ChannelRegistry(ChannelOptions.Default), dialled).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.That(theirs?.Machine, Is.EqualTo("laptop"));
        Assert.That(one.Peers().Single().Reading.FreeSlots, Is.EqualTo(1));
        Assert.That(one.Peers().Single().PeerNodeId, Is.EqualTo(dialled.PeerNodeId));
        var until = DateTime.UtcNow.AddSeconds(20);
        while (two.Peers().Count == 0 && DateTime.UtcNow < until) await Task.Delay(20);
        Assert.That(two.Peers().Single().Reading.Machine, Is.EqualTo("desk"));
        Assert.That(two.Peers().Single().Capacity(DateTime.UtcNow).RamFreeGb, Is.EqualTo(12));
    }

    [Test]
    public void PeersFor_PrefersAFreshLinkReading_AndFallsBackToTheRowWhenStale()
    {
        var now = DateTime.UtcNow;
        var shares = new Dictionary<string, MeshPace.MachineShare>(StringComparer.OrdinalIgnoreCase)
        {
            ["laptop"] = new("laptop", 0, 1, 1, 4),
        };
        MeshResources.Row[] rows = [new("laptop", now, 5, 0, 2L * 1024 * 1024 * 1024, 50, [], AdmissionLevel: MemoryLevel.Ok, AdmissionFits: 1)];
        var reading = Reading("laptop", 10, 3) with { AgeSeconds = 2 };

        var fresh = NodeCapacity.Merge(rows, [new CapacityBook.Entry("node-b", reading, now.AddSeconds(-3))], shares, 120, now).Single();
        Assert.That(fresh.FreeSlots, Is.EqualTo(3), "the link reading wins while fresh");
        Assert.That(fresh.AgeSeconds, Is.EqualTo(5));
        Assert.That(fresh.ShareFree, Is.EqualTo(3));

        var stale = NodeCapacity.Merge(rows, [new CapacityBook.Entry("node-b", reading, now.AddSeconds(-300))], shares, 120, now).Single();
        Assert.That(stale.FreeSlots, Is.EqualTo(1), "a stale link reading falls back to the row");
        Assert.That(stale.RamFreeGb, Is.EqualTo(2));

        var linkOnly = NodeCapacity.Merge([], [new CapacityBook.Entry("node-b", reading, now)], shares, 120, now);
        Assert.That(linkOnly.Single().Machine, Is.EqualTo("laptop"), "a link reading stands in when the shared database can't be read");
    }

    [Test]
    public void Book_ForgetsAPeerAndKeepsOnlyItsLatestReading()
    {
        var book = Book("book");
        book.Keep("node-b", Reading("laptop", 4, 1), DateTime.UtcNow);
        book.Keep("node-b", Reading("laptop", 8, 2), DateTime.UtcNow);
        book.Keep("node-c", Reading("tower", 16, 4), DateTime.UtcNow);
        Assert.That(book.Peers().Single(e => e.PeerNodeId == "node-b").Reading.FreeSlots, Is.EqualTo(2));
        book.Forget("node-b");
        Assert.That(book.Peers().Select(e => e.PeerNodeId), Is.EqualTo(new[] { "node-c" }));
    }
}
