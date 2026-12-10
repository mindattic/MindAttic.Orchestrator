using MindAttic.Orchestrator.Platform;
using MindAttic.Orchestrator.Platform.Paths;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Where a TermHost registers on each OS (M.ORCH-T3983): Windows' folder unchanged, the data folder's terms elsewhere.</summary>
public sealed class TermRegistryPathTests
{
    private static PathEnvironment Env(string home, string? xdg = null) =>
        new(home, name => name == "XDG_DATA_HOME" ? xdg : null, _ => @"C:\Users\amy\AppData\Local");

    [Test]
    public void Windows_keeps_the_local_app_data_folder()
    {
        var dir = TermSessions.DirectoryFor(PlatformPaths.For(OsKind.Windows, Env(@"C:\Users\amy")), @"C:\Users\amy\AppData\Local");
        Assert.That(dir, Is.EqualTo(Path.Combine(@"C:\Users\amy\AppData\Local", "MindAttic", "MindAttic.Orchestrator", "terms")));
    }

    [Test]
    public void MacOs_registers_under_application_support()
    {
        var dir = TermSessions.DirectoryFor(PlatformPaths.For(OsKind.MacOs, Env("/Users/amy")), "");
        Assert.That(dir, Is.EqualTo("/Users/amy/Library/Application Support/MindAttic/Orchestrator/terms"));
    }

    [Test]
    public void Linux_registers_under_the_xdg_data_folder()
    {
        Assert.That(TermSessions.DirectoryFor(PlatformPaths.For(OsKind.Linux, Env("/home/amy")), ""),
            Is.EqualTo("/home/amy/.local/share/mindattic/orchestrator/terms"));
        Assert.That(TermSessions.DirectoryFor(PlatformPaths.For(OsKind.Linux, Env("/home/amy", "/data/xdg")), ""),
            Is.EqualTo("/data/xdg/mindattic/orchestrator/terms"));
    }
}
