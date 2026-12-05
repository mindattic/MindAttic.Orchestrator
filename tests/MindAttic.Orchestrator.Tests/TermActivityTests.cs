using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The badges a dashboard publishes for its hosted CLIs (<see cref="TermActivity"/>, M.ORCH-T2816), and how a mirrored tab
/// reads a CLI's title when its machine publishes none (<see cref="TeamWall.ReadTitle"/>, <see cref="WallSession.ShownActivity"/>)
/// (M.ORCH-T2848). The gateway leaving paused, Launcher-menu and exited sessions' badges out is in GatewayTests.</summary>
public sealed class TermActivityTests
{
    private string dir = "";
    private string Path => System.IO.Path.Combine(dir, "term-activity.json");

    [SetUp]
    public void SetUp() => dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mindattic-term-activity-" + Guid.NewGuid().ToString("N"));

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(dir, recursive: true); } catch (DirectoryNotFoundException) { }
    }

    private DateTime Written => File.GetLastWriteTimeUtc(Path);

    [Test]
    public void Written_badges_read_back_by_session_id_any_case()
    {
        var badges = new Dictionary<string, TermActivityEntry>
        {
            ["s1"] = new(TermActivity.Busy, 3) { Agent = "agt-implementer", CliPid = 4321, Model = "claude-opus-5-5", Ticket = "M.ORCH-T2848", ContextPercent = 12.5 },
            ["s2"] = new(TermActivity.Idle, 0),
            ["s3"] = new(TermActivity.Asking, 1),
        };
        Assert.That(TermActivity.Write(badges, Path), Is.True);

        var read = TermActivity.Read(Written, Path);
        Assert.That(read.Keys, Is.EquivalentTo(new[] { "s1", "s2", "s3" }));
        Assert.That(read["S1"], Is.EqualTo(badges["s1"]));
        Assert.That(read["s2"].Activity, Is.EqualTo(TermActivity.Idle));
        Assert.That(read["s3"].Activity, Is.EqualTo(TermActivity.Asking));
        Assert.That(read["s2"].Agent, Is.Null, "unknown agent state stays null");
        Assert.That(Directory.GetFiles(dir, "*.tmp"), Is.Empty, "the temp file is moved into place");
    }

    [Test]
    public void A_file_older_than_FreshFor_reads_as_nothing()
    {
        TermActivity.Write(new Dictionary<string, TermActivityEntry> { ["s1"] = new(TermActivity.Busy, 0) }, Path);

        Assert.That(TermActivity.Read(Written + TermActivity.FreshFor, Path), Has.Count.EqualTo(1), "still fresh at exactly 90s");
        Assert.That(TermActivity.Read(Written + TermActivity.FreshFor + TimeSpan.FromSeconds(1), Path), Is.Empty,
            "no dashboard rewrote it: unknown, never idle");
    }

    [Test]
    public void A_missing_or_unreadable_file_reads_as_nothing()
    {
        Assert.That(TermActivity.Read(DateTime.UtcNow, Path), Is.Empty);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path, "{ not json");
        Assert.That(TermActivity.Read(Written, Path), Is.Empty);
    }

    [Test]
    public void An_unknown_activity_is_left_out_and_negative_subagents_read_as_zero()
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path, """{"s1":{"activity":"busy","subagents":-2},"s2":{"activity":"sleeping","subagents":0},"s3":null}""");

        var read = TermActivity.Read(Written, Path);
        Assert.That(read.Keys, Is.EquivalentTo(new[] { "s1" }));
        Assert.That(read["s1"].Subagents, Is.Zero);
    }

    [TestCase("⠋ RD: MindAttic.Orchestrator", "MindAttic.Orchestrator", TermActivity.Busy)]
    [TestCase("⣾ Repo", "Repo", TermActivity.Busy)]
    [TestCase("✳ RD: Repo", "Repo", TermActivity.Idle)]
    [TestCase("⏸ Repo", "Repo", TermActivity.Idle)]
    [TestCase("★ Repo", "Repo", null)]
    [TestCase("RD: Repo", "Repo", null)]
    [TestCase("ABCD: Repo", "Repo", null)]
    [TestCase("ABCDE: Repo", "ABCDE: Repo", null)]
    [TestCase("Rd: Repo", "Rd: Repo", null)]
    [TestCase("Repo: a note", "Repo: a note", null)]
    [TestCase("  ✳  Repo  ", "Repo", TermActivity.Idle)]
    public void ReadTitle_drops_the_status_glyph_and_initials_prefix(string title, string name, string? activity)
    {
        Assert.That(TeamWall.ReadTitle(title), Is.EqualTo(((string?)name, activity)));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void ReadTitle_of_a_blank_title_is_nothing(string? title) =>
        Assert.That(TeamWall.ReadTitle(title), Is.EqualTo(((string?)null, (string?)null)));

    [Test]
    public void ReadTitle_of_a_glyph_alone_has_no_name_but_its_activity() =>
        Assert.That(TeamWall.ReadTitle("✳"), Is.EqualTo(((string?)null, (string?)TermActivity.Idle)));

    private static WallSession Tile(string? title, string? activity = null) => new()
    {
        Key = "pc/s1", Gateway = "pc", Person = "Ryan", Id = "s1", Title = title, Activity = activity,
    };

    [Test]
    public void The_listed_activity_wins_over_the_title_glyph()
    {
        Assert.That(Tile("✳ RD: Repo", TermActivity.Asking).ShownActivity, Is.EqualTo(TermActivity.Asking));
        Assert.That(Tile("⠋ RD: Repo", TermActivity.Idle).ShownActivity, Is.EqualTo(TermActivity.Idle));
    }

    [Test]
    public void Without_a_listed_activity_the_title_glyph_says_or_nothing_does()
    {
        Assert.That(Tile("⠋ RD: Repo").ShownActivity, Is.EqualTo(TermActivity.Busy));
        Assert.That(Tile("✳ RD: Repo").ShownActivity, Is.EqualTo(TermActivity.Idle));
        Assert.That(Tile("RD: Repo").ShownActivity, Is.Null, "no glyph: no badge, never idle");
        Assert.That(Tile(null).ShownActivity, Is.Null);
        Assert.That(Tile("⠋ RD: Repo").Name, Is.EqualTo("Repo"));
    }
}
