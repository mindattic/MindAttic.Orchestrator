using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The daemon's watch on the hosted CLIs' badges (<see cref="TermActivityWatch"/>, M.ORCH-T2790): a change to a session's
/// busy state, model or ticket, or a badge coming or going, pokes the mesh peers; subagents, pid and context fill don't.</summary>
public sealed class TermActivityWatchTests
{
    private string dir = "";
    private string Path => System.IO.Path.Combine(dir, "term-activity.json");

    [SetUp]
    public void SetUp() => dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mindattic-term-activity-watch-" + Guid.NewGuid().ToString("N"));

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(dir, recursive: true); } catch (DirectoryNotFoundException) { }
    }

    private bool WriteAndCheck(TermActivityWatch watch, params (string Id, TermActivityEntry Entry)[] badges)
    {
        TermActivity.Write(badges.ToDictionary(b => b.Id, b => b.Entry), Path);
        return watch.Check(File.GetLastWriteTimeUtc(Path));
    }

    [Test]
    public void Busy_state_model_and_ticket_changes_poke_others_dont()
    {
        var pokes = 0;
        var watch = new TermActivityWatch(() => pokes++, Path);
        var idle = new TermActivityEntry(TermActivity.Idle, 0) { Model = "claude-opus-5-5", Ticket = "M.ORCH-T1", CliPid = 10, ContextPercent = 5 };

        Assert.That(WriteAndCheck(watch, ("s1", idle)), Is.False, "the first read only sets the baseline");
        Assert.That(WriteAndCheck(watch, ("s1", idle with { Subagents = 2, CliPid = 11, ContextPercent = 40 })), Is.False);
        Assert.That(WriteAndCheck(watch, ("s1", idle with { Activity = TermActivity.Busy })), Is.True, "busy state");
        Assert.That(WriteAndCheck(watch, ("s1", idle with { Activity = TermActivity.Busy, Model = "claude-sonnet-5" })), Is.True, "model");
        Assert.That(WriteAndCheck(watch, ("s1", idle with { Activity = TermActivity.Busy, Model = "claude-sonnet-5", Ticket = "M.ORCH-T2" })), Is.True, "ticket");
        Assert.That(WriteAndCheck(watch, ("S1", idle with { Activity = TermActivity.Busy, Model = "claude-sonnet-5", Ticket = "M.ORCH-T2" })), Is.False, "ids any case");
        Assert.That(WriteAndCheck(watch, ("s1", idle with { Activity = TermActivity.Busy, Model = "claude-sonnet-5", Ticket = "M.ORCH-T2" }), ("s2", idle)), Is.True, "a badge came");
        Assert.That(WriteAndCheck(watch, ("s2", idle)), Is.True, "a badge went");
        Assert.That(pokes, Is.EqualTo(5));
    }

    [Test]
    public void A_stale_file_reads_as_no_badges_and_pokes_once()
    {
        var pokes = 0;
        var watch = new TermActivityWatch(() => pokes++, Path);
        Assert.That(WriteAndCheck(watch, ("s1", new TermActivityEntry(TermActivity.Busy, 0))), Is.False);

        var later = File.GetLastWriteTimeUtc(Path) + TermActivity.FreshFor + TimeSpan.FromSeconds(1);
        Assert.That(watch.Check(later), Is.True, "the dashboard stopped writing: the badges are unknown now");
        Assert.That(watch.Check(later), Is.False);
        Assert.That(pokes, Is.EqualTo(1));
    }
}
