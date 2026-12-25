using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Scheduling;

/// <summary>
/// A dispatched ticket whose session went dark (M.ORCH-T748): the CLI that claimed it (or the Launcher tab it was started in)
/// exited for any reason but a window's reset (closed, crashed, the machine slept), so its subagent died with it, the ticket is
/// still open, and nothing has worked it since (by repo and ticket in the repo's shared checkout, M.ORCH-T1122; by folder in an
/// old worktree of its own). Kept in the store's <see cref="OrphanWatch.StoreName"/> row so
/// <c>orchestrator status</c> and <c>orchestrator queue</c> show it at once, apart from an ordinary open ticket.
/// </summary>
public sealed record OrphanRecord(string TicketId, string Repo, string Directory, DateTime FirstSeenUtc)
{
    /// <summary>Waiting to be redispatched (<see cref="Why"/> says on what).</summary>
    public const string Orphaned = "orphaned";

    /// <summary>Its dead claim was dropped so the /allocate CLI on its repo claims it again with <c>orchestrator next --claim</c>.</summary>
    public const string HandedBack = "handed back";

    /// <summary>Started again in a new Launcher tab in its repo's checkout.</summary>
    public const string Reopened = "reopened";

    /// <summary>Not redispatched again: it died once per redispatch allowed, or its work can't be carried forward by itself.</summary>
    public const string NeedsYou = "needs you";

    /// <summary>Where it stands: <see cref="Orphaned"/>, <see cref="HandedBack"/>, <see cref="Reopened"/> or <see cref="NeedsYou"/>.</summary>
    public string State { get; init; } = Orphaned;

    /// <summary>How many of its dispatches went dark.</summary>
    public int Deaths { get; init; }

    /// <summary>How many times the daemon redispatched it.</summary>
    public int Redispatches { get; init; }

    /// <summary>The dead assignment last counted (its start), so the same death isn't counted every tick.</summary>
    public DateTime? DeadStartedUtc { get; init; }

    /// <summary>When the daemon last redispatched it (handed back or reopened); null when it never has.</summary>
    public DateTime? RedispatchedUtc { get; init; }

    /// <summary>What it waits on, or what happened to it last.</summary>
    public string? Why { get; init; }

    /// <summary>The CLI (process id) whose exit orphaned it; null for a tab's.</summary>
    public int? Cli { get; init; }

    /// <summary>Its commits not on the main line yet, when it went dark: in the repo's checkout those naming its ticket, in an old
    /// worktree every one on its branch.</summary>
    public int Ahead { get; init; }

    /// <summary>Uncommitted paths in its old worktree when it went dark (at most <see cref="OrphanWatch.MaxPaths"/>); none in the
    /// repo's shared checkout, whose changes can be anyone's.</summary>
    public List<string> Uncommitted { get; init; } = [];

    /// <summary>Still to be acted on: waiting, or given up on (not yet running again).</summary>
    public bool Open => State is Orphaned or NeedsYou;
}

/// <summary>
/// Finds dispatched tickets whose session went dark and redispatches them (M.ORCH-T748), as the daemon resumes a CLI after its
/// window resets (<see cref="LimitWaker"/>) but for a host process that disappeared mid-task. Only through the existing claim
/// and dispatch machinery, never by typing into a session: the dead claim is handed back to the live /allocate CLI on its repo
/// (its next <c>orchestrator next --claim</c> restarts it in the repo's checkout, the prompt carrying the work forward), else a
/// new Launcher tab is opened on it there (<see cref="Dispatcher"/>: a login with room under its cutoffs, never the
/// global login, the API key only when the owner has API billing on). It waits while the window is at its target, allocate is
/// paused, quiet hours run or no login has room; it never redispatches a ticket whose work is left in an old worktree (made
/// before M.ORCH-T1122), which a redispatch in the checkout would leave behind, and after
/// <see cref="OrchestratorSettings.OrphanRedispatches"/> redispatches it stops and says the ticket keeps dying.
/// </summary>
public sealed class OrphanWatch(JsonStore store)
{
    /// <summary>The store row holding the list of <see cref="OrphanRecord"/>s.</summary>
    public const string StoreName = "orphaned-tickets";

