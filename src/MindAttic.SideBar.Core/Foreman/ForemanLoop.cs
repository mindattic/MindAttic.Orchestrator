using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Foreman;

/// <summary>
/// The Foreman's pass over the CLIs this machine hosts (M.ORCH-T5553): each one's <see cref="ForemanVerdict"/>, then for each idle past
/// <see cref="OrchestratorSettings.ForemanActAfterSeconds"/>, longest first, what it would be handed (<see cref="CliWork"/>, on the
/// daemon's latest snapshot and plan; it makes none of its own), written to the <see cref="StateName"/> row. Two CLIs are never named
/// the same ticket. In watch mode that is all it does; on, <paramref name="hands"/> then prompts them (M.ORCH-T5554).
/// On, <paramref name="parking"/> closes the ones long idle in dry repos and brings them back for new work (M.ORCH-T5558).
/// In either, <paramref name="reviews"/> has the repos with an open CLI reviewed (M.ORCH-T5559).
/// </summary>
public sealed class ForemanLoop(ContextCycler cycler, JsonStore store, Action<string> say, ForemanReads? reads = null, ForemanHands? hands = null,
    ForemanReview? reviews = null, ForemanParking? parking = null) : IDisposable
{
    /// <summary>The state row it writes, this machine's own.</summary>
    public const string StateName = "foreman";
    /// <summary>The daemons' lease on running it.</summary>
    public const string LeaseName = "foreman.lock";
    /// <summary>What idle time counts under while a CLI has a ticket to be handed.</summary>
    public const string Handing = "Handing";

    private readonly ForemanReads reads = reads ?? new ForemanReads(cycler, store);

    /// <summary>What a CLI would be given: the tickets <c>next</c> has for it, or (<paramref name="OwnClaims"/>) the ones it holds and
    /// hasn't started; with none, why.</summary>
    public sealed record Offer(IReadOnlyList<string> Repos, IReadOnlyList<string> Tickets, bool OwnClaims, NextHold? Hold, string? Why);

    /// <summary>One CLI idle long enough to act on.</summary>
    public sealed record Due(ForemanVerdict Verdict, TermSessionRecord Host, Offer Offer, string? Ticket);

    /// <summary>What a CLI would be given (seam; <see cref="CliWork"/>).</summary>
    internal Func<ForemanVerdict, Offer>? OfferFor { get; init; }

    private readonly Dictionary<int, DateTime> lastWorking = [];
    private readonly Dictionary<int, (SchedulePlan Plan, bool On, Offer Offer)> offers = [];
    private readonly Dictionary<string, string> said = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, double>? idleSeconds;
    private DateOnly day;
    private DateTime lastPassUtc, savedUtc;
    private string? savedKey;

    /// <summary>One pass; answers what it decided, as the row holds it.</summary>
    public ForemanStatus Tick(string mode, Snapshot snapshot, SchedulePlan plan, OrchestratorSettings settings, DateTime nowUtc)
    {
        var readings = reads.Read(settings, nowUtc) with { LastWorkingUtc = lastWorking };
        var verdicts = ForemanVerdict.Judge(readings, OrchestratorSettings.SecondsSpan(settings.ForemanWakeWaitSeconds),
            OrchestratorSettings.MinutesSpan(settings.ParkWakeGraceMinutes, ParkCheck.WakeGrace), nowUtc);
        return Pass(mode, verdicts, readings.Sessions, snapshot, plan, settings, nowUtc);
    }

    /// <summary>The pass once every CLI is judged (<see cref="Tick"/> without the reading).</summary>
    internal ForemanStatus Pass(string mode, IReadOnlyList<ForemanVerdict> verdicts, IReadOnlyList<TermSessionRecord> hosts, Snapshot snapshot,
        SchedulePlan plan, OrchestratorSettings settings, DateTime nowUtc)
    {
        // Before anything is decided: a row that can't be read must not be written over without its reviews.
        reviews?.Load();
        foreach (var v in verdicts.Where(v => v is { State: ForemanState.Working, Pid: not null })) lastWorking[v.Pid!.Value] = nowUtc;
        var here = verdicts.Select(v => v.Pid).OfType<int>().ToHashSet();
        foreach (var gone in lastWorking.Keys.Where(p => !here.Contains(p)).ToList()) lastWorking.Remove(gone);
        foreach (var gone in offers.Keys.Where(p => !here.Contains(p)).ToList()) offers.Remove(gone);

        var acting = mode == ForemanModes.On ? hands : null;
        acting?.Follow(verdicts, plan, nowUtc);
        var due = Decide(verdicts, hosts, snapshot, plan, settings, acting?.Outstanding, nowUtc);
        var waits = acting?.Act(due, snapshot, plan, settings, nowUtc);
        if (mode == ForemanModes.On) parking?.Tick(due, snapshot, plan, settings, nowUtc);
        var byHost = due.ToDictionary(d => d.Host.Id, StringComparer.OrdinalIgnoreCase);
        var clis = verdicts.OrderBy(v => v.IdleSinceUtc ?? DateTime.MaxValue).ThenBy(v => v.HostSession, StringComparer.Ordinal)
            .Select(v => Row(v, byHost.GetValueOrDefault(v.HostSession)))
            .Select(c => waits?.TryGetValue(c.Session, out var wait) == true ? c with { Reason = wait.Reason, Why = wait.Why } : c)
            .Select(c => acting?.With(c) ?? c).ToList();
        Count(clis, settings, nowUtc);
        foreach (var c in clis) Say(c, mode);
        foreach (var gone in said.Keys.Where(k => !clis.Any(c => c.Session.Equals(k, StringComparison.OrdinalIgnoreCase))).ToList()) said.Remove(gone);
        lastPassUtc = nowUtc;
        var reviewed = reviews?.Tick(mode, verdicts, hosts, snapshot, plan, settings, nowUtc) ?? [];

        var status = new ForemanStatus { Mode = mode, AtUtc = nowUtc, Clis = clis, Day = day, IdleSecondsByReason = new Dictionary<string, double>(idleSeconds!), Reviews = reviewed };
        var key = mode + "|" + string.Join("|", clis.Select(Key)) + "|" + string.Join("|", reviewed.Select(r => $"{r.Repo}/{r.AtUtc:O}/{r.Dry}/{r.Problem}"));
        if (key != savedKey || nowUtc - savedUtc >= ActivityTunables.StatusHeartbeat)
        {
            store.Save(StateName, status);
            (savedKey, savedUtc) = (key, nowUtc);
        }
        return status;
    }

    /// <summary>Whether the last pass was made with the mode on, so what it did is still to be undone. A row that can't be read throws,
    /// to be tried again.</summary>
    public static bool WasOn(JsonStore store) => store.Has(StateName)
        && (store.TryLoad<ForemanStatus>(StateName, out var was) ? was.Mode == ForemanModes.On : throw new IOException("the foreman row couldn't be read"));

    /// <summary>Marks the row on before anything is done under it, so a daemon that ends midway leaves what it did to be undone.</summary>
    public static void SaveOn(JsonStore store, DateTime nowUtc)
    {
        if (WasOn(store)) return;
        var was = store.Has(StateName) ? store.Load<ForemanStatus>(StateName) : new();
        store.Save(StateName, was with { Mode = ForemanModes.On, AtUtc = nowUtc });
    }

    /// <summary>Marks the row off when it says otherwise: what a mode switched off leaves behind.</summary>
    public static void SaveOff(JsonStore store, DateTime nowUtc)
    {
        if (!store.Has(StateName) || !store.TryLoad<ForemanStatus>(StateName, out var was) || was.Mode == ForemanModes.Off) return;
        store.Save(StateName, was with { Mode = ForemanModes.Off, AtUtc = nowUtc, Clis = [] });
    }

    /// <summary>The CLIs idle past the act-after time, longest first, each with what it would be handed.</summary>
    private List<Due> Decide(IReadOnlyList<ForemanVerdict> verdicts, IReadOnlyList<TermSessionRecord> hosts, Snapshot snapshot, SchedulePlan plan,
        OrchestratorSettings settings, IReadOnlyDictionary<string, string>? outstanding, DateTime nowUtc)
    {
        var after = OrchestratorSettings.SecondsSpan(settings.ForemanActAfterSeconds);
        var idle = verdicts.Where(v => v is { State: ForemanState.Idle, Pid: not null, IdleSinceUtc: { } since } && nowUtc - since >= after).OrderBy(v => v.IdleSinceUtc).ToList();
        if (idle.Count == 0) return [];
        var byId = hosts.ToDictionary(h => h.Id, StringComparer.OrdinalIgnoreCase);
        CliWork? work = null;
        var due = new List<Due>();
        var promised = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in idle)
        {
            var (pid, host) = (v.Pid!.Value, byId[v.HostSession]);
            // Worked out once for each plan the daemon makes: nothing it reads changes between two.
            if (!offers.TryGetValue(pid, out var kept) || !ReferenceEquals(kept.Plan, plan))
            {
                if (OfferFor is not null) kept = (plan, false, OfferFor(v));
                else
                {
                    work ??= new CliWork(cycler, store, plan, settings, nowUtc, snapshot);
                    kept = (plan, work.Pilots.ContainsKey(pid), OfferOf(work, plan, pid, v, host, snapshot, settings));
                }
                offers[pid] = kept;
            }
            var offer = kept.Offer;
            // One another CLI was just prompted for isn't free until it's known whether that CLI claimed it.
            var ticket = offer.Tickets.FirstOrDefault(t => !promised.Contains(t)
                && (outstanding?.TryGetValue(t, out var to) != true || to!.Equals(v.HostSession, StringComparison.OrdinalIgnoreCase)));
            if (ticket is not null) promised.Add(ticket);
            else if (offer.Tickets.Count > 0) offer = offer with { Tickets = [], Hold = NextHold.BeingWorked, Why = "what's left for it goes to a CLI idle longer" };
            due.Add(new(v, host, offer, ticket));
        }
        return due;
    }

    private static Offer OfferOf(CliWork work, SchedulePlan plan, int pid, ForemanVerdict v, TermSessionRecord host, Snapshot snapshot, OrchestratorSettings settings)
    {
        // You set an idle CLI to stop and ask rather than carry on.
        if (!settings.KeepGoing) return new([], [], false, NextHold.Paused, "keep going is off in the settings");
        var configDir = v.SessionId is null ? host.ConfigDir : null;
        // The repo it was opened in stands in until it has recorded a session.
        var repos = work.ReposOf(pid) is { Count: > 0 } known ? known : Allocate.RepoFor(host.Cwd, snapshot) is { } here ? [here.Name] : [];
        // What it claimed and nothing works comes before anything new: the CLI has nothing running, so neither has the claim.
        var worked = plan.Worked.Select(w => w.TicketId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var claims = plan.Queue.Where(q => q.IsAssigned && q.Moving is null && q.Assignment is { Worktree: true, Pilot: null } a
            && (a.Cli == pid || (v.SessionId is not null && a.CliSession == v.SessionId)) && !worked.Contains(q.Id)).Select(q => q.Id).ToList();
        if (claims.Count > 0 && settings.Allocate)
        {
            var own = work.PlanOf(pid, configDir).Plan;
            // Unpaced there is no allowance to be over.
            return own.Stopped || own.AllowancePace is { SubagentAllowance: { } allowed } pace && (allowed <= pace.Subagents || pace.CoolOffPercent is not null)
                ? new(repos, [], true, NextHold.Pace, "its login has no room for the tickets it holds")
                : new(repos, claims, true, null, null);
        }
        var answer = work.For(pid, repos, configDir);
        return new(repos, answer.Tickets, false, answer.Hold, answer.Why);
    }

    private ForemanCli Row(ForemanVerdict v, Due? due) => new()
    {
        Session = v.HostSession, Pid = v.Pid, Repo = due?.Offer.Repos.FirstOrDefault() ?? v.Repo, IdleSinceUtc = v.IdleSinceUtc,
        State = v.State switch { ForemanState.Working => "working", ForemanState.Idle => "idle", _ => "left alone" },
        Reason = v.Reason?.ToString() ?? due?.Offer.Hold?.ToString(),
        Why = v.Reason is { } r ? InWords(r) : due?.Offer.Why,
        NextTicket = due?.Ticket,
    };

    /// <summary>Why a CLI is left alone, in words.</summary>
    public static string InWords(ForemanReason reason) => reason switch
    {
        ForemanReason.Asking => "it waits on an answer from you",
        ForemanReason.Goal => "it is on a /goal",
        ForemanReason.WindowStop => "its login's usage window stopped it, and it is resumed when that resets",
        ForemanReason.MovingLogin => "it is moving to another login",
        ForemanReason.OwnWake => "it scheduled its own wake, due soon",
        ForemanReason.AllocateOff => "you typed /allocate off in it",
        ForemanReason.Menu => "it is the Launcher's menu",
        ForemanReason.NotClaude => "no Claude CLI runs in it",
        _ => "its state couldn't be read",
    };

    /// <summary>Adds what this pass saw of idle time past the limit to the day's, under what keeps each CLI idle.</summary>
    private void Count(IReadOnlyList<ForemanCli> clis, OrchestratorSettings settings, DateTime nowUtc)
    {
        var today = DateOnly.FromDateTime(nowUtc.ToLocalTime());
        if (idleSeconds is null || day != today)
        {
            // A daemon restarted during the day carries on from the row.
            var kept = idleSeconds is null && store.TryLoad<ForemanStatus>(StateName, out var was) && was.Day == today ? was.IdleSecondsByReason : null;
            idleSeconds = kept is null ? [] : new(kept);
            day = today;
        }
        var step = OrchestratorSettings.SecondsSpan(settings.ForemanTickSeconds, 1);
        // After a gap (the machine slept, the mode was off) only one pass's worth is known.
        var from = nowUtc - lastPassUtc <= 3 * step ? lastPassUtc : nowUtc - step;
        var limit = OrchestratorSettings.SecondsSpan(settings.ForemanIdleLimitSeconds);
        foreach (var c in clis)
        {
            if (c.IdleSinceUtc is not { } since || since + limit >= nowUtc) continue;
            var over = (nowUtc - (since + limit > from ? since + limit : from)).TotalSeconds;
            var why = c.Reason ?? Handing;
            idleSeconds[why] = idleSeconds.GetValueOrDefault(why) + over;
        }
    }

    private static string Key(ForemanCli c) => $"{c.Session}/{c.Pid}/{c.State}/{c.Reason}/{c.NextTicket}/{c.IdleSinceUtc:O}/{c.PromptedUtc:O}/{c.Result}";

    /// <summary>Logs what was decided about an idle CLI, once until it changes.</summary>
    private void Say(ForemanCli c, string mode)
    {
        var line = c.State != "idle" ? null
            : c.NextTicket is { } t ? mode != ForemanModes.On ? $"would get {t}" : c.Reason is null ? $"is prompted for {t}" : $"waits for {t} ({c.Reason}): {c.Why}"
            : c.Reason is { } hold ? $"gets nothing ({hold}): {c.Why}" : null;
        var key = c.NextTicket + "/" + c.Reason;
        if (line is null) { said.Remove(c.Session); return; }
        if (said.TryGetValue(c.Session, out var was) && was == key) return;
        said[c.Session] = key;
        say($"foreman: the CLI in {c.Repo ?? "no repo"} ({c.Session}) is idle and {line}");
    }

    public void Dispose() => reads.Dispose();
}
