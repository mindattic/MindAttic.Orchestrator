using MindAttic.Orchestrator.Ui.Dashboard.Live;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The hostStats slice's daemonRunning (M.ORCH-T4088): unread until a host reads it, what a pass read, and kept when a
/// pass didn't look.</summary>
public sealed class HostStatsDaemonRunningTests
{
    [Test]
    public void It_is_unread_before_a_host_reads_it()
    {
        Assert.That(new HostStatsModel().Current.DaemonRunning, Is.Null);
    }

    [Test]
    public void A_pass_that_read_it_sets_it()
    {
        var model = new HostStatsModel();
        Assert.That(model.Apply([], null, null, false, null, [], true).DaemonRunning, Is.True);
        Assert.That(model.Apply([], null, null, false, null, [], false).DaemonRunning, Is.False);
    }

    [Test]
    public void A_pass_that_did_not_look_keeps_the_last_one()
    {
        var model = new HostStatsModel();
        model.Apply([], null, null, false, null, [], true);
        Assert.That(model.Apply([], null, null, false, null, []).DaemonRunning, Is.True);
        Assert.That(model.SetNodes(null).DaemonRunning, Is.True);
    }
}
