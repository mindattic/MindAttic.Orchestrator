using MindAttic.SideBar.Status;
using MindAttic.SideBar.Tickets;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>The app bus's <c>changed</c> kind (M.ORCH-T5725): a topic's notice is numbered by the hub, the latest kept per topic
/// and machine, and the kinds that already carry a topic number it too.</summary>
[NonParallelizable] // swaps AppBusClient.Send and AppBusClient.Hub, which are process-wide
public sealed class ChangeBusTests
{
    private StatusStreamServer stream = null!;
    private AppBusHub hub = null!;
    private Func<StatusEnvelope, bool> wasSend = null!;
    private AppBusHub? wasHub;

    [SetUp]
    public void SetUp()
    {
        wasSend = AppBusClient.Send;
        wasHub = AppBusClient.Hub;
        AppBusClient.Hub = null;
        stream = new StatusStreamServer { PipeName = "test-" + Guid.NewGuid().ToString("N") };
        hub = new AppBusHub(stream, new TicketActivityFeed()) { Machine = "PC-1" };
    }

    [TearDown]
    public void TearDown()
    {
        AppBusClient.Send = wasSend;
        AppBusClient.Hub = wasHub;
        stream.Dispose();
    }

    private ChangeNotice? Kept(string topic, string machine = "PC-1") =>
        stream.Retained(AppBusHub.ChangedKey(machine, topic)) is { } line ? StatusStream.Deserialize(line)!.PayloadAs<ChangeNotice>() : null;

    private static StatusEnvelope Peer(string epoch, long seq) => StatusEnvelope.Of(AppBus.Changed,
        new ChangeNotice { Topic = ChangeBus.Ticket, Machine = "PC-2", Epoch = epoch, Seq = seq }, ChangeBus.Version);

    [Test]
    public void A_notice_from_any_process_is_numbered_per_topic_and_the_latest_kept()
    {
        AppBusClient.Send = e => { hub.Take(StatusStream.Deserialize(StatusStream.Serialize(e))!); return true; };
        Assert.That(ChangeBus.Say("Prompts", " 7 "), Is.True);
        AppBusClient.Hub = hub;
        Assert.That(ChangeBus.Say("prompts", "8"), Is.True);
        Assert.That(ChangeBus.Say("notes"), Is.True);

        Assert.That(Kept("prompts"), Is.EqualTo(new ChangeNotice { Topic = "prompts", Key = "8", Machine = "PC-1", Epoch = hub.Epoch, Seq = 2 }));
        Assert.That(Kept("notes"), Is.EqualTo(new ChangeNotice { Topic = "notes", Machine = "PC-1", Epoch = hub.Epoch, Seq = 1 }));
    }

    [Test]
    public void A_kind_that_already_carries_a_topic_numbers_it()
    {
        hub.Take(StatusEnvelope.Of(AppBus.Ticket, new TicketBusEvent { Id = "M.ORCH-T1", Event = TicketEvents.Closed, Source = "tickets-db" }));
        hub.Take(StatusEnvelope.Of(AppBus.Clis, new CliList()));
        hub.Take(StatusEnvelope.Of(AppBus.Logins, new LoginsPayload()));
        foreach (var kind in StateBus.Kinds) hub.Take(StatusEnvelope.Of(kind, new { store = "x" }));
        stream.PublishReadings([new MeterReading { Email = "amy@example.com", WeekPercent = 1, ReadUtc = DateTime.UtcNow }]);
        stream.PublishSnapshot(DateTime.UtcNow);

        Assert.That(Kept(ChangeBus.Ticket)?.Key, Is.EqualTo("M.ORCH-T1"));
        foreach (var topic in (string[])[ChangeBus.Ticket, ChangeBus.Clis, ChangeBus.Logins, ChangeBus.Usage, ChangeBus.Snapshot, .. StateBus.Kinds])
            Assert.That(Kept(topic)?.Seq, Is.EqualTo(1), topic);
    }

