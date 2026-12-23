using MindAttic.SideBar.Activity;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Foreman;

/// <summary>
/// The Foreman's acting half (M.ORCH-T5554), used only while its mode is on: turns /allocate on in an idle CLI that has work and queues
/// it one prompt, as <see cref="MachinePrompts.Foreman"/>, which <see cref="PromptQueueDelivery"/> types once it is safe to. At most
/// <see cref="OrchestratorSettings.ForemanStartsPerMinute"/>, each only while <see cref="NodeAdmission"/> admits it; a CLI is
/// prompted again only after its cool-down, and after a prompt that led to no claim, or only to claims it released, after a back-off
/// that doubles. A prompt still queued is withdrawn once its CLI is anything but idle. What it did to each CLI is in the <c>foreman</c> row, so a daemon started
/// again carries on from it.
/// </summary>
/// <param name="replica">The shared UI state holding the prompt queues.</param>
/// <param name="allocate">Turns /allocate on in a CLI as the Foreman's; false when it couldn't, or you turned it off there.</param>
/// <param name="say">What it did, for the log.</param>
public sealed class ForemanHands(MeshUiReplica replica, JsonStore store, Func<int, IReadOnlyList<string>, bool> allocate, Action<string> say)
{
    /// <summary>Whether this machine has room for one more now, and why not (seam).</summary>
    internal Func<OrchestratorSettings, DateTime, (bool Admits, string Why)> Admit { get; init; } =
        (s, now) => NodeAdmission.Admit(s, now) is { Admits: false } no ? (false, no.Why) : (true, "");

    /// <summary>Why a session's machine-made prompt waits to be typed; null when it doesn't (<see cref="PromptQueueDelivery.Waiting"/>).</summary>
    public Func<string, string?> Waiting { get; init; } = _ => null;

    /// <summary>Sends the queue's changes to the other machines, run after a pass that made any.</summary>
    public Action Flush { get; init; } = () => { };

    /// <summary>The last prompt to one CLI.</summary>
    private sealed class Sent
    {
        public int Pid;
        public string? Item;
        public IReadOnlyList<string> Tickets = [];
        public string? Ticket;
        public bool OwnClaims;
        public DateTime QueuedUtc;
        /// <summary>When it was seen gone from the queue, so typed; null while it waits there.</summary>
        public DateTime? TypedUtc;
        /// <summary>Whether what came of it is known.</summary>
        public bool Settled;
        /// <summary>What it claimed since, until it's known whether it worked any of it or released it all (M.ORCH-T5582).</summary>
        public readonly HashSet<string> Took = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>How many prompts in a row led to no work.</summary>
        public int Failures;
        /// <summary><see cref="Failures"/> before this prompt led to a claim.</summary>
        public int Before;
        public string Result = "";
    }

    private readonly Dictionary<string, Sent> sent = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DateTime> starts = [];
    private bool seeded, changed;

