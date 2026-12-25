using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5558: a parked CLI is kept until it is resumed or dropped, and is started again only once.</summary>
public sealed class ParkedClisTests
{
    private string dir = "";

    [SetUp]
    public void SetUp() => dir = Directory.CreateTempSubdirectory("parked").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    private static ParkedCli Cli() => new()
    {
        Id = "abc", Title = "Repo", Login = "a@x.com", Repos = ["Repo"], SessionId = "s1",
        Request = new PaneRequest("Repo", @"C:\Repo") { Command = ["claude", "--resume", "s1"], DirectClaude = true },
        ParkedUtc = new DateTime(2026, 12, 25, 1, 0, 0, DateTimeKind.Utc),
    };

    [Test]
    public void Parking_is_off_by_default() => Assert.That(new OrchestratorSettings().ForemanParkAfterMinutes, Is.Zero);

    [Test]
    public void Resuming_starts_what_was_kept_and_only_once()
    {
        Assert.That(ParkedClis.Write(Cli(), dir), Is.True);
        PaneRequest? started = null;
        Assert.That(ParkedClis.Resume("abc", r => { started = r; return "new"; }, dir, _ => null), Is.EqualTo("new"));
        Assert.That(started!.Command, Is.EqualTo(new[] { "claude", "--resume", "s1" }));
        Assert.That(ParkedClis.All(dir), Is.Empty);
        Assert.Throws<InvalidOperationException>(() => ParkedClis.Resume("abc", _ => "again", dir, _ => null));
    }

    [Test]
    public void One_that_does_not_start_stays_parked()
    {
        ParkedClis.Write(Cli(), dir);
        Assert.Throws<InvalidOperationException>(() => ParkedClis.Resume("abc", _ => throw new InvalidOperationException("no room"), dir, _ => null));
        Assert.That(ParkedClis.Get("abc", dir)?.SessionId, Is.EqualTo("s1"));
    }

    [Test]
    public void A_conversation_open_already_is_not_started_again()
    {
        ParkedClis.Write(Cli(), dir);
        Assert.That(ParkedClis.Resume("abc", _ => throw new AssertionException("started"), dir, _ => "open"), Is.EqualTo("open"));
        Assert.That(ParkedClis.Get("abc", dir), Is.Null);
    }
}
