using MindAttic.Orchestrator.Sessions;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3441: agent-settings.json is seeded once from the Launcher's old settings.json.</summary>
[TestFixture]
public class ProjectRosterSeedTests
{
    private string _dir = null!;

    [SetUp] public void SetUp() => _dir = Directory.CreateTempSubdirectory("seed").FullName;

    [TearDown] public void TearDown() => Directory.Delete(_dir, recursive: true);

    [Test]
    public void Seeds_when_new_is_missing_and_old_exists()
    {
        var old = Path.Combine(_dir, "old", "settings.json");
        var @new = Path.Combine(_dir, "new", "agent-settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        File.WriteAllText(old, "{\"projects\":[]}");
        Assert.That(ProjectRoster.EnsureSeeded(old, @new), Is.True);
        Assert.That(File.ReadAllText(@new), Is.EqualTo("{\"projects\":[]}"));
        Assert.That(File.Exists(old), Is.True);
    }

    [Test]
    public void Does_not_overwrite_an_existing_new_file()
    {
        var old = Path.Combine(_dir, "settings.json");
        var @new = Path.Combine(_dir, "agent-settings.json");
        File.WriteAllText(old, "old");
        File.WriteAllText(@new, "new");
        Assert.That(ProjectRoster.EnsureSeeded(old, @new), Is.False);
        Assert.That(File.ReadAllText(@new), Is.EqualTo("new"));
    }

    [Test]
    public void Does_nothing_when_old_is_absent()
    {
        var @new = Path.Combine(_dir, "new", "agent-settings.json");
        Assert.That(ProjectRoster.EnsureSeeded(Path.Combine(_dir, "none.json"), @new), Is.False);
        Assert.That(File.Exists(@new), Is.False);
    }
}