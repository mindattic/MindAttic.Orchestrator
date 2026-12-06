using System.Runtime.InteropServices;
using MindAttic.Orchestrator.Setup;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

public sealed class ExtractionPrunerTests
{
    private string root = "";

    [SetUp]
    public void SetUp() => root = Directory.CreateTempSubdirectory("orch-extract-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(root, recursive: true);

    private string Build(string app, string hash, int bytes, double hoursAgo = 0)
    {
        var dir = Path.Combine(root, app, hash);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "wpfgfx_cor3.dll"), new byte[bytes]);
        var at = DateTime.UtcNow.AddHours(-hoursAgo);
        Directory.SetCreationTimeUtc(dir, at);
        Directory.SetLastWriteTimeUtc(dir, at);
        return dir;
    }

    [Test]
    public void The_newest_build_and_a_freshly_unpacked_one_are_kept_though_nothing_in_them_is_loaded_yet()
    {
        // A dashboard a deploy just restarted has unpacked its native libraries but loads them only at its first window
        // (M.ORCH-T3442): deleting them then crashed it with DllNotFoundException.
        var old = Build("MindAttic.Orchestrator.Desktop", "old", 100, hoursAgo: 48);
        var fresh = Build("MindAttic.Orchestrator.Desktop", "fresh", 10, hoursAgo: 0.1);
        var newest = Build("MindAttic.Orchestrator.Desktop", "newest", 10, hoursAgo: 0.05);

        Assert.That(ExtractionPruner.Prune(root, "MindAttic.Orchestrator.Desktop"), Is.EqualTo((1, 100L)));
        Assert.That(Directory.Exists(old), Is.False);
        Assert.That(Directory.Exists(fresh) && Directory.Exists(newest), Is.True);

        // Hours later the newest is still kept (it is the installed build); the other has passed its grace.
        Assert.That(ExtractionPruner.Prune(root, "MindAttic.Orchestrator.Desktop", DateTime.UtcNow.AddHours(2)), Is.EqualTo((1, 10L)));
        Assert.That(Directory.GetDirectories(Path.Combine(root, "MindAttic.Orchestrator.Desktop")), Is.EqualTo(new[] { newest }));
    }

    [Test]
    public void Old_builds_are_deleted_and_every_file_of_one_a_running_copy_has_loaded_is_left()
    {
        var old1 = Build("MindAttic.Orchestrator", "BJZR4SuR2wKJ", 100, hoursAgo: 48);
        var old2 = Build("MindAttic.Orchestrator", "hdW3ULKXB9yl", 50, hoursAgo: 24);
        var running = Build("MindAttic.Orchestrator", "ZnoYCztVtBgV", 10, hoursAgo: 30);
        _ = Build("MindAttic.Orchestrator", "newestInstall", 1, hoursAgo: 1);
        var other = Build("MindAttic.Launcher", "S4BnOP1IGpFx", 10);
        // A really loaded native library: it's mapped with delete sharing, so the folder could still be renamed and its
        // other files deleted under the running copy (what the first version of this did to the live daemon).
        var dll = Path.Combine(running, "e_sqlite3.dll");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native", "e_sqlite3.dll"), dll);
        Directory.SetLastWriteTimeUtc(running, DateTime.UtcNow.AddHours(-30));

        var handle = NativeLibrary.Load(dll);
        (int, long) pruned;
        try { pruned = ExtractionPruner.Prune(root, "MindAttic.Orchestrator"); }
        finally { NativeLibrary.Free(handle); }

        Assert.That(pruned, Is.EqualTo((2, 150L)));
        Assert.That(Directory.Exists(old1) || Directory.Exists(old2), Is.False);
        Assert.That(File.Exists(Path.Combine(running, "wpfgfx_cor3.dll")), Is.True, "a live build keeps the files it hasn't loaded yet too");
        Assert.That(Directory.Exists(other), Is.True, "another app's builds aren't this one's to prune");
        Assert.That(Directory.GetDirectories(Path.Combine(root, "MindAttic.Orchestrator")).Order(),
            Is.EqualTo(new[] { Path.Combine(root, "MindAttic.Orchestrator", "newestInstall"), running }.Order()));
    }

    [Test]
    public void No_extraction_folder_yet_prunes_nothing()
    {
        Assert.That(ExtractionPruner.Prune(root, "MindAttic.Orchestrator"), Is.EqualTo((0, 0L)));
    }
}
