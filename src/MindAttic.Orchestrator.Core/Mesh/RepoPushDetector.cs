using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Push detection on this node (M.ORCH-T3354, epic M.ORCH-T3308; contract docs/contracts/REPO_PUSHED.md). The context gate's
/// PostToolUse hook sees a shell call that ran <c>git push</c> and moved a branch, and says so on the daemon's inbox
/// (<see cref="Kind"/>, a <see cref="RepoPushSeen"/>: the call's folder, the login, the command and git's own "To &lt;url&gt;" and
/// ref-update lines). The daemon turns each branch that moved into one <see cref="RepoPushedEvent"/> from this node
/// (<see cref="RepoPushSource.FromMesh"/>), its <c>after</c> read from the checkout's remote-tracking ref, records it in
/// <see cref="LogPath"/> and raises <see cref="Detected"/>, which the fan-out to peers (M.ORCH-T3355) takes. Never throws.
/// </summary>
public static class RepoPushDetector
{
    private static readonly Serilog.ILogger log = OrchestratorLog.For("RepoPush");
    private static readonly TimeSpan GitTimeout = TimeSpan.FromSeconds(15);
    private static readonly object writing = new();

    /// <summary>The inbox kind the hook writes.</summary>
    public const string Kind = "repo-push-seen";

    /// <summary>Kept at most this size; past it the older half of the lines go.</summary>
    internal const long LogMaxBytes = 512 * 1024;

    /// <summary>Every push this node saw, one event's JSON a line, newest last.</summary>
    public static string LogPath { get; set; } = Path.Combine(Settings.JsonStore.LiveDirectory, "repo-pushes.jsonl");

    /// <summary>Raised once per branch a push from this node moved, after it is recorded.</summary>
    public static event Action<RepoPushedEvent>? Detected;

    // git push's lines: "To <url>", then one per ref, " <flag> <summary> <from> -> <to> [(reason)]". Only a ref it moved counts:
    // a fast-forward (" ", "old..new"), a forced update ("+", "old...new") or a branch it made ("*", "[new branch]"); rejected
    // ("!"), up to date ("="), deleted ("-") and tags move no branch.
    private static readonly Regex ToLine = new(@"^To\s+(?<url>\S+)\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex RefLine = new(
        @"^\s?(?<flag>[ +*])\s+(?:(?<old>[0-9a-f]{4,64})\.{2,3}(?<new>[0-9a-f]{4,64})|\[new branch\])\s+(?<from>\S+)\s+->\s+(?<to>\S+)",
        RegexOptions.CultureInvariant);
    private static readonly Regex Folder = new(
        @"(?:^|[;&|\n(]\s*)(?:cd|Set-Location|sl|pushd|Push-Location)\s+(?:-(?:Literal)?Path\s+)?(?<p>""[^""]+""|'[^']+'|[^\s;&|]+)|\bgit\s+-C\s+(?<p>""[^""]+""|'[^']+'|\S+)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>One branch a push moved, as git's output names it.</summary>
    /// <param name="Url">The remote's URL from the "To" line above it.</param>
    /// <param name="Branch">The remote branch, without <c>refs/heads/</c>.</param>
    /// <param name="OldShort">The abbreviated sha it moved from; null when the push made the branch.</param>
    /// <param name="NewShort">The abbreviated sha it moved to; null when the push made the branch.</param>
    public sealed record PushedRef(string Url, string Branch, string? OldShort, string? NewShort);

    /// <summary>The branches <paramref name="lines"/> (git push's output) say were moved, in order.</summary>
    public static IReadOnlyList<PushedRef> ParseOutput(IEnumerable<string> lines)
    {
        var found = new List<PushedRef>();
        string? url = null;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (ToLine.Match(line) is { Success: true } to) { url = to.Groups["url"].Value; continue; }
            if (url is null || RefLine.Match(line) is not { Success: true } m) continue;
            var branch = m.Groups["to"].Value;
            if (branch.StartsWith("refs/heads/", StringComparison.Ordinal)) branch = branch["refs/heads/".Length..];
            else if (branch.StartsWith("refs/", StringComparison.Ordinal)) continue;
            found.Add(new(url, branch, m.Groups["old"].Success ? m.Groups["old"].Value : null, m.Groups["new"].Success ? m.Groups["new"].Value : null));
        }
        return found;
    }

