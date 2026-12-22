using MindAttic.SideBar.Flow;
using MindAttic.SideBar.Settings;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T3907: each Flow edge counts bytes and messages each way without a lock, works out a rate per window on a
/// sample and keeps a bounded ring of them.</summary>
public sealed class FlowCounterTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private static readonly FlowEdgeId Edge = FlowEdgeId.Of("mesh", "m:a", "m:b", "rpc");

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset now = now;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan by) => now += by;
    }

    [Test]
    public void EdgeIdsFollowTheDesign()
    {
        Assert.That(FlowEdgeId.Of("ui", "p:a:renderer:1", "p:a:uihost").Value, Is.EqualTo("ui:p:a:renderer:1>p:a:uihost"));
        Assert.That(Edge.ToString(), Is.EqualTo("mesh:m:a>m:b:rpc"));
    }

    [Test]
    public void OptionsComeFromTheSettings()
    {
        var options = FlowOptions.From(new OrchestratorSettings { FlowSampleMs = 500, FlowHistoryMinutes = 2 });
        Assert.That(options.RateWindow, Is.EqualTo(TimeSpan.FromMilliseconds(500)));
        Assert.That(FlowOptions.ForSideBar(new OrchestratorSettings { FlowSampleMs = 500, SideBarPollSeconds = 20 }).RateWindow, Is.EqualTo(TimeSpan.FromSeconds(20)));
        Assert.That(options.HistoryLength, Is.EqualTo(240));
        Assert.That(FlowOptions.Default.HistoryLength, Is.EqualTo(900), "15 minutes of one-second rates by default");
    }

    [Test]
    public void TotalsCountEachWayAndTheLastActivity()
    {
        var clock = new ManualClock(Start);
        var counter = new FlowCounter(Edge, new FlowOptions(TimeSpan.FromSeconds(1), 4), clock);
        Assert.That(counter.Totals.LastActivity, Is.Null);

        counter.Sent(100);
        counter.Sent(50);
        clock.Advance(TimeSpan.FromSeconds(3));
        counter.Received(10);
        counter.Failed();

        Assert.That(counter.Totals, Is.EqualTo(new FlowTotals(150, 10, 2, 1, 1, Start.AddSeconds(3))));
    }

    [Test]
    public void RatesAreTakenOverAFullWindowOnTheClock()
    {
        var clock = new ManualClock(Start);
        var counter = new FlowCounter(Edge, new FlowOptions(TimeSpan.FromSeconds(1), 4), clock);
        counter.Sample();

        counter.Sent(1000);
        counter.Received(400);
        counter.Received(400);
        clock.Advance(TimeSpan.FromMilliseconds(500));
        Assert.That(counter.Sample(), Is.EqualTo(default(FlowRate)), "half a window is not a rate yet");

        clock.Advance(TimeSpan.FromMilliseconds(1500));
        var rate = counter.Sample();
        Assert.That(rate, Is.EqualTo(new FlowRate(Start.AddSeconds(2), 500, 400, 0.5, 1)));
        Assert.That(counter.Rate, Is.EqualTo(rate));

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.That(counter.Sample(), Is.EqualTo(new FlowRate(Start.AddSeconds(3), 0, 0, 0, 0)), "a quiet window is a zero rate");
    }

    [Test]
    public void TheRingKeepsTheNewestRatesOldestFirst()
    {
        var clock = new ManualClock(Start);
        var counter = new FlowCounter(Edge, new FlowOptions(TimeSpan.FromSeconds(1), 3), clock);
        counter.Sample();
        Assert.That(counter.History(), Is.Empty);

        for (var i = 1; i <= 5; i++)
        {
            counter.Sent(i);
            clock.Advance(TimeSpan.FromSeconds(1));
            counter.Sample();
        }

        Assert.That(counter.History().Select(r => r.BytesSent), Is.EqualTo(new double[] { 3, 4, 5 }));
        Assert.That(counter.History().Select(r => r.At), Is.EqualTo(new[] { Start.AddSeconds(3), Start.AddSeconds(4), Start.AddSeconds(5) }));
    }

    [Test]
    public void ConcurrentAddsAreNeverLost()
    {
        var registry = new FlowRegistry(new FlowOptions(TimeSpan.FromSeconds(1), 4), new ManualClock(Start));
        const int threads = 8, adds = 20_000;

        Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, _ =>
        {
            var counter = registry.Counter(Edge);
            for (var i = 0; i < adds; i++)
            {
                counter.Sent(3);
                counter.Received(1);
            }
        });

        var totals = registry.Counter(Edge).Totals;
        Assert.That(registry.Counters, Has.Count.EqualTo(1), "every thread got the one counter");
        Assert.That(totals.MessagesSent, Is.EqualTo(threads * adds));
        Assert.That(totals.BytesSent, Is.EqualTo(3L * threads * adds));
        Assert.That(totals.MessagesReceived, Is.EqualTo(threads * adds));
        Assert.That(totals.BytesReceived, Is.EqualTo((long)threads * adds));
    }

    [Test]
    public void TheRegistrySamplesEveryCounterAndForgetsRemovedEdges()
    {
        var clock = new ManualClock(Start);
        var registry = new FlowRegistry(new FlowOptions(TimeSpan.FromSeconds(1), 4), clock);
        var other = FlowEdgeId.Of("term", "p:a:renderer:1", "p:a:uihost");
        registry.Counter(Edge);
        registry.Counter(other);
        registry.Sample();
        registry.Counter(Edge).Sent(10);
        registry.Counter(other).Received(20);
        clock.Advance(TimeSpan.FromSeconds(2));
        registry.Sample();

        Assert.That(registry.Counter(Edge).Rate.BytesSent, Is.EqualTo(5));
        Assert.That(registry.Counter(other).Rate.BytesReceived, Is.EqualTo(10));
        Assert.That(registry.Remove(other), Is.True);
        Assert.That(registry.Counters.Select(c => c.Id), Is.EqualTo(new[] { Edge }));
    }
}
