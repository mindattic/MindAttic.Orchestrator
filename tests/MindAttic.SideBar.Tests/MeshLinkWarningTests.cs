using MindAttic.SideBar.Mesh;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5206: a peer's link is called slow only when the median of its last samples stays over the threshold,
/// "ProtonVPN is off" is said only beside a slow link, and this machine's row says the VPN lowered the packet size only while
/// the overlay's MTU is under what QUIC needs.</summary>
[TestFixture]
public sealed class MeshLinkWarningTests
{
    private static MeshPaths.Link Link(string machine, double ms, bool open = true) => new(machine.ToLowerInvariant(), machine, "direct", ms, open);

    [Test]
    public void Median_takes_the_middle_or_the_mean_of_the_middle_two()
    {
        Assert.That(MeshLinkWarning.Median([400, 10, 350]), Is.EqualTo(350));
        Assert.That(MeshLinkWarning.Median([100, 300, 200, 400]), Is.EqualTo(250));
    }

    [Test]
    public void One_spike_never_makes_a_link_slow()
    {
        Assert.That(MeshLinkWarning.Slow([40, 45, 2000, 50, 42], 5, 300), Is.Null);
    }

    [Test]
    public void A_link_is_slow_once_the_window_is_full_and_its_median_is_over()
    {
        Assert.That(MeshLinkWarning.Slow([400, 420, 410, 500], 5, 300), Is.Null, "too few samples yet");
        Assert.That(MeshLinkWarning.Slow([400, 420, 410, 500, 30], 5, 300), Is.EqualTo(410));
        Assert.That(MeshLinkWarning.Slow([400, 420, 410, 500, 30, 30, 30], 5, 300), Is.Null, "the last five decide");
        Assert.That(MeshLinkWarning.Slow([300, 300, 300], 3, 300), Is.Null, "at the threshold is not over it");
    }

    [Test]
    public void The_line_names_the_peer_its_median_and_the_threshold()
    {
        Assert.That(MeshLinkWarning.SlowLine("Omni", 412.4, 300, false), Is.EqualTo("Slow link to Omni: 412 ms (over 300 ms)"));
        Assert.That(MeshLinkWarning.SlowLine("Omni", 412, 300, true), Is.EqualTo("Slow link to Omni: 412 ms (over 300 ms); ProtonVPN is off"));
    }

    [Test]
    public void The_packet_size_line_shows_only_under_what_QUIC_needs()
    {
        Assert.That(MeshLinkWarning.MtuLine(1200), Is.EqualTo("VPN lowered the network packet size to 1200, so links use the slower fallback"));
        Assert.That(MeshLinkWarning.MtuLine(MeshDoctor.QuicMinMtu), Is.Null);
        Assert.That(MeshLinkWarning.MtuLine(1280), Is.Null);
        Assert.That(MeshLinkWarning.MtuLine(null), Is.Null, "no Tailscale adapter");
    }

    [Test]
    public void Proton_is_up_only_when_an_adapter_named_like_it_is_up()
    {
        Assert.That(MeshLinkWarning.ProtonUp([("ProtonVPN", true)]), Is.True);
        Assert.That(MeshLinkWarning.ProtonUp([("ProtonVPN TUN", true)]), Is.True);
        Assert.That(MeshLinkWarning.ProtonUp([("ProtonVPN", false), ("Tailscale", true)]), Is.False);
        Assert.That(MeshLinkWarning.ProtonUp([]), Is.False);
    }

    [Test]
    public void The_watch_warns_after_a_sustained_window_and_clears_on_recovery()
    {
        using var watch = new MeshLinkWatch(() => new());
        for (var i = 0; i < 2; i++) watch.Update([Link("Omni", 450)], 3, 300, () => true, null);
        Assert.That(watch.SlowLine("Omni", "Omni"), Is.Null, "two samples of three");
        Assert.That(watch.Update([Link("Omni", 450)], 3, 300, () => true, null), Is.True);
        Assert.That(watch.SlowLine("omni", "Omni"), Is.EqualTo("Slow link to Omni: 450 ms (over 300 ms)"));
        watch.Update([Link("Omni", 20)], 3, 300, () => true, null);
        watch.Update([Link("Omni", 20)], 3, 300, () => true, null);
        Assert.That(watch.SlowLine("Omni", "Omni"), Is.Null);
    }

