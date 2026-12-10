using System.Runtime.Versioning;
using MindAttic.Orchestrator.Platform.Ipc;
using MindAttic.Orchestrator.Platform.Paths;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Platform.Tests;

/// <summary>M.ORCH-T3950: pipes as owner-only sockets on Unix, and lock files in place of Local\ mutexes.</summary>
public class IpcPipesTests
{
    private static PathEnvironment Env(string home) =>
        new(home, _ => null, f => f == Environment.SpecialFolder.LocalApplicationData ? @"C:\Users\me\AppData\Local" : @"C:\ProgramData");

    [Test]
    public void On_Windows_a_pipe_keeps_its_name()
    {
        Assert.That(IpcPipes.PathFor("mindattic-term-me-s1", PlatformPaths.For(OsKind.Windows, Env(@"C:\Users\me"))), Is.EqualTo("mindattic-term-me-s1"));
        Assert.That(IpcPipes.Folder(PlatformPaths.For(OsKind.Windows, Env(@"C:\Users\me"))), Is.Null);
    }

    [Test]
    public void On_Linux_and_macOS_a_pipe_is_a_socket_in_the_data_folders_pipes_folder()
    {
        Assert.That(IpcPipes.PathFor("mindattic-term-me-s1", PlatformPaths.For(OsKind.Linux, Env("/home/me"))),
            Is.EqualTo("/home/me/.local/share/mindattic/orchestrator/pipes/mindattic-term-me-s1"));
        Assert.That(IpcPipes.PathFor("mindattic-term-me-s1", PlatformPaths.For(OsKind.MacOs, Env("/Users/me"))),
            Is.EqualTo("/Users/me/Library/Application Support/MindAttic/Orchestrator/pipes/mindattic-term-me-s1"));
    }

    [Test]
    public void A_socket_path_too_long_for_Unix_is_named_by_a_hash_both_ends_agree_on()
    {
        var paths = PlatformPaths.For(OsKind.MacOs, Env("/Users/" + new string('m', 40)));
        var name = "mindattic-term-me-" + new string('s', 40);
        var path = IpcPipes.PathFor(name, paths);
        Assert.That(path.Length, Is.LessThanOrEqualTo(IpcPipes.MaxSocketPath));
        Assert.That(path, Does.StartWith(IpcPipes.Folder(paths) + "/"));
        Assert.That(IpcPipes.PathFor(name, paths), Is.EqualTo(path));
    }

    [Test]
    public void A_held_lock_file_is_refused_until_released()
    {
        var path = Path.Combine(Path.GetTempPath(), "mindattic-lock-" + Guid.NewGuid().ToString("N"), "x.lock");
        try
        {
            using (var held = UserLock.TryFile(path, TimeSpan.Zero))
            {
                Assert.That(held, Is.Not.Null);
                Assert.That(UserLock.TryFile(path, TimeSpan.FromMilliseconds(50)), Is.Null);
            }
            using var again = UserLock.TryFile(path, TimeSpan.Zero);
            Assert.That(again, Is.Not.Null);
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
    }

    [Test]
    [Platform("Linux,MacOsX")]
    [UnsupportedOSPlatform("windows")]
    public void On_Unix_the_pipes_folder_is_0700_even_when_it_was_wider()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mindattic-pipes-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead
                | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            IpcPipes.EnsureFolder(dir);
            Assert.That(File.GetUnixFileMode(dir), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
