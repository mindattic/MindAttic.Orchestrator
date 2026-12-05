using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Status;
using MindAttic.Orchestrator.Tickets;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The ticket feed polls slowly and wakes on a local ticket change on the bus (M.ORCH-T2974).</summary>
public sealed class TicketFeedWakeTests
{
    private string root = "";

    [SetUp]
    public void SetUp()
    {
        root = Path.Combine(Path.GetTempPath(), "feed-wake-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(root, true); } catch (IOException) { }
    }

    private static void WaitFor(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < until) Thread.Sleep(20);
    }

    [Test]
    public void The_poll_is_a_slow_safety_net_by_default()
    {
        Assert.That(OrchestratorSettings.DefaultTicketFeedPollSeconds, Is.InRange(15, 30));
        Assert.That(new OrchestratorSettings().TicketFeedPollSeconds, Is.EqualTo(OrchestratorSettings.DefaultTicketFeedPollSeconds));
    }

    [Test]
    public async Task A_local_ticket_change_on_the_bus_reads_the_feed_at_once_and_one_the_feed_published_does_not()
    {
        using var stream = new StatusStreamServer { PipeName = "test-" + Guid.NewGuid() };
        var hub = new AppBusHub(stream, new TicketActivityFeed());
        var polls = 0;
        using var cts = new CancellationTokenSource();
        var follow = hub.FollowFeedAsync(() => { Interlocked.Increment(ref polls); return root; }, () => TimeSpan.FromHours(1), cts.Token);
        WaitFor(() => Volatile.Read(ref polls) == 1);
        Assert.That(Volatile.Read(ref polls), Is.EqualTo(1));

        hub.Take(StatusEnvelope.Of(AppBus.Ticket, new TicketBusEvent { Id = "M.ORCH-T1", Event = TicketEvents.Claimed, Source = "orchestrator" }));
        WaitFor(() => Volatile.Read(ref polls) == 2);
        Assert.That(Volatile.Read(ref polls), Is.EqualTo(2));

        hub.PublishFromFeed(new TicketBusEvent { Id = "M.ORCH-T1", Event = TicketEvents.Closed, Source = "tickets-db" });
        Thread.Sleep(300);
        Assert.That(Volatile.Read(ref polls), Is.EqualTo(2));

        await cts.CancelAsync();
        await follow;
    }

    [Test]
    public async Task Wakes_that_come_while_one_is_pending_are_one_read()
    {
        using var stream = new StatusStreamServer { PipeName = "test-" + Guid.NewGuid() };
        var hub = new AppBusHub(stream, new TicketActivityFeed());
        hub.WakeFeed();
        hub.WakeFeed();
        hub.WakeFeed();
        var polls = 0;
        using var cts = new CancellationTokenSource();
        var follow = hub.FollowFeedAsync(() => { Interlocked.Increment(ref polls); return root; }, () => TimeSpan.FromHours(1), cts.Token);
        WaitFor(() => Volatile.Read(ref polls) == 2);
        Thread.Sleep(300);
        Assert.That(Volatile.Read(ref polls), Is.EqualTo(2));

        await cts.CancelAsync();
        await follow;
    }
}
