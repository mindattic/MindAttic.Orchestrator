using System.Diagnostics;
using System.Globalization;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Scheduling;

/// <summary>
/// One Opus review of a Sonnet ticket's diff before it lands (M.ORCH-T563): when the diff changes more than
/// <see cref="OrchestratorSettings.ReviewDiffLines"/> lines, or touches a file in <see cref="OrchestratorSettings.RiskyFiles"/>
/// (the gates, pacing, git landing). The reviewer gets the diff and the ticket's summary only, with no tools, so it never
/// re-reads the repo; it's a headless <c>claude -p</c> on <see cref="ModelChoice.OpusId"/> whose prompt names the ticket, so its
/// cost is the ticket's. <c>orchestrator review</c> runs it from the ticket's repo checkout, as the Sonnet subagent's prompt says to,
/// on the commits that name the ticket (M.ORCH-T1122: other agents' commits share that checkout).
/// </summary>
public static class DiffReview
{
    /// <summary>One file of <c>git diff --numstat</c>: lines added and removed (0 and 0 for a binary file).</summary>
    public sealed record FileChange(string Path, int Added, int Removed);

    /// <summary>Whether the diff gets its review, the lines it changes, the risky files it touches, and why, in a few words.</summary>
    public sealed record Verdict(bool Review, int Lines, IReadOnlyList<string> Risky, string Why);

