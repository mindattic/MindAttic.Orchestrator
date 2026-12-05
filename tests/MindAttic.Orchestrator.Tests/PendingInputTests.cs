using MindAttic.Orchestrator.Term.Wpf;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Keys typed into a mirrored tab while its stream is down are held up to a bound and sent after reattach, or
/// discarded past it (M.ORCH-T2807).</summary>
public sealed class PendingInputTests
{
    [Test]
    public void Keys_are_held_in_order_and_taken_once()
    {
        var pending = new PendingInput(64);
        Assert.That(pending.Hold("ab"), Is.EqualTo(PendingInput.Outcome.Held));
        Assert.That(pending.Hold("c\r"), Is.EqualTo(PendingInput.Outcome.Held));
        Assert.That(pending.Any, Is.True);
        Assert.That(pending.Bytes, Is.EqualTo(4));
        Assert.That(pending.Take(), Is.EqualTo("abc\r"));
        Assert.That(pending.Take(), Is.Null);
        Assert.That(pending.Any, Is.False);
    }

    [Test]
    public void Passing_the_bound_discards_everything_until_the_next_take()
    {
        var pending = new PendingInput(4);
        Assert.That(pending.Hold("abc"), Is.EqualTo(PendingInput.Outcome.Held));
        Assert.That(pending.Hold("de"), Is.EqualTo(PendingInput.Outcome.Overflowed));
        Assert.That(pending.Bytes, Is.EqualTo(0));
        Assert.That(pending.Hold("f"), Is.EqualTo(PendingInput.Outcome.Discarded));
        Assert.That(pending.Overflowed, Is.True);
        Assert.That(pending.Take(), Is.Null);
        Assert.That(pending.Overflowed, Is.False);
        Assert.That(pending.Hold("g"), Is.EqualTo(PendingInput.Outcome.Held));
        Assert.That(pending.Take(), Is.EqualTo("g"));
    }

    [Test]
    public void The_bound_counts_utf8_bytes_and_zero_holds_nothing()
    {
        var pending = new PendingInput(3);
        Assert.That(pending.Hold("é"), Is.EqualTo(PendingInput.Outcome.Held));
        Assert.That(pending.Hold("é"), Is.EqualTo(PendingInput.Outcome.Overflowed));
        Assert.That(new PendingInput(0).Hold("a"), Is.EqualTo(PendingInput.Outcome.Overflowed));
        Assert.That(new PendingInput(-5).MaxBytes, Is.EqualTo(0));
    }
}
