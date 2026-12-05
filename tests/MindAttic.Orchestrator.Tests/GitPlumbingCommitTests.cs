using MindAttic.Orchestrator.Scheduling;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// GitPlumbingCommit against real temp git repos with a bare origin (M.ORCH-T2856): the data files go onto origin/main without
/// the checkout's HEAD, index or working tree changing, so agents' uncommitted edits there survive every sync.
/// </summary>
public sealed class GitPlumbingCommitTests
{
    private const string Subject = "Sync data (M.ORCH-T2856)";
    private static readonly string[] Files = ["data/orchestrator.db", "data/orchestrator.sql"];
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private string dir = "";
    private string origin = "";
    private string repo = "";

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), "orch-plumbing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        origin = Path.Combine(dir, "origin.git");
        repo = Clone("A", init: true);
        Directory.CreateDirectory(Path.Combine(repo, "data"));
        File.WriteAllText(Path.Combine(repo, "other.txt"), "committed\n");
        File.WriteAllText(Path.Combine(repo, "staged.txt"), "committed\n");
        File.WriteAllBytes(Path.Combine(repo, "data", "orchestrator.db"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(repo, "data", "orchestrator.sql"), "-- old\n");
        Git(repo, "add", "-A");
        Git(repo, "commit", "-qm", "init");
        Git(repo, "push", "-q", "-u", "origin", "main");
    }

    [TearDown]
    public void TearDown()
    {
        if (dir.Length > 0 && !TempDirs.Delete(dir)) Assert.Fail($"Couldn't delete the test's git repos at {dir}");
    }

    [Test]
    public void A_dirty_checkout_stays_byte_identical_and_only_the_data_files_are_pushed()
    {
        File.WriteAllText(Path.Combine(repo, "other.txt"), "an agent's uncommitted edit\n");
        File.WriteAllText(Path.Combine(repo, "staged.txt"), "an agent's staged edit\n");
        Git(repo, "add", "--", "staged.txt");
        File.WriteAllText(Path.Combine(repo, "untracked.txt"), "new\n");
        File.WriteAllBytes(Path.Combine(repo, "data", "orchestrator.db"), [4, 5, 6]);
        File.WriteAllText(Path.Combine(repo, "data", "orchestrator.sql"), "-- new\n");
        var gitDir = Path.Combine(repo, ".git");
        var before = Snapshot();
        var head = Rev(repo, "HEAD");

        var outcome = GitPlumbingCommit.CommitFilesTo(ProcessRunner.Default, repo, "main", Files, Subject, Timeout, out var message);

        Assert.That(outcome, Is.EqualTo(GitPlumbingOutcome.Pushed), message);
        Assert.That(Snapshot(), Is.EqualTo(before), "the working tree and the real index are untouched");
        Assert.That(Rev(repo, "HEAD"), Is.EqualTo(head), "HEAD doesn't move: the local main falls behind");
        Assert.That(Rev(origin, "main^"), Is.EqualTo(head), "the commit sits on origin/main's old tip");
        Assert.That(Dispatcher.Git(origin, "diff-tree", "--no-commit-id", "--name-only", "-r", "main^", "main").Output.Split('\n', StringSplitOptions.RemoveEmptyEntries),
            Is.EquivalentTo(Files), "only the data files are in the commit");
        Assert.That(Dispatcher.Git(origin, "show", "main:data/orchestrator.sql").Output, Is.EqualTo("-- new\n"));
        Assert.That(Dispatcher.Git(origin, "log", "-1", "--format=%s", "main").Output.Trim(), Is.EqualTo(Subject));
        Assert.That(new[] { "index.lock", "MERGE_HEAD", "ORIG_HEAD", "AUTO_MERGE" }.Where(f => File.Exists(Path.Combine(gitDir, f))), Is.Empty,
            "no lock or merge state is left in the checkout");

        string Snapshot() => string.Join("|",
            new[] { "other.txt", "staged.txt", "untracked.txt", "data/orchestrator.db", "data/orchestrator.sql", ".git/index", ".git/HEAD", ".git/refs/heads/main" }
                .Select(f => Convert.ToHexString(File.ReadAllBytes(Path.Combine(repo, f)))));
    }

    [Test]
    public void A_checkout_copy_marked_staged_lets_the_next_merge_take_the_sync_commit()
    {
        // M.ORCH-T3109: the dirty dump aborted every agent's 'git merge origin/main' after a sync.
        File.WriteAllText(Path.Combine(repo, "other.txt"), "an agent's uncommitted edit\n");
        File.WriteAllBytes(Path.Combine(repo, "data", "orchestrator.db"), [4, 5, 6]);
        File.WriteAllText(Path.Combine(repo, "data", "orchestrator.sql"), "-- new\n");
        var entries = GitPlumbingCommit.HashFiles(ProcessRunner.Default, repo, Files, Timeout, out var error);
        Assert.That(entries, Is.Not.Null, error);
        Assert.That(GitPlumbingCommit.CommitBlobsTo(ProcessRunner.Default, repo, "main", entries!, Subject, Timeout, out var message), Is.EqualTo(GitPlumbingOutcome.Pushed), message);
        Assert.That(Dispatcher.Git(repo, "merge", "--no-edit", "origin/main").Code, Is.Not.Zero, "unmarked, the merge aborts");

        var staged = GitPlumbingCommit.MarkMatchingFilesStaged(ProcessRunner.Default, repo, entries!, Timeout);

        Assert.That(staged, Is.EquivalentTo(Files));
        var (code, output) = Dispatcher.Git(repo, "merge", "--no-edit", "origin/main");
        Assert.That(code, Is.Zero, output);
        Assert.That(Rev(repo, "HEAD"), Is.EqualTo(Rev(origin, "main")));
        Assert.That(File.ReadAllText(Path.Combine(repo, "other.txt")), Is.EqualTo("an agent's uncommitted edit\n"), "other edits survive");
    }

    [Test]
    public void A_file_changed_since_it_was_pushed_is_not_marked_staged()
    {
        File.WriteAllText(Path.Combine(repo, "data", "orchestrator.sql"), "-- new\n");
        var entries = GitPlumbingCommit.HashFiles(ProcessRunner.Default, repo, ["data/orchestrator.sql"], Timeout, out var error)!;
        File.WriteAllText(Path.Combine(repo, "data", "orchestrator.sql"), "-- newer\n");
        Assert.That(GitPlumbingCommit.MarkMatchingFilesStaged(ProcessRunner.Default, repo, entries, Timeout), Is.Empty, error);
        Assert.That(Dispatcher.Git(repo, "diff", "--cached", "--name-only").Output.Trim(), Is.Empty);
    }

    [Test]
    public void A_push_racing_another_is_rebuilt_on_the_new_tip()
    {
        var other = Clone("B");
        File.WriteAllText(Path.Combine(other, "theirs.txt"), "pushed meanwhile\n");
        Git(other, "add", "-A");
        Git(other, "commit", "-qm", "theirs");
        File.WriteAllText(Path.Combine(repo, "data", "orchestrator.sql"), "-- new\n");
        var raced = false;
        var runner = new Racing(c =>
        {
            if (!raced && c.Contains("push")) { raced = true; Git(other, "push", "-q", "origin", "main"); }
        });

        var outcome = GitPlumbingCommit.CommitFilesTo(runner, repo, "main", Files, Subject, Timeout, out var message);

        Assert.That(outcome, Is.EqualTo(GitPlumbingOutcome.Pushed), message);
        Assert.That(runner.Pushes, Is.EqualTo(2), "the rejected push is rebuilt and pushed again");
        Assert.That(Rev(origin, "main^"), Is.EqualTo(Rev(other, "HEAD")), "built on the commit that won the race");
        Assert.That(Dispatcher.Git(origin, "show", "main:theirs.txt").Output, Is.EqualTo("pushed meanwhile\n"));
        Assert.That(Dispatcher.Git(origin, "show", "main:data/orchestrator.sql").Output, Is.EqualTo("-- new\n"));
    }

    [Test]
    public void Files_already_on_origin_make_no_commit()
    {
        var tip = Rev(origin, "main");
        var outcome = GitPlumbingCommit.CommitFilesTo(ProcessRunner.Default, repo, "main", Files, Subject, Timeout, out var message);
        Assert.That(outcome, Is.EqualTo(GitPlumbingOutcome.Unchanged), message);
        Assert.That(Rev(origin, "main"), Is.EqualTo(tip));
    }

    /// <summary>The real runner, with <paramref name="before"/> run ahead of each git call (its arguments).</summary>
    private sealed class Racing(Action<IReadOnlyList<string>> before) : IProcessRunner
    {
        public int Pushes { get; private set; }

        public ProcessResult Run(string file, IReadOnlyList<string> args, TimeSpan timeout) => Run(file, args, timeout, new Dictionary<string, string?>());

        public ProcessResult Run(string file, IReadOnlyList<string> args, TimeSpan timeout, IReadOnlyDictionary<string, string?> environment)
        {
            before(args);
            if (args.Contains("push")) Pushes++;
            return ProcessRunner.Default.Run(file, args, timeout, environment);
        }
    }

    private string Clone(string name, bool init = false)
    {
        if (init) Git(dir, "init", "-q", "--bare", "-b", "main", origin);
        var path = Path.Combine(dir, name);
        Git(dir, "clone", "-q", origin, path);
        Git(path, "config", "user.email", "t@t");
        Git(path, "config", "user.name", "t");
        // A machine-wide hooks path (a commit gate) has no say in a test repo.
        Directory.CreateDirectory(Path.Combine(dir, "no-hooks"));
        Git(path, "config", "core.hooksPath", Path.Combine(dir, "no-hooks"));
        Git(path, "symbolic-ref", "HEAD", "refs/heads/main");
        return path;
    }

    private static string Rev(string where, string rev) => Dispatcher.Git(where, "rev-parse", rev).Output.Trim();

    private static void Git(string where, params string[] args)
    {
        var (code, output) = Dispatcher.Git(where, args);
        Assert.That(code, Is.Zero, $"git {string.Join(" ", args)}: {output}");
    }
}
