using System.Text.Json;
using System.Text.RegularExpressions;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Scheduling;

/// <summary>
/// One vendor's review of commits the other wrote (M.ORCH-T5635): the diff goes to the vendor's CLI, headless and unable to
/// change anything (<see cref="VendorAsk"/>), in the repo's folder so it can read around the change, and its findings come back
/// as a list. <see cref="DiffReview"/> is the other review: Opus on a Sonnet ticket's diff, before it lands.
/// </summary>
public static partial class CrossReview
{
    /// <summary>One thing the reviewer says is wrong: the file, its line when it named one, and what is wrong.</summary>
    public sealed record Finding(string File, int? Line, string Summary)
    {
        /// <summary>The finding on one line, <c>file:line: what is wrong</c>.</summary>
        public override string ToString() => $"{File}{(Line is { } line ? $":{line}" : "")}: {Summary}";
    }

    /// <summary>A review: who made it, of which commits, and what it found; <see cref="Error"/> says why there was none.</summary>
    public sealed record Result(string By, IReadOnlyList<string> Commits, IReadOnlyList<Finding> Findings, string? Error = null)
    {
        public bool Ok => Error is null;
    }

    /// <summary>Asks a vendor (<see cref="VendorAsk.AskAsync"/>): vendor, question, folder, model, time limit.</summary>
    internal delegate Task<VendorAsk.Result> Asker(string vendor, string question, string directory, string? model, TimeSpan timeout, CancellationToken ct);

    /// <summary>The vendor that didn't write it: Claude's work is Codex's to review, and anyone else's Claude's.</summary>
    public static string Reviewer(string author) => author == Providers.Claude ? Providers.Codex : Providers.Claude;

    /// <summary>The vendor that wrote commits with these messages, by their <c>Co-Authored-By</c> trailers: Codex when they name
    /// Codex or OpenAI and never Claude, else Claude.</summary>
    public static string AuthorOf(string messages)
    {
        var trailers = CoAuthor().Matches(messages).Select(m => m.Value).ToList();
        bool Names(params string[] words) => trailers.Any(t => words.Any(w => t.Contains(w, StringComparison.OrdinalIgnoreCase)));
        return Names("codex", "openai") && !Names("claude", "anthropic") ? Providers.Codex : Providers.Claude;
    }

    /// <summary>The commits on <paramref name="directory"/>'s HEAD that name <paramref name="ticketId"/>, newest first; none when git can't say.</summary>
    public static IReadOnlyList<string> CommitsOf(string directory, string ticketId, Func<string, string[], (int Code, string Output)>? git = null)
    {
        var (code, log) = (git ?? RunGit)(directory, ["log", "--no-merges", "--format=%H", .. Dispatcher.TicketGrep(ticketId), "HEAD"]);
        return code == 0 ? log.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : [];
    }

    /// <summary>The full hash of the commit <paramref name="text"/> names in <paramref name="directory"/>'s repo; null when it isn't a
    /// commit hash there (a ticket ID never is one).</summary>
    public static string? CommitIn(string directory, string text)
    {
        var hash = text.Trim();
        if (hash.Length is < 7 or > 40 || !hash.All(char.IsAsciiHexDigit)) return null;
        var (code, full) = RunGit(directory, ["rev-parse", "--verify", "--quiet", hash + "^{commit}"]);
        return code == 0 ? full.Trim() : null;
    }

    /// <summary>The ticket a commit's message is for: the ID in brackets its subject ends in; null when there is none.</summary>
    public static string? TicketOf(string message) =>
        SubjectTicket().Match(message.TrimStart().Split('\n')[0].Trim()) is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>The messages of <paramref name="commits"/>; empty when git can't say.</summary>
    public static string MessagesOf(string directory, IReadOnlyList<string> commits, Func<string, string[], (int Code, string Output)>? git = null)
    {
        if (commits.Count == 0) return "";
        var (code, text) = (git ?? RunGit)(directory, ["log", "--no-walk", "--format=%B", .. commits]);
        return code == 0 ? text : "";
    }

    /// <summary>
    /// Has <paramref name="by"/> (null: whichever vendor didn't write them) review <paramref name="commits"/> of the repo at
    /// <paramref name="directory"/>, on <paramref name="model"/> or its default one. The diff is cut at
    /// <see cref="OrchestratorSettings.ReviewDiffMaxChars"/> and the run stopped after <see cref="OrchestratorSettings.ReviewTimeoutMinutes"/>.
    /// </summary>
    public static Task<Result> ReviewAsync(string directory, IReadOnlyList<string> commits, string? by, string? model,
        OrchestratorSettings settings, CancellationToken ct = default) =>
        ReviewAsync(directory, commits, by, model, settings, RunGit, (v, q, d, m, t, c) => VendorAsk.AskAsync(v, q, d, m, t, c), ct);

