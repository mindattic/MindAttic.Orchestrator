using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Status;
using MindAttic.SideBar.Term;
using MindAttic.SideBar.Ui.Dashboard;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>A feed's pushed read (M.ORCH-T5727): run at its start, on its topics, on Soon and after what a reconnect shows was missed;
/// a burst makes one read, reads never overlap, and nothing signalled means nothing done.</summary>
[NonParallelizable] // The gathering time and AppBusClient.Send are process-wide.
public sealed class PushedReadTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10), Quiet = TimeSpan.FromMilliseconds(300);

    private readonly TempDirs temps = new();
    private Func<StatusEnvelope, bool> wasSend = null!;
    private PushedTopics topics = null!;
    private int reads;

    [SetUp]
    public void SetUp()
    {
        wasSend = AppBusClient.Send;
        AppBusClient.Send = static e => StatusInbox.TrySend(e, "test-none-" + Guid.NewGuid().ToString("N")); // no daemon
        ActivityTunables.Apply(new() { SideBarPushGatherMs = 20 });
        topics = new();
        reads = 0;
    }

    [TearDown]
    public void TearDown()
    {
        AppBusClient.Send = wasSend;
        ActivityTunables.Apply(new());
        temps.DeleteAll();
    }

    private PushedRead Read(PushedTopics on, params string[] follows)
    {
        var read = new PushedRead(on, () => Interlocked.Increment(ref reads), follows);
        Expect(1, "the read at the start");
        return read;
    }

    /// <summary>Waits for <paramref name="count"/> reads, then that no more come.</summary>
    private void Expect(int count, string why)
    {
        Assert.That(SpinWait.SpinUntil(() => Volatile.Read(ref reads) >= count, Soon), Is.True, why);
        Thread.Sleep(Quiet);
        Assert.That(Volatile.Read(ref reads), Is.EqualTo(count), why);
    }

    private static ChangeNotice Notice(string topic, long seq, string epoch = "a", string machine = "PC-1") =>
        new() { Topic = topic, Machine = machine, Epoch = epoch, Seq = seq };

    [Test]
    public void The_gathering_and_reconnect_waits_are_settings()
    {
        ActivityTunables.Apply(new());
        Assert.That(ActivityTunables.SideBarPushGather, Is.EqualTo(TimeSpan.FromMilliseconds(50)));
        Assert.That(ActivityTunables.StatusReconnectMax, Is.EqualTo(TimeSpan.FromSeconds(10)));
        ActivityTunables.Apply(new() { SideBarPushGatherMs = 5, StatusReconnectMaxSeconds = 3 });
        Assert.That(ActivityTunables.SideBarPushGather, Is.EqualTo(TimeSpan.FromMilliseconds(5)));
        Assert.That(ActivityTunables.StatusReconnectMax, Is.EqualTo(TimeSpan.FromSeconds(3)));
    }

    [Test]
    public void It_reads_at_its_start_on_its_topics_and_on_Soon_and_not_for_another_topic()
    {
        using var read = Read(topics, ChangeBus.Ticket, "store:Pacer");
        topics.Signal(ChangeBus.Clis);
        Expect(1, "another topic");
        topics.Signal(ChangeBus.Ticket);
        Expect(2, "its topic");
        topics.Signal("STORE:pacer");
        Expect(3, "a topic in another case");
        read.Soon();
        Expect(4, "Soon");
    }

    [Test]
    public void A_burst_makes_one_read()
    {
        ActivityTunables.Apply(new() { SideBarPushGatherMs = 200 });
        using var read = Read(topics, ChangeBus.Ticket, ChangeBus.Clis);
        for (var i = 0; i < 50; i++) topics.Signal(i % 2 == 0 ? ChangeBus.Ticket : ChangeBus.Clis);
        Expect(2, "a burst");
    }

    [Test]
    public void Signals_during_a_read_make_one_more_after_it()
    {
        using var entered = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        int running = 0, most = 0;
        using var read = new PushedRead(topics, () =>
        {
            most = Math.Max(most, Interlocked.Increment(ref running));
            entered.Set();
            go.Wait(Soon);
            Interlocked.Decrement(ref running);
            Interlocked.Increment(ref reads);
        }, [ChangeBus.Ticket]);
        Assert.That(entered.Wait(Soon), Is.True);
        for (var i = 0; i < 5; i++) topics.Signal(ChangeBus.Ticket);
        go.Set();
        Expect(2, "one more after the running one");
        Assert.That(most, Is.EqualTo(1), "never two at once");
    }

    [Test]
    public void A_failed_read_is_contained_and_a_disposed_one_reads_no_more()
    {
        var read = new PushedRead(topics, () =>
        {
            if (Interlocked.Increment(ref reads) == 1) throw new InvalidOperationException("no");
        }, [ChangeBus.Ticket]);
        Expect(1, "the failed read");
        topics.Signal(ChangeBus.Ticket);
        Expect(2, "after a failed one");
        read.Dispose();
        topics.Signal(ChangeBus.Ticket);
        read.Soon();
        Expect(2, "disposed");
    }

    [Test]
    public void A_reconnect_reads_again_only_for_a_newer_number_or_another_epoch()
    {
        using var read = Read(topics, ChangeBus.Ticket);
        topics.Take(Notice(ChangeBus.Ticket, 4));
        Expect(2, "a number not seen before");

        topics.Connected(false);
        topics.Connected(true);
        topics.Take(Notice(ChangeBus.Ticket, 4));
        Expect(2, "the same number handed over again");
        topics.Take(Notice(ChangeBus.Ticket, 7));
        Expect(3, "a newer number");

        topics.Take(Notice(StateBus.Settings, 1, epoch: "b"));
        Expect(4, "another epoch, whichever topic shows it");
        topics.Take(Notice(ChangeBus.Ticket, 1, epoch: "b"));
        Expect(5, "its numbers start again");
        topics.Take(Notice(ChangeBus.Ticket, 1, machine: "PC-2"));
        Expect(6, "each machine has numbers of its own");
    }

    [Test]
    public void The_model_follows_every_kind_no_notice_numbers_and_each_connect()
    {
        var model = Model();
        foreach (var kind in PushedTopics.Unnumbered)
        {
            reads = 0;
            using var read = Read(model.Topics, kind);
            model.Bus.Dispatch(StatusEnvelope.Of(kind, new { any = 1 }, 99));
            Expect(2, kind);
            model.Topics.Connected(true);
            Expect(3, kind + " on connect");
        }
        Assert.That(PushedTopics.Unnumbered, Is.EquivalentTo(new[] { AppBus.AgentState, AppBus.Activity, MeshPokeBus.Kind }));
    }

    [Test]
    public void The_model_takes_changed_notices_from_the_stream()
    {
        var model = Model();
        using var read = Read(model.Topics, ChangeBus.Logins);
        model.Bus.Dispatch(StatusEnvelope.Of(AppBus.Changed, Notice(ChangeBus.Logins, 1), ChangeBus.Version));
        Expect(2, "the notice");
        model.Bus.Dispatch(StatusEnvelope.Of(AppBus.Changed, Notice(ChangeBus.Logins, 1), ChangeBus.Version));
        Expect(2, "the same notice again");
    }

    [Test]
    public void This_process_s_own_writes_reach_its_feeds_with_no_daemon_while_the_model_runs()
    {
        var model = Model();
        using var read = Read(model.Topics, ChangeBus.Ticket, "prompts", StateBus.Settings);
        model.Start();
        try
        {
            Assert.That(ChangeBus.Say("Prompts"), Is.False, "no daemon took it");
            Expect(2, "a notice");
            AppBusClient.PublishTicket("M.ORCH-T1", TicketEvents.Closed);
            Expect(3, "a kind that carries its topic");
            StateBus.Publish(StateBus.Settings, model.Store.Db, model.Store);
            Expect(4, "a store kind");
        }
        finally { model.Stop(); }
        ChangeBus.Say("prompts");
        Expect(4, "a stopped model");
    }

    private DashboardModel Model()
    {
        var dir = temps.New();
        return new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir });
    }
}