    [Test]
    public void Proton_off_is_said_only_beside_a_slow_link_and_only_asked_then()
    {
        using var watch = new MeshLinkWatch(() => new());
        var asked = 0;
        bool Off() { asked++; return false; }
        watch.Update([Link("Omni", 20)], 1, 300, Off, null);
        Assert.That(asked, Is.Zero, "links are fine, so Proton isn't asked about");
        Assert.That(watch.SlowLine("Omni", "Omni"), Is.Null);
        watch.Update([Link("Omni", 600)], 1, 300, Off, null);
        Assert.That(watch.SlowLine("Omni", "Omni"), Is.EqualTo("Slow link to Omni: 600 ms (over 300 ms); ProtonVPN is off"));
    }

    [Test]
    public void A_closed_or_missing_link_loses_its_samples()
    {
        using var watch = new MeshLinkWatch(() => new());
        watch.Update([Link("Omni", 500)], 2, 300, () => true, null);
        watch.Update([Link("Omni", 500, open: false)], 2, 300, () => true, null);
        watch.Update([Link("Omni", 500)], 2, 300, () => true, null);
        Assert.That(watch.SlowLine("Omni", "Omni"), Is.Null, "the window starts again after the link closed");
        watch.Update(null, 2, 300, () => true, null);
        Assert.That(watch.SlowLine("Omni", "Omni"), Is.Null);
    }

    [Test]
    public void A_peer_is_reached_while_its_link_is_open_and_never_on_a_read_from_before_it_was_lost()
    {
        using var watch = new MeshLinkWatch(() => new());
        var at = new DateTime(2026, 12, 23, 8, 0, 0, DateTimeKind.Utc);
        bool Update(IReadOnlyList<MeshPaths.Link>? links, int second) => watch.Update(links, 3, 300, () => true, null, at.AddSeconds(second));

        Assert.That(watch.Answers("Omni", at, reading: true), Is.True, "no link known: the gateway's answer stands");
        Assert.That(watch.Answers("Omni", at, reading: false), Is.False, "nothing says it is still there");
        Assert.That(Update([Link("Omni", 20)], 1), Is.True, "it came up");
        Assert.That(Update([Link("Omni", 20)], 2), Is.False);
        Assert.That(watch.Answers("omni", at, reading: false), Is.True, "the database is down, the link isn't");
        Assert.That(Update([Link("Omni", 20, open: false)], 10), Is.True, "it was lost");
        Assert.That(watch.Answers("Omni", at.AddSeconds(5), reading: true), Is.False);
        Update([Link("Omni", 20)], 20);
        Assert.That(watch.Answers("Omni", at.AddSeconds(5), reading: true), Is.False, "back, but its CLIs were read before");
        Assert.That(watch.Answers("Omni", at.AddSeconds(25), reading: true), Is.True);
        Update(null, 30);
        Assert.That(watch.Answers("Omni", at.AddSeconds(25), reading: true), Is.True, "an unanswered look says nothing of a link");
        Assert.That(watch.Answers("Omni", at.AddSeconds(25), reading: false), Is.False);
    }

    [Test]
    public void The_watch_reports_the_packet_size_line_and_its_change()
    {
        using var watch = new MeshLinkWatch(() => new());
        Assert.That(watch.Update([], 3, 300, () => true, 1200), Is.True);
        Assert.That(watch.MtuLine, Does.Contain("1200"));
        Assert.That(watch.Update([], 3, 300, () => true, 1200), Is.False);
        Assert.That(watch.Update([], 3, 300, () => true, 1280), Is.True);
        Assert.That(watch.MtuLine, Is.Null);
    }
}