    internal static async Task<Result> ReviewAsync(string directory, IReadOnlyList<string> commits, string? by, string? model,
        OrchestratorSettings settings, Func<string, string[], (int Code, string Output)> git, Asker ask, CancellationToken ct)
    {
        if (commits.Count == 0) return new(by ?? "", commits, [], "there are no commits to review");
        var messages = MessagesOf(directory, commits, git);
        by ??= Reviewer(AuthorOf(messages));
        // Oldest first, so a later commit's change to the same lines reads as the correction it is.
        var (code, diff) = git(directory, ["show", "--format=commit %H%n%s%n", .. commits.Reverse()]);
        if (code != 0) return new(by, commits, [], $"git couldn't show the commits: {diff.Trim()}");
        var said = await ask(by, Prompt(messages, diff, settings.ReviewDiffMaxChars), directory, model,
            TimeSpan.FromMinutes(settings.ReviewTimeoutMinutes), ct).ConfigureAwait(false);
        if (!said.Ok) return new(by, commits, [], said.Error);
        return Parse(said.Answer!) is { } findings ? new(by, commits, findings)
            : new(by, commits, [], $"{by}'s answer wasn't the JSON asked for: {Short(said.Answer!)}");
    }

    /// <summary>What the reviewer is told: the commits' messages, their diff, and the JSON to answer with.</summary>
    internal static string Prompt(string messages, string diff, int maxChars)
    {
        var cut = diff.Length > maxChars;
        return "Review the commits below, which another coding agent wrote in this repo. You can read the repo's files for context; change " +
            "nothing. Later commits may already have changed these lines: report only what is still wrong in the files as they are now.\n\n" +
            "Report real defects only: bugs, behaviour the commit message promises and the code doesn't deliver, broken edge cases, races, " +
            "lost or leaked data. Check each against the code before you report it. Skip style, taste, missing tests and praise. No " +
            "findings is a good answer.\n\n" +
            "Answer with one JSON object and nothing else, most important finding first:\n" +
            "{\"findings\":[{\"file\":\"path from the repo's root\",\"line\":123,\"summary\":\"what is wrong, when it happens, and the fix, in one or two sentences\"}]}\n" +
            "\"line\" is null when no one line is at fault; \"findings\" is [] when nothing is wrong." +
            (cut ? $"\n\nThe diff is long; only its first {maxChars:N0} characters are below. Read the rest in the files." : "") +
            $"\n\nThe commit messages:\n{messages.Trim()}\n\nThe diff:\n```diff\n{(cut ? diff[..maxChars] : diff)}\n```\n";
    }

    /// <summary>The findings in <paramref name="answer"/>, whose JSON may sit in a code fence or a sentence; null when it holds no such
    /// JSON, so a reviewer that failed to answer is never read as one that found nothing.</summary>
    internal static IReadOnlyList<Finding>? Parse(string answer)
    {
        var (start, end) = (answer.IndexOf('{'), answer.LastIndexOf('}'));
        if (start < 0 || end < start) return null;
        try
        {
            using var doc = JsonDocument.Parse(answer[start..(end + 1)]);
            if (!doc.RootElement.TryGetProperty("findings", out var list) || list.ValueKind != JsonValueKind.Array) return null;
            var findings = new List<Finding>();
            foreach (var f in list.EnumerateArray())
            {
                if (f.ValueKind != JsonValueKind.Object || Text(f, "summary") is not { } summary) return null;
                int? line = f.TryGetProperty("line", out var l) && l.ValueKind == JsonValueKind.Number && l.TryGetInt32(out var n) && n > 0 ? n : null;
                findings.Add(new(Text(f, "file") ?? "(no file named)", line, summary));
            }
            return findings;
        }
        catch (JsonException) { return null; }
    }

    private static string? Text(JsonElement f, string name) =>
        f.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && OneLine(v.GetString()!) is { Length: > 0 } text ? text : null;

    private static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Short(string text) => OneLine(text) is { Length: > 300 } long_ ? long_[..297] + "..." : OneLine(text);

    private static (int Code, string Output) RunGit(string directory, string[] args) => Dispatcher.Git(directory, args);

    [GeneratedRegex(@"\(([A-Za-z][A-Za-z0-9.]*-T\d+)\)$")]
    private static partial Regex SubjectTicket();

    [GeneratedRegex(@"^\s*Co-Authored-By:.*$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex CoAuthor();
}
