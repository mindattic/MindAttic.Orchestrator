namespace MindAttic.Orchestrator;

/// <summary>
/// The step before an agent's <c>git merge origin/main</c> (M.ORCH-T3110): the sync daemon rewrites <c>data/orchestrator.sql</c>
/// and <c>data/orchestrator.db</c> in every checkout, so they are often dirty, and a merge that brings in a sync commit aborts
/// with "local changes would be overwritten". Both files are regenerated, so <see cref="DiscardDirtyDataFiles"/> takes
/// origin/main's copy of just those two paths (what the merge would bring in anyway) and never touches any other file.
/// </summary>
public static class LandSync
{
    /// <summary>The only paths <see cref="DiscardDirtyDataFiles"/> ever touches (repo-relative, '/'-separated).</summary>
    public static readonly IReadOnlyList<string> DataFiles = ["data/orchestrator.sql", "data/orchestrator.db"];

    /// <summary>
    /// For each of <see cref="DataFiles"/> that is modified (working tree or index) against HEAD and exists on
    /// <paramref name="remoteRef"/>, runs <c>git checkout &lt;remoteRef&gt; -- &lt;path&gt;</c>, which puts that ref's blob in the
    /// index and the working tree. A clean or absent file is left alone, as is everything else; nothing is saved first. Does
    /// nothing mid-merge, mid-rebase or without the ref. Returns the paths replaced.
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
            if (!Ok(Git("cat-file", "-e", $"{remoteRef}:{path}"))) continue;
            if (Ok(Git("checkout", remoteRef, "--", path))) replaced.Add(path);
        }
        return replaced;
    }

    private static bool Ok(ProcessResult r) => r.ExitCode == 0 && !r.TimedOut;
}
