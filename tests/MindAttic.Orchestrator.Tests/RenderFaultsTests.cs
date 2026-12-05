using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using MindAttic.Orchestrator.Wpf.Services;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The dashboard's render-thread faults (M.ORCH-T2977): only composition's out-of-memory and render-thread failures
/// count, and a burst of them is one full line, a count at most every 30 s, and a new full line after a quiet gap.</summary>
[Apartment(ApartmentState.STA)]
public sealed class RenderFaultsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 20, 17, 48, TimeSpan.Zero);

    private sealed class Throwing(Exception ex) : DrawingVisual
    {
        // Drawn content under the point: WPF skips HitTestCore for a visual whose bounds are empty (M.ORCH-T3059).
        public Throwing(Exception ex, bool _) : this(ex)
        {
            using var dc = RenderOpen();
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, 10, 10));
        }

        protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) => throw ex;
    }

    private static Exception FromMedia(Exception ex)
    {
        try { VisualTreeHelper.HitTest(new Throwing(ex, true), new Point(0, 0)); }
        catch (Exception thrown) { return thrown; }
        Assert.Fail("the hit test didn't throw");
        return null!;
    }

    private static Exception FromHere(Exception ex)
    {
        try { throw ex; }
        catch (Exception thrown) { return thrown; }
    }

    [Test]
    public void Composition_out_of_memory_and_render_thread_failure_are_render_faults()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RenderFaults.IsRenderFault(FromMedia(new OutOfMemoryException())), Is.True);
            Assert.That(RenderFaults.IsRenderFault(FromMedia(new COMException("UCEERR_RENDERTHREADFAILURE", RenderFaults.RenderThreadFailure))), Is.True);
            Assert.That(RenderFaults.IsRenderFault(new InvalidOperationException("wrapped", FromMedia(new OutOfMemoryException()))), Is.True);
        });
    }

    [Test]
    public void Other_faults_are_not()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RenderFaults.IsRenderFault(null), Is.False);
            Assert.That(RenderFaults.IsRenderFault(FromHere(new OutOfMemoryException())), Is.False, "not raised in composition");
            Assert.That(RenderFaults.IsRenderFault(FromMedia(new COMException("other", unchecked((int)0x80004005)))), Is.False);
            Assert.That(RenderFaults.IsRenderFault(FromMedia(new InvalidOperationException())), Is.False);
        });
    }

    [Test]
    public void A_burst_is_one_full_line_then_counts_at_most_every_summary_interval()
    {
        var now = T0;
        var faults = new RenderFaults(() => now);

        Assert.That(faults.Note(out var count), Is.EqualTo(RenderFaults.Step.FirstOfBurst));
        Assert.That(count, Is.EqualTo(1));
        for (var i = 0; i < 50; i++)
        {
            now = now.AddMilliseconds(100);
            Assert.That(faults.Note(out _), Is.EqualTo(RenderFaults.Step.Counted));
        }
        now = T0 + RenderFaults.SummaryEvery;
        Assert.That(faults.Note(out count), Is.EqualTo(RenderFaults.Step.Summary));
        Assert.That(count, Is.EqualTo(51), "the faults since the first line");
        now = now.AddSeconds(1);
        Assert.That(faults.Note(out count), Is.EqualTo(RenderFaults.Step.Counted));
        Assert.That(count, Is.EqualTo(53), "the burst's total");
    }

    [Test]
    public void A_quiet_gap_starts_a_new_burst()
    {
        var now = T0;
        var faults = new RenderFaults(() => now);
        faults.Note(out _);
        now = now.AddSeconds(1);
        faults.Note(out _);

        now += RenderFaults.BurstGap;
        Assert.That(faults.Note(out var count), Is.EqualTo(RenderFaults.Step.FirstOfBurst));
        Assert.That(count, Is.EqualTo(1));
    }
}
