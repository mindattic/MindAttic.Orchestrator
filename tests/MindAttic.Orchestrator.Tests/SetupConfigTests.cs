using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2623: the setup's folders and roster resolve environment first, then setup.json, then the C:-only defaults (M.ORCH-T2727).</summary>
[TestFixture]
public sealed class SetupConfigTests
{
    private string file = "";

    [SetUp]
    public void SetUp() => file = Path.Combine(Path.GetTempPath(), $"setup-{Guid.NewGuid():N}.json");

    [TearDown]
    public void TearDown() => File.Delete(file);

    private static Func<string, string?> Env(string? workspace = null, string? temp = null, string? release = null, string? cache = null) =>
        name => name == SetupConfig.WorkspaceVariable ? workspace : name == SetupConfig.TempVariable ? temp
            : name == SetupConfig.ReleaseVariable ? release : name == SetupConfig.CacheVariable ? cache : null;

    [Test]
    public void No_file_and_no_variables_is_the_c_only_defaults()
    {
        var c = SetupConfig.Load(file, Env());
        Assert.That((c.GitHubOwner, c.Topic, c.Workspace, c.TempFolder),
            Is.EqualTo(("mindattic", "wip", @"C:\MindAttic\Projects", @"C:\MindAttic")));
        Assert.That((c.ReleaseFolder, c.CacheFolder, c.WorktreeRoot),
            Is.EqualTo((@"C:\MindAttic\Apps", @"C:\MindAttic\Cache", @"C:\MindAttic\Projects.worktrees")));
    }

    [Test]
    public void The_cache_folder_comes_from_the_environment_then_the_file_then_the_temp_folder()
    {
        File.WriteAllText(file, """{ "TempFolder": "T:\\", "CacheFolder": "E:\\Caches\\" }""");
        Assert.That(SetupConfig.Load(file, Env()).CacheFolder, Is.EqualTo(@"E:\Caches"));
        Assert.That(SetupConfig.Load(file, Env(cache: @"Q:\Cache\")).CacheFolder, Is.EqualTo(@"Q:\Cache"));
        File.WriteAllText(file, """{ "TempFolder": "T:\\" }""");
        Assert.That(SetupConfig.Load(file, Env()).CacheFolder, Is.EqualTo(@"T:\Cache"));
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
        Assert.That(SetupConfig.Load(file, Env()), Is.EqualTo(new SetupConfig("mindattic", "wip", @"C:\MindAttic\Projects", @"C:\MindAttic", @"C:\MindAttic\Apps", @"C:\MindAttic\Cache")));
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