    /// <summary><c>git diff --numstat</c>'s lines as file changes.</summary>
    public static IReadOnlyList<FileChange> ParseNumstat(string text) =>
        [.. text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split('\t', 3))
            .Where(p => p.Length == 3 && p[2].Length > 0)
            .Select(p => new FileChange(p[2], Count(p[0]), Count(p[1])))];

    private static int Count(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    /// <summary>Whether <paramref name="path"/> (as git prints it, a rename's either side) is one of <paramref name="patterns"/>.</summary>
    public static bool IsRisky(string path, IEnumerable<string> patterns)
    {
        // A rename prints as "old => new" or "dir/{old => new}/file": either side counts.
        var sides = path.Contains(" => ") ? Sides(path) : [path];
        return patterns.Where(p => !string.IsNullOrWhiteSpace(p)).Any(p => sides.Any(s =>
            System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(p.Trim().Replace('\\', '/'), s.Replace('\\', '/'), ignoreCase: true)));
    }

    private static string[] Sides(string path)
    {
        var open = path.IndexOf('{');
        var close = path.IndexOf('}');
        if (open >= 0 && close > open)
        {
            var (head, tail) = (path[..open], path[(close + 1)..]);
            var parts = path[(open + 1)..close].Split(" => ");
            return [.. parts.Select(p => (head + p + tail).Replace("//", "/"))];
        }
        return path.Split(" => ");
    }

    /// <summary>Whether a ticket worked on <paramref name="model"/> whose diff is <paramref name="changes"/> gets its review.</summary>
    public static Verdict Judge(IReadOnlyList<FileChange> changes, OrchestratorSettings settings, string model)
    {
        var lines = changes.Sum(c => c.Added + c.Removed);
        if (model != ModelChoice.Sonnet) return new(false, lines, [], $"an {Capital(model)} ticket: only Sonnet tickets are reviewed");
        var risky = changes.Where(c => IsRisky(c.Path, settings.RiskyFiles)).Select(c => c.Path).ToList();
        var limit = settings.ReviewDiffLines;
        var big = limit >= 0 && lines > limit;
        if (risky.Count > 0)
            return new(true, lines, risky, $"it touches risky files ({string.Join(", ", risky.Take(5))}{(risky.Count > 5 ? ", ..." : "")})" +
                (big ? $" and changes {lines} lines, over the {limit}-line limit" : ""));
        if (big) return new(true, lines, risky, $"it changes {lines} lines, over the {limit}-line limit");
        return new(false, lines, risky, limit >= 0
            ? $"it changes {lines} lines, within the {limit}-line limit, and no risky files"
            : "no risky files (no line limit set)");
    }

    private static string Capital(string model) => model.Length == 0 ? model : char.ToUpperInvariant(model[0]) + model[1..];

    /// <summary>The words in <see cref="Prompt"/> that tell a review's transcript from a dispatch's: it is never the ticket's
    /// worker (M.ORCH-T5587).</summary>
    public const string PromptOpening = "review, once, the diff a Sonnet subagent made for it";

    /// <summary>What the reviewer is told: the ticket, and the diff alone. It opens as every dispatch does, so the session's cost
    /// is charged to the ticket (<see cref="Activity.TicketAttribution"/>).</summary>
    public static string Prompt(string ticketId, string type, string summary, string diff, OrchestratorSettings? settings = null)
    {
        var maxChars = (settings ?? new OrchestratorSettings()).ReviewDiffMaxChars;
        var cut = diff.Length > maxChars;
        return $"Work on ticket {ticketId} ({type}): {PromptOpening}, before it lands. " +
            $"The ticket: {summary}\n\n" +
            "You have only this diff and no tools: don't ask for files or try to read the repo; judge what's here. Report only what must " +
            "change before it lands: bugs, wrong or missing behaviour the ticket asks for, broken edge cases, and anything risky in the " +
            "gates, pacing or git landing. For each, give the file, the line or hunk, what's wrong and the fix, most important first. " +
            "Skip style and taste. If nothing must change, answer with the single word LGTM." +
            (cut ? $"\n\nThe diff is long; only its first {maxChars:N0} characters are below, so say what you couldn't see." : "") +
            "\n\n```diff\n" + (cut ? diff[..maxChars] : diff) + "\n```\n";
    }

    /// <summary>The signed-in login with the most room for the review (busy or not: a review is one short call), or null when none
    /// has room or none is signed in. <c>Spent</c> names each login without room and when it frees.</summary>
    internal static (AccountDir? Account, string Spent) PickLogin(DateTime nowUtc, OrchestratorSettings? settings, AccountDirs? dirs = null)
    {
        try
        {
            dirs ??= new AccountDirs();
            var stop = (settings ?? new OrchestratorSettings()).WeeklyStopPercent;
            var signedIn = dirs.SignedIn();
            var chosen = LoginPicker.Choose(signedIn, new HashSet<string>(), a => ReportedUsage.Load(nowUtc, a.UsagePath), nowUtc, stop);
            var spent = new List<string>();
            foreach (var a in signedIn)
            {
                var u = ReportedUsage.Load(nowUtc, a.UsagePath);
                if (LoginPicker.Headroom(u, nowUtc, stop) > 0) continue;
                var week = ReportedUsage.Usable(u?.Week, nowUtc);
                var five = ReportedUsage.Usable(u?.FiveHour, nowUtc);
                var frees = week is not null && week.Percent >= stop ? week.ResetUtc : five?.ResetUtc;
                spent.Add($"{a.Email} is spent" + (frees is { } at ? $" until {at.ToLocalTime():MMM d HH:mm}" : ""));
            }
            return (chosen, string.Join("; ", spent));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return (null, ""); }
    }

    /// <summary>Runs <paramref name="psi"/> on <paramref name="account"/>: its folder, and its kept token when it has a valid one.</summary>
    private static void UseLogin(ProcessStartInfo psi, AccountDir account, DateTime nowUtc)
    {
        psi.Environment[AccountDirs.EnvVar] = account.Directory;
        foreach (var v in LoginTokens.Outranking) psi.Environment.Remove(v);
        psi.Environment.Remove(LoginTokens.EnvVar);
        try
        {
            if (LoginTokens.Default.For(account.Email) is { } t && t.Valid(nowUtc) && LoginTokens.Reveal(t) is { Length: > 0 } token)
                psi.Environment[LoginTokens.EnvVar] = token;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    /// <summary>The headless Opus run:<paramref name="prompt"/> on stdin, no tools, no MCP servers, from
    /// <paramref name="directory"/>. Returns whether it ran, and its answer (or why it couldn't).</summary>
    public static (bool Ok, string Output) RunClaude(string prompt, string directory, OrchestratorSettings? settings = null)
    {
        var timeout = TimeSpan.FromMinutes((settings ?? new OrchestratorSettings()).ReviewTimeoutMinutes);
        var promptPath = Path.Combine(Path.GetTempPath(), $"orchestrator-review-{Environment.ProcessId}-{Guid.NewGuid():N}.txt");
        // In the resource ledger while it exists (M.ORCH-T1677): a crash before the finally leaves a row the sweeper reclaims.
        using var tracked = Activity.LedgerTemp.Track(promptPath);
        try
        {
            File.WriteAllText(promptPath, prompt);
            // cmd's own quoting, as BackgroundAgent runs claude: /s strips the outer pair and keeps the inner ones as written.
            var psi = new ProcessStartInfo("cmd.exe", $"/d /s /c \"{CommandLine(promptPath)}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = directory,
            };
            // Not the /allocate CLI's process: its hooks resolve the review's own claude.exe, so a gate never takes it for that CLI.
            psi.Environment.Remove("MINDATTIC_CLI_PID");
            // The CLI's own login may be the one at its limit (M.ORCH-T3426): run on a login with room, as dispatch picks one.
            var (account, spent) = PickLogin(DateTime.UtcNow, settings);
            if (account is not null) UseLogin(psi, account, DateTime.UtcNow);
            using var p = Process.Start(psi);
            if (p is null) return (false, "couldn't start claude");
            var output = p.StandardOutput.ReadToEndAsync();
            var error = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeout))
            {
                try { p.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or AggregateException) { }
                return (false, $"the review ran past {timeout.TotalMinutes:0} minutes and was stopped");
            }
            // Bughunt, M.ORCH-T1538: this used to ignore WaitAll's own return value, so a pipe read still incomplete after
            // 10s (a lingering grandchild keeping stdout/stderr open, the same race Dispatcher.Git's own elapsed-time math
            // guards against) read as "" the same as a read that genuinely completed empty - a review that actually
            // finished (ExitCode 0) was then reported as a failure with no reason, rather than the real situation.
            if (!Task.WaitAll([output, error], TimeSpan.FromSeconds(10)))
                return (false, $"claude exited {p.ExitCode}, but its output hadn't finished arriving 10s later");
            var said = output.IsCompletedSuccessfully ? output.Result.Trim() : "";
            if (p.ExitCode == 0 && said.Length > 0) return (true, said);
            var why = said.Length > 0 ? said : error.IsCompletedSuccessfully ? error.Result.Trim() : "";
            var ranOn = account is null ? "this CLI's own login" : account.Email;
            if (why.Contains("limit", StringComparison.OrdinalIgnoreCase))
                why += $" (it ran on {ranOn}; {(spent.Length > 0 ? spent : "no other login with room was found")})";
            return (false, $"claude exited {p.ExitCode}: {why}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return (false, ex.Message);
        }
        finally
        {
            try { File.Delete(promptPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>What <c>orchestrator review</c> says, and whether the diff had its review now.</summary>
    public sealed record Outcome(string Text, bool Reviewed, Verdict? Verdict = null);

    /// <summary>The words a review that finds nothing answers with.</summary>
    public const string Clean = "LGTM";

    /// <summary>
    /// <c>orchestrator review</c>, run from ticket <paramref name="ticketId"/>'s repo checkout (<paramref name="directory"/>): judges
    /// the commits naming it past <c>origin/&lt;main line&gt;</c> (all of them where git can't list those) and, for a Sonnet ticket whose diff needs it, runs its one Opus review and
    /// records that on the ticket's claim, so it isn't run twice. The model is the one the claim recorded, else the one
    /// <see cref="ModelChoice"/> picks for <paramref name="ticket"/>. <paramref name="force"/> reviews any diff, however small and
    /// whatever the model, and even a second time; <paramref name="dryRun"/> only judges.
    /// </summary>
    public static Outcome Review(JsonStore store, OrchestratorSettings settings, string directory, string ticketId, MindAttic.Tickets.Log.Ticket? ticket,
        string? repo, bool force, bool dryRun, DateTime nowUtc,
        Func<string, string[], (int Code, string Output)>? git = null, Func<string, (bool Ok, string Output)>? claude = null,
        Func<string, string>? mainlineOf = null)
    {
        git ??= (dir, args) => Dispatcher.Git(dir, args);
        mainlineOf ??= Dispatcher.Mainline;
        var (topCode, topText) = git(directory, ["rev-parse", "--show-toplevel"]);
        if (topCode != 0) return new($"{directory} isn't in a git checkout: run it from {ticketId}'s repo checkout.", false);
        var top = Path.GetFullPath(topText.Trim());
        claude ??= prompt => RunClaude(prompt, top, settings);

        var claimed = store.LoadAssignments().FirstOrDefault(a => a.TicketId.Equals(ticketId, StringComparison.OrdinalIgnoreCase));
        if (claimed?.ReviewedUtc is { } at && !force)
            return new($"{ticketId} already had its one Opus review ({at.ToLocalTime():MMM d HH:mm}): land it.", false);
        var model = ModelChoice.Parse(claimed?.Model) is { } kept and not ModelChoice.Auto ? kept
            : ticket is not null ? ModelChoice.For(ticket, repo ?? claimed?.Repo ?? "", settings).Model
            : ModelChoice.Sonnet;

        var against = $"origin/{mainlineOf(top)}";
        // In the repo's shared checkout (M.ORCH-T1122) other agents' unpushed commits sit past origin/main too: only the commits
        // naming this ticket are its diff. Where none can be listed (git can't tell), everything past origin/main is, as in a
        // worktree of its own.
        var (logCode, log) = git(top, ["log", "--format=%H", .. Dispatcher.TicketGrep(ticketId), $"{against}..HEAD"]);
        var mine = logCode == 0 ? log.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : null;
        if (mine is { Length: 0 }) return new($"No commits naming {ticketId} past {against} here: commit its work first, then review it.", false);
        string[] Diff(params string[] head) => mine is null ? [.. head, $"{against}...HEAD"] : ["show", "--format=", .. head[1..], .. mine];
        var (statCode, stat) = git(top, Diff("diff", "--numstat"));
        if (statCode != 0) return new($"Couldn't diff {ticketId}'s commits against {against}: {stat.Trim()}", false);
        var verdict = Judge(ParseNumstat(stat), settings, force ? ModelChoice.Sonnet : model);
        if (!verdict.Review) return new($"No Opus review needed for {ticketId}: {verdict.Why}. Land it.", false, verdict);
        if (dryRun) return new($"{ticketId}'s diff gets its one Opus review: {verdict.Why} (not run: --dry-run).", false, verdict);

        var (diffCode, diff) = git(top, Diff("diff"));
        if (diffCode != 0) return new($"Couldn't diff {ticketId}'s commits against {against}: {diff.Trim()}", false, verdict);
        var (ok, said) = claude(Prompt(ticketId, ticket?.Type ?? "fix", ticket?.Summary ?? "(its summary isn't known here)", diff, settings));
        if (!ok) return new($"{ticketId}'s Opus review couldn't run ({said}). Land it without one, and say so when you report.", false, verdict);
        store.UpdateAssignments(all =>
        {
            var i = all.FindIndex(a => a.TicketId.Equals(ticketId, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) all[i] = all[i] with { ReviewedUtc = nowUtc };
        });
        var clean = said.Trim().TrimEnd('.').Equals(Clean, StringComparison.OrdinalIgnoreCase);
        return new($"Opus review of {ticketId}'s diff ({verdict.Why}):\n{said.Trim()}\n\n" + (clean
            ? "Nothing to change: land it."
            : "Fix what's really wrong above, rebuild and commit, then land it. Don't run the review again."), true, verdict);
    }

    /// <summary>The command <see cref="RunClaude"/> runs under <c>cmd /c</c>.</summary>
    internal static string CommandLine(string promptPath) =>
        $"claude --model {ModelChoice.OpusId} --tools \"\" --strict-mcp-config -p < \"{promptPath}\"";
}
