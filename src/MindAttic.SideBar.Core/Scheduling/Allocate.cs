using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Setup;

namespace MindAttic.SideBar.Scheduling;

/// <summary>
/// The daemon's side of allocate. <c>/allocate</c> runs inside the CLI it's typed into, as that CLI's subagents
/// (<c>orchestrator next --claim</c>); here the lease holder (<see cref="DispatchLease"/>) reaps headless background
/// agents started before that (M.ORCH-T164), giving back a ticket one left unclosed, sweeps the old worktrees of landed
/// tickets (none is made since M.ORCH-T1122: every ticket is worked in its repo's own checkout on main), and works out why allocate would wait (switched off, quiet hours, machine health, the pace). The
/// starting half of <see cref="Tick"/> runs only when <see cref="Order"/> names repos, which nothing in production does.
/// </summary>
public sealed class Allocate(JsonStore store, ContextCycler sessions, DispatchLease? lease = null)
{
    internal Func<string, string, string, int?> Start { get; init; } = BackgroundAgent.Start;
    internal Func<Assignment, bool> IsRunning { get; init; } = a => a.Pilot is { } p && BackgroundAgent.IsRunning(p, a.PilotStartedUtc);
    internal Func<int, DateTime?> StartTimeOf { get; init; } = BackgroundAgent.StartTimeOf;
    // Ends an agent just started whose ticket was claimed elsewhere meanwhile (M.ORCH-T1968); pid and its start time.
    internal Action<int, DateTime?> StopAgent { get; init; } = (pid, startedUtc) =>
    {
        if (!BackgroundAgent.IsRunning(pid, startedUtc)) return;
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); p.Kill(true); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or AggregateException or System.ComponentModel.Win32Exception) { }
    };
    // The daemon no longer starts headless background agents (M.ORCH-T164): /allocate runs inside the CLI it's typed into, as
    // that CLI's subagents (see Next). Tick still reaps agents started before, lands their work and sweeps old finished worktrees.
    internal Func<IReadOnlyList<string>?> Order { get; init; } = () => null;
    internal Func<int, bool> Alive { get; init; } = ContextCycler.IsClaude;
    internal string LogDirectory { get; init; } = BackgroundAgent.LogDirectory;
    internal Func<string, string> MainlineOf { get; init; } = Dispatcher.Mainline;

    /// <summary>The orgs and the repos' orgs (seam; <see cref="OrgRouting.Load"/>).</summary>
    internal Func<OrgRouting>? Orgs { get; init; }

    /// <summary>Where the shared statusline reads which repos wait on the pace (<see cref="DefaultWaitingPath"/>);
    /// null writes nothing.</summary>
    public string? WaitingPath { get; init; }

    /// <summary><c>~/.claude/allocate-waiting.json</c>: the repos allocate is on for that have no agent working because
    /// the pace can't afford one yet, so each repo's CLI can say so in its statusline (no turn, no tokens).</summary>
    public static string DefaultWaitingPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "allocate-waiting.json");

    /// <summary>What the dashboard's banner and <c>orchestrator clis</c> say while the master switch is off (M.ORCH-T1491):
    /// every CLI's own /allocate stays recorded, but none is handed anything.</summary>
    public const string PausedGlobally = "Allocation paused globally - orchestrator settings --allocate true resumes";

    private readonly Dictionary<string, string> told = [];

    /// <summary>Stories whose agent ended without closing them: not retried (it would likely fail the same way) until
    /// you look, or the orchestrator restarts.</summary>
    private readonly HashSet<string> parked = new(StringComparer.Ordinal);

    /// <summary>Another orchestrator process (usually the logon daemon) is starting the agents.</summary>
    public bool HeldElsewhere { get; private set; }

    /// <summary>Why no new agent starts right now (switched off, quiet hours, the pace), if that's so.</summary>
    public string? Paused { get; private set; }

    /// <summary>Set by the daemon while the machine is short of handles or memory (<see cref="Activity.MachineHealth"/>). It holds only this
    /// class's own starting in <see cref="Tick"/>, which runs only when <see cref="Order"/> names repos; <c>orchestrator next</c>
    /// never reads it.</summary>
    public string? HealthHold { get; set; }

    /// <summary>Whether <c>/allocate</c> is on (until <c>/allocate off</c>).</summary>
    public bool On { get; private set; }

    /// <summary>The repos the last <see cref="Tick"/> found <c>/allocate</c> on for, less those in <see cref="LeftAlone"/>, sorted by name; empty when it's off.</summary>
    public IReadOnlyList<string> Repos { get; private set; } = [];

    /// <summary>Repos it would work but is leaving alone, and why (worked by hand, or set to be skipped).</summary>
    public IReadOnlyDictionary<string, string> LeftAlone { get; private set; } = new Dictionary<string, string>();

    /// <summary>The stored assignments whose background agent (with a log and a pilot CLI) is still running, as of the last <see cref="Tick"/>.</summary>
    public IReadOnlyList<Assignment> Working { get; private set; } = [];

    /// <summary>Whether <paramref name="pid"/> (a Claude CLI) runs inside one of the background agents.</summary>
    public bool IsAgent(int pid) => Working.Any(a => a.Pilot is { } p && (p == pid || ProcessTree.IsAncestor(p, pid)));

    /// <summary>Reaps finished agents and starts new ones; returns what happened, and once each, why a repo waits.
    /// <paramref name="dryRun"/> only says what it would start.</summary>
    public IReadOnlyList<string> Tick(SchedulePlan plan, Snapshot snapshot, OrchestratorSettings settings, DateTime nowUtc, bool dryRun = false)
    {
        var said = new List<string>();
        void Tell(string key, string why) { if (told.GetValueOrDefault(key) != why) said.Add(why); told[key] = why; }

        var order = Order();
        On = order is not null;
        // Reaping and the hourly sweep (git fetch, merge, worktree remove) are the lease holder's whatever /allocate's state:
        // with the order unset (CLIs run allocate now) the dashboard used to run them too, on its UI thread, beside the daemon.
        HeldElsewhere = lease is not null && !lease.TryAcquire();
        if (!dryRun && !HeldElsewhere)
        {
            Reap(plan, snapshot, said);
            if (nowUtc - sweptUtc >= SweepEvery)
            {
                sweptUtc = nowUtc;
                Sweep(snapshot, settings, said, nowUtc);
            }
        }
        Working = [.. store.LoadAssignments().Where(a => a.Log is not null && a.Pilot is not null && IsRunning(a))];

        // Repos with an open Claude CLI (agents' own sessions aside), or the ones named.
        // "/allocate all" (order "*"): every repo in the workspace with an open story, CLI open or not.
        var everyRepo = order?.Any(IsAll) == true;
        var repos = order is null ? []
            : everyRepo ? snapshot.Repos.Where(r => r.Path.Length > 0 && !r.Name.StartsWith('(') && r.OpenTickets.Count > 0).ToList()
            // Only the repos /allocate was turned on for (each CLI adds its own), never every repo that has a CLI open.
            : snapshot.Repos.Where(r => r.Path.Length > 0 && Named(order, r.Name)).ToList();
        // Repos you've told it to skip, and ones whose own CLI you're working in by hand, get no new agents.
        var byHand = ByHand(nowUtc, snapshot, TimeSpan.FromMinutes(Math.Max(0, settings.AllocateHandMinutes)));
        var alone = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in repos.ToList())
        {
            var why = settings.AllocateSkip.Contains(r.Name, StringComparer.OrdinalIgnoreCase) ? "you set it to be skipped (settings --allocate-skip)"
                : byHand.Contains(r.Name) ? "its CLI is being worked by hand" : null;
            if (why is null) continue;
            repos.Remove(r);
            alone[r.Name] = why;
            Tell(r.Name, $"allocate: leaving {r.Name} alone: {why}");
        }
        LeftAlone = alone;
        Repos =[.. repos.Select(r => r.Name).Order(StringComparer.OrdinalIgnoreCase)];
        if (order is { Count: > 0 } && !everyRepo && order.Where(n => !snapshot.Repos.Any(r => Named([n], r.Name))).ToList() is { Count: > 0 } unknown)
            Tell("unknown", $"allocate: no repo named {string.Join(", ", unknown)} in the workspace");

        Paused = !settings.Allocate ? "allocate is switched off"
            : HealthHold is { } sick ? $"machine health: {sick}"
            : QuietHours.Active(settings.QuietHours, nowUtc.ToLocalTime()) is { } quiet ? $"quiet hours ({quiet})"
            : PaceHold(plan, snapshot);
        if (repos.Count == 0 || Paused is not null || HeldElsewhere) return Done(Paused is not null && Paused == PaceHold(plan, snapshot));

        // Every agent works in its repo's own checkout on main (M.ORCH-T1122), touching only its ticket's files, so a repo
        // runs as many stories at once as its session limit and the pace allow.
        var running = Working.Count;
        var room = plan.Pace?.RoomTokens;
        // How many more the pace pays for, worked out fresh every tick. An agent started in the last control
        // window isn't in the measured draw yet, so it's counted as drawing already; unpaced, the session setting decides.
        var fresh = Working.Count(a => nowUtc - a.StartedUtc < BudgetCalculator.ControlWindow);
        var more = plan.Pace is { } pace ? pace.SpareSessions - fresh : settings.MaxConcurrentSessions - running;
        var byName = repos.ToDictionary(r => r.Name, StringComparer.OrdinalIgnoreCase);
        var inRepo = repos.ToDictionary(r => r.Name, r => Working.Count(a => Same(a.Repo, r.Name)), StringComparer.OrdinalIgnoreCase);
        var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paceBound = false;
        // A background agent runs on the global login (the daemon's own), so with more than one org it's started only on that
        // login's org's tickets (M.ORCH-T758, as orchestrator next --claim hands a CLI only its login's org's).
        var orgs = Orgs?.Invoke() ?? OrgRouting.Load(store, settings, snapshot.GlobalEmail);
        // The whole queue in its order (manual priority, then newest first, prerequisites first: M.ORCH-T863), not repo by repo: filling the first repo
        // alphabetically before looking at the next left a +70 story waiting behind five unprioritized ones (found live).
        foreach (var next in plan.Queue)
        {
            if (!byName.TryGetValue(next.Repo, out var repo) || failed.Contains(repo.Name)) continue;
            // A ticket assigned to a user (M.ORCH-T668) goes only to a CLI on their login, never to a background agent.
            if (next.IsAssigned || next.IsPinned || next.BlockedBy.Count > 0 || parked.Contains(next.Id) || !next.MayWork ||
                (room is { } left && next.Estimate is { } e && e.Fresh > left)) continue;
            if (!orgs.MayTake(next, null))
            {
                Tell("org " + next.Repo, $"allocate: {next.Repo}'s tickets are {orgs.NameOf(orgs.OrgOf(next))}'s and go only to its members' logins, not a background agent on the global login");
                continue;
            }
            if (more <= 0)
            {
                Tell("cap", $"allocate: {running} agent{(running == 1 ? "" : "s")} working; the pace has no room for another right now");
                paceBound = true;
                break;
            }
            // Each agent touches only its own ticket's files, so a repo is only capped if you've capped it yourself.
            if (inRepo[repo.Name] >= OrchestratorSettings.ForRepo(settings.RepoMaxSessions, repo.Name, int.MaxValue))
            {
                Tell(repo.Name, $"allocate: {repo.Name} has {inRepo[repo.Name]} agents working, the cap you set for it (settings --repo-sessions)");
                continue;
            }
            if (dryRun)
            {
                said.Add($"allocate would start a background agent on {next.Id} in {repo.Name}: {next.Ticket.Summary}");
                running++;
                more--;
                inRepo[repo.Name]++;
                continue;
            }

            // In the repo's own checkout, on main: no worktree, no branch (M.ORCH-T1122).
            var tree = repo.Path;
            var log = Path.Combine(LogDirectory, $"{next.Id}-{nowUtc.ToLocalTime():yyyyMMdd-HHmm}.log");
            // The plan may be seconds old: a CLI's `next --claim` may have taken the ticket since (as Dispatcher guards,
            // M.ORCH-T1968). Only the assignment the plan saw may be replaced.
            bool ClaimedElsewhere(IEnumerable<Assignment> all) => all.Any(a => a.TicketId == next.Id && a != next.Assignment);
            if (ClaimedElsewhere(store.LoadAssignments())) continue;
            if (Start(tree, PromptFor(next, tree, MainlineOf(repo.Path), branch: BranchWorkFor(settings, MachineTopology.Current, store, next)), log) is not { } pid)
            {
                Tell(repo.Name, $"allocate: couldn't start an agent in {repo.Name}");
                failed.Add(repo.Name);
                continue;
            }
            var started = new Assignment(next.Id, next.Repo, tree, Providers.Claude, nowUtc, true) { Pilot = pid, PilotStartedUtc = StartTimeOf(pid), Log = log };
            var raced = false;
            store.UpdateAssignments(all =>
            {
                if (ClaimedElsewhere(all)) { raced = true; return; }
                all.RemoveAll(a => a.TicketId == next.Id);
                all.Add(started);
            });
            if (raced)
            {
                // Lost the race after starting: the other claim stands, so the agent just started is ended (M.ORCH-T1968).
                StopAgent(pid, started.PilotStartedUtc);
                continue;
            }
            running++;
            more--;
            inRepo[repo.Name]++;
            told.Remove(repo.Name);
            said.Add($"allocate: started {next.Id} in {repo.Name} in the background: {next.Ticket.Summary} (log {log})");
        }
        if (!paceBound)
            foreach (var repo in repos.Where(r => inRepo[r.Name] == 0 && !failed.Contains(r.Name)))
                Tell(repo.Name, plan.Queue.Any(q => Same(q.Repo, repo.Name) && !q.IsAssigned && q.MayWork) // a stale unapproved one waits for approval (M.ORCH-T401)
                    ? $"allocate: {repo.Name}'s open stories are blocked, parked or too big for what's left before the reset"
                    : plan.AwaitingApproval.Count(q => Same(q.Repo, repo.Name)) is > 0 and var waiting
                        ? $"allocate: {repo.Name}'s {waiting} open stor{(waiting == 1 ? "y waits" : "ies wait")} for your approval (tickets ticket approve)"
                        : $"allocate: {repo.Name} has no open stories left");
        return Done(paceBound);

        IReadOnlyList<string> Done(bool paceBound)
        {
            Working = [.. store.LoadAssignments().Where(a => a.Log is not null && a.Pilot is not null && IsRunning(a))];
            if (!dryRun && !HeldElsewhere)
                SaveWaiting(paceBound ? [.. Repos.Where(r => !Working.Any(a => Same(a.Repo, r)))] : [], nowUtc);
            return said;
        }
    }

    /// <summary>Saves the repos waiting on the pace, and those left alone and why, for the statusline; best effort, it's only a hint.</summary>
    private void SaveWaiting(IReadOnlyList<string> repos, DateTime nowUtc)
    {
        if (WaitingPath is null) return;
        try
        {
            var json = System.Text.Json.JsonSerializer.Serialize(new { repos, left_alone = LeftAlone, at = nowUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture) });
            var tmp = $"{WaitingPath}.{Environment.ProcessId}.tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, WaitingPath, overwrite: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// The story's prompt for an agent (M.ORCH-T1122): it works in the repo's own checkout on main, which other agents on the
    /// same repo share, never a worktree or branch of its own. It starts like <see cref="Scheduler.PromptFor"/> (so its
    /// session is tied to the ticket), stages only its own files, lands on main itself, then closes the ticket in the ticket
    /// database.
    /// </summary>
    internal static string PromptFor(QueueItem item, string checkout, string mainline = "main", ModelChoice.Choice? model = null, BranchWork? branch = null,
        string? scratch = null) =>
        // M.ORCH-T1633: on the remote host with branch builds on, the ticket is worked on its own work branch instead; everywhere
        // else (the setting off, or any machine but the host) the prompt below is unchanged, byte for byte.
        branch is not null ? PromptOnBranch(item, checkout, mainline, model, branch, scratch) :
        $"Work on ticket {item.Id} ({item.Ticket.Type}): {item.Ticket.Summary} " +
        // M.ORCH-T1906 (docs/WORK_UNITS.md): a task names its budget; an unplanned leaf gets a cheap plan pass first. Unknown
        // (null, a hand-built item) adds nothing, so the pinned prompt stays byte for byte (BranchWorkTests).
        WorkUnitSentence(item) +
        $"Work in {item.Repo}'s own checkout ({checkout}) on {mainline}, never a separate branch or worktree: run every command from that folder (cd there first). " +
        $"Other agents may be working {item.Repo} in this same checkout at the same time, so touch only the files this ticket needs and leave every change " +
        "you didn't make as it is (never git add -A or git add ., git stash, git reset, git checkout -- or git clean). " +
        $"If the checkout isn't on {mainline}, don't switch it: say so and stop. " +
        // M.ORCH-T1676: the ticket's own scratch dir (ORCH_SCRATCH), only when the claim made one; without it (null) the prompt is
        // the pinned one, byte for byte (BranchWorkTests).
        (scratch is not null ? Activity.TicketScratch.Sentence(scratch) : "") +
        // Run headless (-p): the run ends with your last turn, so a subagent left running in the background is cut off with it.
        "Run any subagents in the foreground, never in the background. " +
        // M.ORCH-T561: the full suite (often 20+ minutes that spend no tokens) is the daemon's, run on main after the landing
        // (MainlineTests), so the subagent's slot goes to the next ticket as soon as its own work is done.
        // M.ORCH-T896: numbered, so the commit reads as one step of several (it used to end a Sonnet's turn: "not pushed, as instructed"),
        // and build-only (MAT-T59: agents never run tests; the tests run as the /commit gate, which a subagent skips with plain git commit).
        "Do these steps in order: " +
        "1. When the work is done, build it to check it; do not run any tests (not even the ones your change touches), " +
        $"because once you land, the orchestrator runs {item.Repo}'s full suite on {mainline} itself and files a fix ticket for any test that fails, so don't wait for a full run. " +
        // M.ORCH-T1149: the checkout is shared, so its index may already hold another agent's staged files; a bare git commit
        // took all of them (13df3ae7). Naming the paths after -- commits those paths and nothing else, whatever is staged.
        // M.ORCH-T1178: the checkout is also shared file-by-file, so another agent's concurrent edit, pull or commit on the
        // same path can overwrite or drop this one's own edit with no conflict shown (observed twice live: a Badge edit
        // silently swept into an unrelated commit, and a test edit vanished with nothing run to explain it). Re-reading each
        // path right before committing can't prevent that race, but it turns a silent loss into a loud one.
        $"2. Right before committing, re-read each file you changed and confirm it still has the edit you made (this checkout is shared, so " +
        "another agent's own concurrent edit, pull, or commit on the same path can overwrite or drop yours with no error shown): if any doesn't " +
        "match, STOP without committing it — don't commit whatever is currently on disk and don't assume your edit is simply gone — and say so " +
        "loudly, naming the path, so it can be re-checked instead of silently lost or bundled into the wrong commit. Otherwise commit this " +
        "ticket's work alone, as one commit, naming every file you changed: git add <path> ... for new files, then plain " +
        "git commit -m \"<subject>\" -- <path> <path> ... (the -- and the paths are required: other agents share this checkout and " +
        "may have files staged, and a commit without paths would take theirs too) " +
        $"(not /commit, whose gate runs the test suite), with {item.Id} at the end of the subject; Never reuse .git/COMMIT_EDITMSG (no git commit -F .git/COMMIT_EDITMSG, -c or --amend off it): this checkout is shared, so it holds whatever message another agent wrote last; pass your own -m, or a message file in ORCH_SCRATCH. no push yet, the steps below do that, so keep going. " +
        // M.ORCH-T563: a Sonnet ticket's big or risky diff gets one Opus review of the diff alone before it lands.
        (model is { IsSonnet: true } ? "3. " + ReviewStep(item.Id) : "") +
        $"{(model is { IsSonnet: true } ? 4 : 3)}. Land it on {item.Repo}'s main line, {mainline}: git fetch origin {mainline}, then orchestrator land-sync (puts origin/{mainline}'s copy of data/orchestrator.sql and .db in place if the sync left them dirty, so they can't block the merge), then git merge --no-edit origin/{mainline} " +
        // M.ORCH-T1482: --autostash stashes EVERY agent's uncommitted work in the shared checkout and, when its reset --hard hit a locked file, left 34 files of others' work reverted.
        "(never git pull --rebase --autostash, git stash or git reset here: they sweep other agents' uncommitted work; a merge leaves it alone and git refuses it safely if incoming changes touch a file someone has dirty, so wait a moment and retry; resolve any conflicts in your own files, then rebuild), " +
        $"then git push origin HEAD:{mainline}. " +
        // Found live (M.ORCH-T178): chained after the push, a rejected push (main moved) still closed the ticket, unlanded, on a pre-rebase hash.
        $"If the push is rejected because {mainline} moved, fetch and merge again (still no stash) and push again. " +
        // M.ORCH-T2874: the T2132 private-index route (GIT_INDEX_FILE + read-tree + commit-tree + update-ref HEAD) moved HEAD without touching the real index or worktree,
        // leaving every file origin changed stale on disk and staged as a revert, and a GIT_INDEX_FILE set in one shell call made bare commits of the real index in the next.
        "Commit only with plain git commit -m \"<subject>\" -- <paths>; never git update-ref or symbolic-ref HEAD, git read-tree, git checkout-index, git commit-tree or GIT_INDEX_FILE in this shared checkout. " +
        "If a file you changed also holds another ticket's uncommitted hunks, wait for that agent to land them or ask; never sweep them into your commit. " +
        "Before every push run git diff --stat <parent> <commit> (the commit's parent against the commit): if it names any path outside this ticket's own files, " +
        "do not push, redo the commit with plain git commit -- <your paths> only; MINDATTIC_SHARED_OK is never a reason to push such a commit. " +
        $"{(model is { IsSonnet: true } ? 5 : 4)}. Only once the push has succeeded, as its own step, " +
        $"mark it finished: tickets ticket close {item.Id} --ref <the commit hash as it landed on {mainline}>. " +
        "You are done only when the push has succeeded and the ticket is closed. " +
        "If you can't finish or land it, leave the ticket open and say why.";

    /// <summary>
    /// The work-unit sentence after the ticket line (M.ORCH-T1906, docs/WORK_UNITS.md): a task is one unit of about the
    /// budget, landed then split if it runs over; an unplanned leaf is sized first and either marked a task and done, or
    /// split into tasks without changing code. Empty when the item doesn't say which it is.
    /// </summary>
    internal static string WorkUnitSentence(QueueItem item)
    {
        if (item.IsTask is not { } isTask) return "";
        var budget = WorkUnits.Size(item.UnitBudget > 0 ? item.UnitBudget : Settings.OrchestratorSettings.DefaultUnitTokenBudget);
        return isTask
            ? $"This is one unit of work sized for about {budget} uncached tokens. If it turns out bigger, land what's complete, " +
              $"file the rest with tickets ticket split {item.Id} --task \"...\", and stop. "
            : $"Plan first, cheaply: read the ticket (tickets ticket show {item.Id}) and only the code needed to size it. " +
              $"If one unit of about {budget} tokens does it, run tickets ticket level {item.Id} task and do it. " +
              $"Otherwise split it with tickets ticket split {item.Id} --task \"...\" --task \"...\" (2-6 concrete tasks, each naming its " +
              "area/files, --sequential when each needs the one before), report the new IDs and stop without changing code; the tasks are dispatched next. ";
    }

    /// <summary>What a Sonnet ticket's prompt says between its commit and its landing (M.ORCH-T563).</summary>
    internal static string ReviewStep(string id) =>
        $"Before landing, run orchestrator review {id} from the checkout: it decides whether this Sonnet ticket's diff needs its one Opus " +
        "review (a big diff, or one touching the gates, pacing or git landing) and, if so, runs it on the diff alone. Fix what the review " +
        "finds that's really wrong, rebuild, and, same as before, re-read each path right before this commit too (the review took time, so another " +
        "agent's concurrent edit to the same path is even more likely here; M.ORCH-T1178) and commit that with plain git commit -m \"<subject>\" " +
        "-- <path> ... (only your paths); don't run the review again. ";

    /// <summary>
    /// Where a ticket is worked when <see cref="WorksOnBranches"/> (M.ORCH-T1633, a M.ORCH-T1501 follow-up): its own
    /// <c>origin/work/&lt;ticket&gt;</c> branch (<see cref="Branch"/>; the one it already has, when an earlier round left one, so it
    /// keeps going on it: <see cref="Exists"/>), checked out in a worktree of its own (<see cref="Worktree"/>), never the repo's
    /// shared checkout, which other agents keep on main. <see cref="Brief"/> is what the last local test run of that branch found,
    /// when it failed and the branch came back to this ticket (<see cref="BranchBuilds.Brief"/>).
    /// </summary>
    public sealed record BranchWork(string Branch, string Worktree, bool Exists = false, string? Brief = null);

    /// <summary>How a ticket's own work worktree starts (<c>WorktreeRoot\&lt;repo&gt;\work-&lt;ticket&gt;</c>): apart from the host's build
    /// (<see cref="BranchBuilds.WorktreeName"/>) and merge (<see cref="BranchMerges.MergeTreeName"/>) worktrees, and never named
    /// as a bare ticket, so the old-worktree sweep leaves it alone.</summary>
    public const string WorkTreeName = "work-";

    /// <summary>Whether <c>/allocate</c> here works each ticket on its own work branch (M.ORCH-T1633): only on the remote host
    /// (<see cref="MachineTopology.IsHost"/>), and only with the Vault's <see cref="OrchestratorSettings.RemoteBranchBuilds"/> on.
    /// The host-only carve-out from main-only: never on the owner's PC (a client), a standalone install, or with the setting off.</summary>
    public static bool WorksOnBranches(OrchestratorSettings settings, MachineTopology topology) =>
        settings.RemoteBranchBuilds && topology.IsHost;

    /// <summary>The ticket's own worktree for its work branch.</summary>
    public static string WorkTreeOf(string worktreeRoot, string repo, string ticketId) =>
        Path.Combine(worktreeRoot, repo, WorkTreeName + ticketId);

    /// <summary>
    /// Where <paramref name="item"/> is worked (M.ORCH-T1633): null (the repo's own checkout on main, as ever) unless
    /// <see cref="WorksOnBranches"/>; else its work branch: the one the host already knows it by (<see cref="BranchBuilds.BranchFor"/>),
    /// or <c>work/&lt;ticket&gt;</c>, with the failure text when that branch's last local test run failed at the head it still stands
    /// at (<see cref="BranchBuilds.ReturnedToWork"/>).
    /// </summary>
    public static BranchWork? BranchWorkFor(OrchestratorSettings settings, MachineTopology topology, JsonStore store, QueueItem item)
    {
        if (!WorksOnBranches(settings, topology)) return null;
        var state = BranchBuilds.Load(store);
        var existing = BranchBuilds.BranchFor(state, item.Repo, item.Id);
        var branch = existing ?? BranchBuilds.Prefix + item.Id;
        var returned = BranchBuilds.ReturnedToWork(state, BranchBuilds.LoadTests(store))
            .FirstOrDefault(r => Same(r.Repo, item.Repo) && string.Equals(r.Branch, branch, StringComparison.Ordinal));
        // M.ORCH-T1661: a head the host couldn't build hands the ticket back too, with the build's errors.
        return new BranchWork(branch, WorkTreeOf(settings.WorktreeRoot, item.Repo, item.Id), existing is not null,
            returned is not null ? BranchBuilds.Brief(returned) : BranchBuilds.BuildBrief(state, item.Repo, branch));
    }

    /// <summary>
    /// The story's prompt on the remote host with branch builds on (M.ORCH-T1633): worked on its own work branch in a worktree of
    /// its own, pushed to <c>origin/work/&lt;ticket&gt;</c> and never to main. The host builds each push, the owner's PC runs the
    /// branch's tests, and the host merges a signed-off head into main itself (M.ORCH-T1501, T1637, T1636); a failed run comes back
    /// to this ticket, whose next round carries on on the same branch (with what failed, <see cref="BranchWork.Brief"/>).
    /// </summary>
    private static string PromptOnBranch(QueueItem item, string checkout, string mainline, ModelChoice.Choice? model, BranchWork b, string? scratch = null)
    {
        var sonnet = model is { IsSonnet: true };
        return
            $"Work on ticket {item.Id} ({item.Ticket.Type}): {item.Ticket.Summary} " +
            WorkUnitSentence(item) +
            (b.Brief is { Length: > 0 } brief ? $"This ticket is back from its branch: {brief.Trim()} " : "") +
            $"This machine is the remote host with branch builds on, so this ticket is worked on its own branch, {b.Branch}, never on {mainline}: " +
            $"the host builds each push to origin/{b.Branch}, the owner's PC runs its tests, and the host merges it into {mainline} itself once they pass. " +
            $"Work in the ticket's own worktree ({b.Worktree}), never in {item.Repo}'s shared checkout ({checkout}), which other agents keep on {mainline}: " +
            "never switch that checkout's branch, and never commit or push there. " +
            (b.Exists ? $"{b.Branch} already has work from an earlier round: carry on from it, on that same branch, not a new one. " : "") +
            $"Set the worktree up first: git -C \"{checkout}\" fetch origin; then, if {b.Worktree} already exists, cd there, git checkout {b.Branch}, " +
            $"and git merge --ff-only origin/{b.Branch} when origin has that branch; otherwise git -C \"{checkout}\" worktree add -B {b.Branch} \"{b.Worktree}\" " +
            $"origin/{b.Branch} when origin has that branch (git -C \"{checkout}\" rev-parse --verify --quiet origin/{b.Branch}), else origin/{mainline}. " +
            "Then run every command from the worktree (cd there first), touching only the files this ticket needs " +
            "(never git stash, git reset --hard or git clean, and never a push to " + mainline + "). " +
            (scratch is not null ? Activity.TicketScratch.Sentence(scratch) : "") + // M.ORCH-T1676
            "Run any subagents in the foreground, never in the background. " +
            "Do these steps in order: " +
            "1. When the work is done, build it to check it; do not run any tests (not even the ones your change touches), " +
            $"because the owner's PC runs {item.Repo}'s suite on this branch's head once the host has built it clean, and a failure comes back to this ticket. " +
            $"2. Commit this ticket's work on {b.Branch}, naming every file you changed: git add <path> ... for new files, then plain " +
            "git commit -m \"<subject>\" -- <path> <path> ... " +
            $"(not /commit, whose gate runs the test suite), with {item.Id} at the end of the subject; no push yet, the steps below do that, so keep going. " +
            (sonnet ? "3. " + ReviewStep(item.Id) : "") +
            $"{(sonnet ? 4 : 3)}. Push it to its own branch, never to {mainline}: git push origin HEAD:{b.Branch}. " +
            $"If the push is rejected because origin/{b.Branch} moved, git fetch origin {b.Branch}, git merge --no-edit origin/{b.Branch} (never a stash), rebuild and push again. " +
            $"Don't merge it into {mainline} yourself: the host does that once its local test run passes. " +
            // M.ORCH-T1661: the ticket stays open until the host merges the branch (BranchMerges closes it then, with the merged
            // commit as its ref), so a failed local run can hand it back without the Tickets library needing a reopen.
            $"{(sonnet ? 5 : 4)}. Only once the push has succeeded, as its own step, " +
            $"mark it awaiting its branch test: orchestrator branches pushed {item.Repo} {b.Branch} <the commit hash as it landed on origin/{b.Branch}>. " +
            $"Don't close the ticket: it stays open, isn't handed out again while the branch waits, and the host closes it once it merges {b.Branch} into {mainline}. " +
            "Leave the worktree where it is: a failed local test run sends the branch back to this ticket, and its next round carries on there. " +
            "You are done only when the push has succeeded and the ticket is marked awaiting its branch test. " +
            "If you can't finish or push it, leave the ticket unmarked and say why.";
    }

    /// <summary>
    /// Agents that exited. One in the repo's checkout (every one since M.ORCH-T1122) is done when its ticket is closed: it
    /// pushed to main itself. One started before in a worktree of its own is done when its ticket is closed (in the ticket
    /// database, or on origin/main before the migration) and its branch is on origin/main: then your checkout is
    /// fast-forwarded (git refuses if that would touch your own changes) and the worktree removed (git keeps it if anything
    /// there is uncommitted). Otherwise the ticket goes back in the queue, parked for you.
    /// </summary>
    private void Reap(SchedulePlan plan, Snapshot snapshot, List<string> said)
    {
        // A tab's assignment (no agent of ours) whose ticket closed is simply done; kept, it was listed as "done" by every
        // queue forever. A claim by a CLI's subagent (orchestrator next) is the same; an old one's worktree is tidied by the sweep.
        var finishedTabs = plan.Finished.Where(a => a.Log is null).Select(a => a.TicketId).ToHashSet(StringComparer.Ordinal);
        if (finishedTabs.Count > 0) store.UpdateAssignments(all => all.RemoveAll(a => a.Log is null && finishedTabs.Contains(a.TicketId)));
        // M.ORCH-T1676: its unit ended, so whatever the ticket held in the resource ledger (its scratch dir) is released for the
        // sweeper to reclaim. Best effort: a busy database leaves it to its lease.
        foreach (var id in finishedTabs)
            try { new Activity.ResourceLedger(store.Db).ReleaseOwnedBy(Activity.ResourceLedger.TicketOwner(id), DateTime.UtcNow); }
            catch (Exception ex) when (ex is System.Data.Common.DbException or IOException or UnauthorizedAccessException) { }
        // Nobody works a finished ticket (M.ORCH-T766): cleared in the ticket database, as the daemon's sync would next tick.
        foreach (var a in plan.Finished.Where(a => a.Log is null))
            if (snapshot.Repos.FirstOrDefault(r => r.Path.Length > 0 && Same(r.Name, a.Repo))?.Path is { } finishedRepo)
                Tickets.TicketWorking.Clear(Path.GetDirectoryName(finishedRepo), a.TicketId);

        var gone = store.LoadAssignments().Where(a => a.Log is not null && !(a.Pilot is not null && IsRunning(a))).ToList();
        if (gone.Count == 0) return;
        foreach (var a in gone.ToList())
        {
            // The repo's own checkout, from the snapshot: the queue has no item for a repo whose last open story this was.
            var repoPath = snapshot.Repos.FirstOrDefault(r => r.Path.Length > 0 && Same(r.Name, a.Repo))?.Path
                ?? plan.Queue.FirstOrDefault(q => Same(q.Repo, a.Repo))?.RepoPath ?? a.Directory;
            bool closed;
            string note;
            // The repo's tickets couldn't be read this tick: its queue is empty for that reason alone, so "not in the queue" would
            // call an unfinished ticket finished (Scheduler's Finished skips such repos the same way). Judged again next tick.
            if (!a.InOwnWorktree(repoPath) && snapshot.UnknownRepos.Contains(a.Repo))
            {
                gone.Remove(a);
                continue;
            }
            // Only an agent started before M.ORCH-T1122 has a worktree of its own to land and tidy; one in the checkout pushed
            // to main itself, so it's done when its ticket is closed.
            try { (closed, note) = a.InOwnWorktree(repoPath) ? Land(a, repoPath) : (!plan.Queue.Any(q => q.Id == a.TicketId), ""); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Data.Common.DbException)
            {
                // The ticket database busy (as StillOpen allows for): unknown, not unfinished. Kept, and judged again next tick,
                // rather than throwing the rest of the tick away with the reaped already landed (bughunt 2026-10-27).
                gone.Remove(a);
                said.Add($"allocate: couldn't tell whether {a.TicketId} in {a.Repo} landed ({ex.Message}); trying again next tick");
                continue;
            }
            // Halted by the window's stop, it didn't fail: its work stays where it was and it carries on after the reset.
            var halted = !closed && plan.Stopped;
            if (!closed && !halted) parked.Add(a.TicketId);
            // Landed, given back or halted, its agent is gone: nobody works it now (M.ORCH-T766).
            Tickets.TicketWorking.Clear(Path.GetDirectoryName(repoPath), a.TicketId);
            said.Add(closed
                ? $"allocate: finished {a.TicketId} in {a.Repo}{note}"
                : halted ? $"allocate: {a.TicketId}'s agent in {a.Repo} stopped at the window's target; it starts again after the reset{note}"
                : $"{NeedsYouPrefix}{a.TicketId}'s agent in {a.Repo} ended without finishing it (closed and landed), so allocate leaves it for you (it's back in the queue); see {a.Log}{note}");
        }
        // Landing runs git for a while; only what was reaped is removed, under the lock, so a Dispatch meanwhile survives.
        store.UpdateAssignments(all => all.RemoveAll(gone.Contains));
    }

    internal static readonly TimeSpan SweepEvery = TimeSpan.FromHours(1);

    /// <summary>A ticket id as a worktree folder is named after it: M.ORCH-T123, M.COMP-T4, USS-T5.</summary>
    private static readonly System.Text.RegularExpressions.Regex TicketName =
        new(@"^(?:[A-Z]\.)?[A-Z][A-Z0-9]*-T\d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private DateTime sweptUtc;

    /// <summary>
    /// Old ticket worktrees (made before M.ORCH-T1122; nothing makes one now) under <see cref="OrchestratorSettings.WorktreeRoot"/> that no agent is on (no assignment, no tab open there, no
    /// session written from there in <see cref="Scheduler.WorkingWithin"/>) and whose ticket is no longer
    /// open: landed, they're removed (as <see cref="Land"/> would have, had it not missed them, e.g. on a repo landing on
    /// master before that was understood); not landed, they're kept and named once, since the work is only there.
    /// </summary>
    private void Sweep(Snapshot snapshot, OrchestratorSettings settings, List<string> said, DateTime nowUtc)
    {
        var assigned = store.LoadAssignments().Select(a => a.TicketId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var open = snapshot.Repos.SelectMany(r => r.OpenTickets).Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var repo in snapshot.Repos.Where(r => r.Path.Length > 0 && !r.Name.StartsWith('(')))
        {
            var root = Path.Combine(settings.WorktreeRoot, repo.Name);
            string[] trees;
            try { trees = Directory.Exists(root) ? Directory.GetDirectories(root) : []; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var tree in trees)
            {
                var id = Path.GetFileName(tree);
                // Only a folder named as a ticket is (PREFIX-T<n>) is a ticket's worktree: a bughunt or hand-made one isn't a closed
                // ticket because the database doesn't know its name, and a subagent may be working in it unseen (M.ORCH-T547).
                if (!TicketName.IsMatch(id)) continue;
                // A junction to a sibling repo (M.ORCH-T652) is never a worktree to tidy, whatever it's named.
                if (new DirectoryInfo(tree).Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                // Only a ticket's own worktree (a .git file, not a full clone that ended up here) whose ticket is finished.
                if (assigned.Contains(id) || open.Contains(id) || !File.Exists(Path.Combine(tree, ".git"))) continue;
                // Nor one a tab is open in or a session wrote from lately: a tab's or a claim's assignment is gone as soon as its
                // ticket closes, and the agent (or you, reviewing) may still be there (M.ORCH-T329).
                var here = new Assignment(id.ToUpperInvariant(), repo.Name, tree, Providers.Claude, DateTime.MinValue, true);
                if (snapshot.TakenUtc - Scheduler.LastActivityUtc(here, snapshot) < Scheduler.WorkingWithin) continue;
                bool landed;
                string note;
                try { (landed, note) = Land(here with { StartedUtc = nowUtc }, repo.Path); }
                // The ticket database busy: the next sweep looks again (bughunt 2026-10-27).
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Data.Common.DbException) { continue; }
                if (landed) said.Add($"allocate: tidied the finished worktree of {id} in {repo.Name}{note}");
                else
                {
                    var why = $"allocate: {id}'s worktree in {repo.Name} isn't open work any more but isn't landed{note}";
                    if (told.GetValueOrDefault("sweep:" + tree) != why) said.Add(why); // once, not every hour
                    told["sweep:" + tree] = why;
                }
            }
        }
    }

    /// <summary>Whether an old worktree agent's ticket landed closed on origin/main, after tidying up; and what to add about it.
    /// Only for a worktree made before M.ORCH-T1122: an assignment in the repo's checkout never comes here.</summary>
    internal Func<Assignment, string, (bool Closed, string Note)> Land { get; init; } = LandOnMain;

    internal static (bool Closed, string Note) LandOnMain(Assignment a, string repoPath)
    {
        Dispatcher.Git(repoPath, "fetch", "-q", "origin");
        // Found live: Automata, Prose and MindAttic.Authentication land on master; checking origin/main parked their
        // finished stories, and one agent told to push HEAD:main created a stray main branch.
        var mainline = Dispatcher.Mainline(repoPath);
        bool closed;
        using (var db = MindAttic.Tickets.Data.TicketsDb.OpenIfMigrated(Path.GetDirectoryName(repoPath)))
        {
            if (db?.Ticket(a.TicketId) is { } known) closed = known.Ticket.Status is "closed" or "wont-do";
            else if (db is not null && db.Repos().Any(r => Same(r.Name, a.Repo)))
                // A ticket the database doesn't have (an old prefix, USS- before U.SPC-) isn't open work either: its worktree
                // is tidied if it's landed and clean, not reported unlanded after every start (M.ORCH-T368).
                closed = true;
            else
            {
                // No database, or one that doesn't hold this repo yet: its tickets are in its USER_STORIES.md, as next --claim
                // reads them; read as closed, an open one's worktree was removed and the ticket handed out again (M.ORCH-T551).
                var (code, stories) = Dispatcher.Git(repoPath, "show", $"origin/{mainline}:docs/USER_STORIES.md");
                closed = code == 0 && ClosedIn(stories, a.TicketId);
            }
        }
        var note = "";
        // Closed but never landed: its commits are only on its branch, so it isn't done. Judged by where the worktree
        // itself stands, not by an orch/<id> branch it may never have been on (found live: 35 worktrees whose work was all
        // on master were reported unlanded because that branch didn't exist).
        var landed = Directory.Exists(a.Directory)
            ? Dispatcher.Git(a.Directory, "merge-base", "--is-ancestor", "HEAD", $"origin/{mainline}").Code == 0
            : Dispatcher.Git(repoPath, "merge-base", "--is-ancestor", Dispatcher.BranchFor(a.TicketId), $"origin/{mainline}").Code == 0;
        if (closed && !landed)
            return (false, $"; it closed its ticket but its branch {Dispatcher.BranchFor(a.TicketId)} isn't on {mainline}; the work is in {a.Directory}");
        if (closed && Dispatcher.Git(repoPath, "rev-parse", "--abbrev-ref", "HEAD").Output.Trim() == mainline)
            note += Dispatcher.Git(repoPath, "merge", "--ff-only", "-q", $"origin/{mainline}").Code == 0
                ? "; your checkout is up to date with it" : $"; pull {mainline} to get it (your checkout has changes in the way)";
        if (closed)
        {
            if (Dispatcher.Git(repoPath, "worktree", "remove", a.Directory).Code == 0) DeleteMergedBranch(repoPath, a.TicketId, mainline);
            else note += $"; its worktree {a.Directory} kept (something there is uncommitted)";
        }
        else note += $"; its work is in {a.Directory} (branch {Dispatcher.BranchFor(a.TicketId)})";
        return (closed, note);
    }

    /// <summary>Deletes ticket <paramref name="ticketId"/>'s old <c>orch/</c> branch once every commit on it is on
    /// origin/<paramref name="mainline"/> (M.ORCH-T1122: none is made now); one with work of its own is kept. Best effort.</summary>
    internal static void DeleteMergedBranch(string repoPath, string ticketId, string mainline)
    {
        var branch = "refs/heads/" + Dispatcher.BranchFor(ticketId);
        if (Dispatcher.Git(repoPath, "rev-parse", "--verify", "--quiet", branch).Code != 0) return;
        if (Dispatcher.Git(repoPath, "merge-base", "--is-ancestor", branch, $"origin/{mainline}").Code != 0) return;
        Dispatcher.Git(repoPath, "branch", "-D", Dispatcher.BranchFor(ticketId));
    }

    /// <summary>A ticket handed to a CLI's subagent: where it works (the repo's own checkout, M.ORCH-T1122), what it's told,
    /// and the model it runs on (M.ORCH-T563).</summary>
    public sealed record Handout(QueueItem Item, string? Directory, string? Prompt, ModelChoice.Choice? Model = null)
    {
        /// <summary>The role it's worked as (M.ORCH-T1746, <see cref="Roles"/>): its <c>role:</c> label, else
        /// <see cref="Roles.Default"/>. The role's model, when it names one, is <see cref="Model"/>.</summary>
        public string? Role { get; init; }

        /// <summary>Not this CLI's: sent to another login, which opens a tab on it (M.ORCH-T666); null for this CLI's own.</summary>
        public LoginRoom? DelegatedTo { get; init; }

        /// <summary>Why it went there (<see cref="Redelegation.Text"/>); null for this CLI's own.</summary>
        public string? Delegated { get; init; }

        /// <summary>The work branch it's worked on (M.ORCH-T1633: on the remote host with branch builds on), whose own worktree
        /// is <see cref="Directory"/>; null when it's worked in the repo's own checkout on main.</summary>
        public string? Branch { get; init; }

        /// <summary>Its own scratch dir (M.ORCH-T1676, <see cref="Activity.TicketScratch"/>), named in its prompt as
        /// <c>ORCH_SCRATCH</c>; null when none was made.</summary>
        public string? Scratch { get; init; }
    }

    /// <summary>What <c>orchestrator next --claim</c> ends with once it claimed some (M.ORCH-T529: a CLI held two claims unstarted
    /// to avoid merge conflicts while the window ran under its target): start every one now, at once, each on its model.</summary>
    public static string StartAllLine(int claimed) => claimed == 1
        ? "Start a subagent on this ticket now, with the prompt above, on the model it names (the Agent tool's model: sonnet or opus). " +
          "Claimed, it's this CLI's to work: nothing else will."
        : $"Start all {claimed} now: one subagent per ticket above, all in one message, each with its own prompt and on the model it names " +
          "(the Agent tool's model: sonnet or opus). Don't hold one back " +
          "because its files overlap another's: they share the repo's checkout on main, each staging only its own files by path, " +
          "and each lands with git fetch + git merge --no-edit origin/main (never a stash, M.ORCH-T1417) as it lands. Claimed, they're this CLI's to work: nothing else will.";

    /// <summary>
    /// The next tickets a CLI running <c>/allocate</c> hands to its own subagents (M.ORCH-T164): workable ones (fixes and
    /// approved, already the only ones in the queue) of <paramref name="repos"/> ("*": all) that nobody has, in queue order,
    /// as many as the pace's subagent allowance has room for (or <paramref name="count"/>). With <paramref name="claim"/>
    /// each gets an assignment in the repo's own checkout on main (M.ORCH-T1122: no worktree), so it isn't handed out twice; when nothing
    /// is handed out, <c>Why</c> says why. For an <paramref name="unthrottled"/> CLI (/pacing off, M.ORCH-T195/T483) the pace's
    /// subagent allowance and room don't apply, as the pace gate skips its holds for it: it gets <paramref name="count"/>
    /// or <see cref="OrchestratorSettings.MaxConcurrentSessions"/> less the tickets already being worked or claimed (as unpaced), and the daemon's next measurement holds everyone else to make up
    /// for it. Only the window's hard stop still applies. A ticket another agent is working isn't handed out (M.ORCH-T255): one in
    /// <see cref="SchedulePlan.Worked"/> (filed this turn by an agent fixing it, or named in a live session's prompt or worktree),
    /// except what the calling CLI <paramref name="self"/> itself filed, and one whose assignment went stale while the
    /// background agent on it is still running.
    /// Paced, the calling CLI (<paramref name="cli"/>) gets its fair share of the allowance, not all of it (M.ORCH-T495: one
    /// repo's /allocate claimed all 8 places at once): the other CLIs' running subagents, and a share held for every other
    /// /allocate CLI (<paramref name="pilots"/>) that has workable tickets of its own, are left to them (<see cref="SubagentShare"/>).
    /// It also warms up (M.ORCH-T558): one subagent the minute its /allocate turned on (<paramref name="onSince"/>, by CLI), one
    /// more each minute after, up to its share, so a CLI opened just after it gets to claim its own before every place is taken.
    /// A ticket assigned to a user (M.ORCH-T668) is handed only to a CLI on that user's login (<paramref name="login"/>, the calling
    /// CLI's account email; null when not known, which takes no pinned ticket), and its claim records that login.
    /// </summary>
    public static (IReadOnlyList<Handout> Handed, string? Why) Next(SchedulePlan plan, OrchestratorSettings settings, JsonStore store,
        IReadOnlyList<string> repos, int? count, bool claim, DateTime nowUtc,
        Func<string, string>? mainlineOf = null, bool unthrottled = false,
        string? self = null, Func<Assignment, bool>? pilotRunning = null, Func<string, string, bool>? stillOpen = null,
        int? cli = null, IReadOnlyDictionary<int, IReadOnlyList<string>>? pilots = null, Func<int, bool>? cliRunning = null,
        IReadOnlyDictionary<int, DateTime>? onSince = null, Func<int, string?>? loginOf = null,
        string? login = null, OrgRouting? orgs = null, MachineTopology? topology = null, Func<QueueItem, string?>? scratchFor = null,
        Func<string, string, IReadOnlyList<string>>? openPrerequisites = null, Func<QueueItem, string?>? meshClaim = null,
        Func<QueueItem, bool>? meshPinnedElsewhere = null, Func<IReadOnlyList<Mesh.MeshResources.Row>>? meshPeers = null,
        Func<IReadOnlyList<Mesh.NodeCapacity>>? meshCapacity = null)
    {
        var (handed, why, _) = NextOrSwitch(plan, settings, store, repos, count, claim, nowUtc, switching: null, mainlineOf, unthrottled, self, pilotRunning,
            stillOpen, cli, pilots, cliRunning, onSince, loginOf, login, orgs, topology, scratchFor, openPrerequisites, meshClaim, meshPinnedElsewhere,
            meshPeers, meshCapacity);
        return (handed, why);
    }

    /// <summary><see cref="Next"/>, and while <paramref name="repos"/> have nothing for the CLI, the other repo it may switch to
    /// (M.ORCH-T5656, <see cref="RepoSwitch"/>; <paramref name="switching"/> null: never). <c>SwitchedTo</c> names that repo when
    /// the tickets are from it.</summary>
    public static (IReadOnlyList<Handout> Handed, string? Why, string? SwitchedTo) NextOrSwitch(SchedulePlan plan, OrchestratorSettings settings, JsonStore store,
        IReadOnlyList<string> repos, int? count, bool claim, DateTime nowUtc, RepoSwitch.Cli? switching,
        Func<string, string>? mainlineOf = null, bool unthrottled = false,
        string? self = null, Func<Assignment, bool>? pilotRunning = null, Func<string, string, bool>? stillOpen = null,
        int? cli = null, IReadOnlyDictionary<int, IReadOnlyList<string>>? pilots = null, Func<int, bool>? cliRunning = null,
        IReadOnlyDictionary<int, DateTime>? onSince = null, Func<int, string?>? loginOf = null,
        string? login = null, OrgRouting? orgs = null, MachineTopology? topology = null, Func<QueueItem, string?>? scratchFor = null,
        Func<string, string, IReadOnlyList<string>>? openPrerequisites = null, Func<QueueItem, string?>? meshClaim = null,
        Func<QueueItem, bool>? meshPinnedElsewhere = null, Func<IReadOnlyList<Mesh.MeshResources.Row>>? meshPeers = null,
        Func<IReadOnlyList<Mesh.NodeCapacity>>? meshCapacity = null)
    {
        // Org dispatch (M.ORCH-T753): an org's tickets go only to its own members' logins; with one org, nothing changes.
        orgs ??= OrgRouting.Load(store, settings);
        openPrerequisites ??= OpenPrerequisites;
        var answer = RepoSwitch.Ask((from, claiming) => NextHere(plan, settings, store, from, count, claiming, nowUtc, mainlineOf, unthrottled, self,
            pilotRunning, stillOpen, cli, pilots, cliRunning, onSince, loginOf, login, orgs, topology ?? MachineTopology.Current, scratchFor,
            openPrerequisites, meshClaim, meshPinnedElsewhere, meshPeers, meshCapacity), repos, claim, plan, settings, switching);
        return (answer.Handed, answer.Why, answer.Repo);
    }

    /// <summary><see cref="Next"/> with nothing claimed, for the CLI <paramref name="cli"/> (M.ORCH-T5552): what its own
    /// <c>orchestrator next</c> would hand it, from another repo while its own is dry and <paramref name="switching"/> lets it, and
    /// when that's nothing, why as a <see cref="NextHold"/> beside the text.</summary>
    internal static (IReadOnlyList<Handout> Handed, string? Why, NextHold? Hold) DryRun(SchedulePlan plan, OrchestratorSettings settings, JsonStore store,
        IReadOnlyList<string> repos, DateTime nowUtc, int cli, string? self, bool unthrottled, IReadOnlyDictionary<int, IReadOnlyList<string>> pilots,
        IReadOnlyDictionary<int, DateTime> onSince, Func<int, string?> loginOf, string? login, OrgRouting orgs, Func<QueueItem, bool>? meshPinnedElsewhere,
        RepoSwitch.Cli? switching = null)
    {
        var answer = RepoSwitch.Ask((from, _) => NextHere(plan, settings, store, from, count: null, claim: false, nowUtc, mainlineOf: null, unthrottled, self,
            pilotRunning: null, stillOpen: null, cli, pilots, cliRunning: null, onSince, loginOf, login, orgs, MachineTopology.Current, scratchFor: null,
            OpenPrerequisites, meshClaim: null, meshPinnedElsewhere), repos, claim: false, plan, settings, switching);
        return (answer.Handed, answer.Why, answer.Hold);
    }

    /// <summary>The mesh peers with room for more subagents, roomiest first (M.ORCH-T3142): "Omni fits 6, Kepler fits 2". Only a
    /// row measured within <paramref name="freshSeconds"/> whose admission admits counts; null when none does.</summary>
    internal static string? PeersWithRoom(IReadOnlyList<Mesh.MeshResources.Row>? peers, int freshSeconds)
    {
        var room = (peers ?? []).Where(r => r.AgeSeconds <= freshSeconds && r.AdmissionLevel == Activity.MemoryLevel.Ok && r.AdmissionFits > 0)
            .OrderByDescending(r => r.AdmissionFits).ThenBy(r => r.Machine, StringComparer.OrdinalIgnoreCase)
            .Select(r => r.AdmissionFits >= Activity.NodeAdmission.Unbounded ? $"{r.Machine} has room" : $"{r.Machine} fits {r.AdmissionFits}")
            .ToList();
        return room.Count > 0 ? string.Join(", ", room) : null;
    }

    /// <summary>
    /// Why `next` has no room for another subagent (M.ORCH-T2246), in place of a bare "the pace has no room": the allowance, what
    /// fills it (the subagents running by the CLI running each, with its /allocate repos when known, and claims with no subagent
    /// on yet), and what set it: RAM, the week's own pace, a cool-off, a stopped or locked login, or the 5-hour pace. With no
    /// allowance at all it says the fallback it used: the session setting less every ticket being worked in the workspace.
    /// </summary>
    internal static string NoRoom(Pace? sub, int unstarted, int maxSessions, int busy,
        IReadOnlyDictionary<int, IReadOnlyList<string>>? pilots = null)
    {
        if (sub?.SubagentAllowance is not { } allowed)
            return $"no subagent allowance is known for this login, so the session setting ({maxSessions}) less the {busy} tickets being " +
                "worked across the workspace was used, which leaves none; run it again in a few minutes";
        var holders = sub.SubagentsByCli.Where(c => c.Value > 0).OrderByDescending(c => c.Value)
            .Select(c => $"{c.Value} on CLI {c.Key}" + (pilots?.GetValueOrDefault(c.Key) is { Count: > 0 } r ? $" ({string.Join(", ", r)})" : ""))
            .ToList();
        var unnamed = sub.Subagents - sub.SubagentsByCli.Values.Sum();
        if (unnamed > 0) holders.Add($"{unnamed} whose CLI isn't known");
        if (unstarted > 0) holders.Add($"{unstarted} claimed with no subagent on yet");
        var filled = holders.Count > 0 ? string.Join(", ", holders) : "nothing running";
        var why = sub switch
        {
            { Memory: { Level: > Activity.MemoryLevel.Ok } m } => $"RAM: {m.Reading.Describe()}",
            { Stop: true } or { Mode: PaceMode.Over } => sub.Note,
            { WeeklyPaceLinePercent: { } line, WeeklyPaceUsedPercent: { } used } => $"the week's own pace (at {used:0}%, above its {line:0}% line)",
            { CoolOffPercent: { } hot } => $"a cool-off ({sub.CoolOffClis} CLIs on course to end the 5-hour window near {hot:0}%)",
            { IsPaced: false } => $"this login's own allowance while unpaced (the session setting, at most {allowed})",
            _ => $"the 5-hour pace ({sub.Note})",
        };
        return $"the subagent allowance is full: {sub.Subagents + unstarted} of {allowed} ({filled}); set by {why}. Run it again in a few minutes";
    }

    /// <summary>What `next` says when the named repos' queue has run dry (M.ORCH-T700): nothing open, waiting, busy or held.
    /// It offers a bug hunt and leaves it to the user: "Ask but don't do unless explicitly given permission."</summary>
    internal static string Dry(IReadOnlyList<string> repos, IReadOnlySet<string>? unknownRepos = null)
    {
        // A repo whose Tickets.db couldn't be read isn't dry, its tickets are unknown (M.ORCH-T740): no bug hunt on that.
        var every = Every(repos);
        var unread = Unread(repos, unknownRepos);
        if (unread.Count > 0)
            return $"couldn't read the tickets of {string.Join(", ", unread)} (its Tickets.db failed to open), so its queue isn't known to be empty; " +
                "nothing else is ready. Try again shortly, and don't offer a bug hunt for it";
        var named = every ? "these repos" : string.Join(", ", repos);
        return $"no open fixes or approved tickets left there: {named} ran dry. Ask the user whether to run /bughunt on {named}, " +
            "and hunt only after an explicit yes (anything else means no); each bug it finds becomes a fix ticket that /allocate then works";
    }

    private static bool Every(IReadOnlyList<string> repos) => repos.Count == 0 || repos.Any(IsAll);

    /// <summary>The named repos whose tickets couldn't be read.</summary>
    private static List<string> Unread(IReadOnlyList<string> repos, IReadOnlySet<string>? unknownRepos) => unknownRepos is { Count: > 0 }
        ? [.. unknownRepos.Where(r => Every(repos) || Named(repos, r)).OrderBy(r => r, StringComparer.OrdinalIgnoreCase)] : [];

    private static (IReadOnlyList<Handout> Handed, string? Why, NextHold? Hold) NextHere(SchedulePlan plan, OrchestratorSettings settings, JsonStore store,
        IReadOnlyList<string> repos, int? count, bool claim, DateTime nowUtc,
        Func<string, string>? mainlineOf, bool unthrottled,
        string? self, Func<Assignment, bool>? pilotRunning, Func<string, string, bool>? stillOpen,
        int? cli, IReadOnlyDictionary<int, IReadOnlyList<string>>? pilots, Func<int, bool>? cliRunning,
        IReadOnlyDictionary<int, DateTime>? onSince, Func<int, string?>? loginOf, string? login, OrgRouting orgs, MachineTopology topology,
        Func<QueueItem, string?>? scratchFor, Func<string, string, IReadOnlyList<string>> openPrerequisites, Func<QueueItem, string?>? meshClaim,
        Func<QueueItem, bool>? meshPinnedElsewhere = null, Func<IReadOnlyList<Mesh.MeshResources.Row>>? meshPeers = null,
        Func<IReadOnlyList<Mesh.NodeCapacity>>? meshCapacity = null)
    {
        cliRunning ??= ContextCycler.IsClaude;
        stillOpen ??= StillOpen;
        pilotRunning ??= a => a.Pilot is { } p && BackgroundAgent.IsRunning(p, a.PilotStartedUtc);
        mainlineOf ??= Dispatcher.Mainline;
        // A CLI on its way to another login (M.ORCH-T637) claims nothing until it lands: its own tickets are handed back then.
        if (cli is { } moving && new Sessions.MoveLocks(store).All().FirstOrDefault(m => m.Pid == moving || (self is not null && m.SessionId == self)) is { } move)
            return ([], $"this CLI is moving to {move.ToName}: it claims nothing until the move lands, " +
                "then its tickets are handed back to it to start again", NextHold.Moving);
        if (plan.Stopped)
            return ([], plan.Pace?.StopKind is not null ? $"{plan.Pace.StopWhy}: nothing starts until that's lifted" : $"the {plan.Pace?.Governing ?? "5-hour"} window is at its target: nothing starts before it resets" +
                (plan.Pace?.ResetUtc is { } reset ? $" ({Formatting.ResetTime(reset, nowUtc)})" : ""), NextHold.Pace);
        // The switches the settings and the Settings panel offer apply to the CLIs that run /allocate: Tick, which
        // read them, starts nothing since M.ORCH-T164.
        // While the cool-off is on and its last-resort abort would fire (M.ORCH-T1253), a new subagent is aborted within seconds and its
        // ticket requeued: claim, spawn, abort, requeue looped at ~45k tokens each. Nothing is handed out until the trend bends back.
        if (!unthrottled && settings.AgentAbort && plan.Pace?.CoolOffPercent is { } hot)
            return ([], $"cooling off: this login is on course for {hot:0}% of the 5-hour window, past its pace line, so a new subagent would be aborted; run it again in a few minutes", NextHold.Pace);
        if (!settings.Allocate) return ([], "allocate is paused (orchestrator settings --allocate true, or the dashboard's Settings, resumes it)", NextHold.Paused);
        if (QuietHours.Active(settings.QuietHours, nowUtc.ToLocalTime()) is { } quiet) return ([], $"quiet hours ({quiet}): nothing starts until they end", NextHold.QuietHours);
        plan = DropClosedClaims(plan, store, stillOpen);
        bool Named(string repo) => Allocate.Named(repos, repo);
        var room = unthrottled ? null : plan.Pace?.RoomTokens;
        // As the queue judges too big: a reserved ticket against the whole room, the rest against what isn't reserved.
        double? RoomFor(QueueItem q) => q.Reserved > 0 ? room : unthrottled ? null : plan.RoomForRest ?? room;
        bool TooBigNow(QueueItem q) => RoomFor(q) is { } left && q.Estimate is { } e && e.Fresh > left;
        // Only what the calling CLI filed itself is free to it: the ticket it was started on is its own work (M.ORCH-T328).
        var elsewhere = plan.Worked.Where(w => !(w.Filed && w.AgentId is null && self is not null && w.SessionId == self))
            .Select(w => w.TicketId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Busy(QueueItem q) => q.IsAssigned || elsewhere.Contains(q.Id) || (q.Assignment is { } a && pilotRunning(a));
        bool Free(QueueItem q) => !settings.AllocateSkip.Contains(q.Repo, StringComparer.OrdinalIgnoreCase) &&
            q.RepoPath.Length > 0 && !Busy(q) && q.BlockedBy.Count == 0 &&
            q.MayWork && !TooBigNow(q); // a stale unapproved one waits for your yes (M.ORCH-T383)
        // A ticket that went dark (M.ORCH-T748): one that kept dying, or whose work can't be carried forward, is yours, never
        // handed out again by itself; one handed back is claimed with its predecessor's work carried forward.
        var orphans = OrphanWatch.Load(store).ToDictionary(r => r.TicketId, StringComparer.OrdinalIgnoreCase);
        bool GivenUp(QueueItem q) => orphans.TryGetValue(q.Id, out var r) && r.State == OrphanRecord.NeedsYou;
        // A pinned ticket (M.ORCH-T668) is only its user's: on another login it waits for them, never handed on from here.
        // Another org's ticket (M.ORCH-T753) is only its members' logins': it waits for them, never handed to this login.
        // A mesh pin (M.ORCH-T2624) keeps a repo's or ticket's work on its machine and login: skipped here, refused at the claim.
        bool PinnedAway(QueueItem q) => meshPinnedElsewhere?.Invoke(q) == true;
        bool Workable(QueueItem q) => Free(q) && TicketPins.MayTake(q, login) && orgs.MayTake(q, login) && !GivenUp(q) && !PinnedAway(q);
        var open = plan.Queue.Where(q => Named(q.Repo) && Workable(q)).ToList();
        if (open.Count == 0)
        {
            var pinnedAway = plan.Queue.Count(q => Named(q.Repo) && Free(q) && !GivenUp(q) && PinnedAway(q));
            if (pinnedAway > 0 && plan.Queue.Count(q => Named(q.Repo) && Free(q) && !GivenUp(q)) == pinnedAway)
                return ([], $"nothing else is ready here: {pinnedAway} pinned to another machine or login wait for it (orchestrator pins)", NextHold.Elsewhere);
            bool Skipped(string repo) => settings.AllocateSkip.Contains(repo, StringComparer.OrdinalIgnoreCase);
            var skipped = plan.Queue.Where(q => Named(q.Repo) && Skipped(q.Repo)).Select(q => q.Repo).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var waiting = plan.AwaitingApproval.Count(q => Named(q.Repo) && !Skipped(q.Repo));
            var busy = plan.Queue.Count(q => Named(q.Repo) && !Skipped(q.Repo) && Busy(q));
            // Open but held back for a reason of their own: not "nothing left".
            var free = plan.Queue.Where(q => Named(q.Repo) && !Skipped(q.Repo) && !Busy(q) && q.RepoPath.Length > 0 && q.MayWork).ToList(); // an unapproved one is counted as waiting (M.ORCH-T401)
            var blocked = free.Count(q => q.BlockedBy.Count > 0);
            var tooBig = free.Count(q => q.BlockedBy.Count == 0 && TooBigNow(q));
            var pinned = free.Where(q => q.BlockedBy.Count == 0 && !TooBigNow(q) && !TicketPins.MayTake(q, login)).ToList();
            var otherOrgs = free.Where(q => q.BlockedBy.Count == 0 && !TooBigNow(q) && TicketPins.MayTake(q, login) && !orgs.MayTake(q, login)).ToList();
            if (otherOrgs.Count > 0 && pinned.Count == 0 && busy == 0 && blocked == 0 && tooBig == 0)
                return ([], $"nothing else is ready for this login's org ({orgs.NameOf(orgs.OrgOfLogin(login))}): {otherOrgs.Count} belong to " +
                    string.Join(", ", otherOrgs.Select(q => orgs.NameOf(orgs.OrgOf(q))).Distinct(StringComparer.OrdinalIgnoreCase)) +
                    " and go only to their members' logins (orchestrator orgs repo sets a repo's org)", NextHold.Elsewhere);
            if (pinned.Count > 0 && busy == 0 && blocked == 0 && tooBig == 0)
                return ([], $"nothing else is ready: {pinned.Count} assigned to other users wait for them on their own logins (" +
                    string.Join(", ", pinned.Select(q => q.Assignee).Distinct(StringComparer.OrdinalIgnoreCase)) + ")", NextHold.Elsewhere);
            return ([], waiting == 0 && busy == 0 && blocked == 0 && tooBig == 0 && skipped.Count > 0 ? $"{string.Join(", ", skipped)} set to be skipped (settings --allocate-skip); nothing else is ready"
                : waiting > 0 && busy == 0 && blocked == 0 && tooBig == 0 ? $"none left that may be worked: {waiting} wait for your approval (tickets ticket approve)"
                : busy > 0 && blocked == 0 && tooBig == 0 ? $"{busy} already being worked; nothing else is ready"
                : blocked > 0 || tooBig > 0 ? "nothing ready: " + string.Join(", ", new[]
                    {
                        busy > 0 ? $"{busy} already being worked" : null,
                        blocked > 0 ? $"{blocked} wait on other open tickets" : null,
                        tooBig > 0 ? $"{tooBig} estimated past what's left before the reset" : null,
                        waiting > 0 ? $"{waiting} wait for your approval" : null,
                    }.OfType<string>())
                : Dry(repos, plan.UnknownRepos),
                tooBig > 0 ? NextHold.Pace : blocked > 0 ? NextHold.Blocked : busy > 0 ? NextHold.BeingWorked : waiting > 0 ? NextHold.NoApprovedWork
                : skipped.Count > 0 ? NextHold.Skipped : Unread(repos, plan.UnknownRepos).Count > 0 ? NextHold.Unknown : NextHold.NoApprovedWork);
        }
        // What this CLI claimed and released itself isn't handed back to it at every ask (M.ORCH-T5582).
        var released = ReleasedTickets.Held(store, settings, open, cli, self, nowUtc);
        open.RemoveAll(q => released.ContainsKey(q.Id));
        if (open.Count == 0)
            return ([], $"nothing else is ready for this CLI: it claimed and released {string.Join(", ", released.Keys)} itself, so " +
                $"{(released.Count == 1 ? "that one is" : "those are")} held back from it until the ticket changes or {Formatting.ResetTime(released.Values.Min(), nowUtc)} " +
                "(settings --released-hold-hours); other CLIs may still take them, and orchestrator claim <ID> takes one by name", NextHold.Released);
        // Without the pace's allowance the session setting caps it, less what's already being worked or claimed, as Tick
        // subtracts its running agents: with nothing subtracted, each call handed out the whole setting again (M.ORCH-T549).
        // With no CLI resolved the fair-share block below is skipped, so unstarted claims count here too (M.ORCH-T732): else
        // each next --claim handed out the full allowance again.
        // Short of RAM nothing new is handed out, counted or unthrottled (M.ORCH-T1494): the daemon's judgment (it steps down only
        // once clear of the line) or this process's own verdict, whichever is worse. The verdict is NodeAdmission's, the one every
        // start asks (M.ORCH-T3156), and no more are handed out than it says fit, so next --claim and CLI starts never disagree.
        var node = Activity.NodeAdmission.Admit(settings, nowUtc);
        var memory = new[] { plan.Pace?.Memory, node is null ? null : new Activity.MemoryState(node.Level, node.Reading, node.Why) }
            .Where(m => m is not null).MaxBy(m => m!.Level);
        // Held here in a mesh (M.ORCH-T3142): the answer names the peers whose fresh mesh_resources row says they have room.
        if ((memory is { Level: > Activity.MemoryLevel.Ok } || node is { Fits: <= 0 })
            && PeersWithRoom(meshPeers?.Invoke(), settings.MeshPaceStaleSeconds) is { } peers)
            return ([], $"held here ({node?.Why ?? memory!.Reading.Describe()}): {peers}. Nothing is claimed on this machine; " +
                "a CLI on one of those takes the work", NextHold.Ram);
        if (memory is { Level: > Activity.MemoryLevel.Ok } low)
            return ([], $"RAM is low ({low.Reading.Describe()}): nothing new starts until it recovers, so the machine doesn't page " +
                "itself to a full disk. Finish what's running and run it again in a few minutes", NextHold.Ram);
        if (node is { Fits: <= 0 })
            return ([], $"this machine has room for no more subagents ({node.Why}): nothing new starts until some finish. Run it again in a few minutes", NextHold.Ram);
        // Under the disk floor even after a self-cleanup nothing new is handed out either (M.ORCH-T1679): this process's own
        // reading, with the resume margin when the daemon's pace already holds, so a stale pace can't hold a drive that has room.
        if (Activity.DiskGuard.Shared.Observe(settings, nowUtc, heldElsewhere: plan.Pace?.Disk is not null) is { } full)
            return ([], $"{full.Why}; run it again once space is freed", NextHold.Disk);
        // An unpaced login's own allowance counts too (M.ORCH-T2246, SchedulePlan.AllowancePace), never the workspace's busy tickets.
        var sub = plan.AllowancePace;
        var unstarted = cli is null && !unthrottled && sub?.SubagentAllowance is not null ? UnstartedClaims(plan, cliRunning, login) : 0;
        var more = count ?? (!unthrottled && sub?.SubagentAllowance is { } allowed ? allowed - sub.Subagents - unstarted
            : settings.MaxConcurrentSessions - plan.Queue.Count(Busy));
        if (node is not null) more = Math.Min(more, node.Fits);
        if (more <= 0) return ([], NoRoom(sub, unstarted, settings.MaxConcurrentSessions, plan.Queue.Count(Busy), pilots), NextHold.Pace);
        // Its fair share, not every free place (M.ORCH-T495): another /allocate CLI with workable tickets of its own keeps its share.
        if (count is null && !unthrottled && cli is { } me && sub?.SubagentAllowance is { } cap)
        {
            // A CLI's claims no subagent has shown up on yet are its subagents about to run (M.ORCH-T532): they count against its
            // own share, not against whichever CLI covers their repo. A claim whose CLI isn't known counts for nobody.
            // A live /allocate CLI (pilots holds only running ones) or this one is running; any other claimer is asked of Windows.
            // Only CLIs billing the same login share its allowance (M.ORCH-T674): another login's CLIs have their own limits.
            var myLogin = loginOf?.Invoke(me);
            bool SameLogin(int c) => loginOf is null || string.Equals(loginOf(c), myLogin, StringComparison.OrdinalIgnoreCase);
            var pending = PendingClaims(plan, c => (c == me || pilots?.ContainsKey(c) == true || cliRunning(c)) && SameLogin(c));
            var running = sub.SubagentsByCli.Keys.Union(pending.Keys)
                .ToDictionary(c => c, c => sub.SubagentsByCli.GetValueOrDefault(c) + pending.GetValueOrDefault(c));
            var wanting = (pilots ?? new Dictionary<int, IReadOnlyList<string>>())
                .Where(p => p.Key != me && SameLogin(p.Key) && plan.Queue.Any(q => Allocate.Named(p.Value, q.Repo) && Free(q)))
                .Select(p => p.Key).ToList();
            var total = sub.Subagents + pending.Values.Sum();
            var fair = SubagentShare.Room(cap, total, me, running, wanting);
            // Warming up (M.ORCH-T558): at most one more each minute since this CLI's /allocate turned on.
            var since = onSince is not null && onSince.TryGetValue(me, out var on) ? on : (DateTime?)null;
            var warm = SubagentShare.WarmUp(since, nowUtc);
            if (fair > 0 && SubagentShare.Room(cap, total, me, running, wanting, warm) <= 0)
                return ([], $"this CLI's /allocate is warming up (on {Math.Max(0, (int)(nowUtc - since!.Value).TotalMinutes)} min: at most {warm} " +
                    $"subagents yet, {running.GetValueOrDefault(me)} running or claimed; one more each minute, so CLIs opened just after it " +
                    "get theirs too). Run it again in a minute", NextHold.Pace);
            fair = SubagentShare.Room(cap, total, me, running, wanting, warm);
            // Under its share but every place taken, other CLIs' unstarted claims included: say so, not "its fair share" while it
            // runs nothing (M.ORCH-T601).
            if (fair <= 0 && cap - total <= 0 && SubagentShare.Limit(cap, me, running, wanting) > running.GetValueOrDefault(me))
            {
                var othersClaimed = pending.Where(p => p.Key != me).Sum(p => p.Value);
                // Which CLIs hold those claims (M.ORCH-T2246), with their /allocate repos when known, so a stale one can be found.
                var claimants = string.Join(", ", pending.Where(p => p.Key != me && p.Value > 0).OrderByDescending(p => p.Value)
                    .Select(p => $"{p.Value} by CLI {p.Key}" + (pilots?.GetValueOrDefault(p.Key) is { Count: > 0 } r ? $" ({string.Join(", ", r)})" : "")));
                return ([], $"the subagent allowance is full ({total} of {cap}: {total - pending.Values.Sum()} running" +
                    (othersClaimed > 0 ? $", {othersClaimed} claimed by other CLIs with no subagent on yet: {claimants}" : "") +
                    $"); this CLI, with {running.GetValueOrDefault(me)}, is under its share and gets the next place that frees. Run it again in a few minutes", NextHold.Pace);
            }
            if (fair <= 0)
                return ([], $"this CLI has its fair share of the subagent allowance ({running.GetValueOrDefault(me)} " +
                    (pending.GetValueOrDefault(me) is > 0 and var mine ? $"running or claimed ({mine} claimed with no subagent on yet: start them)" : "running") +
                    $" of {cap} across {wanting.Count + 1} CLIs that want them); the rest are kept for the others. Run it again when one of yours finishes", NextHold.Pace);
            more = Math.Min(more, fair);
        }

        // In a mesh (M.ORCH-T3775) each ready leaf is placed on the node with headroom within the login's share there: this one
        // takes only those placed on it, and the others' /allocate take theirs, so one tree's leaves run on every node with room.
        var placement = claim && count is null && meshCapacity?.Invoke() is { Count: > 0 } peerNodes
            ? Mesh.LeafPlacement.Place(open.Select(q => new Mesh.LeafPlacement.Leaf(q.Id, q.BlockedBy)),
                [new Mesh.NodeCapacity(Mesh.LeafPlacement.Here, Activity.MachineHealth.Ram()?.FreeGb, null, more,
                    memory?.Level ?? Activity.MemoryLevel.Ok), .. peerNodes], Mesh.LeafPlacement.Limits.Of(settings))
            : null;
        var placedAway = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var handed = new List<Handout>();
        // Past one it can't have (another CLI claimed it first, or it closed since) to the next, until `more` are handed out.
        var claimedElsewhere = 0;
        string? meshWhy = null;
        var closedSince = 0;
        var blockedSince = 0;
        // A repo you capped (settings --repo-sessions) gets no more than that at once, counting what's already being worked
        // there: each agent touches only its own ticket's files, so only a cap you set applies (M.ORCH-T358).
        var inRepo = plan.Queue.Where(Busy).GroupBy(q => q.Repo, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var capped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // When room is scarce (M.ORCH-T669: the 5-hour window's or the week's), it goes to the higher-priority tickets first: each
        // one handed out takes its estimate out of what's left, in queue order (priority, tickets ticket bump, first; a user's own
        // assigned tickets in the same order), so a lower-priority ticket waits behind them rather than taking the room they need.
        double committed = 0;
        // Each role's model, read from the roles table once per call (M.ORCH-T1746).
        var roleModels = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in open)
        {
            if (handed.Count >= more) break;
            if (placement is not null && placement.GetValueOrDefault(item.Id) is var placedOn && placedOn != Mesh.LeafPlacement.Here)
            {
                if (placedOn is not null) placedAway.Add(placedOn);
                continue;
            }
            if (committed > 0 && RoomFor(item) is { } roomLeft && item.Estimate is { } cost && committed + cost.Fresh > roomLeft) continue;
            if (plan.OverRepoCap.Contains(item.Repo) ||
                inRepo.GetValueOrDefault(item.Repo) >= OrchestratorSettings.ForRepo(settings.RepoMaxSessions, item.Repo, int.MaxValue))
            {
                capped.Add(item.Repo);
                continue;
            }
            var role = Roles.Of(item.Role);
            if (!roleModels.TryGetValue(role, out var roleModel)) roleModels[role] = roleModel = Roles.ModelOf(store.Db, role);
            var model = ModelChoice.For(item.Ticket, item.Repo, settings, role, roleModel);
            // The plan's ticket list may be older than a `tickets ticket close` made a second ago: one closed since isn't
            // handed out to be worked twice (M.ORCH-T489), nor listed as workable without --claim (M.ORCH-T4676).
            if (!stillOpen(item.RepoPath, item.Id)) { closedSince++; continue; }
            // Nor one given a 'requires' prerequisite that's still open since (M.ORCH-T2059): the plan's links come from the
            // daemon's published snapshot, up to a tick and SnapshotFile.MaxAge behind a `tickets ticket link A requires B`.
            if (openPrerequisites(item.RepoPath, item.Id).Count > 0) { blockedSince++; continue; }
            if (!claim)
            {
                handed.Add(new Handout(item, null, null, model) { Role = role });
                inRepo[item.Repo] = inRepo.GetValueOrDefault(item.Repo) + 1;
                committed += item.Estimate?.Fresh ?? 0;
                continue;
            }
            // Worked in the repo's own checkout on main (M.ORCH-T1122): no worktree, no branch.
            var tree = item.RepoPath;
            // The plan was read before the claim: another CLI's `next --claim` may have taken it since. The check and the
            // claim are one step under the assignments lock; only the (stale) assignment the plan saw may be replaced.
            var taken = false;
            store.UpdateAssignments(all =>
            {
                if (all.Any(a => a.TicketId == item.Id && a != item.Assignment)) { taken = true; return; }
                all.RemoveAll(a => a.TicketId == item.Id);
                all.Add(new Assignment(item.Id, item.Repo, tree, Providers.Claude, nowUtc, true) { Cli = cli, CliSession = self, Model = model.Model, Account = AccountDirs.Normalize(login), Role = role });
            });
            if (taken) { claimedElsewhere++; continue; }
            // M.ORCH-T2565: in a mesh the claim also has to be granted in the shared database, so no CLI on another machine works it
            // too; refused there (or the database unreachable), this machine's claim is undone and the ticket isn't handed out.
            if (meshClaim?.Invoke(item) is { } meshRefused)
            {
                store.UpdateAssignments(all => all.RemoveAll(a => a.TicketId == item.Id && a.Cli == cli && a.CliSession == self));
                meshWhy = meshRefused;
                claimedElsewhere++;
                if (Mesh.MeshLeases.IsUnreachable(meshRefused)) break;
                continue;
            }
            // Who works it, for Tickets Desktop's link back (M.ORCH-T766): best effort, never holds up the claim.
            Tickets.TicketWorking.Set(Path.GetDirectoryName(item.RepoPath), item.Id, login, self);
            var carried = orphans.TryGetValue(item.Id, out var orphan) && orphan.State == OrphanRecord.HandedBack ? OrphanWatch.CarryForward(orphan) : "";
            // M.ORCH-T1633: on the remote host with branch builds on, on its own work branch in a worktree of its own; the claim
            // still names the repo's checkout, as every claim does.
            var onBranch = BranchWorkFor(settings, topology, store, item);
            // M.ORCH-T1676: its own scratch dir, registered in the resource ledger and named in its prompt as ORCH_SCRATCH; none (the
            // seam not given, or it couldn't be made) leaves the prompt as it was.
            var scratch = scratchFor?.Invoke(item);
            handed.Add(new Handout(item, onBranch?.Worktree ?? tree, carried + PromptFor(item, tree, mainlineOf(item.RepoPath), model, onBranch, scratch), model)
                { Branch = onBranch?.Branch, Scratch = scratch, Role = role });
            inRepo[item.Repo] = inRepo.GetValueOrDefault(item.Repo) + 1;
            committed += item.Estimate?.Fresh ?? 0;
        }
        return (handed, handed.Count > 0 ? null
            : capped.Count > 0 ? $"{string.Join(", ", capped)} {(capped.Count == 1 ? "is" : "are")} at the cap you set (settings --repo-sessions or --repo-cap); nothing else is ready"
            : meshWhy is not null ? meshWhy + "; nothing else is ready"
            : placedAway.Count > 0 ? $"the ready tickets are placed on {string.Join(", ", placedAway.Order(StringComparer.OrdinalIgnoreCase))}, " +
                "whose share and headroom have more room; nothing else is ready here"
            : claimedElsewhere > 0 ? "another CLI claimed them first; nothing else is ready"
            : closedSince > 0 ? "they were closed since the queue was read; nothing else is ready"
            : blockedSince > 0 ? "they now require other open tickets (linked since the queue was read); nothing else is ready"
            : placement is not null ? "no node has RAM and CPU headroom for another ticket (settings: mesh placement free RAM floor and CPU ceiling); run it again in a few minutes"
            : "nothing else fits what's left before the reset (see orchestrator queue)",
            handed.Count > 0 ? null
            : capped.Count > 0 ? NextHold.Skipped
            : meshWhy is not null ? NextHold.BeingWorked
            : placedAway.Count > 0 ? NextHold.Elsewhere
            : claimedElsewhere > 0 ? NextHold.BeingWorked
            : closedSince > 0 ? NextHold.Unknown
            : blockedSince > 0 ? NextHold.Blocked
            : placement is not null ? NextHold.Ram
            : NextHold.Pace);
    }

    /// <summary>The plan without the claimed tickets no subagent is on that closed since it was read, and their claims dropped
    /// from the store (M.ORCH-T3338: 15 claims on a batch one agent closed counted as unstarted, filling the CLI's share).</summary>
    internal static SchedulePlan DropClosedClaims(SchedulePlan plan, JsonStore store, Func<string, string, bool> stillOpen)
    {
        var worked = plan.Worked.Select(w => w.TicketId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var closed = plan.Queue.Where(q => q.IsAssigned && q.Assignment is { IsClaim: true } && !worked.Contains(q.Id) && !stillOpen(q.RepoPath, q.Id))
            .Select(q => q.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (closed.Count == 0) return plan;
        store.UpdateAssignments(all => all.RemoveAll(a => a.IsClaim && closed.Contains(a.TicketId)));
        return plan with { Queue = [.. plan.Queue.Where(q => !closed.Contains(q.Id))] };
    }

    /// <summary>Every claim no subagent has shown up on yet, whether or not its CLI is known (a claim made where the CLI
    /// couldn't be resolved has none); one whose CLI is known counts only while that CLI runs (M.ORCH-T732).</summary>
    internal static int UnstartedClaims(SchedulePlan plan, Func<int, bool>? cliRunning, string? login)
    {
        var worked = plan.Worked.Select(w => w.TicketId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return plan.Queue.Count(q => q.IsAssigned && q.Assignment is { IsClaim: true } a && !worked.Contains(q.Id) &&
            (a.Cli is not { } c || cliRunning?.Invoke(c) != false) &&
            (login is null || a.Account is null || string.Equals(a.Account, login, StringComparison.OrdinalIgnoreCase))); // another login's claims use its own allowance
    }

    /// <summary>Each CLI's claims (by the CLI that made them, M.ORCH-T532) that no subagent is seen working yet
    /// (<see cref="SchedulePlan.Worked"/>), not gone stale: the subagents it's about to start. A claim whose CLI is no longer
    /// running (<paramref name="cliRunning"/>) starts nothing: it isn't pending (M.ORCH-T550: a closed CLI's unstarted claims held
    /// their places until StaleAfterHours), and <see cref="AllocateWaker"/> offers it to the /allocate CLI on its repo.</summary>
    internal static IReadOnlyDictionary<int, int> PendingClaims(SchedulePlan plan, Func<int, bool>? cliRunning = null)
    {
        var worked = plan.Worked.Select(w => w.TicketId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return plan.Queue.Where(q => q.IsAssigned && q.Assignment is { IsClaim: true, Cli: { } c } && !worked.Contains(q.Id) && cliRunning?.Invoke(c) != false)
            .GroupBy(q => q.Assignment!.Cli!.Value).ToDictionary(g => g.Key, g => g.Count());
    }

    /// <summary>Whether ticket <paramref name="id"/> of the repo at <paramref name="repoPath"/> is still open right now: in the
    /// ticket database once the workspace is migrated, else in the repo's <c>docs/USER_STORIES.md</c>. True when that can't
    /// be read (the plan's own read stands).</summary>
    internal static bool StillOpen(string repoPath, string id)
    {
        try
        {
            using (var db = MindAttic.Tickets.Data.TicketsDb.OpenIfMigrated(Path.GetDirectoryName(repoPath)))
                if (db?.Ticket(id) is { } known) return known.Ticket.Status == MindAttic.Tickets.Log.TicketRules.Open;
            var stories = Path.Combine(repoPath, "docs", "USER_STORIES.md");
            return !File.Exists(stories) || !ClosedIn(File.ReadAllText(stories), id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Data.Common.DbException)
        {
            return true;
        }
    }

    /// <summary>
    /// Ticket <paramref name="id"/>'s prerequisites still open right now, read from the ticket database at claim time
    /// (M.ORCH-T2059): what it requires, what its part-of ancestors require (M.ORCH-T1909) and a part-of epic not yet approved at any depth
    /// (M.ORCH-T1210, M.ORCH-T2349), as <see cref="Scheduler"/>'s blockers judge them, an approved epic required waiting no longer (M.ORCH-T1146).
    /// The plan's own links can trail a `tickets ticket link A requires B` by a daemon tick and the published snapshot's age.
    /// Only this ticket's links and their ends are read, not the whole links table. Empty when the database can't be read or
    /// the workspace isn't migrated (the plan's own read stands).
    /// </summary>
    internal static IReadOnlyList<string> OpenPrerequisites(string repoPath, string id)
    {
        try
        {
            using var db = MindAttic.Tickets.Data.TicketsDb.OpenIfMigrated(Path.GetDirectoryName(repoPath));
            if (db is null) return [];
            bool IsOpen(string t) => db.Ticket(t) is { } known && known.Ticket.Status == MindAttic.Tickets.Log.TicketRules.Open;
            bool IsEpic(string t) => db.Labels(t).Contains(Tickets.OpenTicketSource.EpicLabel, StringComparer.OrdinalIgnoreCase);
            bool IsApproved(string t) => db.QueueState(t).Approval == MindAttic.Tickets.Data.TicketsDb.Approved;
            // Ticket t's part-of parents, read on demand, for the descendant check below (M.ORCH-T2286).
            IReadOnlyList<string> Parents(string t) =>
                [.. db.Links(t).Where(l => l.Kind == "part-of" && l.From.Equals(t, StringComparison.OrdinalIgnoreCase)).Select(l => l.To)];
            bool Under(string t, string ancestor)
            {
                var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { t };
                var up = new Stack<string>(Parents(t));
                while (up.TryPop(out var p))
                {
                    if (p.Equals(ancestor, StringComparison.OrdinalIgnoreCase)) return true;
                    if (visited.Add(p)) foreach (var q in Parents(p)) up.Push(q);
                }
                return false;
            }
            var candidates = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { id };
            var pending = new Stack<string>([id]);
            while (pending.TryPop(out var at))
            {
                var ancestor = !at.Equals(id, StringComparison.OrdinalIgnoreCase);
                foreach (var link in db.Links(at).Where(l => l.From.Equals(at, StringComparison.OrdinalIgnoreCase)))
                {
                    // An ancestor's requires link to its own part-of descendant is the split's own work, not a prerequisite
                    // handed down: counting it deadlocked a split's tasks on their parent or on each other (M.ORCH-T2286).
                    if (link.Kind == "requires") { if (!ancestor || !Under(link.To, at)) candidates.Add(link.To); }
                    else if (link.Kind == "part-of")
                    {
                        // A part-of epic at any depth blocks it until approved (M.ORCH-T2349); an ancestor's requires blocks it too.
                        if (IsEpic(link.To) && !IsApproved(link.To)) candidates.Add(link.To);
                        if (seen.Add(link.To)) pending.Push(link.To);
                    }
                }
            }
            return [.. candidates.Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(t => !t.Equals(id, StringComparison.OrdinalIgnoreCase) && IsOpen(t) && !(IsEpic(t) && IsApproved(t)))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Data.Common.DbException)
        {
            return [];
        }
    }

    private const string NeedsYouPrefix = "allocate: needs you: ";

    /// <summary>The order <c>/allocate all</c> writes: every repo with open stories.</summary>
    public const string AllRepos = "*";

    /// <summary>Whether <paramref name="name"/> means every repo: <see cref="AllRepos"/>, or the word "all" as typed
    /// (<c>orchestrator next --repos all</c>, M.ORCH-T728), which a literal match would take for a repo called "all".</summary>
    public static bool IsAll(string name) => name.Trim() is var n && (n == AllRepos || n.Equals("all", StringComparison.OrdinalIgnoreCase));

    /// <summary>The names in <paramref name="names"/> that match no repo in <paramref name="snapshot"/> (M.ORCH-T728), so a
    /// typo is said as one rather than read as a repo that ran dry; "all" and "*" always match.</summary>
    public static IReadOnlyList<string> Unmatched(IEnumerable<string> names, Snapshot snapshot) =>
        [.. names.Where(n => !IsAll(n) && !snapshot.Repos.Any(r => Named([n], r.Name)))];

    /// <summary>Narrows <paramref name="repos"/> (names, wildcards, "*") to what the CLI's /crossrepo list names (M.ORCH-T1258):
    /// /allocate -repo=Unity.* with /crossrepo Unity.A works Unity.A only. Each requested repo is expanded against the workspace
    /// and kept when <paramref name="crossRepo"/> names it or it is the CLI's own repo (<paramref name="own"/>); with no
    /// /crossrepo list (null) nothing is narrowed.</summary>
    public static IReadOnlyList<string> WithinCrossRepo(IReadOnlyList<string> repos, IReadOnlyList<string>? crossRepo, string? own, Snapshot snapshot)
    {
        if (crossRepo is null || crossRepo.Count == 0) return repos;
        return [.. snapshot.Repos.Select(r => r.Name)
            .Where(n => Named(repos, n) && (Named(crossRepo, n) || (own is not null && n.Equals(own, StringComparison.OrdinalIgnoreCase))))];
    }

    /// <summary>The alert text when <paramref name="line"/> is one of <see cref="Tick"/>'s "needs you" lines; null for any other
    /// (a started line can carry "needs you" inside its ticket summary).</summary>
    public static string? NeedsYou(string line) =>
        line.StartsWith(NeedsYouPrefix, StringComparison.Ordinal) ? line[NeedsYouPrefix.Length..] : null;

    /// <summary>Whether the ticket table in <paramref name="stories"/> has <paramref name="id"/> closed (or wont-do).</summary>
    internal static bool ClosedIn(string stories, string id) =>
        stories.Split('\n').Any(l => l.TrimStart().StartsWith($"| {id} |", StringComparison.Ordinal) &&
            l.Split('|').Select(c => c.Trim()).ElementAtOrDefault(4) is "closed" or "wont-do");

    /// <summary>Why the pace can't afford another story right now; null when it can.</summary>
    internal static string? PaceHold(SchedulePlan plan, Snapshot snapshot) =>
        plan.Pace is { Mode: PaceMode.Over or PaceMode.Coast } p ? $"pace: {p.Note}"
        : snapshot.Budget is { Level: BudgetLevel.Over } b ? $"budget at {b.WorstPercent:0}%"
        : null;

    /// <summary>The repos whose own CLI (not one of the agents) is mid-turn, or ended a turn within <paramref name="window"/>
    /// (<see cref="OrchestratorSettings.AllocateHandMinutes"/>), so a pause between your prompts doesn't hand the repo to allocate.</summary>
    internal HashSet<string> ByHand(DateTime nowUtc, Snapshot snapshot, TimeSpan window) =>
        sessions.Load().Where(s => s.Pid is { } p && Alive(p) && !IsAgent(p) && (!s.Idle || nowUtc - s.TurnUtc < window))
            .Select(s => RepoFor(s.Cwd, snapshot)?.Name).OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The repo a CLI runs in: its root or a folder under it (never a worktree, which lives elsewhere).</summary>
    public static RepoStatus? RepoFor(string? cwd, Snapshot snapshot)
    {
        if (string.IsNullOrEmpty(cwd)) return null;
        var dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cwd));
        return snapshot.Repos.Where(r => r.Path.Length > 0).FirstOrDefault(r =>
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(r.Path));
            return dir.Equals(root, StringComparison.OrdinalIgnoreCase) || dir.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
        });
    }

    /// <summary>The repos <c>orchestrator next</c> takes from when none are named: the repo of <paramref name="cwd"/>, or at the
    /// workspace root every repo (M.ORCH-T5592), whose own queue would otherwise read as dry over full child repos.</summary>
    public static IReadOnlyList<string> DefaultRepos(string? cwd, Snapshot snapshot) =>
        RepoFor(cwd, snapshot) is not { } here ? [] : here.Name == StatusAggregator.WorkspaceRootName ? [AllRepos] : [here.Name];

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="repo"/> is one of <paramref name="names"/>: a name, or a wildcard (<c>*</c>, <c>?</c>)
    /// such as <c>GTFO.*</c> for every repo whose name starts <c>GTFO.</c> (M.ORCH-T165); <c>*</c> or "all" alone is every repo.</summary>
    public static bool Named(IEnumerable<string> names, string repo) =>
        names.Any(n => IsAll(n) || System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(n.Trim(), repo, ignoreCase: true));
}
