using System.Collections.Concurrent;

namespace MindAttic.Orchestrator.Scheduling;

/// <summary>
/// Reads a checkout's refs from its files instead of spawning git (M.ORCH-T2970: the main-line scan spawned two git processes
/// per repo per minute). Loose ref files first, then packed-refs; a symbolic ref ("ref: ...") is followed; a worktree's .git
/// file ("gitdir: ...") is followed to its git dir and that dir's commondir, where the shared refs live. Each Try method
/// returns false when the files can't decide (no git dir found, a reftable repo, a ref file caught mid-write, an IO error), and
/// the caller asks git instead.
/// </summary>
internal static class GitRefs
{
    private const int MaxSymbolicDepth = 5;

    private static readonly ConcurrentDictionary<string, (string Stamp, string Mainline)> Mainlines =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Caches <paramref name="repoPath"/>'s mainline, keeping at most <see cref="Settings.CacheBound.Max"/> repos (M.ORCH-T3188).</summary>
    internal static void Remember(string repoPath, string stamp, string mainline)
    {
        Mainlines[repoPath] = (stamp, mainline);
        Settings.CacheBound.Trim(Mainlines, repoPath);
    }

    /// <summary>How many repos' mainlines are cached.</summary>
    internal static int CachedCount => Mainlines.Count;

    /// <summary>The commit <paramref name="refName"/> (e.g. "refs/remotes/origin/main" or "HEAD") points at, or null when the
    /// repo has no such ref. False when only git can tell.</summary>
    public static bool TryResolve(string repoPath, string refName, out string? sha)
    {
        sha = null;
        try
        {
            if (Dirs(repoPath) is not { } dirs) return false;
            return TryResolve(dirs, refName, 0, out sha);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>What <see cref="Dispatcher.Mainline"/> answers, from the files: what origin/HEAD points at, else whichever of
    /// main and master origin has, else main. Cached per repo until origin/HEAD, packed-refs or the remote's ref folder
    /// changes, so a renamed default branch is still followed (M.ORCH-T731).</summary>
    public static bool TryMainline(string repoPath, out string mainline)
    {
        mainline = "main";
        try
        {
            if (Dirs(repoPath) is not { } dirs) return false;
            var stamp = Stamp(dirs.Common);
            if (Mainlines.TryGetValue(repoPath, out var cached) && cached.Stamp == stamp)
            {
                mainline = cached.Mainline;
                return true;
            }
            if (!TryMainline(dirs, out mainline)) return false;
            Remember(repoPath, stamp, mainline);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool TryMainline((string Git, string Common) dirs, out string mainline)
    {
        mainline = "main";
        const string remote = "refs/remotes/origin/";
        var originHead = Path.Combine(dirs.Common, "refs", "remotes", "origin", "HEAD");
        if (File.Exists(originHead))
        {
            var text = File.ReadAllText(originHead).Trim();
            if (text.Length == 0) return false;
            if (text.StartsWith("ref:", StringComparison.Ordinal) && text[4..].Trim() is var target
                && target.StartsWith(remote, StringComparison.Ordinal) && target.Length > remote.Length)
            {
                mainline = target[remote.Length..];
                return true;
            }
        }
        foreach (var name in new[] { "main", "master" })
        {
            if (!TryResolve(dirs, remote + name, 0, out var sha)) return false;
            if (sha is not null)
            {
                mainline = name;
                return true;
            }
        }
        return true;
    }

    private static string Stamp(string common) => string.Join('|',
        File.GetLastWriteTimeUtc(Path.Combine(common, "refs", "remotes", "origin", "HEAD")).Ticks,
        File.GetLastWriteTimeUtc(Path.Combine(common, "packed-refs")).Ticks,
        Directory.GetLastWriteTimeUtc(Path.Combine(common, "refs", "remotes", "origin")).Ticks);

    private static bool TryResolve((string Git, string Common) dirs, string refName, int depth, out string? sha)
    {
        sha = null;
        if (depth > MaxSymbolicDepth) return false;
        // HEAD and the per-worktree refs live in the worktree's own git dir; everything else in the common dir.
        var perWorktree = refName == "HEAD" || refName.StartsWith("refs/worktree/", StringComparison.Ordinal)
            || refName.StartsWith("refs/bisect/", StringComparison.Ordinal);
        var loose = Path.Combine(perWorktree ? dirs.Git : dirs.Common, refName.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(loose))
        {
            var text = File.ReadAllText(loose).Trim();
            if (text.StartsWith("ref:", StringComparison.Ordinal))
                return TryResolve(dirs, text[4..].Trim(), depth + 1, out sha);
            if (!IsSha(text)) return false;
            sha = text.ToLowerInvariant();
            return true;
        }
        if (perWorktree) return refName != "HEAD";
        var packed = Path.Combine(dirs.Common, "packed-refs");
        if (!File.Exists(packed)) return true;
        foreach (var line in File.ReadLines(packed))
        {
            if (line.Length == 0 || line[0] is '#' or '^') continue;
            var space = line.IndexOf(' ');
            if (space <= 0 || !line.AsSpan(space + 1).TrimEnd().Equals(refName, StringComparison.Ordinal)) continue;
            var value = line[..space];
            if (!IsSha(value)) return false;
            sha = value.ToLowerInvariant();
            return true;
        }
        return true;
    }

    /// <summary>The worktree's git dir and the common dir its shared refs live in; null when there's no git dir to read or the
    /// repo keeps its refs in a reftable.</summary>
    private static (string Git, string Common)? Dirs(string repoPath)
    {
        var dotGit = Path.Combine(repoPath, ".git");
        string gitDir;
        if (Directory.Exists(dotGit)) gitDir = dotGit;
        else if (File.Exists(dotGit))
        {
            var text = File.ReadAllText(dotGit).Trim();
            if (!text.StartsWith("gitdir:", StringComparison.Ordinal)) return null;
            gitDir = Path.GetFullPath(Path.Combine(repoPath, text["gitdir:".Length..].Trim()));
            if (!Directory.Exists(gitDir)) return null;
        }
        else return null;
        var common = gitDir;
        var commonFile = Path.Combine(gitDir, "commondir");
        if (File.Exists(commonFile))
        {
            common = Path.GetFullPath(Path.Combine(gitDir, File.ReadAllText(commonFile).Trim()));
            if (!Directory.Exists(common)) return null;
        }
        if (Directory.Exists(Path.Combine(common, "reftable"))) return null;
        return (gitDir, common);
    }

    private static bool IsSha(string text) =>
        text.Length is 40 or 64 && text.All(Uri.IsHexDigit);
}
