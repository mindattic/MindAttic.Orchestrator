using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3134: only the machine hosting a CLI delivers its queued prompts, the head one at a time, once the CLI's
/// badge has stayed idle the settle time since it was first seen idle and since the last delivery; busy, asking or no badge waits,
/// a session hosted elsewhere is never touched, and a sending item this machine left behind is dropped once, never resent.</summary>
public sealed class PromptQueueDeliveryTests
{
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);

    private sealed class Rig
    {
        public readonly MeshUiReplica Replica = new(null);
        public DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
        public readonly Dictionary<string, TermActivityEntry> Badges = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Hosted = ["s1"];
        public readonly List<(string Session, string Text)> Sent = [];
        public int Flushes;
        public Func<string, string, Task>? Send;
        public readonly PromptQueueDelivery Delivery;

        public Rig()
        {
            Delivery = new(Replica, "rig", () => Settle, () => Flushes++, () => Now, _ => Badges, () => Hosted,
                (session, text) =>
                {
                    // At typing time the item must already be marked sending by this machine, and flushed.
                    var item = PromptQueue.Items(Replica, session).First(p => p.Text == text);
                    Assert.That(item.IsSending, Is.True);
                    Assert.That(item.Node, Is.EqualTo("rig"));
                    Assert.That(Flushes, Is.GreaterThan(0));
                    Sent.Add((session, text));
                    return Send?.Invoke(session, text) ?? Task.CompletedTask;
                });
        }

        public void Badge(string session, string activity) => Badges[session] = new(activity, 0);

        public Task<int> TickAfter(TimeSpan wait)
        {
            Now += wait;
            return Delivery.TickAsync();
        }

        public string[] Texts(string session = "s1") => [.. PromptQueue.Items(Replica, session).Select(p => p.Text)];
    }

    [Test]
    public async Task Idle_delivers_the_head_only_in_order_across_ticks()
    {
        var rig = new Rig();
        PromptQueue.Add(rig.Replica, "s1", "first", "rig");
        PromptQueue.Add(rig.Replica, "s1", "second", "omni");
        rig.Badge("s1", TermActivity.Idle);

        Assert.That(await rig.TickAfter(TimeSpan.Zero), Is.EqualTo(0), "first seen idle: the settle time starts now");
        Assert.That(await rig.TickAfter(Settle), Is.EqualTo(1));
        Assert.That(rig.Sent, Is.EqualTo(new[] { ("s1", "first") }), "one prompt per tick, the head");
        Assert.That(rig.Texts(), Is.EqualTo(new[] { "second" }), "a delivered prompt is removed");

        Assert.That(await rig.TickAfter(Settle), Is.EqualTo(1));
        Assert.That(rig.Sent.Select(s => s.Text), Is.EqualTo(new[] { "first", "second" }));
        Assert.That(rig.Texts(), Is.Empty);
        Assert.That(await rig.TickAfter(Settle), Is.EqualTo(0), "an empty queue sends nothing");
    }

    [TestCase(TermActivity.Busy)]
    [TestCase(TermActivity.Asking)]
    [TestCase(null)]
    public async Task Busy_asking_or_no_badge_waits(string? activity)
    {
        var rig = new Rig();
        PromptQueue.Add(rig.Replica, "s1", "hello", "rig");
        if (activity is not null) rig.Badge("s1", activity);

        for (var i = 0; i < 5; i++) Assert.That(await rig.TickAfter(Settle), Is.EqualTo(0));
        Assert.That(rig.Sent, Is.Empty);
        Assert.That(rig.Replica.Value(MeshUiKeys.QueueItem("s1", PromptQueue.Items(rig.Replica, "s1")[0].Id)), Does.Contain(PromptQueue.Queued));

        rig.Badge("s1", TermActivity.Idle);
        Assert.That(await rig.TickAfter(TimeSpan.Zero), Is.EqualTo(0), "turning idle starts the settle time");
        Assert.That(await rig.TickAfter(Settle), Is.EqualTo(1));
    }

    [Test]
    public async Task The_settle_gap_is_honoured_after_idle_and_after_a_delivery()
    {
        var rig = new Rig();
        PromptQueue.Add(rig.Replica, "s1", "a", "rig");
        PromptQueue.Add(rig.Replica, "s1", "b", "rig");
        rig.Badge("s1", TermActivity.Idle);

        await rig.TickAfter(TimeSpan.Zero);
        Assert.That(await rig.TickAfter(Settle - TimeSpan.FromSeconds(1)), Is.EqualTo(0), "not idle long enough yet");
        Assert.That(await rig.TickAfter(TimeSpan.FromSeconds(1)), Is.EqualTo(1));

        // The badge still reads idle right after the delivery (it hasn't turned busy yet): the gap counts from the delivery.
        Assert.That(await rig.TickAfter(TimeSpan.FromSeconds(1)), Is.EqualTo(0));
        Assert.That(await rig.TickAfter(Settle - TimeSpan.FromSeconds(2)), Is.EqualTo(0));

        // A busy blip resets it: idle must be seen afresh for the whole settle time.
        rig.Badge("s1", TermActivity.Busy);
        Assert.That(await rig.TickAfter(TimeSpan.FromSeconds(1)), Is.EqualTo(0));
        rig.Badge("s1", TermActivity.Idle);
        Assert.That(await rig.TickAfter(TimeSpan.FromSeconds(1)), Is.EqualTo(0));
        Assert.That(await rig.TickAfter(Settle - TimeSpan.FromSeconds(1)), Is.EqualTo(0));
        Assert.That(await rig.TickAfter(TimeSpan.FromSeconds(1)), Is.EqualTo(1));
        Assert.That(rig.Sent.Select(s => s.Text), Is.EqualTo(new[] { "a", "b" }));
    }

    [Test]
    public async Task A_session_hosted_on_another_machine_is_never_touched()
    {
        var rig = new Rig();
        var foreign = PromptQueue.Add(rig.Replica, "elsewhere", "not mine", "omni");
        PromptQueue.MarkSending(rig.Replica, "elsewhere", PromptQueue.Add(rig.Replica, "elsewhere", "theirs", "omni").Id, "rig");
        rig.Badge("elsewhere", TermActivity.Idle);

        for (var i = 0; i < 3; i++) Assert.That(await rig.TickAfter(Settle), Is.EqualTo(0));
        Assert.That(rig.Sent, Is.Empty);
        Assert.That(rig.Texts("elsewhere"), Is.EqualTo(new[] { "not mine", "theirs" }), "nothing removed from a queue this machine doesn't host");
        Assert.That(PromptQueue.Get(rig.Replica, "elsewhere", foreign.Id)!.IsSending, Is.False);
    }

    [Test]
    public async Task A_sending_item_this_machine_left_behind_is_dropped_once_and_not_resent()
    {
        var rig = new Rig();
        var left = PromptQueue.Add(rig.Replica, "s1", "half sent", "rig");
        PromptQueue.Add(rig.Replica, "s1", "next", "rig");
        PromptQueue.MarkSending(rig.Replica, "s1", left.Id, "rig");
        rig.Badge("s1", TermActivity.Busy);

        Assert.That(await rig.TickAfter(TimeSpan.Zero), Is.EqualTo(0));
        Assert.That(PromptQueue.Get(rig.Replica, "s1", left.Id), Is.Null, "the crash leftover is removed");
        Assert.That(rig.Texts(), Is.EqualTo(new[] { "next" }));
        Assert.That(await rig.TickAfter(Settle), Is.EqualTo(0));
        Assert.That(rig.Texts(), Is.EqualTo(new[] { "next" }), "dropped once; the rest is untouched");

        rig.Badge("s1", TermActivity.Idle);
        await rig.TickAfter(TimeSpan.Zero);
        Assert.That(await rig.TickAfter(Settle), Is.EqualTo(1));
        Assert.That(rig.Sent.Select(s => s.Text), Is.EqualTo(new[] { "next" }), "the leftover is never typed");
    }

    [Test]
    public async Task A_head_another_machine_is_sending_holds_the_queue()
    {
        var rig = new Rig();
        var head = PromptQueue.Add(rig.Replica, "s1", "theirs", "omni");
        PromptQueue.Add(rig.Replica, "s1", "after", "rig");
        PromptQueue.MarkSending(rig.Replica, "s1", head.Id, "omni");
        rig.Badge("s1", TermActivity.Idle);

        await rig.TickAfter(TimeSpan.Zero);
        Assert.That(await rig.TickAfter(Settle), Is.EqualTo(0));
        Assert.That(rig.Texts(), Is.EqualTo(new[] { "theirs", "after" }));
    }

    [Test]
    public async Task A_failed_send_is_removed_not_retried()
    {
        var rig = new Rig { Send = (_, _) => throw new IOException("That CLI has already exited (code 0).") };
        PromptQueue.Add(rig.Replica, "s1", "lost", "rig");
        rig.Badge("s1", TermActivity.Idle);

        await rig.TickAfter(TimeSpan.Zero);
        Assert.That(await rig.TickAfter(Settle), Is.EqualTo(0));
        Assert.That(rig.Sent, Has.Count.EqualTo(1));
        Assert.That(rig.Texts(), Is.Empty, "at most once: never typed twice");
        await rig.TickAfter(Settle);
        Assert.That(rig.Sent, Has.Count.EqualTo(1));
    }
}
