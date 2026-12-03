using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2623: the setup's folders and roster resolve environment first, then setup.json, then today's defaults.</summary>
[TestFixture]
public sealed class SetupConfigTests
{
    private string file = "";

    [SetUp]
    public void SetUp() => file = Path.Combine(Path.GetTempPath(), $"setup-{Guid.NewGuid():N}.json");

    [TearDown]
    public void TearDown() => File.Delete(file);

    private static Func<string, string?> Env(string? workspace = null, string? temp = null, string? release = null) =>
        name => name == SetupConfig.WorkspaceVariable ? workspace : name == SetupConfig.TempVariable ? temp : name == SetupConfig.ReleaseVariable ? release : null;

    [Test]
    public void No_file_and_no_variables_is_todays_defaults()
    {
        var c = SetupConfig.Load(file, Env());
        Assert.That((c.GitHubOwner, c.Topic, c.Workspace, c.TempFolder),
            Is.EqualTo(("mindattic", "wip", @"D:\Projects\MindAttic", @"R:\")));
        Assert.That((c.ReleaseFolder, c.WorktreeRoot), Is.EqualTo((@"R:\Apps", @"D:\Projects\MindAttic.worktrees")));
    }

    [Test]
    public void The_file_is_read_and_its_folders_lose_the_trailing_separator()
    {
        File.WriteAllText(file, """{ "GitHubOwner": "acme", "Topic": "active", "Workspace": "E:\\Work\\", "TempFolder": "T:\\Scratch\\" }""");
        var c = SetupConfig.Load(file, Env());
        Assert.That((c.GitHubOwner, c.Topic, c.Workspace, c.TempFolder), Is.EqualTo(("acme", "active", @"E:\Work", @"T:\Scratch")));
        Assert.That(c.ReleaseExe("MindAttic.Launcher", "MindAttic.Launcher.exe"),
            Is.EqualTo(@"T:\Scratch\Apps\MindAttic.Launcher\MindAttic.Launcher.exe"));
    }

    [Test]
    public void The_environment_wins_over_the_file()
    {
        File.WriteAllText(file, """{ "Workspace": "E:\\Work\\", "TempFolder": "T:\\" }""");
        var c = SetupConfig.Load(file, Env(@"C:\Projects\MindAttic\", @"Q:\"));
        Assert.That((c.Workspace, c.TempFolder), Is.EqualTo((@"C:\Projects\MindAttic", @"Q:\")));
    }

    [Test]
    public void A_malformed_file_is_the_defaults()
    {
        File.WriteAllText(file, "not json");
        Assert.That(SetupConfig.Load(file, Env()), Is.EqualTo(new SetupConfig("mindattic", "wip", @"D:\Projects\MindAttic", @"R:\", @"R:\Apps")));
    }

    [Test]
    public void The_release_folder_comes_from_the_environment_then_the_file()
    {
        File.WriteAllText(file, """{ "TempFolder": "T:\\", "ReleaseFolder": "E:\\Deployed\\" }""");
        Assert.That(SetupConfig.Load(file, Env()).ReleaseFolder, Is.EqualTo(@"E:\Deployed"));
        Assert.That(SetupConfig.Load(file, Env(release: @"Q:\Apps\")).AppDir("MindAttic.Orchestrator"), Is.EqualTo(@"Q:\Apps\MindAttic.Orchestrator"));
    }

    [TestCase(@"R:", @"R:\")]
    [TestCase(@"R:\", @"R:\")]
    [TestCase(@" E:\Work\ ", @"E:\Work")]
    [TestCase("E:/Work/", "E:/Work")]
    public void A_drive_root_keeps_its_separator(string folder, string expected) =>
        Assert.That(SetupConfig.NormalizeFolder(folder), Is.EqualTo(expected));
}
