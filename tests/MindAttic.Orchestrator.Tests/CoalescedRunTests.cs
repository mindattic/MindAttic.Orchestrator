using MindAttic.Orchestrator.Wpf.ViewModels;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>A burst of presence changes shows the marks once (M.ORCH-T3557).</summary>
[TestFixture]
public sealed class CoalescedRunTests
{
    [Test]
    public void A_burst_before_the_run_posts_it_once()
    {
        var posted = new List<Action>();
        var runs = 0;
        var run = new CoalescedRun(posted.Add, () => runs++);

        run.Request();
        run.Request();
        run.Request();

        Assert.That(posted, Has.Count.EqualTo(1));
        posted[0]();
        Assert.That(runs, Is.EqualTo(1));
    }

    [Test]
    public void A_request_after_the_run_started_posts_it_again()
    {
        var posted = new List<Action>();
        var runs = 0;
        CoalescedRun? run = null;
        run = new CoalescedRun(posted.Add, () => { if (++runs == 1) run!.Request(); });

        run.Request();
        posted[0]();

        Assert.That(posted, Has.Count.EqualTo(2));
        posted[1]();
        Assert.That(runs, Is.EqualTo(2));
    }
}