    [Test]
    public void Another_store_s_state_isn_t_this_topic_changing()
    {
        var own = new AppBusHub(stream, new TicketActivityFeed()) { Machine = "PC-1", OwnStore = @"C:\own\orchestrator.db" };
        own.Take(StatusEnvelope.Of(StateBus.Members, new { store = @"C:\scratch\orchestrator.db" }));
        Assert.That(Kept(StateBus.Members), Is.Null);
    }

    [Test]
    public void Each_hub_has_an_epoch_of_its_own() =>
        Assert.That(new AppBusHub(stream, new TicketActivityFeed()).Epoch, Is.Not.Empty.And.Not.EqualTo(hub.Epoch));

    [Test]
    public void Notices_said_at_once_are_kept_and_sent_in_order()
    {
        AppBusClient.Hub = hub;
        Parallel.For(0, 500, i => ChangeBus.Say("prompts", i.ToString()));
        Assert.That(Kept("prompts")?.Seq, Is.EqualTo(500));
    }

    [Test]
    public void A_peer_s_notice_keeps_its_own_numbers_beside_this_machine_s()
    {
        AppBusClient.Hub = hub;
        ChangeBus.Say(ChangeBus.Ticket);
        hub.Take(Peer("a", 9));
        hub.Take(Peer("a", 8));
        Assert.That(Kept(ChangeBus.Ticket, "pc-2")?.Seq, Is.EqualTo(9), "an older one never replaces it");
        hub.Take(Peer("b", 1));
        Assert.That(Kept(ChangeBus.Ticket, "PC-2"), Has.Property("Epoch").EqualTo("b").And.Property("Seq").EqualTo(1), "its daemon started again");
        hub.Take(Peer("", 0));
        Assert.That(Kept(ChangeBus.Ticket, "PC-2")?.Epoch, Is.EqualTo("b"), "an unnumbered one of a peer's is dropped");
        hub.Take(StatusEnvelope.Of(AppBus.Changed, Kept(ChangeBus.Ticket)!, ChangeBus.Version));
        Assert.That(Kept(ChangeBus.Ticket)?.Seq, Is.EqualTo(1), "this hub's own, come back from a peer, isn't numbered again");
    }

    [Test]
    public async Task A_new_subscriber_gets_every_kept_topic_s_latest()
    {
        AppBusClient.Hub = hub;
        ChangeBus.Say("prompts");
        ChangeBus.Say("prompts");
        ChangeBus.Say("notes");
        stream.Start();
        var got = new List<ChangeNotice>();
        var both = new TaskCompletionSource();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var bus = new StatusBus().On<ChangeNotice>(AppBus.Changed, (_, n) =>
        {
            got.Add(n);
            if (got.Count == 2) both.TrySetResult();
        }, ChangeBus.Version);
        var client = StatusStreamClient.RunAsync(bus.Dispatch, _ => { }, stop.Token, stream.PipeName);
        await both.Task.WaitAsync(stop.Token);
        stop.Cancel();
        await client;
        Assert.That(got.Select(n => (n.Topic, n.Seq)), Is.EquivalentTo(new[] { ("prompts", 2L), ("notes", 1L) }));
    }

    [Test]
    public void With_no_daemon_a_notice_is_dropped_and_nothing_is_thrown()
    {
        AppBusClient.Send = e => StatusInbox.TrySend(e, "test-none-" + Guid.NewGuid().ToString("N"));
        Assert.That(ChangeBus.Say(ChangeBus.Ticket, "M.ORCH-T1"), Is.False);
        AppBusClient.Send = _ => throw new IOException("no pipe");
        Assert.That(ChangeBus.Say(ChangeBus.Ticket), Is.False);
        Assert.That(ChangeBus.Say(" "), Is.False);
        Assert.That(ChangeBus.Say(null!), Is.False);
    }
}
