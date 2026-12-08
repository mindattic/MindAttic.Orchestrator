using MindAttic.Orchestrator.Flow;
using MindAttic.Orchestrator.Status;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Tickets;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T4136: a counter takes reported totals (set, not added) and works the rate out from two reports; TermFlow
/// keeps a hosted CLI's two edges from its host's term-session reports, unknown until one carries totals, gone when it ends.</summary>
public sealed class TermFlowReportTests
{
    private static readonly DateTime Start = new(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
    private static readonly FlowOptions Options = new(TimeSpan.FromSeconds(1), 4);

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset now = now;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan by) => now += by;
    }

    private static TermSessionEvent Message(string id, string sessionEvent, TermFlowCounts? flow = null) =>
        new(new TermSessionRecord { Id = id, HostPid = 4242, Flow = flow }, sessionEvent);

    private static TermFlowCounts Counts(double seconds, long cliOut = 0, long cliIn = 0, long viewerOut = 0, long viewerIn = 0, long errors = 0) => new()
    {
        CliOutBytes = cliOut, CliOutChunks = cliOut / 100, CliInBytes = cliIn, CliInWrites = cliIn / 10,
        ViewerOutBytes = viewerOut, ViewerOutFrames = viewerOut / 100, ViewerInBytes = viewerIn, ViewerInFrames = viewerIn / 10,
        Errors = errors, Viewers = 1, AtUtc = Start.AddSeconds(seconds),
    };

    [Test]
    public void ReportedTotalsReplaceTheCountersAndTwoReportsGiveTheRate()
    {
        var counter = new FlowCounter(FlowEdgeId.Of("cli", "a", "b"), Options, new ManualClock(Start));

        counter.Report(1000, 4000, 10, 40, 0, Start);
        Assert.That(counter.Rate, Is.EqualTo(default(FlowRate)), "one report has no rate");
        Assert.That(counter.Totals.BytesSent, Is.EqualTo(1000));

        var rate = counter.Report(1500, 6000, 15, 60, 2, Start.AddSeconds(2));
        Assert.That(counter.Totals, Is.EqualTo(new FlowTotals(1500, 6000, 15, 60, 2, Start.AddSeconds(2))), "set, not added");
        Assert.That(rate, Is.EqualTo(new FlowRate(Start.AddSeconds(2), 250, 1000, 2.5, 10)));
        Assert.That(counter.History(), Has.Length.EqualTo(1));
    }

    [Test]
    public void ALowerTotalStartsANewBaseline()
    {
        var counter = new FlowCounter(FlowEdgeId.Of("cli", "a", "b"), Options, new ManualClock(Start));
        counter.Report(1000, 0, 10, 0, 0, Start);
        var before = counter.Report(2000, 0, 20, 0, 0, Start.AddSeconds(1));

        Assert.That(counter.Report(100, 0, 1, 0, 0, Start.AddSeconds(2)), Is.EqualTo(before), "the host restarted: no rate from a negative difference");
        Assert.That(counter.Totals.BytesSent, Is.EqualTo(100));
        Assert.That(counter.Report(400, 0, 4, 0, 0, Start.AddSeconds(3)).BytesSent, Is.EqualTo(300));
    }

    [Test]
    public void AReportedCounterGoesQuietAfterTwoWindowsWithoutAReport()
    {
        var clock = new ManualClock(Start);
        var counter = new FlowCounter(FlowEdgeId.Of("cli", "a", "b"), Options, clock);
        counter.Report(0, 0, 0, 0, 0, Start);
        counter.Report(500, 0, 5, 0, 0, Start.AddSeconds(1));

        clock.Advance(TimeSpan.FromSeconds(1.5));
        Assert.That(counter.Sample().BytesSent, Is.EqualTo(500), "a sample between reports keeps the reported rate");
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.That(counter.Sample().BytesSent, Is.Zero);
        Assert.That(counter.Totals.BytesSent, Is.EqualTo(500));
    }

    [Test]
    public void TwoReportsFromAHostGiveTheSessionsRates()
    {
        var registry = new FlowRegistry(Options, new ManualClock(Start));
        var flow = new TermFlow(registry, "node1");

        flow.Take(Message("abc123", TermSessionEvents.Started, Counts(0, cliOut: 1000, cliIn: 100, viewerOut: 2000, viewerIn: 200)));
        flow.Take(Message("abc123", TermSessionEvents.Flow, Counts(2, cliOut: 5000, cliIn: 300, viewerOut: 8000, viewerIn: 400, errors: 1)));

        var session = flow.Of("abc123");
        Assert.That(session, Is.Not.Null);
        Assert.That(session!.Cli.Id.Value, Is.EqualTo("cli:p:node1:term:abc123>p:node1:term:abc123:cli"));
        Assert.That(session.Viewers.Id.Value, Is.EqualTo("viewer:p:node1:viewers>p:node1:term:abc123"));
        Assert.That(session.Cli.Rate.BytesReceived, Is.EqualTo(2000), "what the CLI wrote out, per second");
        Assert.That(session.Cli.Rate.BytesSent, Is.EqualTo(100));
        Assert.That(session.Viewers.Rate.BytesReceived, Is.EqualTo(3000), "what the host wrote to its viewers, per second");
        Assert.That(session.Viewers.Rate.BytesSent, Is.EqualTo(100));
        Assert.That(session.Viewers.Totals.Errors, Is.EqualTo(1));
        Assert.That(registry.Counters, Has.Count.EqualTo(2));
    }

    [Test]
    public void AMessageWithoutCountsLeavesTheSessionUnknown()
    {
        var registry = new FlowRegistry(Options);
        var flow = new TermFlow(registry, "node1");

        flow.Take(Message("old001", TermSessionEvents.Started));
        flow.Take(Message("old001", TermSessionEvents.Changed));

        Assert.That(flow.Of("old001"), Is.Null, "unknown, not zero");
        Assert.That(registry.Counters, Is.Empty);
    }

    [Test]
    public void EndedRemovesTheSessionsEdges()
    {
        var registry = new FlowRegistry(Options);
        var flow = new TermFlow(registry, "node1");
        flow.Take(Message("abc123", TermSessionEvents.Started, Counts(0, cliOut: 1000)));
        flow.Take(Message("other1", TermSessionEvents.Started, Counts(0, cliOut: 1000)));

        flow.Take(Message("abc123", TermSessionEvents.Ended, Counts(1, cliOut: 1200)));

        Assert.That(flow.Of("abc123"), Is.Null);
        Assert.That(registry.Counters.Select(c => c.Id), Is.EquivalentTo(new[] { flow.CliEdge("other1"), flow.ViewerEdge("other1") }));
    }

    [Test]
    public void TheHubFeedsItsTermFlowFromTheTermSessionMessages()
    {
        using var stream = new StatusStreamServer { PipeName = "test-" + Guid.NewGuid() };
        var flow = new TermFlow(new FlowRegistry(Options), "node1");
        var hub = new AppBusHub(stream, new TicketActivityFeed()) { TermFlow = flow };

        hub.Take(StatusEnvelope.Of(TermBus.Kind, Message("abc123", TermSessionEvents.Flow, Counts(0, cliOut: 1000)), TermBus.Version));
        hub.Take(StatusEnvelope.Of(TermBus.Kind, Message("abc123", TermSessionEvents.Flow, Counts(1, cliOut: 1800)), TermBus.Version));
        Assert.That(flow.Of("abc123")?.Cli.Rate.BytesReceived, Is.EqualTo(800));

        hub.Take(StatusEnvelope.Of(TermBus.Kind, Message("abc123", TermSessionEvents.Ended), TermBus.Version));
        Assert.That(flow.Of("abc123"), Is.Null);
    }
}
