namespace MindAttic.Orchestrator;

/// <summary>How <see cref="GitPlumbingCommit.CommitBlobsTo"/> ended.</summary>
public enum GitPlumbingOutcome { Pushed, Unchanged, Failed }

/// <summary>
/// Commits files straight onto a remote branch without touching the checkout they come from (M.ORCH-T2856): the commit is
/// built on origin's tip in a private index (<c>GIT_INDEX_FILE</c>, a temp file) and pushed by hash, so HEAD, the real index
/// and the working tree are never read or written, and no merge, reset or checkout runs where agents keep uncommitted edits.
/// Only objects and the <c>refs/remotes/origin</c> ref are written; the local branch simply falls behind until its own merge.
/// </summary>
public static class GitPlumbingCommit
{
    /// <summary>Writes each of <paramref name="files"/> (repo-relative, '/'-separated) in <paramref name="repo"/>'s working tree
    /// as a blob (<c>git hash-object -w</c>, which reads the file only), or null when one couldn't be written.</summary>
    public static (string Path, string Blob)[]? HashFiles(IProcessRunner runner, string repo, IReadOnlyList<string> files, TimeSpan timeout, out string error)
    {
        var entries = new List<(string, string)>();
        foreach (var path in files)
        {
            var hashed = runner.Run("git", ["-C", repo, "hash-object", "-w", "--", path], timeout);
            if (!Ok(hashed)) { error = $"git hash-object {path} failed: {Text(hashed)}"; return null; }
            entries.Add((path, hashed.Output.Trim()));
        }
        error = "";
        return [.. entries];
    }

    /// <summary><see cref="HashFiles"/> then <see cref="CommitBlobsTo"/>.</summary>
    public static GitPlumbingOutcome CommitFilesTo(IProcessRunner runner, string repo, string branch, IReadOnlyList<string> files, string subject, TimeSpan timeout, out string message, int attempts = 3)
    {
        if (HashFiles(runner, repo, files, timeout, out message) is not { } entries) return GitPlumbingOutcome.Failed;
        return CommitBlobsTo(runner, repo, branch, entries, subject, timeout, out message, attempts);
    }

    /// <summary>
    /// Fetches <paramref name="branch"/>, commits <paramref name="entries"/> on top of <c>origin/&lt;branch&gt;</c> with
    /// <paramref name="subject"/> (commit-tree runs no hooks: the subject must already pass them) and pushes that commit to
    /// it. A rejected push (someone pushed meanwhile) is rebuilt on the new tip, up to <paramref name="attempts"/> times.
    /// When the files already match origin's, nothing is committed (<see cref="GitPlumbingOutcome.Unchanged"/>).
    /// </summary>
    public static GitPlumbingOutcome CommitBlobsTo(IProcessRunner runner, string repo, string branch, IReadOnlyList<(string Path, string Blob)> entries, string subject, TimeSpan timeout, out string message, int attempts = 3)
    {
        var index = Path.Combine(Path.GetTempPath(), $"mindattic-plumbing-{Guid.NewGuid():N}.index");
        var privateIndex = new Dictionary<string, string?> { ["GIT_INDEX_FILE"] = index };
        var remote = $"refs/remotes/origin/{branch}";
        ProcessResult Git(params string[] args) => runner.Run("git", ["-C", repo, .. args], timeout);
        ProcessResult Private(params string[] args) => runner.Run("git", ["-C", repo, .. args], timeout, privateIndex);
        message = "";
        try
        {
            for (var attempt = 1; attempt <= Math.Max(1, attempts); attempt++)
            {
                var fetch = Git("fetch", "-q", "origin", $"+refs/heads/{branch}:{remote}");
                if (!Ok(fetch)) { message = $"git fetch failed: {Text(fetch)}"; continue; }
                var tip = Git("rev-parse", "--verify", "-q", remote + "^{commit}");
                if (!Ok(tip)) { message = $"no {remote}: {Text(tip)}"; return GitPlumbingOutcome.Failed; }
                var parent = tip.Output.Trim();
                Delete(index);
                var read = Private("read-tree", parent);
                if (!Ok(read)) { message = $"git read-tree failed: {Text(read)}"; return GitPlumbingOutcome.Failed; }
                foreach (var (path, blob) in entries)
                {
                    var update = Private("update-index", "--add", "--cacheinfo", $"100644,{blob},{path}");
                    if (!Ok(update)) { message = $"git update-index {path} failed: {Text(update)}"; return GitPlumbingOutcome.Failed; }
                }
                var tree = Private("write-tree");
                if (!Ok(tree)) { message = $"git write-tree failed: {Text(tree)}"; return GitPlumbingOutcome.Failed; }
                var parentTree = Git("rev-parse", parent + "^{tree}");
                if (Ok(parentTree) && parentTree.Output.Trim() == tree.Output.Trim()) { message = $"already on origin/{branch}"; return GitPlumbingOutcome.Unchanged; }
                var commit = Git("commit-tree", tree.Output.Trim(), "-p", parent, "-m", subject);
                if (!Ok(commit)) { message = $"git commit-tree failed: {Text(commit)}"; return GitPlumbingOutcome.Failed; }
                var push = Git("push", "-q", "origin", $"{commit.Output.Trim()}:refs/heads/{branch}");
                if (Ok(push)) { message = commit.Output.Trim(); return GitPlumbingOutcome.Pushed; }
                message = $"git push failed: {Text(push)}";
            }
            return GitPlumbingOutcome.Failed;
        }
        finally
        {
            Delete(index);
            Delete(index + ".lock");
        }
    }

    /// <summary>
    /// Tells the checkout's real index that each of <paramref name="entries"/> whose working-tree file still hashes to its blob
    /// (so it is byte-identical to the commit just pushed) is that blob (<c>git update-index --add --cacheinfo</c>; no file is
    /// written). Without it the file shows as modified against HEAD, and a later <c>git merge origin/main</c> that brings in the
    /// sync commit aborts with "local changes would be overwritten"; with the index already at the incoming blob, the merge takes
    /// it (M.ORCH-T3109). Touches only those index entries, never HEAD, other paths or the working tree; a file that has moved
    /// on since, or an index that is locked, is left as it is. Returns the paths staged.
    /// </summary>
    public static IReadOnlyList<string> MarkMatchingFilesStaged(IProcessRunner runner, string repo, IReadOnlyList<(string Path, string Blob)> entries, TimeSpan timeout)
    {
        var staged = new List<string>();
        foreach (var (path, blob) in entries)
        {
            var now = runner.Run("git", ["-C", repo, "hash-object", "--", path], timeout);
            if (!Ok(now) || now.Output.Trim() != blob) continue;
            if (Ok(runner.Run("git", ["-C", repo, "update-index", "--add", "--cacheinfo", $"100644,{blob},{path}"], timeout))) staged.Add(path);
        }
        return staged;
    }

    private static bool Ok(ProcessResult r) => r.ExitCode == 0 && !r.TimedOut;

    private static string Text(ProcessResult r) => r.TimedOut ? "timed out" : (r.Output + r.Error).Trim();

    private static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