    /// <summary>The ticket each CLI was last prompted for, while what came of it isn't known: not for another CLI meanwhile.</summary>
    public IReadOnlyDictionary<string, string> Outstanding =>
        sent.Where(s => s.Value is { Settled: false, Ticket: not null }).DistinctBy(s => s.Value.Ticket, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(s => s.Value.Ticket!, s => s.Key, StringComparer.OrdinalIgnoreCase);

    /// <summary>Withdraws the prompts of CLIs that are no longer idle, and notes which prompts were typed and which led to a claim.</summary>
    public void Follow(IReadOnlyList<ForemanVerdict> verdicts, SchedulePlan plan, DateTime nowUtc)
    {
        if (!seeded) Seed(verdicts, nowUtc);
        var rows = replica.Rows;
        foreach (var gone in sent.Keys.Where(k => !verdicts.Any(v => v.HostSession.Equals(k, StringComparison.OrdinalIgnoreCase))).ToList()) sent.Remove(gone);
        foreach (var v in verdicts)
        {
            var mine = PromptQueue.Items(rows, v.HostSession).Where(i => i.By == MachinePrompts.Foreman).ToList();
            var last = sent.GetValueOrDefault(v.HostSession);
            // Another Claude process in the same host: what was said to the last one is nothing to it.
            if (last is not null && v.Pid is { } pid && last.Pid != pid) { Withdraw(v.HostSession, mine); sent.Remove(v.HostSession); continue; }
            if (v.State != ForemanState.Idle)
            {
                if (Withdraw(v.HostSession, mine) && last is { Settled: false })
                    (last.Settled, last.Result) = (true, "withdrawn: " + (v.Reason is { } r ? ForemanLoop.InWords(r) : "it went to work before it was typed"));
            }
            if (last is null) continue;
            if (last.Took.Count > 0)
            {
                last.Took.UnionWith(NewClaims(last, v, plan));
                if (plan.Worked.Any(w => w.AgentId is not null && last.Took.Contains(w.TicketId))) last.Took.Clear();
            }
            if (last.Settled) continue;
            if (last.TypedUtc is null && !mine.Any(i => i.Id == last.Item)) (last.TypedUtc, last.Result) = (nowUtc, "typed");
            if (last.TypedUtc is not null && Claimed(last, v, plan) is { } ticket)
            {
                (last.Settled, last.Before, last.Failures, last.Result) = (true, last.Failures, 0, $"it took {ticket}");
                last.Took.UnionWith(NewClaims(last, v, plan));
            }
        }
    }

    /// <summary>What the last <c>foreman</c> row says of each CLI still open, and any prompt an earlier daemon left queued.</summary>
    private void Seed(IReadOnlyList<ForemanVerdict> verdicts, DateTime nowUtc)
    {
        if (store.Has(ForemanLoop.StateName))
        {
            // Until it can be read nothing is known of the cool-downs, so nothing is done: the pass fails and is tried again.
            if (!store.TryLoad<ForemanStatus>(ForemanLoop.StateName, out var row)) throw new IOException("the foreman row couldn't be read");
            foreach (var c in row.Clis.Where(c => c is { PromptedUtc: not null, Pid: not null } && verdicts.Any(v => v.Pid == c.Pid && v.HostSession.Equals(c.Session, StringComparison.OrdinalIgnoreCase))))
            {
                sent[c.Session] = new Sent { Pid = c.Pid!.Value, QueuedUtc = c.PromptedUtc!.Value, Failures = c.Failures, Settled = true, Result = c.Result ?? "" };
                if (nowUtc - c.PromptedUtc.Value < TimeSpan.FromMinutes(1)) starts.Add(c.PromptedUtc.Value);
            }
        }
        var rows = replica.Rows;
        foreach (var v in verdicts.Where(v => v.Pid is not null))
            if (PromptQueue.Items(rows, v.HostSession).FirstOrDefault(i => i.By == MachinePrompts.Foreman) is { } left)
            {
                if (!sent.TryGetValue(v.HostSession, out var last)) sent[v.HostSession] = last = new Sent { Pid = v.Pid!.Value };
                (last.Item, last.QueuedUtc, last.Settled, last.Result) = (left.Id, left.At, false, "queued");
            }
        seeded = true;
    }

    private bool Withdraw(string session, IReadOnlyList<QueuedPrompt> items)
    {
        var any = false;
        foreach (var i in items) any |= PromptQueue.Cancel(replica, session, i.Id);
        changed |= any;
        return any;
    }

    /// <summary>The ticket <paramref name="last"/> led its CLI to claim, or of its own that is worked now; null for none seen.</summary>
    private static string? Claimed(Sent last, ForemanVerdict v, SchedulePlan plan) =>
        last.OwnClaims && plan.Worked.FirstOrDefault(w => last.Tickets.Contains(w.TicketId, StringComparer.OrdinalIgnoreCase)) is { } worked ? worked.TicketId
            : NewClaims(last, v, plan).FirstOrDefault();

    private static IEnumerable<string> NewClaims(Sent last, ForemanVerdict v, SchedulePlan plan) =>
        plan.Queue.Where(q => q.Assignment is { } a && IsNew(a, last, v)).Select(q => q.Id);

    private static bool IsNew(Assignment a, Sent last, ForemanVerdict v) =>
        a.StartedUtc >= last.QueuedUtc && (a.Cli == last.Pid || (v.SessionId is not null && a.CliSession == v.SessionId));

    /// <summary>Hands out the work: <paramref name="due"/>, longest idle first, each answered with why it got no prompt now (null: it
    /// was just queued one).</summary>
    public IReadOnlyDictionary<string, (string Reason, string? Why)> Act(IReadOnlyList<ForemanLoop.Due> due, Snapshot snapshot, SchedulePlan plan,
        OrchestratorSettings settings, DateTime nowUtc)
    {
        var waits = new Dictionary<string, (string, string?)>(StringComparer.OrdinalIgnoreCase);
        starts.RemoveAll(s => nowUtc - s >= TimeSpan.FromMinutes(1));
        foreach (var d in due)
            if (Hand(d, snapshot, plan, settings, nowUtc) is { } wait) waits[d.Host.Id] = wait;
        if (changed) Flush();
        changed = false;
        return waits;
    }

    private (string Reason, string? Why)? Hand(ForemanLoop.Due d, Snapshot snapshot, SchedulePlan plan, OrchestratorSettings settings, DateTime nowUtc)
    {
        var (session, pid) = (d.Host.Id, d.Verdict.Pid!.Value);
        var queue = PromptQueue.Items(replica, session);
        var mine = queue.Where(i => i.By == MachinePrompts.Foreman).ToList();
        var last = sent.GetValueOrDefault(session);
        if (d.Ticket is null)
        {
            // Held by its login's pace, the machine or your settings since, or the ticket went elsewhere.
            if (Withdraw(session, mine) && last is { Settled: false }) (last.Settled, last.Result) = (true, "withdrawn: " + (d.Offer.Why ?? "nothing left to hand it"));
            // Its last prompt is still judged, so the ticket named in it is free for another CLI.
            else if (!(last is { OwnClaims: true } && d.Offer.OwnClaims)) Judge(d, last, snapshot, settings, nowUtc);
            return d.Offer.Hold is { } hold ? (hold.ToString(), d.Offer.Why) : null;
        }
        if (mine.Count > 0) return ("Queued", Waiting(session) ?? "its prompt is queued");
        if (queue.Count > 0) return ("Queued", "a prompt is queued for it already");
        // The pace and the tickets it was decided on may be long gone while the daemon's loop is held up.
        if (nowUtc - snapshot.TakenUtc > Budget.RateLimitStatusWriter.GateStale) return ("StalePlan", "the daemon's reading of the tickets and the pace is old");

        var cooldown = OrchestratorSettings.SecondsSpan(settings.ForemanCooldownSeconds);
        if (Judge(d, last, snapshot, settings, nowUtc) is { } wait) return ("Typed", wait);
        if (last is not null)
        {
            var until = last.QueuedUtc + (last.Failures > 0 && BackOff(last.Failures, settings) is var off && off > cooldown ? off : cooldown);
            if (nowUtc < until)
                return (last.Failures > 0 ? "BackOff" : "CoolDown", $"it was last prompted at {last.QueuedUtc.ToLocalTime():HH:mm:ss}, so not again before {until.ToLocalTime():HH:mm:ss}");
        }
        if (starts.Count >= Math.Max(0, settings.ForemanStartsPerMinute)) return ("StartRate", $"{settings.ForemanStartsPerMinute} CLIs were set to work in the last minute");
        if (Admit(settings, nowUtc) is { Admits: false } full) return (nameof(NextHold.Ram), full.Why);

        var text = d.Offer.OwnClaims
            ? AllocateWaker.ClaimsPrompt([.. plan.Queue.Where(q => q.Assignment is not null && d.Offer.Tickets.Contains(q.Id, StringComparer.OrdinalIgnoreCase))])
            : AllocateWaker.Prompt(d.Offer.Repos, d.Offer.Tickets);
        if (!allocate(pid, d.Offer.Repos)) return ("AllocateMark", "its /allocate couldn't be turned on, or was just turned off");
        var item = PromptQueue.Add(replica, session, text, MachinePrompts.Foreman, nowUtc);
        changed = true;
        starts.Add(nowUtc);
        sent[session] = new Sent
        {
            Pid = pid, Item = item.Id, Ticket = d.Ticket, Tickets = d.Offer.Tickets, OwnClaims = d.Offer.OwnClaims, QueuedUtc = nowUtc,
            Failures = last?.Failures ?? 0, Result = "queued",
        };
        return null;
    }

    /// <summary>Settles what the last prompt to an idle CLI led to, once its turn has ended: work, no claim, or claims it only released
    /// (M.ORCH-T5582), which count as a prompt that led to no work. Answers what it still waits for; null for nothing.</summary>
    private string? Judge(ForemanLoop.Due d, Sent? last, Snapshot snapshot, OrchestratorSettings settings, DateTime nowUtc)
    {
        if (last is not { TypedUtc: { } typed } || (last.Settled && last.Took.Count == 0)) return null;
        if (d.Verdict.IdleSinceUtc <= typed && nowUtc - typed < OrchestratorSettings.SecondsSpan(settings.ForemanCooldownSeconds)) return "its prompt was just typed";
        // Judged only on a plan made since its turn ended, so a claim made in it isn't missed.
        if (snapshot.TakenUtc <= d.Verdict.IdleSinceUtc) return "waiting to see what its prompt led to";
        var released = ReleasedTickets.By(store, last.Pid, d.Verdict.SessionId).Where(r => r.AtUtc >= last.QueuedUtc)
            .Select(r => r.TicketId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var claims = last.Settled ? last.Took : last.OwnClaims ? last.Tickets.ToHashSet(StringComparer.OrdinalIgnoreCase) : released;
        var gaveBack = claims.Count > 0 && released.IsSupersetOf(claims);
        // An own claim it has started and finished is no longer one it could be told to start.
        var took = last.Settled || (last.OwnClaims ? !d.Offer.OwnClaims || !d.Offer.Tickets.Intersect(last.Tickets, StringComparer.OrdinalIgnoreCase).Any()
            : store.LoadAssignments().Any(a => IsNew(a, last, d.Verdict)));
        if (took && !(gaveBack && (last.Settled || last.OwnClaims)))
        {
            if (!last.Settled) (last.Settled, last.Failures, last.Result) = (true, 0, "it took the work");
            last.Took.Clear();
            return null;
        }
        last.Failures = (last.Settled ? last.Before : last.Failures) + 1;
        last.Settled = true;
        last.Took.Clear();
        last.Result = (gaveBack ? $"it released {string.Join(", ", claims)} and worked nothing" : "it claimed nothing") + $" ({last.Failures} in a row)";
        say($"foreman: the prompt to the CLI in {d.Offer.Repos.FirstOrDefault()} ({d.Host.Id}) led to no work: {last.Result}; it's left alone until {(last.QueuedUtc + BackOff(last.Failures, settings)).ToLocalTime():HH:mm:ss}");
        return null;
    }

    /// <summary>How long after a prompt a CLI is left alone once <paramref name="failures"/> in a row led to no claim: doubling from
    /// <see cref="OrchestratorSettings.ForemanBackoffSeconds"/> to <see cref="OrchestratorSettings.ForemanBackoffMaxSeconds"/>.</summary>
    internal static TimeSpan BackOff(int failures, OrchestratorSettings settings) => OrchestratorSettings.SecondsSpan(
        Math.Min(settings.ForemanBackoffSeconds * Math.Pow(2, Math.Clamp(failures - 1, 0, 30)), Math.Max(settings.ForemanBackoffSeconds, settings.ForemanBackoffMaxSeconds)));

    /// <summary><paramref name="cli"/> with its last prompt and what came of it.</summary>
    public ForemanCli With(ForemanCli cli) => sent.TryGetValue(cli.Session, out var s) && s.Pid == cli.Pid
        ? cli with { PromptedUtc = s.QueuedUtc, Result = s.Result, Failures = s.Failures } : cli;

    /// <summary>
    /// Undoes what a Foreman switched off leaves behind: its prompts still queued for <paramref name="sessions"/> are withdrawn, and
    /// /allocate winds down in each CLI it turned it on in (one you have since typed /allocate in is yours). Answers false when some of
    /// it couldn't be done, to try again.
    /// </summary>
    public static bool StandDown(MeshUiReplica replica, IEnumerable<string> sessions, ContextCycler cycler, Action<string> say)
    {
        var rows = replica.Rows;
        var withdrawn = 0;
        foreach (var session in sessions)
            foreach (var item in PromptQueue.Items(rows, session).Where(i => i.By == MachinePrompts.Foreman))
                if (PromptQueue.Cancel(replica, session, item.Id)) withdrawn++;
        var mine = CliMarks.Read(cycler.Directory, CliMarks.Foreman, out var all);
        var on = CliMarks.Read(cycler.Directory, CliMarks.Allocate, out var known);
        var (wound, done) = (0, all && known);
        foreach (var pid in mine.Keys.Where(on.ContainsKey))
            if (CliMarks.SetAllocateAsForeman(cycler.Directory, pid, null)) wound++;
            else done = false;
        if (withdrawn + wound > 0) say($"foreman: switched off: {withdrawn} queued prompts withdrawn, /allocate winds down in the {wound} CLIs it turned it on in");
        return done;
    }
}
