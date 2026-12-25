using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Engine;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;
using MindAttic.SideBar.Ui.Dashboard;
using MindAttic.Tickets.Data;

namespace MindAttic.SideBar.Foreman;

/// <summary>The tickets a parked CLI was started again for (M.ORCH-T5558), the <see cref="ForemanParking.StateName"/> row.</summary>
public sealed record ForemanWakes
{
    /// <summary>When each ticket woke one.</summary>
    public Dictionary<string, DateTime> Tickets { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Parks idle CLIs in dry repos (M.ORCH-T5558), used only while the Foreman's mode is on: a CLI that has been idle, and with no
/// approved work in any repo it is given work from, for <see cref="OrchestratorSettings.ForemanParkAfterMinutes"/> (0, the default:
/// never) is closed, and kept as a <see cref="ParkedCli"/> whose sidebar row resumes its conversation. Closing one can't be taken
/// back, so every check must pass and anything that can't be read keeps it open (<see cref="WhyNot"/>). At most one is parked a
/// pass, and each is asked about once a plan.
/// <para>Once work is approved there and no idle CLI is left to take it, the longest parked is started again. A ticket wakes only one,
/// ever, so a CLI that then gets no work isn't parked and woken for the same ticket again.</para>
/// </summary>
/// <param name="root">The workspace's folder, for the ticket database.</param>
public sealed class ForemanParking(ContextCycler cycler, JsonStore store, MeshUiReplica replica, Func<string> root, Action<string> say)
{
    /// <summary>The state row holding what woke parked CLIs.</summary>
    public const string StateName = "foreman-parking";

    private readonly Dictionary<string, DateTime> drySince = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SchedulePlan> asked = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> said = new(StringComparer.OrdinalIgnoreCase);
    private SchedulePlan? wokenFor;

    /// <summary>One pass over the CLIs idle long enough to act on. A failure is the caller's to log; nothing is left half parked.</summary>
    public void Tick(IReadOnlyList<ForemanLoop.Due> due, Snapshot snapshot, SchedulePlan plan, OrchestratorSettings settings, DateTime nowUtc)
    {
        // The tickets may have changed since a reading this old.
        if (nowUtc - snapshot.TakenUtc > RateLimitStatusWriter.GateStale) return;
        if (!ReferenceEquals(plan, wokenFor))
        {
            wokenFor = plan;
            Wake(due, snapshot, plan, settings, nowUtc);
        }

        var dry = due.Where(d => IsDry(d, snapshot)).ToList();
        foreach (var gone in drySince.Keys.Where(k => !dry.Any(d => d.Host.Id.Equals(k, StringComparison.OrdinalIgnoreCase))).ToList())
        {
            drySince.Remove(gone);
            asked.Remove(gone);
            said.Remove(gone);
        }
        foreach (var d in dry) drySince.TryAdd(d.Host.Id, nowUtc);
        if (settings.ForemanParkAfterMinutes <= 0) return;

        var after = TimeSpan.FromMinutes(settings.ForemanParkAfterMinutes);
        foreach (var d in dry.Where(d => nowUtc - drySince[d.Host.Id] >= after && nowUtc - d.Verdict.IdleSinceUtc >= after))
        {
            if (asked.TryGetValue(d.Host.Id, out var on) && ReferenceEquals(on, plan)) continue;
            asked[d.Host.Id] = plan;
            var why = Park(d, snapshot, plan, settings, after);
            if (why is null) return;
            if (said.TryGetValue(d.Host.Id, out var was) && was == why) continue;
            said[d.Host.Id] = why;
            say($"foreman: the CLI in {d.Offer.Repos[0]} ({d.Host.Id}) isn't parked: {why}");
        }
    }

    /// <summary>Whether no repo <paramref name="d"/>'s CLI is given work from has any approved work, all of them having been read.</summary>
    internal static bool IsDry(ForemanLoop.Due d, Snapshot snapshot) =>
        d is { Ticket: null, Offer: { OwnClaims: false, Tickets.Count: 0, Repos.Count: > 0, Hold: NextHold.NoApprovedWork } }
        && !d.Offer.Repos.Any(r => snapshot.UnknownRepos.Contains(r));

    /// <summary>Parks <paramref name="d"/>'s CLI; answers why not when it stays open.</summary>
    private string? Park(ForemanLoop.Due d, Snapshot snapshot, SchedulePlan plan, OrchestratorSettings settings, TimeSpan after)
    {
        var id = d.Host.Id;
        string? why;
        ParkedCli? cli = null;
        try { why = WhyNot(d, snapshot, plan, settings, after, out cli); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { why = $"a check failed: {ex.Message}"; }
        if (why is not null || cli is null) return why ?? "it couldn't be judged";
        if (!ParkedClis.Write(cli)) return "what resumes it couldn't be saved";
        // Saving it took a moment: asked once more, right before it is closed.
        if (LastLook(d) is { } late)
        {
            ParkedClis.Forget(id);
            return late;
        }
        var idle = DateTime.UtcNow - d.Verdict.IdleSinceUtc!.Value;
        var stopped = EngineCliOwner.Stop(id);
        if (!stopped.Ok)
        {
            ParkedClis.Forget(id);
            return $"it couldn't be closed ({stopped.Message})";
        }
        say($"foreman: parked the CLI in {string.Join(", ", d.Offer.Repos)} ({id}, pid {d.Verdict.Pid}) on {cli.Login ?? "the global login"}: idle {idle.TotalMinutes:0} min and no approved work there " +
            $"for {(DateTime.UtcNow - drySince[id]).TotalMinutes:0} min; its sidebar row resumes session {cli.SessionId}");
        return null;
    }

    private string? LastLook(ForemanLoop.Due d)
    {
        // The settings this pass was given may be minutes old: switched off since, nothing is closed.
        if (!store.TryLoadSettings(out var now) || ForemanModes.Normalize(now.ForemanMode) != ForemanModes.On || now.ForemanParkAfterMinutes <= 0) return "parking was switched off";
        if (TermSessions.Get(d.Host.Id) is not { Exited: false } host || host.HostPid != d.Host.HostPid) return "its host changed meanwhile";
        if (PromptQueue.Items(replica, d.Host.Id).Count > 0) return "a prompt is queued for it";
        return cycler.ReadTurn(d.Verdict.SessionId!, DateTime.UtcNow) is not { } turn ? "its session's state can't be read"
            : turn.Busy ? "its turn is running" : turn.Asking ? "it is waiting on you" : null;
    }

    /// <summary>
    /// The first reason <paramref name="d"/>'s CLI may not be closed; null when all of these hold, and then <paramref name="cli"/> is what
    /// resumes it: its conversation is recorded and its command can resume it; <see cref="ParkCheck"/> finds nothing running, claimed,
    /// asked, planned or unreadable; no ticket is marked as worked by it; no prompt is queued for it; no shell runs under it; no
    /// /allocate, /crossrepo or split of yours depends on it; it isn't about to be restarted; and its screen shows an empty input box
    /// nobody typed in for the whole <paramref name="after"/>.
    /// </summary>
    private string? WhyNot(ForemanLoop.Due d, Snapshot snapshot, SchedulePlan plan, OrchestratorSettings settings, TimeSpan after, out ParkedCli? cli)
    {
        cli = null;
        var (id, pid) = (d.Host.Id, d.Verdict.Pid!.Value);
        if (d.Verdict.SessionId is not { Length: > 0 } session) return "no session is recorded for it, so it can't be resumed";

        var pane = TermPaneFile.Read(id) ?? TermPaneFile.FromRecord(d.Host);
        if (pane.Elevated) return "it runs elevated, so resuming it would ask you for permission";
        if (pane.UsesApiKey) return "it bills the API key, which a resume wouldn't carry over";
        if (d.Host.Login is { } login && AccountDirs.Normalize(login) != AccountDirs.Normalize(pane.Email)) return "its login isn't the one it was opened on";
        var tab = new RestoreTab { Request = pane, SessionId = session, Login = pane.Email, HostId = id };
        if (!SessionRestoreStore.Resumes(tab)) return "its command can't resume its session";

        var queued = PromptQueue.Items(replica, id).Count;
        if (queued > 0) return $"{queued} prompt(s) are queued for it";
        if (new TermRelaunch().Pending().Contains(id, StringComparer.OrdinalIgnoreCase)) return "it is about to be restarted";
        if (WorkedBy(d, session, pane.Email ?? snapshot.GlobalEmail, snapshot, plan) is { } worked) return worked;
        if (Marked(id, pid, out var foremans) is { } marked) return marked;
        if (ProcessTree.Snapshot() is var tree && tree.Any(p => BackgroundJobs.Shells.Contains(p.Value.Exe, StringComparer.OrdinalIgnoreCase) && ProcessTree.ClaudeAncestor(p.Key, tree) == pid))
            return "a shell runs under it";

        if (ParkCheck.Scan(after, cycler, store, settings: settings, strict: true, allocateDone: foremans ? pid : null).FirstOrDefault(v => v.Pid == pid) is not { } verdict)
            return "its process wasn't found";
        if (!verdict.Safe) return string.Join("; ", verdict.Why);
        if (!string.Equals(verdict.SessionId, session, StringComparison.OrdinalIgnoreCase)) return "it changed sessions meanwhile";

        if (TermActivity.Read(DateTime.UtcNow).GetValueOrDefault(id) is not { } badge) return "its state isn't published";
        if (badge.Activity != TermActivity.Idle || badge.Subagents > 0) return $"its badge says {badge.Activity}";
        if (!string.Equals(badge.SessionId, session, StringComparison.OrdinalIgnoreCase)) return "its badge names another session";
        // As the Foreman asks before typing in it, but nobody may have typed for as long as it must have been idle.
        var probe = new QueuedPrompt("park", "", "", MachinePrompts.Foreman, DateTime.UtcNow, "");
        var quiet = settings with { ForemanTypingQuietSeconds = Math.Max(settings.ForemanTypingQuietSeconds, (int)after.TotalSeconds) };
        if (MachinePrompts.AskAsync(id, badge, probe, quiet, cycler).GetAwaiter().GetResult() is { } wait) return wait;

        cli = new ParkedCli
        {
            Id = id, Title = pane is { CustomName: { Length: > 0 } name } ? name.Trim() : d.Host.Repo ?? pane.Repo ?? d.Offer.Repos[0],
            Login = pane.Email ?? snapshot.GlobalEmail, Repos = d.Offer.Repos, SessionId = session, Request = SessionRestoreStore.ReopenRequest(tab),
            ParkedUtc = DateTime.UtcNow, IdleSinceUtc = d.Verdict.IdleSinceUtc!.Value,
        };
        return null;
    }

    /// <summary>The ticket the CLI is on by the plan or the ticket database, in words; null for none. A ticket there that names its login
    /// and no session may be its own.</summary>
    private string? WorkedBy(ForemanLoop.Due d, string session, string? login, Snapshot snapshot, SchedulePlan plan)
    {
        var mine = cycler.Load().Where(s => s.Pid == d.Verdict.Pid).Select(s => s.SessionId).Append(session).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (plan.Worked.FirstOrDefault(w => mine.Contains(w.SessionId)) is { } seen) return $"it works {seen.TicketId}";
        using var db = TicketsDb.OpenIfMigrated(root());
        if (db is null) return "who works the tickets can't be read";
        var here = snapshot.Repos.Where(r => d.Offer.Repos.Contains(r.Name, StringComparer.OrdinalIgnoreCase)).SelectMany(r => r.OpenTickets).Select(t => t.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (ticket, work) in db.WorkStates().Where(w => w.Value.IsWorking))
            if (work.Session is { } on ? mine.Contains(on) : here.Contains(ticket) && string.Equals(work.Login, login, StringComparison.OrdinalIgnoreCase))
                return $"{ticket} is marked as being worked by it";
        return null;
    }

    /// <summary>What its marks say it must stay open for; null for nothing. <paramref name="foremans"/>: its /allocate is the
    /// Foreman's own, which holds nothing once its repos are dry.</summary>
    private string? Marked(string id, int pid, out bool foremans)
    {
        foremans = CliMarks.Read(cycler.Directory, CliMarks.Foreman, out var known).ContainsKey(pid);
        if (!known) return "its marks can't be read";
        if (CliMarks.Read(cycler.Directory, CliMarks.Crossrepo, out known).ContainsKey(pid)) return "/crossrepo is on in it";
        if (!known) return "its marks can't be read";
        foreach (var kind in new[] { CliMarks.Split, CliMarks.Forward })
        {
            var marks = CliMarks.Read(cycler.Directory, kind, out known);
            if (!known) return "its marks can't be read";
            if (marks.Any(m => m.Key == pid || m.Value.Contains(id, StringComparison.OrdinalIgnoreCase))) return "work was split off from it or to it";
        }
        return null;
    }

    /// <summary>Starts the longest parked CLI again for approved work no idle CLI is there to take: one a plan.</summary>
    private void Wake(IReadOnlyList<ForemanLoop.Due> due, Snapshot snapshot, SchedulePlan plan, OrchestratorSettings settings, DateTime nowUtc)
    {
        var parked = ParkedClis.All();
        // One whose CLI still runs was saved by a daemon that ended before closing it.
        foreach (var p in parked.Where(p => TermSessions.Get(p.Id) is not null).ToList()) ParkedClis.Forget(p.Id);
        parked = [.. parked.Where(p => p.ParkedUtc < snapshot.TakenUtc && TermSessions.Get(p.Id) is null)];
        if (parked.Count == 0) return;

        ForemanWakes row = new();
        if (store.Has(StateName) && !store.TryLoad(StateName, out row)) return;
        var woke = new Dictionary<string, DateTime>(row.Tickets, StringComparer.OrdinalIgnoreCase);
        var locks = LoginLocks.Load(store);
        foreach (var p in parked)
        {
            if (AccountDirs.Normalize(p.Login) is { } email && LoginLocks.IsLocked(locks, email)) continue;
            if (TicketFor(p, due, plan, woke) is not { } ticket) continue;
            // Noted first: one that can't be noted could wake CLIs for ever.
            if (plan.UnknownRepos.Count == 0)
                foreach (var closed in woke.Keys.Except(plan.Queue.Concat(plan.AwaitingApproval).Select(q => q.Id), StringComparer.OrdinalIgnoreCase).ToList()) woke.Remove(closed);
            woke[ticket] = nowUtc;
            store.Save(StateName, new ForemanWakes { Tickets = woke });
            try
            {
                var id = ParkedClis.Resume(p.Id, request => NewCli.StartPane(store, request));
                said.Remove(p.Id);
                say($"foreman: resumed the parked CLI in {string.Join(", ", p.Repos)} ({p.Id}, now {id}) on session {p.SessionId}: {ticket} is approved and no idle CLI is there for it");
            }
            catch (InvalidOperationException ex)
            {
                woke.Remove(ticket);
                store.Save(StateName, new ForemanWakes { Tickets = woke });
                if (!said.TryGetValue(p.Id, out var was) || was != ex.Message) say($"foreman: the parked CLI in {string.Join(", ", p.Repos)} ({p.Id}) isn't resumed for {ticket} yet: {ex.Message}");
                said[p.Id] = ex.Message;
            }
            return;
        }
    }

    /// <summary>The approved ticket <paramref name="p"/> is to be woken for: one free in its repos that has woken none before, past as
    /// many as there are idle CLIs there to take them; null for none.</summary>
    internal static string? TicketFor(ParkedCli p, IReadOnlyList<ForemanLoop.Due> due, SchedulePlan plan, IReadOnlyDictionary<string, DateTime> woke)
    {
        var worked = plan.Worked.Select(w => w.TicketId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var idle = due.Count(d => d.Offer.Repos.Intersect(p.Repos, StringComparer.OrdinalIgnoreCase).Any());
        return plan.Queue.Where(q => q.MayWork && !q.IsAssigned && q.BlockedBy.Count == 0 && p.Repos.Contains(q.Repo, StringComparer.OrdinalIgnoreCase)
            && !worked.Contains(q.Id)).Skip(idle).FirstOrDefault(q => !woke.ContainsKey(q.Id))?.Id;
    }
}
