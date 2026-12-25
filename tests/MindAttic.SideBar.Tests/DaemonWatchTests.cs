using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Setup;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T4999: UiHost and the gateway ask the daemon's owner for one that is gone, and only then.</summary>
public sealed class DaemonWatchTests
{
    private bool _running;
    private int _asked;
    private readonly List<string> _said = [];

    private DaemonWatch Watch() => new(_said.Add) { Running = () => _running, Ask = () => { _asked++; return "started the daemon"; } };

    [SetUp]
    public void Reset()
    {
        (_running, _asked) = (false, 0);
        _said.Clear();
    }

    [Test]
    public void With_no_daemon_at_the_start_it_asks_at_once()
    {
        Watch().Check();
        Assert.That(_asked, Is.EqualTo(1));
        Assert.That(_said, Is.EqualTo(new[] { "started the daemon" }));
    }

    [Test]
    public void A_daemon_gone_at_one_check_only_is_left_to_the_deploy_restarting_it()
    {
        var watch = Watch();
        _running = true;
        watch.Check();
        _running = false;
        watch.Check();
        Assert.That(_asked, Is.Zero, "gone at one check");
        _running = true;
        watch.Check();
        _running = false;
        watch.Check();
        Assert.That(_asked, Is.Zero, "one check again, not two in a row");
        watch.Check();
        Assert.That(_asked, Is.EqualTo(1), "gone at two checks in a row");
    }

    [Test]
    public void Asking_in_vain_waits_longer_each_time_up_to_the_cap_and_says_it_once()
    {
        var watch = Watch();
        var waits = Enumerable.Range(0, 12).Select(_ => watch.Check()).ToList();
        Assert.That(waits[0], Is.EqualTo(SessionTimings.DaemonWatchEvery));
        Assert.That(waits, Is.Ordered);
        Assert.That(waits[^1], Is.EqualTo(SessionTimings.DaemonRestartMax));
        Assert.That(_said, Has.Count.EqualTo(1));
    }

    [Test]
    public void A_failed_ask_is_said_and_contained()
    {
        var watch = new DaemonWatch(_said.Add) { Running = () => false, Ask = () => throw new InvalidOperationException("no exe") };
        Assert.DoesNotThrow(() => watch.Check());
        Assert.That(_said.Single(), Does.Contain("no exe"));
    }
}
