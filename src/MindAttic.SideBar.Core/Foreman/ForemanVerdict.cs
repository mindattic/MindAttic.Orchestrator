using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Foreman;

/// <summary>Where the Foreman puts one hosted CLI (M.ORCH-T5548).</summary>
public enum ForemanState
{
    /// <summary>A turn, a subagent or a background job of its is running.</summary>
    Working,
    /// <summary>Nothing of its is running and nothing says to leave it: it could be given work.</summary>
    Idle,
    /// <summary>Not working, but left as it is for a <see cref="ForemanReason"/>.</summary>
    LeftAlone,
}

/// <summary>Why the Foreman leaves a CLI alone (M.ORCH-T5548).</summary>
public enum ForemanReason
{
    /// <summary>It waits on a permission prompt or a question, or its last turn ended by asking you something.</summary>
    Asking,
    /// <summary>On a <c>/goal</c>, which keeps it going.</summary>
    Goal,
    /// <summary>Its last turn stopped for a usage window; the limit waker resumes it.</summary>
    WindowStop,
    /// <summary>On its way to another login.</summary>
    MovingLogin,
    /// <summary>A wake it scheduled itself is due soon.</summary>
    OwnWake,
    /// <summary>You typed <c>/allocate off</c> in it.</summary>
    AllocateOff,
    /// <summary>The Launcher's own menu, not a CLI.</summary>
    Menu,
    /// <summary>No Claude CLI runs in it.</summary>
    NotClaude,
    /// <summary>Its state, or its transcript, couldn't be read.</summary>
    Unreadable,
}

/// <summary>What <see cref="ForemanReads"/> read for one pass (M.ORCH-T5548), so <see cref="ForemanVerdict.Judge"/> reads nothing.</summary>
/// <param name="Sessions">The sessions this machine hosts.</param>
/// <param name="Clis">The Claude CLI in each session that has one, by host session id.</param>
/// <param name="States">The recorded session states.</param>
/// <param name="Subagents">The subagents running now.</param>
/// <param name="Background">How many background jobs each CLI (by process id) has running.</param>
/// <param name="Moving">The CLIs on their way to another login.</param>
/// <param name="AllocateOff">The CLIs you typed <c>/allocate off</c> in; null when that couldn't be read, which leaves every CLI alone.</param>
/// <param name="Wakes">The wakes each CLI that isn't in a turn still holds; null for one whose transcript couldn't be read.</param>
public sealed record ForemanReadings(
    IReadOnlyList<TermSessionRecord> Sessions,
    IReadOnlyDictionary<string, BusyClis.Proc> Clis,
    IReadOnlyList<BusyClis.State> States,
    IReadOnlyList<BusyClis.Subagent> Subagents,
    IReadOnlyDictionary<int, int> Background,
    IReadOnlySet<int> Moving,
    IReadOnlySet<int>? AllocateOff,
    IReadOnlyDictionary<int, IReadOnlyList<PendingWake>?> Wakes)
{
    /// <summary>When each CLI (by process id) was last seen working: one whose last subagent or background job just ended is idle from
    /// then, not from when its turn ended.</summary>
    public IReadOnlyDictionary<int, DateTime> LastWorkingUtc { get; init; } = new Dictionary<int, DateTime>();
}