    /// <summary>The most uncommitted paths a record keeps and a prompt names.</summary>
    internal const int MaxPaths = OrchestratorSettings.DefaultOrphanWatchMaxPaths;

    /// <summary>Whether a CLI process still runs, Claude's or Codex's (M.ORCH-T5630) (seam).</summary>
    internal Func<int, bool> CliRunning { get; init; } = pid => ContextCycler.IsClaude(pid) || IsCodex(pid);

    private static bool IsCodex(int pid)
    {
        if (pid <= 0) return false;
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return p.ProcessName.Equals("codex", StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>Whether a live CliHost runs a CLI in a folder (seam; M.ORCH-T928): a hosted CLI outlives a dashboard restart, so its
    /// tab vanishing from the dashboard (no Launcher tab seen) never makes its ticket dark. With a ticket (the repo's shared
    /// checkout, M.ORCH-T1122) only a host titled for that ticket counts; null takes any host in the folder (an old worktree).</summary>
    internal Func<string, string?, bool> HostedIn { get; init; } = DefaultHostedIn;

    private static bool DefaultHostedIn(string directory, string? ticketId)
    {
        try
        {
            return Term.TermSessions.Enumerate().Any(t => !t.Exited && IsUnder(t.Cwd, directory) &&
                (ticketId is null || TicketActivity.NamesTicket(t.Title, ticketId)))
                // A ticket running as a chat (M.ORCH-T4861) is hosted while its chat is open, even while a ChatHost restart has its
                // claude.exe down until its next message.
                || Chats.ChatIndexFile.Open().Any(c => IsUnder(c.Cwd, directory) && (ticketId is null || TicketActivity.NamesTicket(c.Title, ticketId)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return false; }
    }

    /// <summary>Where a dark ticket's work stands (seam; directory, repo path, ticket, whether it's an old worktree of its own): its
    /// commits ahead of the main line and its uncommitted paths; null when it can't be read.</summary>
    internal Func<string, string, string, bool, (int Ahead, IReadOnlyList<string> Dirty)?> Inspect { get; init; } = InspectWork;

    /// <summary>Opens a new tab on a ticket in its repo's checkout with the prompt and on the provider given (seam); null opens none.</summary>
    internal Func<QueueItem, string, string, Dispatcher.Result>? OpenTab { get; init; }

    /// <summary>Whether a ticket is still open right now (seam; <see cref="Allocate.StillOpen"/>).</summary>
    internal Func<string, string, bool> StillOpen { get; init; } = Allocate.StillOpen;

    /// <summary>The main line a repo lands on (seam).</summary>
    internal Func<string, string> MainlineOf { get; init; } = Dispatcher.Mainline;

    /// <param name="Line">For the log.</param>
    /// <param name="Alert">The alert's title and text when it's worth one; null for the log alone.</param>
    public sealed record Event(string Line, bool Warn, (string Title, string Text, bool Urgent)? Alert = null);

    /// <summary>The records kept: tickets that went dark and what became of them.</summary>
    public static List<OrphanRecord> Load(JsonStore store) => store.Load<List<OrphanRecord>>(StoreName);

    /// <summary>Forgets <paramref name="ticketId"/>'s record (<c>orchestrator release</c>): it's yours now.</summary>
    public static bool Forget(JsonStore store, string ticketId)
    {
        var removed = false;
        store.Update<List<OrphanRecord>>(StoreName, all => removed = all.RemoveAll(r => Same(r.TicketId, ticketId)) > 0);
        return removed;
    }

    /// <summary>
    /// The assignments gone dark: a dispatched claim or tab (no background agent) on an open ticket, dispatched at least
    /// <paramref name="quiet"/> ago and not moving between logins, whose owner is gone (the claiming CLI's process, or, with no
    /// CLI recorded, the Launcher tab running it), with nothing working it for <paramref name="quiet"/> and no other live session
    /// on it. In the repo's shared checkout (M.ORCH-T1122) all of that is judged by repo and ticket, never by the folder other
    /// agents work in too (<see cref="TicketActivity"/>); only an old worktree of its own is judged by its folder.
    /// </summary>
    internal static IReadOnlyList<QueueItem> Dark(SchedulePlan plan, Snapshot snapshot, Func<int, bool> cliRunning, TimeSpan quiet, Func<string, string?, bool>? hostedIn = null)
    {
        var dark = new List<QueueItem>();
        foreach (var q in plan.Queue)
        {
            if (q.Assignment is not { Worktree: true, Pilot: null, Log: null } a || q.Moving is not null) continue;
            if (snapshot.TakenUtc - a.StartedUtc < quiet) continue;
            var byFolder = q.RepoPath.Length == 0 || a.InOwnWorktree(q.RepoPath);
            var ownerGone = a.Cli is { } cli ? !cliRunning(cli)
                : !snapshot.Repos.Any(r => r.Hosts.Any(h => TicketActivity.Hosts(h, a, byFolder))) && hostedIn?.Invoke(a.Directory, byFolder ? null : a.TicketId) != true;
            if (!ownerGone) continue;
            // Another live session working it (not the dead CLI's own, whose subagents died with it). A Codex claim with no CLI
            // recorded is a chat's or a tab's: whatever Codex works it now is its own, and alive (M.ORCH-T5630).
            var codexOwn = a.Cli is null && a.Provider == Providers.Codex;
            if (plan.Worked.Any(w => Same(w.TicketId, q.Id) && (codexOwn || a.CliSession is null || w.SessionId != a.CliSession))) continue;
            if (TicketActivity.Active(a, snapshot, at => snapshot.TakenUtc - at < quiet)) continue;
            dark.Add(q);
        }
        return dark;
    }

    /// <summary>
    /// One pass: records each dispatch that went dark (once), alerts on it, and redispatches what may be; drops the records of
    /// tickets that closed. <paramref name="pilots"/> are the live /allocate CLIs and their repos.
    /// </summary>
    /// <param name="orgs">With more than one org (M.ORCH-T758), a dark ticket is handed back only to an /allocate CLI of its own
    /// org (each CLI's login in <paramref name="cliLogins"/>); else it opens in a tab on one of its members' logins.</param>
    public IReadOnlyList<Event> Tick(SchedulePlan plan, Snapshot snapshot, OrchestratorSettings settings,
        IReadOnlyDictionary<int, IReadOnlyList<string>> pilots, DateTime nowUtc, OrgRouting? orgs = null,
        IReadOnlyDictionary<int, string?>? cliLogins = null)
    {
        var events = new List<Event>();
        if (!store.TryLoad<List<OrphanRecord>>(StoreName, out var records)) return events;
        var before = records.ToList();
        var open = snapshot.Repos.SelectMany(r => r.OpenTickets).Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in records.Where(r => !open.Contains(r.TicketId) && !snapshot.UnknownRepos.Contains(r.Repo)).ToList())
        {
            records.Remove(gone);
            events.Add(new Event($"orphaned: {gone.TicketId} is closed now" + (gone.Redispatches > 0 ? $" (redispatched {Times(gone.Redispatches)})" : ""), false));
        }

        var quiet = TimeSpan.FromMinutes(Math.Clamp(settings.OrphanQuietMinutes, 1, 24 * 60));
        foreach (var q in Dark(plan, snapshot, CliRunning, quiet, HostedIn))
        {
            var a = q.Assignment!;
            var i = records.FindIndex(r => Same(r.TicketId, q.Id));
            var rec = i >= 0 ? records[i] : new OrphanRecord(q.Id, q.Repo, a.Directory, nowUtc);
            if (rec.DeadStartedUtc != a.StartedUtc)
            {
                // A new death: its work read as it was left, so the next agent is told what's there.
                var state = Inspect(a.Directory, q.RepoPath, q.Id, a.InOwnWorktree(q.RepoPath));
                rec = rec with
                {
                    Directory = a.Directory, Deaths = rec.Deaths + 1, DeadStartedUtc = a.StartedUtc, Cli = a.Cli,
                    State = rec.State == OrphanRecord.NeedsYou ? OrphanRecord.NeedsYou : OrphanRecord.Orphaned, Why = null,
                    Ahead = state?.Ahead ?? 0, Uncommitted = [.. (state?.Dirty ?? []).Take(SchedulingTunables.OrphanWatchMaxPaths)],
                };
                var owner = a.Cli is { } c ? $"the CLI that claimed it (pid {c}) is gone" : "the tab it was started in is gone";
                var text = $"{q.Id} in {q.Repo}: {owner} and nothing has worked it ({a.Directory}) for {quiet.TotalMinutes:0}+ min; the ticket is still open" +
                    (rec.Deaths > 1 ? $" (it went dark {Times(rec.Deaths)})" : "");
                events.Add(new Event($"orphaned: {text}", true, ("Orphaned ticket", text, false)));
            }
            if (rec.State == OrphanRecord.Orphaned)
                rec = Redispatch(q, ProviderChoice.For(q, snapshot, settings, orgs ?? OrgRouting.Single), rec, plan, settings, orgs is { Active: true } ? AllocateWaker.OfOrg(pilots, orgs, cliLogins, q) : pilots, nowUtc, events);
            if (i >= 0) records[i] = rec; else records.Add(rec);
        }

        if (!records.SequenceEqual(before))
            // Only this tick's changes, onto the row as it is now, so a record forgotten meanwhile stays gone (M.ORCH-T2299).
            try
            {
                var changed = records.Where(r => !before.Contains(r)).ToList();
                var closed = before.Where(b => !records.Any(r => Same(r.TicketId, b.TicketId))).Select(b => b.TicketId).ToList();
                store.Update<List<OrphanRecord>>(StoreName, all =>
                {
                    all.RemoveAll(r => closed.Any(c => Same(r.TicketId, c)));
                    foreach (var rec in changed)
                    {
                        var j = all.FindIndex(r => Same(r.TicketId, rec.TicketId));
                        if (j >= 0) all[j] = rec;
                        else if (!before.Any(b => Same(b.TicketId, rec.TicketId))) all.Add(rec);
                    }
                });
            }
            catch (IOException ex) { events.Add(new Event($"orphaned: couldn't save what went dark: {ex.Message}", true)); }
        return events;
    }

    /// <summary>Redispatches <paramref name="q"/> when it may go now, else says what it waits on (once per reason).</summary>
    /// <param name="provider">What it starts on (<see cref="ProviderChoice"/>, M.ORCH-T5632): another than Claude only while every Claude
    /// login is at its cutoff, so neither Claude's stop nor an /allocate CLI, stopped too, holds it.</param>
    private OrphanRecord Redispatch(QueueItem q, string provider, OrphanRecord rec, SchedulePlan plan, OrchestratorSettings settings,
        IReadOnlyDictionary<int, IReadOnlyList<string>> pilots, DateTime nowUtc, List<Event> events)
    {
        OrphanRecord Wait(string why)
        {
            if (rec.Why != why) events.Add(new Event($"orphaned: {q.Id} waits: {why}", false));
            return rec with { Why = why };
        }
        OrphanRecord GiveUp(string why)
        {
            var text = $"{q.Id} in {q.Repo}: {why}";
            events.Add(new Event($"orphaned: {text}", true, ("Needs you", text, true)));
            return rec with { State = OrphanRecord.NeedsYou, Why = why };
        }

        var max = Math.Max(0, settings.OrphanRedispatches);
        if (max == 0) return Wait("redispatching orphaned tickets is off (settings --orphan-redispatches); start it again yourself");
        if (rec.Redispatches >= max)
            return GiveUp($"it went dark {Times(rec.Deaths)} and was redispatched {Times(rec.Redispatches)}, so it isn't redispatched again; its work is in {rec.Directory} (orchestrator release {q.Id} hands it back to you)");
        // Its work is carried forward only where a new claim or tab opens: the repo's own checkout, on main (M.ORCH-T1122). Work
        // left in an old worktree of its own would stay behind there, so that one is yours.
        var tree = q.RepoPath;
        if (!SamePath(rec.Directory, tree) && (rec.Ahead > 0 || rec.Uncommitted.Count > 0))
            return GiveUp($"its work is in {rec.Directory}, not {tree} where a redispatch would start, so it isn't redispatched (that would leave the work behind)");
        if (!settings.Allocate) return Wait("allocate is paused");
        if (QuietHours.Active(settings.QuietHours, nowUtc.ToLocalTime()) is { } quietHours) return Wait($"quiet hours ({quietHours})");
        if (plan.Stopped && provider == Providers.Claude) return Wait(plan.Pace?.StopKind is not null ? $"{plan.Pace.StopWhy}; it's redispatched once that's lifted" : $"the {plan.Pace?.Governing ?? "5-hour"} window is at its target; it's redispatched after the reset");
        if (!StillOpen(q.RepoPath, q.Id)) return rec;

        var cli = provider != Providers.Claude ? null : pilots.Where(p => Allocate.Named(p.Value, q.Repo)).Select(p => (int?)p.Key).Order().FirstOrDefault();
        if (cli is { } pilot)
        {
            // Handed back: the dead claim goes, so the /allocate CLI's next `orchestrator next --claim` claims it again in the repo's
            // checkout (nothing is typed into it; keep-going and AllocateWaker send it on as they do any workable ticket).
            var dead = q.Assignment!;
            store.UpdateAssignments(all => all.RemoveAll(x => Same(x.TicketId, q.Id) && x.StartedUtc == dead.StartedUtc && x.Cli == dead.Cli));
            // Nobody works it until that claim (M.ORCH-T766), which records its new owner; a tab opened below records its own.
            Tickets.TicketWorking.Clear(Path.GetDirectoryName(q.RepoPath), q.Id);
            events.Add(new Event($"orphaned: handed {q.Id} back to the /allocate CLI {pilot} on {q.Repo}: its next orchestrator next --claim restarts it in {tree}, carrying its work forward", false));
            return rec with { State = OrphanRecord.HandedBack, Redispatches = rec.Redispatches + 1, RedispatchedUtc = nowUtc, Why = $"handed back to the /allocate CLI {pilot}" };
        }
        if (OpenTab is not { } open) return Wait("no /allocate CLI works its repo, and this process can't open a tab");
        // M.ORCH-T1633: on its own work branch on the remote host with branch builds on; else in the checkout on main, as ever.
        var prompt = CarryForward(rec) + Allocate.PromptFor(q, tree, MainlineOf(q.RepoPath),
            branch: Allocate.BranchWorkFor(settings, Setup.MachineTopology.Current, store, q));
        var result = open(q, prompt, provider);
        if (!result.Ok) return Wait(result.Message);
        events.Add(new Event($"orphaned: started {q.Id} again in a new tab: {result.Message}", false, ("Redispatched", $"{q.Id} in {q.Repo} went dark; started again in a new tab in its checkout.", false)));
        return rec with { State = OrphanRecord.Reopened, Redispatches = rec.Redispatches + 1, RedispatchedUtc = nowUtc, Why = "started again in a new tab" };
    }

    /// <summary>What the next agent on an orphaned ticket is told before its ticket prompt: one line, no double quote.</summary>
    public static string CarryForward(OrphanRecord rec)
    {
        var work = new List<string>();
        if (rec.Ahead > 0) work.Add($"{rec.Ahead} commit{(rec.Ahead == 1 ? "" : "s")} not on the main line yet");
        if (rec.Uncommitted.Count > 0) work.Add("uncommitted changes in " + string.Join(", ", rec.Uncommitted.Select(p => p.Replace("\"", ""))));
        // Counted once it's redispatched: before that (a tab's prompt is written first) this is the next one.
        var attempt = rec.State == OrphanRecord.Orphaned ? rec.Redispatches + 1 : Math.Max(1, rec.Redispatches);
        return $"A previous agent on {rec.TicketId} died mid-task (its host process exited without closing the ticket; this is redispatch {attempt}). " +
            $"Its work so far is in {rec.Directory}" + (work.Count > 0 ? ": " + string.Join("; ", work) : "") + ". " +
            $"Start by reading git status, git log and git diff there (its commits name {rec.TicketId}) and any notes it left, and carry forward what is this ticket's " +
            "(other agents may share that checkout; their changes are theirs): never discard, reset or stash any of it away. ";
    }

    /// <summary>The line <c>orchestrator status</c> and <c>orchestrator queue</c> show for a record.</summary>
    public static string Describe(OrphanRecord r, DateTime nowUtc) => r.State switch
    {
        OrphanRecord.Orphaned => $"{r.TicketId} in {r.Repo} went dark {Formatting.Ago(r.FirstSeenUtc, nowUtc)} ({r.Directory}); " + (r.Why is { } why ? $"waits: {why}" : "being redispatched"),
        OrphanRecord.NeedsYou => $"{r.TicketId} in {r.Repo} needs you: {r.Why}",
        _ => $"{r.TicketId} in {r.Repo} went dark {Times(r.Deaths)}; {r.Why ?? r.State} {Formatting.Ago(r.RedispatchedUtc, nowUtc)}",
    };

    /// <summary>In an old worktree of its own: every commit on it past the main line and every uncommitted path. In the repo's
    /// shared checkout (M.ORCH-T1122): only the unpushed commits naming its ticket, and no uncommitted paths, which can be any
    /// agent's.</summary>
    private static (int Ahead, IReadOnlyList<string> Dirty)? InspectWork(string directory, string repoPath, string ticketId, bool ownWorktree)
    {
        if (!System.IO.Directory.Exists(directory)) return null;
        var mainline = Dispatcher.Mainline(repoPath);
        if (!ownWorktree)
        {
            var (code, mine) = Dispatcher.Git(directory, ["rev-list", "--count", .. Dispatcher.TicketGrep(ticketId), $"origin/{mainline}..HEAD"]);
            return code == 0 && int.TryParse(mine.Trim(), out var own) ? (own, []) : null;
        }
        var (statusCode, status) = Dispatcher.Git(directory, "status", "--porcelain");
        if (statusCode != 0) return null;
        var dirty = status.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Length > 3 ? l[3..].Trim().Trim('"') : l).ToList();
        var (aheadCode, ahead) = Dispatcher.Git(directory, "rev-list", "--count", $"origin/{mainline}..HEAD");
        return (aheadCode == 0 && int.TryParse(ahead.Trim(), out var n) ? n : 0, dirty);
    }

    private static string Times(int n) => n == 1 ? "once" : n == 2 ? "twice" : $"{n} times";

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    private static bool IsUnder(string? path, string directory)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(directory)) return false;
        var p = Path.TrimEndingDirectorySeparator(path.Replace('/', '\\'));
        var d = Path.TrimEndingDirectorySeparator(directory.Replace('/', '\\'));
        return p.Equals(d, StringComparison.OrdinalIgnoreCase) || p.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase);
    }
}
