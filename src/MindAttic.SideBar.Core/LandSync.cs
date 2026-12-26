namespace MindAttic.SideBar;

/// <summary>How <see cref="LandSync.Merge"/> ended: whether HEAD now holds the other side, and what happened.</summary>
public sealed record LandMergeResult(bool Merged, string Message);

/// <summary>
/// The step before an agent's <c>git merge origin/main</c> (M.ORCH-T3110): the sync daemon rewrites <c>data/orchestrator.sql</c>
/// and <c>data/orchestrator.db</c> in every checkout, so they are often dirty, and a merge that brings in a sync commit aborts
/// with "local changes would be overwritten". Both files are regenerated, so <see cref="DiscardDirtyDataFiles"/> puts HEAD's
/// copy of just those two paths back in the index and working tree (the merge then brings in origin/main's copy cleanly) and
/// never touches any other file. Restoring HEAD's copy rather than checking out origin/main's keeps the index matching HEAD
/// for those paths, so the dump is never left staged for a later commit to sweep in (M.ORCH-T3170).
/// </summary>
public static class LandSync
{
    /// <summary>The only paths <see cref="DiscardDirtyDataFiles"/> ever touches (repo-relative, '/'-separated).</summary>
    public static readonly IReadOnlyList<string> DataFiles = ["data/orchestrator.sql", "data/orchestrator.db"];

    /// <summary>
    /// For each of <see cref="DataFiles"/> that is modified (working tree or index) against HEAD and exists on
    /// <paramref name="remoteRef"/> and in HEAD, runs <c>git checkout HEAD -- &lt;path&gt;</c>, which puts HEAD's blob back in the
    /// index and the working tree, so the following merge of <paramref name="remoteRef"/> takes its copy without a conflict. A
    /// clean or absent file is left alone, as is everything else; nothing is saved first. Does nothing mid-merge, mid-rebase or
    /// without the ref. Returns the paths replaced.
    /// </summary>
    public static IReadOnlyList<string> DiscardDirtyDataFiles(IProcessRunner runner, string repo, TimeSpan timeout, string remoteRef = "origin/main")
    {
        ProcessResult Git(params string[] args) => runner.Run("git", ["-C", repo, .. args], timeout);
        var replaced = new List<string>();
        var gitDir = Git("rev-parse", "--absolute-git-dir");
        if (!Ok(gitDir)) return replaced;
        var dir = gitDir.Output.Trim();
        if (new[] { "MERGE_HEAD", "rebase-merge", "rebase-apply", "CHERRY_PICK_HEAD" }.Any(n => File.Exists(Path.Combine(dir, n)) || Directory.Exists(Path.Combine(dir, n)))) return replaced;
        if (!Ok(Git("rev-parse", "--verify", "-q", remoteRef + "^{commit}"))) return replaced;
        foreach (var path in DataFiles)
        {
            var status = Git("status", "--porcelain", "--untracked-files=no", "--", path);
            if (!Ok(status) || status.Output.Trim().Length == 0) continue;
            if (!Ok(Git("cat-file", "-e", $"{remoteRef}:{path}")) || !Ok(Git("cat-file", "-e", $"HEAD:{path}"))) continue;
            if (Ok(Git("checkout", "HEAD", "--", path))) replaced.Add(path);
        }
        return replaced;
    }

    /// <summary>
    /// Brings <paramref name="remoteRef"/> into the checked-out branch of a shared checkout without ever resetting its tree
    /// (M.ORCH-T5766). A plain <c>git merge</c> of a diverged branch that refuses over someone's uncommitted work runs
    /// <c>git reset --hard</c> and re-applies a stash, which can fail and leave every agent's work reverted. Here the merge is
    /// built outside the tree (<c>merge-tree</c>, <c>commit-tree</c>) and then only fast-forwarded to, which git refuses
    /// before touching anything when an incoming file is dirty. Staged and unstaged work on other files stays as it is.
    /// </summary>
    public static LandMergeResult Merge(IProcessRunner runner, string repo, TimeSpan timeout, string remoteRef = "origin/main")
    {
        ProcessResult Git(params string[] args) => runner.Run("git", ["-C", repo, .. args], timeout);
        LandMergeResult Failed(string what) => new(false, what + " Nothing in the checkout changed.");
        if (Ok(Git("rev-parse", "--verify", "-q", "MERGE_HEAD"))) return Failed("A merge is already under way here.");
        var resolved = Git("rev-parse", "--verify", "-q", remoteRef + "^{commit}");
        if (!Ok(resolved)) return Failed($"There is no {remoteRef}.");
        var theirs = resolved.Output.Trim();
        var error = "";
        // Another agent's commit between the merge being built and the fast-forward makes it refuse: build it again.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var head = Git("rev-parse", "HEAD").Output.Trim();
            if (Ok(Git("merge-base", "--is-ancestor", theirs, head))) return new(true, $"Already holds {remoteRef}.");
            var target = theirs;
            if (!Ok(Git("merge-base", "--is-ancestor", head, theirs)))
            {
                var tree = Git("merge-tree", "--write-tree", "--name-only", "--no-messages", head, theirs);
                var lines = tree.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (tree.ExitCode == 1 && lines.Length > 1)
                    return Failed($"{remoteRef} conflicts with local commits in {string.Join(", ", lines.Skip(1))}; "
                        + "git merge can resolve that only once nothing in the checkout is uncommitted; until then, leave the ticket open and report it.");
                if (!Ok(tree) || lines.Length == 0) return Failed($"git merge-tree failed (it needs git 2.38 or later): {tree.Error.Trim()}.");
                var commit = Git("commit-tree", lines[0], "-p", head, "-p", theirs, "-m", $"Merge remote-tracking branch '{remoteRef}'");
                if (!Ok(commit)) return Failed($"git commit-tree failed: {commit.Error.Trim()}.");
                target = commit.Output.Trim();
            }
            DiscardDirtyDataFiles(runner, repo, timeout, remoteRef);
            var forward = Git("merge", "--ff-only", "--no-autostash", "-q", target);
            if (Ok(forward)) return new(true, $"Merged {remoteRef}.");
            error = forward.Error.Trim();
            if (Git("rev-parse", "HEAD").Output.Trim() == head) break;
        }
        return new(false, $"Can't merge {remoteRef} yet (wait a moment and retry): {error}");
    }

    private static bool Ok(ProcessResult r) => r.ExitCode == 0 && !r.TimedOut;
}