    /// <summary>The <c>owner/name</c> a remote URL names (https, ssh or scp-like, <c>.git</c> dropped), in its own casing; null
    /// when it names no two path segments.</summary>
    public static string? RepoOf(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var s = url.Trim().TrimEnd('/');
        if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        var parts = s.Split(['/', ':', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        var name = parts[^2] + "/" + parts[^1];
        return Regex.IsMatch(name, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$") ? name : null;
    }

    /// <summary>The folders a push could have run in, most likely first: each one the command moved to (<c>cd</c>,
    /// <c>Set-Location</c>, <c>pushd</c>, <c>git -C</c>), latest first, resolved against <paramref name="cwd"/>, then
    /// <paramref name="cwd"/> itself.</summary>
    public static IReadOnlyList<string> CandidateFolders(string? cwd, string? command)
    {
        var list = new List<string>();
        foreach (var m in Folder.Matches(command ?? "").Reverse())
        {
            var p = m.Groups["p"].Value.Trim('"', '\'');
            if (p.Length == 0 || p == "-") continue;
            try { list.Add(string.IsNullOrWhiteSpace(cwd) ? Path.GetFullPath(p) : Path.GetFullPath(p, cwd)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
        }
        if (!string.IsNullOrWhiteSpace(cwd)) list.Add(cwd);
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// The events <paramref name="seen"/> stands for: one per branch it moved whose checkout is found (a candidate folder with a
    /// remote at that URL's repo) and whose shas resolve there. <c>after</c> is the remote-tracking ref
    /// (<c>refs/remotes/&lt;remote&gt;/&lt;branch&gt;</c>, which the push just set), or git's own new sha when that ref doesn't hold it.
    /// </summary>
    public static IReadOnlyList<RepoPushedEvent> EventsFor(RepoPushSeen seen, string node, IProcessRunner? runner = null)
    {
        runner ??= ProcessRunner.Default;
        var events = new List<RepoPushedEvent>();
        var refs = ParseOutput(seen.Lines ?? []);
        if (refs.Count == 0) return events;
        var login = string.IsNullOrWhiteSpace(seen.Login) ? Environment.UserName : seen.Login.Trim();
        var folders = CandidateFolders(seen.Cwd, seen.Command);
        foreach (var pushed in refs)
        {
            var repo = RepoOf(pushed.Url);
            if (repo is null) continue;
            if (Locate(folders, repo, runner) is not { } at) { log.Information("A push to {Repo:l} {Branch:l} was seen but no checkout of it was found", repo, pushed.Branch); continue; }
            var after = Rev(runner, at.Folder, $"refs/remotes/{at.Remote}/{pushed.Branch}");
            if (after is null || (pushed.NewShort is { } n && !after.StartsWith(n, StringComparison.OrdinalIgnoreCase)))
                after = pushed.NewShort is { } s ? Rev(runner, at.Folder, s + "^{commit}") : after;
            var before = pushed.OldShort is { } o ? Rev(runner, at.Folder, o + "^{commit}") : RepoPushedEvent.ZeroSha;
            if (after is null || before is null) { log.Information("A push to {Repo:l} {Branch:l} was seen but its shas didn't resolve in {Folder:l}", repo, pushed.Branch, at.Folder); continue; }
            var e = RepoPushedEvent.Create(repo, pushed.Branch, before, after, RepoPushSource.FromMesh(node, login));
            if (e.IsValid) events.Add(e);
        }
        return events;
    }

    /// <summary>The inbox handler: works out <paramref name="seen"/>'s events off the inbox's thread, records each and raises
    /// <see cref="Detected"/>.</summary>
    public static void Take(RepoPushSeen seen) => _ = Task.Run(() =>
    {
        try
        {
            foreach (var e in EventsFor(seen, Environment.MachineName)) Record(e);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { log.Warning(ex, "Turning a seen push into events failed"); }
    });

    /// <summary>Records <paramref name="e"/> in <see cref="LogPath"/> and the log, then raises <see cref="Detected"/>.</summary>
    public static void Record(RepoPushedEvent e)
    {
        log.Information("Push seen: {Repo:l} {Branch:l} {Before:l}..{After:l} by {Login:l} on {Node:l} ({EventId})",
            e.Repo, e.Branch, e.Before[..Math.Min(12, e.Before.Length)], e.After[..Math.Min(12, e.After.Length)], e.Source.Login, e.Source.Node, e.EventId);
        try
        {
            lock (writing)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                var file = new FileInfo(LogPath);
                if (file.Exists && file.Length > LogMaxBytes)
                {
                    var lines = File.ReadAllLines(LogPath);
                    File.WriteAllLines(LogPath, lines.Skip(lines.Length / 2));
                }
                File.AppendAllText(LogPath, e.ToJson() + "\n");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Warning("Recording a push failed: {Message:l}", ex.Message); }
        try { Detected?.Invoke(e); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { log.Warning(ex, "A push-detected handler failed"); }
    }

    internal static (string Folder, string Remote)? Locate(IReadOnlyList<string> folders, string repo, IProcessRunner runner)
    {
        foreach (var folder in folders)
        {
            if (!Directory.Exists(folder)) continue;
            var r = Git(runner, folder, "remote", "-v");
            if (r is null) continue;
            foreach (var line in r.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && string.Equals(RepoOf(parts[1]), repo, StringComparison.OrdinalIgnoreCase)) return (folder, parts[0]);
            }
        }
        return null;
    }

    private static string? Rev(IProcessRunner runner, string folder, string rev)
    {
        var sha = Git(runner, folder, "rev-parse", "--verify", "-q", rev)?.Trim();
        return RepoPushedEvent.IsSha(sha) ? sha : null;
    }

    private static string? Git(IProcessRunner runner, string folder, params string[] args)
    {
        try
        {
            var r = runner.Run("git", ["-C", folder, .. args], GitTimeout);
            return r.ExitCode == 0 && !r.TimedOut ? r.Output : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }
}

/// <summary>What the context gate's PostToolUse says on the inbox for a shell call that ran <c>git push</c>
/// (<see cref="RepoPushDetector.Kind"/>).</summary>
/// <param name="Cwd">The session's folder when the call ran.</param>
/// <param name="Login">The login the CLI is signed in as.</param>
/// <param name="Command">The shell command, which may have moved to the checkout first.</param>
/// <param name="Lines">git's "To &lt;url&gt;" and ref-update lines from the call's output.</param>
public sealed record RepoPushSeen(
    [property: JsonPropertyName("cwd")] string? Cwd,
    [property: JsonPropertyName("login")] string? Login,
    [property: JsonPropertyName("command")] string? Command,
    [property: JsonPropertyName("lines")] string[]? Lines);
