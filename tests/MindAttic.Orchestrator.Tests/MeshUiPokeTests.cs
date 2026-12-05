using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3021: a <c>ui</c> poke's body, the bus kind it travels as, and how UI pokes are gathered.</summary>
public sealed class MeshUiPokeParseTests
{
    [Test]
    public void Ui_poke_keeps_its_revision_and_epoch()
    {
        var poke = MeshPokeBus.Parse("ui", 18342, 3, "laptop");
        Assert.That(poke, Is.EqualTo(new MeshPokeEvent { What = MeshPokeBus.Ui, From = "laptop", Rev = 18342, Epoch = 3 }));
        Assert.That(MeshPokeBus.KindOf(poke!), Is.EqualTo(MeshPokeBus.UiKind));
    }

    [TestCase(null, 0L)]
    [TestCase(0L, 0L)]
    [TestCase(-5L, 0L)]
    [TestCase(7L, null)]
    [TestCase(7L, -1L)]
    public void Ui_poke_without_a_revision_or_epoch_is_refused(long? rev, long? epoch) =>
        Assert.That(MeshPokeBus.Parse("ui", rev, epoch, "laptop"), Is.Null);

    [TestCase("members")]
    [TestCase("sessions")]
    [TestCase("stats")]
    public void Other_pokes_drop_any_revision(string what)
    {
        var poke = MeshPokeBus.Parse(what, 9, 2, "laptop");
        Assert.That(poke, Is.EqualTo(new MeshPokeEvent { What = what, From = "laptop" }));
        Assert.That(MeshPokeBus.KindOf(poke!), Is.EqualTo(MeshPokeBus.Kind));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("UI")]
    [TestCase("everything")]
    public void Unknown_what_is_refused(string? what) => Assert.That(MeshPokeBus.Parse(what, 1, 0, "laptop"), Is.Null);

    [TestCase(10L, 2L, 2L, 9L, true)]
    [TestCase(9L, 2L, 2L, 9L, false)]
    [TestCase(3L, 2L, 2L, 9L, false)]
    [TestCase(3L, 3L, 2L, 9L, true)]
    [TestCase(null, null, 2L, 9L, true)]
    [TestCase(1L, 0L, 0L, 0L, true)]
    public void A_hint_is_news_only_above_the_watermark_of_the_same_epoch(long? rev, long? epoch, long replicaEpoch, long watermark, bool news) =>
        Assert.That(MeshUiFollower.IsNews(rev, epoch, replicaEpoch, watermark), Is.EqualTo(news));
}

public sealed class MeshUiPokeCoalescerTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    [Test]
    public async Task Offers_during_the_wait_go_as_one_poke_with_the_highest_revision()
    {
        var gate = new TaskCompletionSource();
        var sent = new List<(long Rev, long Epoch)>();
        var coalescer = new MeshUiPokeCoalescer(() => gate.Task, (rev, epoch) => { lock (sent) sent.Add((rev, epoch)); return Task.CompletedTask; });
        coalescer.Offer(5, 1);
        coalescer.Offer(9, 1);
        coalescer.Offer(7, 1);
        gate.SetResult();
        await coalescer.Pending.WaitAsync(Wait);
        Assert.That(sent, Is.EqualTo(new[] { (9L, 1L) }));
    }

    [Test]
    public async Task A_newer_epoch_wins_over_a_higher_revision_of_the_old_one()
    {
        var gate = new TaskCompletionSource();
        var sent = new List<(long Rev, long Epoch)>();
        var coalescer = new MeshUiPokeCoalescer(() => gate.Task, (rev, epoch) => { lock (sent) sent.Add((rev, epoch)); return Task.CompletedTask; });
        coalescer.Offer(900, 1);
        coalescer.Offer(4, 2);
        coalescer.Offer(800, 1);
        gate.SetResult();
        await coalescer.Pending.WaitAsync(Wait);
        Assert.That(sent, Is.EqualTo(new[] { (4L, 2L) }));
    }

    [Test]
    public async Task An_offer_after_a_round_starts_the_next_one()
    {
        var sent = new List<(long Rev, long Epoch)>();
        var coalescer = new MeshUiPokeCoalescer(() => Task.CompletedTask, (rev, epoch) => { lock (sent) sent.Add((rev, epoch)); return Task.CompletedTask; });
        coalescer.Offer(3, 0);
        await coalescer.Pending.WaitAsync(Wait);
        coalescer.Offer(4, 0);
        await coalescer.Pending.WaitAsync(Wait);
        Assert.That(sent, Is.EqualTo(new[] { (3L, 0L), (4L, 0L) }));
    }

    [Test]
    public async Task An_offer_while_a_poke_is_going_is_not_lost()
    {
        var sending = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var sent = new List<(long Rev, long Epoch)>();
        var coalescer = new MeshUiPokeCoalescer(() => Task.CompletedTask, async (rev, epoch) =>
        {
            lock (sent) sent.Add((rev, epoch));
            if (rev == 1) { sending.SetResult(); await release.Task; }
        });
        coalescer.Offer(1, 0);
        var first = coalescer.Pending;
        await sending.Task.WaitAsync(Wait);
        coalescer.Offer(2, 0);
        var second = coalescer.Pending;
        release.SetResult();
        await Task.WhenAll(first, second).WaitAsync(Wait);
        Assert.That(sent, Is.EqualTo(new[] { (1L, 0L), (2L, 0L) }));
    }

    [Test]
    public async Task A_failed_poke_is_contained_and_the_next_still_goes()
    {
        var failures = new List<Exception>();
        var sent = new List<long>();
        var coalescer = new MeshUiPokeCoalescer(() => Task.CompletedTask,
            (rev, _) => rev == 1 ? throw new InvalidOperationException("peer down") : Task.Run(() => { lock (sent) sent.Add(rev); }),
            ex => { lock (failures) failures.Add(ex); });
        coalescer.Offer(1, 0);
        await coalescer.Pending.WaitAsync(Wait);
        coalescer.Offer(2, 0);
        await coalescer.Pending.WaitAsync(Wait);
        Assert.Multiple(() =>
        {
            Assert.That(failures, Has.Count.EqualTo(1));
            Assert.That(sent, Is.EqualTo(new[] { 2L }));
        });
    }
}