/// <summary>
/// Whether one hosted CLI is really idle (M.ORCH-T5548), since when, and otherwise that it's working or the one reason it is left
/// alone. Idle is <see cref="BusyClis.Judge"/> counting only work that runs, so a ticket claimed and not started doesn't hide an
/// idle CLI as its badge does. A CLI that has had no turn yet is idle from its CliHost's start.
/// </summary>
/// <param name="HostSession">The CliHost session's id.</param>
/// <param name="Repo">What it was opened for.</param>
/// <param name="Pid">Its Claude process; null when none was found.</param>
/// <param name="SessionId">The Claude session it is in; null when none is recorded.</param>
/// <param name="State">Working, idle or left alone.</param>
/// <param name="Reason">Why it is left alone; null otherwise.</param>
/// <param name="IdleSinceUtc">Since when nothing of its has run; null while it works or when not known.</param>
public sealed record ForemanVerdict(string HostSession, string? Repo, int? Pid, string? SessionId, ForemanState State,
    ForemanReason? Reason = null, DateTime? IdleSinceUtc = null)
{
    private static readonly BusyScope Scope = new(Hosted: true, RunningOnly: true, SkipGoal: true);

    /// <summary>One verdict for each session that hasn't exited. <paramref name="wakeWait"/>: how soon a CLI's own wake must be due for
    /// it to be left to it; <paramref name="wakeGrace"/>: how long past its due time a wake that hasn't fired still counts.</summary>
    public static IReadOnlyList<ForemanVerdict> Judge(ForemanReadings r, TimeSpan wakeWait, TimeSpan wakeGrace, DateTime nowUtc)
    {
        // A state its CLI's start wrote names no turn yet: that CLI is at its first prompt, not unknown. The login isn't judged here,
        // so its folder is left out rather than looked up.
        var states = r.States.Select(s => s with { ConfigDir = null, Turn = s.Turn ?? (s.Unreadable ? null : "idle") }).ToList();
        var busy = BusyClis.Judge([.. r.Clis.Values.DistinctBy(p => p.Pid)], states, r.Subagents, [], self: null, new AccountDirs(), [], nowUtc, r.Background, Scope)
            .Clis.Where(c => c.Pid is not null).ToDictionary(c => c.Pid!.Value);
        return [.. r.Sessions.Where(s => !s.Exited && s.Id.Length > 0).Select(s => Of(s, r, states, busy, wakeWait, wakeGrace, nowUtc))];
    }

    private static ForemanVerdict Of(TermSessionRecord session, ForemanReadings r, IReadOnlyList<BusyClis.State> states,
        IReadOnlyDictionary<int, BusyCli> busy, TimeSpan wakeWait, TimeSpan wakeGrace, DateTime nowUtc)
    {
        ForemanVerdict Leave(ForemanReason why, int? pid = null, string? id = null, DateTime? since = null) =>
            new(session.Id, session.Repo, pid, id, ForemanState.LeftAlone, why, since);

        if (session.IsMenu) return Leave(ForemanReason.Menu);
        if (!r.Clis.TryGetValue(session.Id, out var cli) || !busy.TryGetValue(cli.Pid, out var judged)) return Leave(ForemanReason.NotClaude);
        var pid = cli.Pid;
        var state = judged.SessionId is { } id ? states.FirstOrDefault(s => !s.Unreadable && s.SessionId == id && s.Pid == pid) : null;
        if (judged.Activity == CliActivity.Working) return new(session.Id, session.Repo, pid, judged.SessionId, ForemanState.Working);

        // With no readable state of its own, one that can't be read may be its.
        if (state is null && states.Any(s => s.Unreadable && (cli.StartedUtc is not { } started || s.WrittenUtc >= started - BusyClis.StartSlack)))
            return Leave(ForemanReason.Unreadable, pid);

        var since = session.StartedUtc;
        if (state?.AtUtc is { } turn && turn > since) since = turn;
        if (r.LastWorkingUtc.TryGetValue(pid, out var worked) && worked > since) since = worked;

        ForemanReason? why =
            judged.Activity == CliActivity.OnGoal ? ForemanReason.Goal
            : judged.Activity != CliActivity.Idle ? ForemanReason.Unreadable
            : state?.AskingSinceUtc is not null || state?.EndedAskingUtc is not null ? ForemanReason.Asking
            : state?.LimitStop is not null ? ForemanReason.WindowStop
            : r.Moving.Contains(pid) ? ForemanReason.MovingLogin
            : r.AllocateOff is null ? ForemanReason.Unreadable
            : r.AllocateOff.Contains(pid) ? ForemanReason.AllocateOff
            : !r.Wakes.TryGetValue(pid, out var wakes) || wakes is null ? ForemanReason.Unreadable
            : wakes.Any(w => DueSoon(w, since, wakeWait, wakeGrace, nowUtc)) ? ForemanReason.OwnWake
            : null;
        return why is { } leave ? Leave(leave, pid, judged.SessionId, since)
            : new(session.Id, session.Repo, pid, judged.SessionId, ForemanState.Idle, IdleSinceUtc: since);
    }

    /// <summary>Whether <paramref name="wake"/> is due within <paramref name="within"/> and hasn't fired yet (a turn that ended after its
    /// due time was it). One whose time can't be read counts.</summary>
    internal static bool DueSoon(PendingWake wake, DateTime idleSinceUtc, TimeSpan within, TimeSpan grace, DateTime nowUtc)
    {
        if (wake.DueUtc is { } due) return due > idleSinceUtc && due <= nowUtc + within && nowUtc < due + grace;
        if (wake.Cron is not { } cron) return true;
        // Its schedule is in this machine's own time, by the minute.
        var first = nowUtc.ToLocalTime();
        first = first.AddTicks(-(first.Ticks % TimeSpan.TicksPerMinute));
        for (var at = first; at <= nowUtc.ToLocalTime() + within; at = at.AddMinutes(1))
            if (CronMatches(cron, at) != false) return true;
        return false;
    }

    /// <summary>Whether a five-field cron schedule runs in the minute <paramref name="at"/>; null when it can't be read.</summary>
    internal static bool? CronMatches(string cron, DateTime at)
    {
        var fields = cron.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 5) return null;
        var minute = Field(fields[0], at.Minute, 0, 59);
        var hour = Field(fields[1], at.Hour, 0, 23);
        var day = Field(fields[2], at.Day, 1, 31);
        var month = Field(fields[3], at.Month, 1, 12);
        // Sunday is 0 or 7.
        var weekday = Field(fields[4], (int)at.DayOfWeek, 0, 7);
        if (weekday == false && at.DayOfWeek == DayOfWeek.Sunday) weekday = Field(fields[4], 7, 0, 7);
        if (minute is null || hour is null || day is null || month is null || weekday is null) return null;
        // With both days given, either will do.
        var onDay = !fields[2].StartsWith('*') && !fields[4].StartsWith('*') ? day.Value || weekday.Value : day.Value && weekday.Value;
        return minute.Value && hour.Value && month.Value && onDay;
    }

    /// <summary>Whether <paramref name="value"/> is in a cron field (<c>*</c>, <c>*/n</c>, <c>a</c>, <c>a-b</c>, <c>a-b/n</c>, or a list
    /// of them); null when the field can't be read.</summary>
    private static bool? Field(string field, int value, int min, int max)
    {
        var hit = false;
        foreach (var part in field.Split(','))
        {
            var slash = part.Split('/');
            var step = 1;
            if (slash.Length > 2 || (slash.Length == 2 && (!int.TryParse(slash[1], out step) || step < 1))) return null;
            int from = min, to = max;
            if (slash[0] != "*")
            {
                var range = slash[0].Split('-');
                if (range.Length > 2 || !int.TryParse(range[0], out from)) return null;
                to = slash.Length == 2 ? max : from;
                if (range.Length == 2 && !int.TryParse(range[1], out to)) return null;
                if (from < min || to > max) return null;
            }
            hit |= value >= from && value <= to && (value - from) % step == 0;
        }
        return hit;
    }
}
