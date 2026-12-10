using MindAttic.Orchestrator.Platform.Paths;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Platform.Tests;

/// <summary>M.ORCH-T3954: each OS's folders and executable names, from a fake environment.</summary>
[NonParallelizable]
public class PlatformPathsTests
{
    // PlatformTests resets the registry; put the paths back before each test.
    [SetUp]
    public void SetUp() => PlatformPaths.RegisterDefaults();

    private static PathEnvironment Env(string home, Dictionary<string, string>? vars = null) => new(
        home,
        name => vars is not null && vars.TryGetValue(name, out var v) ? v : null,
        folder => folder switch
        {
            Environment.SpecialFolder.LocalApplicationData => @"C:\Users\ann\AppData\Local",
            Environment.SpecialFolder.CommonApplicationData => @"C:\ProgramData",
            _ => "",
        });

    [Test]
    public void Windows_keeps_its_paths()
    {
        var paths = PlatformPaths.For(OsKind.Windows, Env(@"C:\Users\ann"));
        Assert.That(paths.DataFolder, Is.EqualTo(@"C:\Users\ann\AppData\Local\MindAttic\Orchestrator").IgnoreCase.Or.EqualTo(@"C:\Users\ann\AppData\Local/MindAttic/Orchestrator"));
        Assert.That(paths.DefaultWorkspace, Is.EqualTo(@"C:\MindAttic\Projects"));
        Assert.That(paths.DefaultTempFolder, Is.EqualTo(@"C:\MindAttic\"));
        Assert.That(paths.ExeName("orchestrator"), Is.EqualTo("orchestrator.exe"));
        Assert.That(paths.ExeName("orchestrator.exe"), Is.EqualTo("orchestrator.exe"));
    }

    [Test]
    public void MacOs_uses_application_support()
    {
        var paths = PlatformPaths.For(OsKind.MacOs, Env("/Users/ann"));
        Assert.That(paths.DataFolder, Is.EqualTo("/Users/ann/Library/Application Support/MindAttic/Orchestrator"));
        Assert.That(paths.MachineDataFolder, Is.EqualTo("/Library/Application Support/MindAttic"));
        Assert.That(paths.DefaultWorkspace, Is.EqualTo("/Users/ann/MindAttic/Projects"));
        Assert.That(paths.DefaultTempFolder, Is.EqualTo("/Users/ann/MindAttic"));
        Assert.That(paths.ExeName("orchestrator.exe"), Is.EqualTo("orchestrator"));
    }

    [Test]
    public void Linux_uses_xdg_data_home()
    {
        var paths = PlatformPaths.For(OsKind.Linux, Env("/home/ann", new() { ["XDG_DATA_HOME"] = "/data/ann" }));
        Assert.That(paths.DataFolder, Is.EqualTo("/data/ann/mindattic/orchestrator"));
        Assert.That(paths.MachineDataFolder, Is.EqualTo("/var/lib/mindattic"));
        Assert.That(paths.DefaultWorkspace, Is.EqualTo("/home/ann/MindAttic/Projects"));
        Assert.That(paths.ExeName("MindAttic.Orchestrator.Daemon"), Is.EqualTo("MindAttic.Orchestrator.Daemon"));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("relative/path")]
    public void Linux_falls_back_to_local_share(string? xdg)
    {
        var vars = xdg is null ? null : new Dictionary<string, string> { ["XDG_DATA_HOME"] = xdg };
        Assert.That(PlatformPaths.For(OsKind.Linux, Env("/home/ann", vars)).DataFolder, Is.EqualTo("/home/ann/.local/share/mindattic/orchestrator"));
    }

    [Test]
    public void Current_is_this_os() => Assert.That(PlatformPaths.Current.Os, Is.EqualTo(Os.Current));
}
