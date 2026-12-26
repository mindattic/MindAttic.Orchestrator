using MindAttic.SideBar.Scheduling;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>LandSync against real temp git repos with a bare origin (M.ORCH-T3110, M.ORCH-T3170, M.ORCH-T3175).</summary>
public sealed class LandSyncTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private string dir = "";
    private string origin = "";
    private string repo = "";
    private string other = "";

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), "orch-landsync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        origin = Path.Combine(dir, "origin.git");
        Git(dir, "init", "-q", "--bare", "-b", "main", origin);
        repo = Clone("A");
        Directory.CreateDirectory(Path.Combine(repo, "data"));
        File.WriteAllText(Path.Combine(repo, "other.txt"), "committed\n");
        File.WriteAllText(Path.Combine(repo, "data", "orchestrator.sql"), "-- old\n");
        File.WriteAllBytes(Path.Combine(repo, "data", "orchestrator.db"), [1, 2, 3]);
        Git(repo, "add", "-A");
        Git(repo, "commit", "-qm", "init");
        Git(repo, "push", "-q", "-u", "origin", "main");
        other = Clone("B");
        File.WriteAllText(Path.Combine(other, "data", "orchestrator.sql"), "-- synced\n");
        File.WriteAllBytes(Path.Combine(other, "data", "orchestrator.db"), [7, 8, 9]);
        // Commit just the two data files: the sync commit must not carry other.txt, or the merge rightly refuses the agent's edit.
        Git(other, "commit", "-qm", "sync", "--", "data/orchestrator.sql", "data/orchestrator.db");
        Git(other, "push", "-q", "origin", "main");
        Git(repo, "fetch", "-q", "origin");
    }

    [TearDown]
    public void TearDown()
    {
        if (dir.Length > 0 && !TempDirs.Delete(dir)) Assert.Fail($"Couldn't delete the test's git repos at {dir}");
    }

    [Test]
    public void Dirty_data_files_are_replaced_so_the_merge_succeeds_and_other_edits_survive()
    {
        File.WriteAllText(Path.Combine(repo, "data", "orchestrator.sql"), "-- local dump\n");
        File.WriteAllBytes(Path.Combine(repo, "data", "orchestrator.db"), [4, 5, 6]);
        File.WriteAllText(Path.Combine(repo, "other.txt"), "an agent's edit\n");
        File.WriteAllText(Path.Combine(repo, "untracked.txt"), "new\n");
        Assert.That(Dispatcher.Git(repo, "merge", "--no-edit", "origin/main").Code, Is.Not.Zero, "unprepared, the merge aborts");

        var replaced = LandSync.DiscardDirtyDataFiles(ProcessRunner.Default, repo, Timeout);

        Assert.That(replaced, Is.EquivalentTo(LandSync.DataFiles));
        var (code, output) = Dispatcher.Git(repo, "merge", "--no-edit", "origin/main");
        Assert.That(code, Is.Zero, output);
        Assert.That(File.ReadAllText(Path.Combine(repo, "data", "orchestrator.sql")), Is.EqualTo("-- synced\n"));
        Assert.That(File.ReadAllText(Path.Combine(repo, "other.txt")), Is.EqualTo("an agent's edit\n"));
        Assert.That(File.ReadAllText(Path.Combine(repo, "untracked.txt")), Is.EqualTo("new\n"));
    }

    [Test]
    public void Only_the_dirty_data_file_is_touched()
    {
        File.WriteAllText(Path.Combine(repo, "data", "orchestrator.sql"), "-- local dump\n");
        File.WriteAllText(Path.Combine(repo, "other.txt"), "an agent's edit\n");
        Git(repo, "add", "--", "other.txt");

        var replaced = LandSync.DiscardDirtyDataFiles(ProcessRunner.Default, repo, Timeout);

        Assert.That(replaced, Is.EqualTo(new[] { "data/orchestrator.sql" }));
        Assert.That(File.ReadAllBytes(Path.Combine(repo, "data", "orchestrator.db")), Is.EqualTo(new byte[] { 1, 2, 3 }), "the clean file is left alone");
        Assert.That(Dispatcher.Git(repo, "diff", "--cached", "--name-only").Output.Trim(), Is.EqualTo("other.txt"), "the staged edit stays staged");
        Assert.That(File.ReadAllText(Path.Combine(repo, "other.txt")), Is.EqualTo("an agent's edit\n"));
    }

    [Test]
    public void A_clean_checkout_is_left_alone()
    {
        Assert.That(LandSync.DiscardDirtyDataFiles(ProcessRunner.Default, repo, Timeout), Is.Empty);
        Assert.That(File.ReadAllText(Path.Combine(repo, "data", "orchestrator.sql")), Is.EqualTo("-- old\n"));
    }

    [Test]
    public void A_missing_remote_ref_changes_nothing()
    {
        File.WriteAllText(Path.Combine(repo, "data", "orchestrator.sql"), "-- local dump\n");
        Assert.That(LandSync.DiscardDirtyDataFiles(ProcessRunner.Default, repo, Timeout, "origin/nope"), Is.Empty);
        Assert.That(File.ReadAllText(Path.Combine(repo, "data", "orchestrator.sql")), Is.EqualTo("-- local dump\n"));
    }

    [Test]
    public void A_diverged_merge_leaves_every_other_agents_staged_and_unstaged_work()
    {
        File.WriteAllText(Path.Combine(repo, "mine.txt"), "mine\n");
        Git(repo, "add", "--", "mine.txt");
        Git(repo, "commit", "-qm", "mine", "--", "mine.txt");
        File.WriteAllText(Path.Combine(repo, "staged.txt"), "staged\n");
        Git(repo, "add", "--", "staged.txt");
        File.WriteAllText(Path.Combine(repo, "other.txt"), "an agent's edit\n");

        var result = LandSync.Merge(ProcessRunner.Default, repo, Timeout);

        Assert.That(result.Merged, Is.True, result.Message);
        Assert.That(Dispatcher.Git(repo, "merge-base", "--is-ancestor", "origin/main", "HEAD").Code, Is.Zero);
        Assert.That(Dispatcher.Git(repo, "diff", "--cached", "--name-only").Output.Trim(), Is.EqualTo("staged.txt"));
        Assert.That(File.ReadAllText(Path.Combine(repo, "other.txt")), Is.EqualTo("an agent's edit\n"));
        Assert.That(File.ReadAllText(Path.Combine(repo, "data", "orchestrator.sql")), Is.EqualTo("-- synced\n"));
    }

    private string Clone(string name)
    {
        var path = Path.Combine(dir, name);
        // Pin line endings at clone time, before the checkout: a machine whose effective core.autocrlf is true (e.g. Git for
        // Windows' system config with no global override) checks a committed LF file out with CRLF line endings (M.ORCH-T3175),
        // and pinning it only after the clone left other.txt CRLF on disk, so B's sync commit took it in as a change and the
        // merge then refused the agent's edit to it (M.ORCH-T3200).
        Git(dir, "clone", "-q", "-c", "core.autocrlf=false", origin, path);
        Git(path, "config", "user.email", "t@t");
        Git(path, "config", "user.name", "t");
        Directory.CreateDirectory(Path.Combine(dir, "no-hooks"));
        Git(path, "config", "core.hooksPath", Path.Combine(dir, "no-hooks"));
        Git(path, "symbolic-ref", "HEAD", "refs/heads/main");
        return path;
    }

    private static void Git(string where, params string[] args)
    {
        var (code, output) = Dispatcher.Git(where, args);
        Assert.That(code, Is.Zero, $"git {string.Join(" ", args)}: {output}");
    }
}
