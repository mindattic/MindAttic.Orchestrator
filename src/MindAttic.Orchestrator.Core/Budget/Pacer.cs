using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Budget;

/// <summary>How the pace stands: how many session slots the burn rate allows.</summary>
public enum PaceMode
{
    /// <summary>No limit to pace against, or pacing is off: the warn line decides, as before.</summary>
    Unpaced,
    /// <summary>The burn rate fits: every session slot is available.</summary>
    Open,
    /// <summary>Burning faster than the window allows: fewer sessions until it fits again.</summary>
    Throttled,
    /// <summary>Under the limit, but not even one more session fits before the reset.</summary>
    Coast,
    /// <summary>At or past a limit.</summary>
    Over,
}

/// <summary>The disk floor's lines as the pace carries them (M.ORCH-T1692): the floor and the free GB that lifts a hold, and the
/// drive roots it watches.</summary>
public sealed record DiskFloorLines(double FloorGb, double ResumeGb, IReadOnlyList<string> Roots);

/// <summary>How fast you can spend and still reach the reset without hitting the wall, and how many sessions that allows.</summary>
public sealed record Pace(
    PaceMode Mode,
    int SessionCap,
    double SustainablePerHour,
    double RecentPerHour,
    double? PerSessionPerHour,
    string? Governing,
    DateTime? ResetUtc,
    string Note,
    string AgentNote = "")
{
    /// <summary>Whether there is a limit being paced against (any mode but <see cref="PaceMode.Unpaced"/>).</summary>
    public bool IsPaced => Mode != PaceMode.Unpaced;

    /// <summary>Uncached tokens left before the tightest window reaches its pace target; null when unpaced.</summary>
    public double? RoomTokens { get; init; }

    /// <summary>Seconds running agents wait before each tool call so the burn lasts until the reset; 0 runs them free.</summary>
    public double AgentDelaySeconds { get; init; }

    /// <summary>The login's 5-hour use <see cref="AgentDelaySeconds"/> was ramped by (M.ORCH-T2943); null with no 5-hour window.</summary>
    public double? HoldUsedPercent { get; init; }

    /// <summary>The 5-hour use under which no tool call is held (<see cref="OrchestratorSettings.ThrottleStartPercent"/>).</summary>
    public double HoldStartPercent { get; init; }

    /// <summary>Why tool calls are held, for the hold's text: "(72% used; holds start at 50%)"; empty with no 5-hour use.</summary>
    public string HoldReason => HoldUsedPercent is { } used ? $" ({used:0}% used; holds start at {HoldStartPercent:0.#}%)" : "";

    /// <summary>How many subagents may run at once across every CLI right now (the gate holds a new one past it);
    /// null when unpaced, so nothing is held.</summary>
    public int? SubagentAllowance { get; init; }

    /// <summary>How many more sessions the spare rate pays for right now (what fits the target minus what's being drawn,
    /// over what one session draws); negative when the draw is already over. Allocate starts at most this many.</summary>
    public int SpareSessions { get; init; }

    /// <summary>Subagents running when the allowance was worked out.</summary>
    public int Subagents { get; init; }

    /// <summary>The last-write time of the newest subagent mark <see cref="Subagents"/> was counted from (null: it saw
    /// none); a mark newer than it started since the count.</summary>
    public DateTime? SubagentsSeenThroughUtc { get; init; }

    /// <summary><see cref="Subagents"/> by the CLI (process id) running each, for each CLI's fair share of the allowance
    /// (<see cref="Scheduling.SubagentShare"/>, M.ORCH-T495); a subagent whose mark names no CLI isn't in it.</summary>
    public IReadOnlyDictionary<int, int> SubagentsByCli { get; init; } = new Dictionary<int, int>();

    /// <summary>Where the 5-hour window is on course to end, when <see cref="Pacer.UnderTarget"/> raised the allowance for
    /// being under <see cref="TargetPercent"/> (M.ORCH-T529); null when it didn't.</summary>
    public double? UnderTargetPercent { get; init; }

    /// <summary>The pace target <see cref="UnderTargetPercent"/> is short of, or <see cref="CoolOffPercent"/> is past.</summary>
    public double TargetPercent { get; init; }

    /// <summary>Where the 5-hour window is on course to end, when <see cref="Pacer.CoolOff"/> slowed new subagent starts for a
    /// login split across many CLIs whose live trend crossed <see cref="TargetPercent"/> (M.ORCH-T785); null when it didn't.</summary>
    public double? CoolOffPercent { get; init; }

    /// <summary>The CLIs spending on the login when <see cref="Pacer.CoolOff"/> slowed it; 0 when it didn't.</summary>
    public int CoolOffClis { get; init; }

    /// <summary>Where the week's pace line is now, when <see cref="Pacer.WeeklyPace"/> slowed a login with no 5-hour window for
    /// being above it (M.ORCH-T1885); null when it didn't.</summary>
    public double? WeeklyPaceLinePercent { get; init; }

    /// <summary>The week's use when <see cref="Pacer.WeeklyPace"/> slowed the login; null when it didn't.</summary>
    public double? WeeklyPaceUsedPercent { get; init; }

    /// <summary>The week's use when <see cref="Pacer.WeeklyWindDown"/> wound the login down for being within its headroom under
    /// the weekly cutoff (<see cref="TargetPercent"/>, M.ORCH-T4542); null when it didn't.</summary>
    public double? WeeklyWindDownPercent { get; init; }

    /// <summary>The higher of the login's 5-hour and weekly use when <see cref="Pacer.Dormant"/> lifted every pace guard for being
    /// under <see cref="GuardStartPercent"/> (M.ORCH-T1592); null when the guards are awake.</summary>
    public double? DormantPercent { get; init; }

    /// <summary>The use line the pace guards start at (<see cref="OrchestratorSettings.PaceGuardStartPercent"/>), when dormant.</summary>
    public double GuardStartPercent { get; init; }

    /// <summary>The pace guards are dormant: full speed, nothing held, no agent asked to conserve.</summary>
    public bool GuardsDormant => DormantPercent is not null;

    /// <summary>The window is at its target or a limit: nothing more may be spent before the reset. The pace gate then
    /// refuses tool calls (every CLI, /pacing off included) rather than letting a held call through, so usage never
    /// passes the limit, whatever the hold settings.</summary>
    public bool Stop { get; init; }

    /// <summary>The profile the pace was worked out on (<see cref="OrchestratorSettings.PaceProfile"/>).</summary>
    public string Profile { get; init; } = OrchestratorSettings.LinearProfile;

    /// <summary>Weekly-aware pacing's view of the week (M.ORCH-T666): whether it caps this window and why; null while it's off.</summary>
    public WeeklyCap? Weekly { get; init; }

    /// <summary>Uncached tokens left before the week reaches its weekly-aware stop (M.ORCH-T666); null while the week isn't
    /// taken in (the toggle off, the week under its line, or no ratio learned).</summary>
    public double? WeeklyRoomTokens { get; init; }

    /// <summary>What a new ticket's estimate must fit: the smaller of <see cref="RoomTokens"/> and <see cref="WeeklyRoomTokens"/>.</summary>
    public double? FitRoomTokens => (RoomTokens, WeeklyRoomTokens) switch
    {
        ({ } five, { } week) => Math.Min(five, week),
        (var five, var week) => five ?? week,
    };

    /// <summary>The memory guard's judgment when this pace was worked out (M.ORCH-T1494); null while it's off.</summary>
    public Activity.MemoryState? Memory { get; init; }

    /// <summary>Short of RAM: nothing new starts, whatever the windows allow.</summary>
    public bool MemoryHold => Memory is { Level: > Activity.MemoryLevel.Ok };

    /// <summary>The disk floor's hold when this pace was worked out (M.ORCH-T1679); null while the disk has room or the floor is off.</summary>
    public Activity.DiskHold? Disk { get; init; }

    /// <summary>The disk floor's lines and the drives it watches (M.ORCH-T1692), held or not, for the agent hook's own live
    /// check; null while the floor is off.</summary>
    public DiskFloorLines? DiskFloor { get; init; }

    /// <summary>What agents are told about the allowance at the start of each turn.</summary>
    public string SubagentNote => SubagentAllowance switch
    {
        _ when Memory is { Level: > Activity.MemoryLevel.Ok } m => Activity.MemoryGuard.Note(m, Subagents),
        null => "",
        _ when WeeklyWindDownPercent is { } wound => $"Subagents: none new ({Subagents} running). Weekly wind-down: this login's week is at " +
            $"{wound:0.#}%, within its headroom under the {TargetPercent:0.#}% weekly cutoff, so nothing new starts; let the running work finish.",
        var a when WeeklyPaceLinePercent is { } line && WeeklyPaceUsedPercent is { } weekUsed => $"Subagents: {a} at once across all agents " +
            $"({Subagents} running now). Weekly pace: this login has no 5-hour window, and its week is at {weekUsed:0}%, above the {line:0}% " +
            $"its line to {TargetPercent:0}% at the reset is at now, so don't start extra subagents (a new one waits for a free slot)" +
            (AgentDelaySeconds > 0 ? $" and tool calls are held about {AgentDelaySeconds:0}s each" : "") +
            " until it's back under. Nothing running is stopped; keep working normally.",
        var a when DormantPercent is { } used => $"Subagents: up to {a} may run at once across all agents ({Subagents} running now). Usage is at " +
            $"{used:0}%, under the {GuardStartPercent:0}% line where pacing starts, so run at full speed: a subagent on every ticket you've claimed " +
            "or been handed, and parallel subagents for independent pieces." +
            (AgentDelaySeconds > 0 ? $" Tool calls are still held about {AgentDelaySeconds:0.#}s each{HoldReason}: the burn is outpacing the curve even this early." : ""),
        0 => $"Subagents: none new right now ({Note}). Finish with the {Subagents} running; a new one waits until there's room.",
        var a when CoolOffPercent is { } hot => $"Subagents: {a} at once across all agents ({Subagents} running now). Cooling off: this login's " +
            $"{CoolOffClis} CLIs together are on course to end the 5-hour window near {hot:0}%, past its {TargetPercent:0}% pace line, so new " +
            "subagents start slower (a new one waits for a free slot) until the trend bends back under it. Nothing running is stopped or held; " +
            "keep working normally.",
        var a when a > Subagents && UnderTargetPercent is { } projected => $"Subagents: up to {a} may run at once across all agents ({Subagents} running now). " +
            $"The 5-hour window is on course to end near {projected:0}%, under its {TargetPercent:0}% target, so start more now: a subagent on every ticket " +
            "you've claimed or been handed, all at once, and parallel subagents for independent pieces. Don't hold one back because its files overlap " +
            "another's: each rebases onto main as it lands.",
        var a when a > Subagents => $"Subagents: up to {a} may run at once across all agents ({Subagents} running now). There's room under the 5-hour pace, " +
            "so hand independent pieces (searches, separate files, test runs, reviews) to parallel subagents rather than doing them one after another.",
        var a => $"Subagents: {a} at once across all agents ({Subagents} running now). Usage is ahead of the 5-hour pace, so don't start extra subagents; a new one waits for a free slot.",
    };

    /// <summary>Less room under the 5-hour stop than one subagent's burn (<see cref="OrchestratorSettings.HeadroomPerSubagentPercent"/>), so even the
    /// running session can spend past the stop before the next reading (M.ORCH-T1426: told to keep working at 96%, refused minutes
    /// later); <see cref="AgentNote"/> then says to wrap up instead.</summary>
    public bool WindDown { get; init; }

    /// <summary>The mode in lower case ("open", "throttled"...), as <c>rl-status.json</c> and the log say it.</summary>
    public string Key => Mode.ToString().ToLowerInvariant();

    /// <summary>Running agents should conserve: past a limit, out of room, or burning faster than fits.
    /// Coasting only means no room for another session; the ones running are told nothing.</summary>
    public bool Advise => Mode is PaceMode.Over || WindDown || (IsPaced && !GuardsDormant &&(SustainablePerHour <= 0 || RecentPerHour > SustainablePerHour));
}

/// <summary>
/// Steers spend so usage reaches <see cref="OrchestratorSettings.PaceTargetPercent"/> of each limit
/// as the window resets, instead of hitting the wall early and waiting hours. For every window with a
/// real limit (the 5-hour block, and the week once it has a limit and a reset), the sustainable rate
/// is what's left of the target divided by the hours until reset, or on the front-loaded profile what
/// keeps it on its curve (<see cref="SustainableRate"/>); the tightest window governs. The
/// session cap is how many sessions at today's per-session burn fit in that rate. Near a reset with
/// budget left the sustainable rate climbs, so the cap opens back up and the leftover gets used.
/// </summary>
public static class Pacer
{
    private static readonly TimeSpan Bucket = TimeSpan.FromMinutes(10);

    /// <summary>Why nothing is paced while the sign-in is an API key: it's billed per token, with no window to run into.</summary>
    public const string ApiKeyNote = "API key: no 5-hour or weekly windows, so nothing is paced or stopped.";

    /// <param name="recentDelaySeconds">The agent delay averaged over the recent-rate window (see
    /// <see cref="RateLimitStatusWriter.AgentDelay"/>): what the measured rate was slowed by.</param>
    /// <param name="subagents">Subagents running now across every CLI (the context gate's SubagentStart/Stop marks).</param>
    /// <param name="week">Weekly-aware pacing's cap on this window (<see cref="WeeklyPacing.Cap"/>, M.ORCH-T666); null while it's
    /// off, which changes nothing.</param>
    public static Pace Compute(BudgetStatus b, int activeSessions, double? typicalPerSession, OrchestratorSettings s, DateTime nowUtc,
        double recentDelaySeconds = 0, int subagents = 0, WeeklyCap? week = null)
    {
        var max = s.MaxConcurrentSessions;
        var recent = b.RecentFreshPerHour;

        // The stop never depends on pacing being on: a wall Claude reported, or a known 5-hour limit spent to its target,
        // stops everything either way (found in review: with pacing off nothing ever said stop).
        if (!s.Pacing && b.AtLimitUntilUtc is null && !b.WeeklyStopped(nowUtc))
        {
            var spentOut = !b.BlockLimitIsPeak && b.BlockLimit > 0 && b.CurrentBlock is { } blk &&
                (blk.Usage.Fresh >= b.BlockLimit * Math.Clamp(s.PaceTargetPercent, 1, 100) / 100.0 ||
                 StopPercentOf(b, subagents) / 100.0 >= Math.Clamp(s.PaceTargetPercent, 1, 100) / 100.0);
            // Said when it's so: "Pacing is off." alone read as nothing held while the gate refused every call (M.ORCH-T466).
            var offNote = spentOut && b.CurrentBlock is { } end
                ? $"Pacing is off, but the 5-hour window is at its target: tool calls are refused until it resets at {Formatting.ResetTime(end.EndUtc, nowUtc)}."
                : "Pacing is off.";
            return new Pace(PaceMode.Unpaced, max, 0, recent, null, "5-hour", b.CurrentBlock?.EndUtc, offNote) { Stop = spentOut };
        }

        if (b.AtLimitUntilUtc is { } until)
        {
            var name = b.AtLimitKind == LimitKind.Weekly ? "weekly" : "5-hour";
            return new Pace(PaceMode.Over, 0, 0, recent, null, name, until,
                $"At the {name} limit until {Formatting.ResetTime(until, nowUtc)}.",
                $"At the {name} limit until {Formatting.ResetTime(until, nowUtc)}. Finish the current step and stop at a clean point.")
            { SubagentAllowance = 0, Subagents = subagents, Stop = true };
        }

        // Claude reports the week at the stop line: the hooks refuse every tool call from here to the weekly reset, so nothing
        // may be handed out or said to be on pace (M.ORCH-T438). A hard stop only, at the hooks' own line; below it the week
        // is never paced.
        if (b.WeeklyStopped(nowUtc) && b.WeeklyStop is { } weekStop)
        {
            // The line is the weekly reserve's (M.ORCH-T609): 100 minus the reserve kept back, 95% by default.
            var at = $"Claude reports the week at {weekStop.Percent.ToString("0", System.Globalization.CultureInfo.InvariantCulture)}% (stops at {b.WeeklyStopPercent}%)";
            return new Pace(PaceMode.Over, 0, 0, recent, null, "weekly", weekStop.ResetUtc,
                $"{at}: stopped at the weekly limit until {Formatting.ResetTime(weekStop.ResetUtc, nowUtc)}.",
                $"{at}: at the weekly limit until {Formatting.ResetTime(weekStop.ResetUtc, nowUtc)}. Finish the current step and stop at a clean point.")
            { SubagentAllowance = 0, Subagents = subagents, Stop = true };
        }

        var windows = new List<(string Name, long Limit, long Used, DateTime StartUtc, DateTime ResetUtc)>();
        // Weekly-aware (M.ORCH-T669): a window the week caps that the weekly reset cuts short is paced to the weekly reset, not its
        // own, so its ceiling (all the week has left) is spent as the week resets: the week lands at its stop seconds to minutes
        // before it, not hours early.
        DateTime EndOf(DateTime end) => week is { Capped: true, WeekResetUtc: { } weekReset } && weekReset < end && weekReset > nowUtc ? weekReset : end;
        if (!b.BlockLimitIsPeak && b.BlockLimit > 0)
            windows.Add(b.CurrentBlock is { } block
                ? ("5-hour", b.BlockLimit, block.Usage.Fresh, block.StartUtc, EndOf(block.EndUtc))
                : ("5-hour", b.BlockLimit, 0, nowUtc, EndOf(nowUtc + BudgetCalculator.BlockLength)));
        // The week is shown, never paced: spending each 5-hour window to its target is the goal, and a
        // week-long stretch would hold agents for days. Only a real weekly wall, or Claude's week at the hooks' stop line
        // (both above), stops new work.
        if (windows.Count == 0)
            return new Pace(PaceMode.Unpaced, max, 0, recent, null, null, null,
                "Nothing to pace against yet: set a budget, or one is learned the first time you hit a limit.");

        // Past a limit only as far as the orchestrator can tell (no wall from Claude): keep going at the
        // slowest pace; if the limit was wrong, the learner retires it.
        if (windows.FirstOrDefault(w => w.Used >= w.Limit) is { Name: not null } spent)
            return new Pace(PaceMode.Over, 0, 0, recent, null, spent.Name, spent.ResetUtc,
                $"Past the {spent.Name} limit until {Clock(spent.ResetUtc, nowUtc)}.",
                $"Past the {spent.Name} limit until {Clock(spent.ResetUtc, nowUtc)}. Finish the current step and stop at a clean point.")
            {
                AgentDelaySeconds = AgentDelay(b.ControlFreshPerHour, 0, recentDelaySeconds, StopPercentOf(b), s),
                HoldUsedPercent = StopPercentOf(b), HoldStartPercent = s.ThrottleStartPercent,
                SubagentAllowance = 0, Subagents = subagents, Stop = true,
            };

        var target = Math.Clamp(s.PaceTargetPercent, 1, 100) / 100.0;
        // Weekly-aware (M.ORCH-T666): a week past its line with less room than this window's share lowers the window's ceiling;
        // the stop, the room and the rate all follow it, so the week lands at its stop line as it resets.
        var fiveTarget = target;
        if (week is { Capped: true, CeilingPercent: { } ceiling }) target = Math.Clamp(ceiling / 100, 0, target);
        var k = s.PaceExponent;
        var (gov, sustainable) = windows
            .Select(w => (w, Rate: SustainableRate(w.Limit, w.Used, target, w.StartUtc, w.ResetUtc, nowUtc, k)))
            .MinBy(x => x.Rate);
        // At the target: nothing more is spent before the reset. Under the front-loaded curve the rate is also 0 while usage is
        // above the curve, but that only holds agents until the curve catches up; it never stops them.
        // Claude's own percent too: the tokens used are floored from it, so at exactly the target they fall a fraction short
        // and the stop would wait for the hooks' own line (M.ORCH-T1087).
        // And by the percent the spend since Claude's last reading and the next minute's burn put it at, not the last reading alone
        // (M.ORCH-T1110: the 98% stop landed at the next refresh's 99%, and the window ran on to 100%).
        var atTarget = windows.Any(w => w.Used >= w.Limit * target) || (b.CurrentBlock is not null && StopPercentOf(b, subagents) / 100.0 >= target);
        // No wind-down note at the target itself (M.ORCH-T741): the per-call hold (ThrottleAgents) already slows agents on
        // the way there; the owner's rule is just that nothing warns in advance of the cutoff, it simply refuses calls there.

        // What one more session costs: today's sessions if any are running, else your usual session. A
        // held session burns less than it will once let go, so judge it by what it would draw unheld.
        // Never below the historical typical: a lull right after a batch of sessions ends (recent draw
        // momentarily near zero) must not make the next session look free, or spare/perSession explodes
        // into a burst of new sessions sized for a cost that isn't real (found live: allocate read a
        // post-batch lull as near-zero cost and started 24 sessions in one tick, well past the 5-hour
        // target before its reset, M.ORCH-T111).
        double? perSession = activeSessions > 0 && recent > 0
            ? Math.Max(Unheld(recent, recentDelaySeconds, s) / activeSessions, typicalPerSession ?? 0)
            : typicalPerSession;
        // At the stop nothing new starts, though the tokens counted (Claude's floored percent) leave the target a fraction of room.
        var cap = atTarget || sustainable <= 0 ? 0
            : perSession is > 0 and var p ? (int)Math.Clamp(Math.Floor(sustainable / p), 0, max)
            : Math.Min(1, max); // no history at all: start one and measure it

        var mode = cap == 0 ? PaceMode.Coast : cap < max ? PaceMode.Throttled : PaceMode.Open;
        var rates = $"{Formatting.Tokens((long)recent)}/h now, {Formatting.Tokens((long)sustainable)}/h fits the {gov.Name} window until {Clock(gov.ResetUtc, nowUtc)}";
        var note = mode switch
        {
            PaceMode.Open => $"On pace: {rates}.",
            PaceMode.Throttled => $"Pacing: {rates}; capped at {cap} of {max} sessions.",
            _ => atTarget
                ? $"Coasting: the {gov.Name} window is at its {(target * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture)}% {(target < fiveTarget ? "ceiling" : "target")} until {Clock(gov.ResetUtc, nowUtc)}; no new sessions."
                : sustainable <= 0
                ? $"Coasting: the {gov.Name} window is ahead of its front-loaded curve; held until the curve catches up (resets {Clock(gov.ResetUtc, nowUtc)})."
                : $"Coasting: {rates}; not even one more session fits.",
        };
        var used = StopPercentOf(b);
        var delay = AgentDelay(b.ControlFreshPerHour, sustainable, recentDelaySeconds, used, s);
        var holdReason = $" ({used:0}% used; holds start at {s.ThrottleStartPercent:0.#}%)";
        var agentNote = $"Usage is running ahead of the {gov.Name} limit (resets {Clock(gov.ResetUtc, nowUtc)}); the orchestrator is stretching it" +
                        (delay > 0 ? $" by holding each tool call about {delay:0.#}s{holdReason}" : "") +
                        ". Keep working normally; the subagent allowance says how many subagents may run at once.";
        if (delay > 0) note += $" Agents held {delay:0.#}s per tool call{holdReason}.";
        // A stop Claude's own number doesn't show yet says what it's judged by (M.ORCH-T1110).
        if (atTarget && b.StopBlockPercent is { } judged && b.BlockPercent / 100.0 < target)
            note += $" Claude last reported {b.BlockPercent:0.#}%; the tokens spent since and the next minute's burn put it at {judged:0.#}%.";
        // Every pace note says weekly-aware pacing is on, and which limit governs (M.ORCH-T666).
        if (week is not null) note += " " + week.Note;
        // And what it plans this window and the week to end at, so the curve can be checked against how they end (M.ORCH-T669).
        if (week is { Plan.Length: > 0 }) note += " (" + char.ToUpperInvariant(week.Plan[0]) + week.Plan[1..] + ".)";
        var room = windows.Min(w => Math.Max(0, w.Limit * target - w.Used));
        double? weekRoom = week?.WeekRoom5HourPoints is { } points && b.BlockLimit > 0 ? points / 100 * b.BlockLimit : null;
        var demand = Unheld(b.ControlFreshPerHour, recentDelaySeconds, s);
        var allowance = atTarget ? 0 : SubagentAllowance(sustainable, demand, perSession, subagents, s.MaxSubagents);
        return new Pace(mode, cap, sustainable, recent, perSession, gov.Name, gov.ResetUtc, note, agentNote)
        {
            RoomTokens = room, AgentDelaySeconds = delay, HoldUsedPercent = used, HoldStartPercent = s.ThrottleStartPercent,
            SubagentAllowance = allowance, Subagents = subagents,
            SpareSessions = SpareSessions(sustainable, demand, perSession),
            Stop = atTarget,
            Weekly = week, WeeklyRoomTokens = weekRoom,
            Profile = s.FrontLoaded ? OrchestratorSettings.FrontLoadedProfile : OrchestratorSettings.LinearProfile,
        };
    }

    /// <summary>The 5-hour percent the stop goes by (M.ORCH-T1110): <see cref="BudgetStatus.StopBlockPercent"/> where the window is
    /// sized from Claude's reports, else <see cref="BudgetStatus.BlockPercent"/>.</summary>
    internal static double StopPercentOf(BudgetStatus b) => Math.Max(b.BlockPercent, b.StopBlockPercent ?? 0);

    /// <summary><see cref="StopPercentOf(BudgetStatus)"/> plus the lead for the <paramref name="subagents"/> running now, each assumed to
    /// finish one more turn after its last gate pass (M.ORCH-T2002): the lead the near-zero held burn could not give.</summary>
    internal static double StopPercentOf(BudgetStatus b, int subagents) => StopPercentOf(b) + BudgetCalculator.SubagentLead(b, subagents);

    /// <summary>
    /// The uncached tokens per hour that keep a window on its pace curve. Linear (<paramref name="k"/> = 1): what's left of the
    /// target spread evenly over the hours to the reset. Front-loaded (<paramref name="k"/> &lt; 1): the rate that reaches the
    /// curve target × elapsed^k at <see cref="CurveHorizon"/> from now (the reset, once it's nearer), so it spends fast early and
    /// eases off; the curve never passes the target, and over the last stretch it is the linear rate. 0 at the target, or while
    /// usage is above the curve (held until the curve catches up).
    /// </summary>
    internal static double SustainableRate(double limit, double used, double target, DateTime startUtc, DateTime resetUtc, DateTime nowUtc, double k)
    {
        var left = Math.Max((resetUtc - nowUtc).TotalHours, 1.0 / 60);
        var length = (resetUtc - startUtc).TotalHours;
        if (k >= 1 || length <= 0) return Math.Max(0, limit * target - used) / left;
        var horizon = Math.Min(CurveHorizon.TotalHours, left);
        var at = Math.Clamp(((nowUtc - startUtc).TotalHours + horizon) / length, 0, 1);
        return Math.Max(0, limit * target * Math.Pow(at, k) - used) / horizon;
    }

    /// <summary>How far ahead the front-loaded rate aims along its curve: short enough to follow the bend, long enough not to
    /// swing with every reading.</summary>
    public static readonly TimeSpan CurveHorizon = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Sessions the spare rate pays for: (<paramref name="sustainable"/> − <paramref name="demand"/>) ÷ one session's
    /// draw, rounded down; negative when over. With no session history yet, one while there's any room, to measure it.
    /// </summary>
    internal static int SpareSessions(double sustainable, double demand, double? perSession)
    {
        if (sustainable <= 0) return 0;
        var spare = sustainable - demand;
        return perSession is > 0 and var p ? (int)Math.Clamp(Math.Floor(spare / p), -100, 100) : spare > 0 ? 1 : 0;
    }

    /// <summary>
    /// Raises the subagent allowance while the 5-hour window is on course to end under its target (M.ORCH-T529: it projected ~65%
    /// of a 98% target while claimed tickets sat unstarted): to the ones running plus one more for every 10 points it's short
    /// (at least one), never past <paramref name="max"/> and never lower than it was. Left as it is at the stop, when the pace
    /// says none new (0), or when the window isn't under its target.
    /// </summary>
    public static Pace UnderTarget(Pace pace, Utilization? window, int max)
    {
        if (pace is not { IsPaced: true, Stop: false, SubagentAllowance: { } allowed and > 0 } || max <= 0) return pace;
        if (window is not { Ended: false } u || u.ProjectedEndPercent >= u.TargetPercent) return pace;
        var shortBy = u.TargetPercent - Math.Max(0, u.ProjectedEndPercent);
        var raised = (int)Math.Min(max, Math.Max(allowed, (long)pace.Subagents + Math.Max(1, (int)Math.Ceiling(shortBy / 10))));
        return pace with { SubagentAllowance = raised, UnderTargetPercent = Math.Max(0, u.ProjectedEndPercent), TargetPercent = u.TargetPercent };
    }

    /// <summary>
    /// Where this login's 5-hour window really stops, as a percent of Claude's meter, for <see cref="CapByStopHeadroom"/>
    /// (M.ORCH-T1003: it was handed the hooks' fixed 99%, so at a 90% stop and 84% used it let 5 subagents start, not 2): the
    /// lowest of the hooks' own stop (<see cref="PaceLedger.TargetPercent"/>), the pace target <paramref name="s"/> carries (its
    /// <see cref="OrchestratorSettings.PaceTargetPercent"/>, a member's own 5-hour cutoff already laid over it) and, while the week
    /// caps the window, its ceiling. At full precision: nothing here is rounded.
    /// </summary>
    public static double StopPercent(OrchestratorSettings s, WeeklyCap? week = null)
    {
        var stop = Math.Min(s.PaceLedgerTargetPercent, Math.Clamp(s.PaceTargetPercent, 1, 100));
        if (week is { Capped: true, CeilingPercent: { } ceiling }) stop = Math.Min(stop, Math.Max(0, ceiling));
        return stop;
    }

    /// <summary>
    /// The room under the 5-hour stop limits how many subagents run at once (M.ORCH-T959). The stop is only read at tool calls, and
    /// a subagent mid-turn spends past it, so a burst started with little room left overshoots the stop and reaches the limit. With
    /// Claude's <paramref name="percent"/> of the window and the <paramref name="stopPercent"/>, no more subagents start than
    /// the room holds at <see cref="OrchestratorSettings.HeadroomPerSubagentPercent"/> each; the ones already running are never cut
    /// (the allowance never drops below them) and none start once there's no room for one. It only ever lowers the allowance, and
    /// is left alone at the stop, when none are allowed, when unpaced with no allowance, or with no report of the window.
    /// </summary>
    public static Pace CapByStopHeadroom(Pace pace, double? percent, double stopPercent, OrchestratorSettings s)
    {
        // A setting read from the Vault bypasses the settings-modal range check, so a stray 0 or negative value is
        // guarded here too: a non-positive headroom would divide by zero below and never wind the session down.
        var headroom = s.HeadroomPerSubagentPercent > 0 ? s.HeadroomPerSubagentPercent : OrchestratorSettings.DefaultHeadroomPerSubagentPercent;
        var burstMargin = Math.Max(0, s.StopBurstMarginPercent);
        // M.ORCH-T1608: counting the room to the stop alone charged M.ORCH-T1462's 96%-under-98% margin twice (wind-down
        // began at 93%, subagents capped 2 points sooner, windows ended near 94-95%), so the room counts to the stop plus
        // that margin instead (never past the hooks' own line). M.ORCH-T1750 put the stop itself back to 98%, so this
        // margin now just extends the room to the hooks' 99% line for anyone at or above the old 96% default.
        // Only a stop at the default or above has that margin: a lower, member-set cutoff (org limit --5h) keeps its own room unchanged.
        var room = stopPercent >= s.BurstMarginFromPercent
            ? Math.Min(stopPercent + burstMargin, Math.Max(stopPercent, s.PaceLedgerTargetPercent))
            : stopPercent;
        if (percent is { } near && pace is { Stop: false, WindDown: false } && room - near < headroom)
            pace = pace with
            {
                WindDown = true,
                // Nothing new starts in the zone, sessions included, while the work in flight finishes (M.ORCH-T4542).
                SpareSessions = Math.Min(pace.SpareSessions, 0),
                AgentNote = $"Claude reports the 5-hour window at {near:0.#}%, under {Math.Max(0, stopPercent - near):0.#} points from its {stopPercent:0.#}% stop, where every tool call is refused until the reset. " +
                            "Wind down now: start no new work or subagents, finish the current step, commit what is done, and end your turn at a clean point rather than being cut off mid-step.",
            };
        if (percent is not { } p || pace is not { Stop: false, SubagentAllowance: { } allowed and > 0 }) return pace;
        var fits = (int)Math.Floor(Math.Max(0, room - p) / headroom);
        // With no room for even one more, none start (a new one spends ~3 points before the stop reaches it); the running ones continue.
        var capped = Math.Min(allowed, Math.Max(pace.Subagents, fits));
        if (capped >= allowed) return pace;
        return pace with
        {
            SubagentAllowance = capped,
            Note = $"{pace.Note} Claude reports the window at {p:0.#}%, {Math.Max(0, stopPercent - p):0.#} points under the {stopPercent:0.#}% stop: no more than {capped} subagent{(capped == 1 ? "" : "s")} at once, so a burst can't run past the stop.",
        };
    }

    /// <summary>
    /// The memory guard's cap on new subagents (M.ORCH-T1494), the last step on every pace, paced or not, /pacing off included.
    /// Short of RAM (<paramref name="memory"/> past <see cref="Activity.MemoryLevel.Ok"/>) none new start: the allowance is the
    /// ones running, so they finish and nothing replaces them. With RAM to spare, no more start than free RAM holds above the
    /// hold line at <see cref="OrchestratorSettings.MemoryPerSubagentGb"/> each. It never cuts below the running ones (shedding
    /// is the daemon's, at Critical), never raises an allowance, and leaves the pace as it is while the guard is off.
    /// </summary>
    public static Pace CapByMemory(Pace pace, Activity.MemoryState? memory, OrchestratorSettings s)
    {
        if (memory is null || !s.MemoryGuard) return pace;
        pace = pace with { Memory = memory };
        // Below the guard's start line (M.ORCH-T1591) free RAM caps nothing: full speed until near the edge.
        if (memory.Level == Activity.MemoryLevel.Ok && memory.Reading.Dormant(s)) return pace;
        var cap = memory.Level > Activity.MemoryLevel.Ok ? pace.Subagents
            : pace.Subagents + Activity.NodeAdmission.Fits(memory.Reading, s);
        if (pace.SubagentAllowance is { } allowed && allowed <= cap) return pace;
        if (pace.SubagentAllowance is null && memory.Level == Activity.MemoryLevel.Ok && cap >= s.MaxSubagents) return pace;
        var note = memory.Level > Activity.MemoryLevel.Ok
            ? $"{pace.Note} RAM is low ({memory.Reading.Describe()}): no new subagents until it recovers."
            : $"{pace.Note} Free RAM ({memory.Reading.Describe()}) holds {cap} subagent{(cap == 1 ? "" : "s")} at once.";
        return pace with { SubagentAllowance = cap, Note = note.TrimStart() };
    }

    /// <summary>
    /// The disk floor's hold (M.ORCH-T1679) carried on the pace, so every reader of it (allocate in another process, the
    /// dashboard's pace note) sees the daemon's judgment and its reason. It changes no allowance: the holding is done where new
    /// work starts (allocate, new CLIs, main-line tests, branch builds), and running work carries on.
    /// </summary>
    public static Pace HoldForDisk(Pace pace, Activity.DiskHold? disk, OrchestratorSettings? s = null)
    {
        // The floor's lines ride along whenever it's on (M.ORCH-T1692): the agent hook reads free disk live against them, so a
        // stale or dead daemon can't hide a drive filling, as it does for RAM.
        if (s is { DiskHoldGb: > 0 })
            pace = pace with { DiskFloor = new DiskFloorLines(s.DiskHoldGb, s.DiskHoldGb + Math.Max(0, s.DiskHoldResumeMarginGb), Activity.DiskWatch.Roots(s.WorktreeRoot)) };
        return disk is null ? pace : pace with { Disk = disk, Note = $"{pace.Note} {disk.Why}.".TrimStart() };
    }

    /// <summary>The fewest independent streams on one login for <see cref="CoolOff"/> to apply: <paramref name="clis"/> CLIs
    /// spending at once, or that many of a single CLI's own subagents already running (M.ORCH-T1767) - either way, several
    /// streams whose own per-call hold can't see what the others add up to. A setting, <see cref="OrchestratorSettings.CoolOffMinClis"/> (M.ORCH-T2365).</summary>

    /// <summary>
    /// The cool-off for a login running hot across several independent streams at once (M.ORCH-T785, a user-approved narrow
    /// exception, 2026-10-24, to M.ORCH-T706/T707's hard-cutoffs-only rule; broadened by M.ORCH-T1767, 2026-11-18, to a single
    /// CLI's own subagents too - found live: 11 subagents under one CLI ran a window to 100% with the per-call hold maxed out,
    /// because <paramref name="clis"/> only counted distinct CLIs and this never even looked): with at least
    /// <see cref="OrchestratorSettings.CoolOffMinClis"/> of either <paramref name="clis"/> or <see cref="Pace.Subagents"/> and the live aggregated
    /// 5-hour trend (<paramref name="window"/>, all their spend together) on course past its pace target, new subagent starts
    /// are slowed: the allowance drops to the ones running less one for every 10 points over (at least one), so the excess
    /// drains as they finish. It never stops: never below one, nothing running is held, and the window's hard cutoff
    /// (<see cref="Pace.Stop"/>) is left to do that - the last-resort <see cref="Scheduling.AgentAbort"/> is what can act on
    /// already-running subagents if this alone doesn't bend the trend back in time. Off (the pace as it is) under the line,
    /// with one stream, at the stop, when the pace says none new or is unpaced, and when no window is running.
    /// </summary>
    public static Pace CoolOff(Pace pace, Utilization? window, int clis, OrchestratorSettings? settings = null)
    {
        var minClis = (settings ?? new OrchestratorSettings()).CoolOffMinClis;
        var streams = Math.Max(clis, pace.Subagents);
        if (streams < minClis || pace is not { IsPaced: true, Stop: false, SubagentAllowance: { } allowed and > 0 }) return pace;
        if (window is not { Ended: false, Idle: false } u || u.EndUtc <= u.NowUtc || u.ProjectedEndPercent <= u.TargetPercent) return pace;
        var overBy = u.ProjectedEndPercent - u.TargetPercent;
        var slowed = (int)Math.Clamp((long)pace.Subagents - Math.Max(1, (long)Math.Ceiling(Math.Min(overBy, 1000) / 10)), 1, allowed);
        var who = clis >= minClis ? $"{clis} CLIs on this login are" : $"{pace.Subagents} subagents on this login are";
        var note = $"{pace.Note} Cooling off: {who} on course for {u.ProjectedEndPercent:0}% of the 5-hour window, " +
                   $"past its {u.TargetPercent:0}% pace line, so new subagents start slower ({slowed} at once) until it bends back under.";
        return pace with { SubagentAllowance = slowed, CoolOffPercent = u.ProjectedEndPercent, CoolOffClis = clis, TargetPercent = u.TargetPercent, Note = note };
    }

    /// <summary>
    /// The week's own pace for a login with no 5-hour window (M.ORCH-T1885: a solo Ultra account ran 90% of its week in two days,
    /// because the 5-hour window is what spreads every other login's spend out and it has none, and its cutoff only bites at the
    /// end). <paramref name="week"/> is the week against a straight line from 0% to the login's own weekly cutoff at its reset
    /// (M.ORCH-T4540), so under the line nothing is held and the week is spent up to the cutoff, not short of it; while the
    /// week's use is above that line, new subagents start slower (the ones running less one for every 10 points over, at least
    /// one) and each tool call is held so the burn fits what's left to the target over the hours left. Never stops: nothing
    /// running is cut off, and the weekly cutoff (<see cref="Pace.Stop"/>) is left to do that. Off at or under the line, at the
    /// stop, with pacing off (<see cref="OrchestratorSettings.Pacing"/>), and with no week running. Run after <see cref="Dormant"/>, whose 5-hour line means nothing here.
    /// </summary>
    /// <param name="recentDelaySeconds">The per-call hold the measured rate was already slowed by (<see cref="AgentDelay"/>).</param>
    public static Pace WeeklyPace(Pace pace, Utilization week, double recentDelaySeconds, int maxSubagents, OrchestratorSettings s)
    {
        if (!s.Pacing || pace is { Stop: true } || week is not { Ended: false } u || u.EndUtc <= u.NowUtc) return pace;
        var line = u.PaceAt(u.NowUtc);
        if (u.NowPercent <= line) return pace;
        var overBy = u.NowPercent - line;
        var room = Math.Max(1, (long)(pace.SubagentAllowance ?? (maxSubagents > 0 ? maxSubagents : 1)));
        var slowed = (int)Math.Clamp((long)pace.Subagents - Math.Max(1, (long)Math.Ceiling(Math.Min(overBy, 1000) / 10)), 1, room);
        // In week-points an hour: what's left to the target over the hours left, against the week's own recent burn.
        var sustainable = Math.Max(0, u.TargetPercent - u.NowPercent) / Math.Max(1.0 / 60, (u.EndUtc - u.NowUtc).TotalHours);
        // No 5-hour window, so no 5-hour ramp: the week's own pace line is this hold's start.
        var hold = Math.Max(pace.AgentDelaySeconds, AgentDelay(Math.Max(0, u.PercentPerHour), sustainable, recentDelaySeconds, null, s));
        var note = $"{pace.Note} Weekly pace: this login has no 5-hour window, and its week is at {u.NowPercent:0}%, above the " +
                   $"{line:0}% its line to {u.TargetPercent:0}% at the reset is at now, so new subagents start slower ({slowed} at once)" +
                   (hold > 0 ? $" and tool calls wait about {hold:0.#}s each" : "") + " until it's back under.";
        return pace with
        {
            Mode = pace.IsPaced ? pace.Mode : PaceMode.Open,
            SubagentAllowance = slowed, AgentDelaySeconds = hold, DormantPercent = null, UnderTargetPercent = null,
            WeeklyPaceLinePercent = line, WeeklyPaceUsedPercent = u.NowPercent, TargetPercent = u.TargetPercent, Note = note.TrimStart(),
        };
    }

    /// <summary>
    /// The budget a login with no 5-hour window (Ultra) is paced on (owner 2026-12-08, M.ORCH-T4543): no 5-hour limit, percent or
    /// wall, so <see cref="Compute"/> and <see cref="Dormant"/> run no 5-hour pace, hold, stop or session cap on it, whatever a
    /// learned block limit or a 5-hour reading says. A weekly wall and the week's figures stand.
    /// </summary>
    public static BudgetStatus WithoutFiveHour(BudgetStatus b) => b with
    {
        BlockLimit = 0, BlockLimitIsPeak = false, BlockPercent = 0, StopBlockPercent = null,
        AtLimitUntilUtc = b.AtLimitKind == LimitKind.Weekly ? b.AtLimitUntilUtc : null,
        AtLimitKind = b.AtLimitKind == LimitKind.Weekly ? b.AtLimitKind : null,
    };

    /// <summary>
    /// Session admission on the week's pace (M.ORCH-T4543): while <see cref="WeeklyPace"/> has the week above its line, no more
    /// sessions start than the week's rate pays for: what's left to the cutoff over the hours left, less the week's live burn,
    /// over one running session's share of that burn (<see cref="SpareSessions"/>), so allocate, AssignedDispatch and
    /// orchestrator next start none while the burn is over the line's rate; the session cap is the ones running plus that. With no
    /// other window paced (<see cref="Pace.Governing"/> null: a login with no 5-hour window) the week alone decides; otherwise
    /// it only ever lowers. Left as it is under the line and at the stop.
    /// </summary>
    /// <param name="active">Sessions running on the login now.</param>
    public static Pace WeeklySessions(Pace pace, Utilization week, int active)
    {
        if (pace is { Stop: true } || pace.WeeklyPaceLinePercent is null || week is not { Ended: false } u || u.EndUtc <= u.NowUtc) return pace;
        var running = Math.Max(0, active);
        var burn = Math.Max(0, u.PercentPerHour);
        var sustainable = Math.Max(0, u.TargetPercent - u.NowPercent) / Math.Max(1.0 / 60, (u.EndUtc - u.NowUtc).TotalHours);
        var spare = SpareSessions(sustainable, burn, running > 0 && burn > 0 ? burn / running : null);
        return pace with
        {
            SpareSessions = pace.Governing is null ? spare : Math.Min(pace.SpareSessions, spare),
            SessionCap = Math.Min(pace.SessionCap, Math.Max(0, running + spare)),
        };
    }

    /// <summary>
    /// The week's wind-down at its cutoff (M.ORCH-T4542, owner 2026-12-08: run a login up to its weekly cutoff, then start nothing
    /// new and let the work in flight finish, so the week coasts into its reset as close to the cutoff as it can). The headroom
    /// under the login's own weekly cutoff (<paramref name="week"/>'s target) is <see cref="OrchestratorSettings.WeeklyWindDownHours"/>
    /// of the week's live burn, never under <see cref="OrchestratorSettings.WeeklyWindDownMinPercent"/>; inside it the subagent
    /// allowance is the ones running, no session is spare and agents are told to finish what they have. Nothing running is cut
    /// off: the cutoff stays the hard stop (<see cref="Pace.Stop"/>), so the week never passes it. Off with pacing off, at the
    /// stop, with no week running, and below the headroom.
    /// </summary>
    /// <param name="active">Sessions running on the login now: the session cap goes no higher.</param>
    public static Pace WeeklyWindDown(Pace pace, Utilization week, int active, OrchestratorSettings s)
    {
        if (!s.Pacing || pace is { Stop: true } || week is not { Ended: false } u || u.EndUtc <= u.NowUtc) return pace;
        var headroom = Math.Max(Math.Max(0, s.WeeklyWindDownMinPercent), Math.Max(0, u.PercentPerHour) * Math.Max(0, s.WeeklyWindDownHours));
        var left = u.TargetPercent - u.NowPercent;
        if (left >= headroom) return pace;
        var at = $"This login's week is at {u.NowPercent:0.#}%, {Math.Max(0, left):0.#} points under its {u.TargetPercent:0.#}% weekly cutoff " +
                 $"(resets {Clock(u.EndUtc, u.NowUtc)})";
        return pace with
        {
            Mode = pace.Mode == PaceMode.Over ? pace.Mode : PaceMode.Coast,
            SessionCap = Math.Min(pace.SessionCap, Math.Max(0, active)),
            SpareSessions = Math.Min(pace.SpareSessions, 0),
            SubagentAllowance = Math.Min(pace.SubagentAllowance ?? pace.Subagents, pace.Subagents),
            WindDown = true, DormantPercent = null, UnderTargetPercent = null, CoolOffPercent = null, CoolOffClis = 0,
            WeeklyWindDownPercent = u.NowPercent, TargetPercent = u.TargetPercent,
            Note = $"{pace.Note} Weekly wind-down: {at[0..1].ToLowerInvariant()}{at[1..]}, within its {headroom:0.#}-point headroom, so nothing new starts while the work in flight finishes.".TrimStart(),
            AgentNote = $"{at}, where every tool call is refused until the reset. Start no new work, tickets or subagents: finish the current " +
                        "step, commit what is done, and end your turn at a clean point.",
        };
    }

    /// <summary>
    /// The pace guards' start line (M.ORCH-T1592: a CLI was told it was paced at 6% of its 5-hour window and 1% of its week). While
    /// both the login's 5-hour use (<see cref="StopPercentOf"/>, the figure the stop goes by) and its weekly use are under
    /// <see cref="OrchestratorSettings.PaceGuardStartPercent"/>, no subagent-facing guard is considered: no cap on
    /// <see cref="OrchestratorSettings.MaxSubagents"/>, no cool-off, no coasting, and every session slot open (<paramref name="active"/>
    /// sessions running). The per-call hold (<see cref="AgentDelay"/>) is left exactly as <see cref="Compute"/> worked it out, not
    /// zeroed here (M.ORCH-T1750: zeroing it let a lone CLI with no subagents to cap run a window from ~20% to 91.6% while its pace
    /// line sat at 34%, all of it under this line, with the UserPromptSubmit hook still saying "run at full speed"), so a burst this
    /// early still slows the CLI's own tool calls instead of coasting unthrottled to the stop. Left as it is at the stop, past a
    /// limit, unpaced, while the week caps the window, and once either window reaches the line, from where the guards work as
    /// before. Run before <see cref="CapByStopHeadroom"/> and <see cref="CapByMemory"/>, which guard the hard stop and the machine,
    /// not the pace.
    /// </summary>
    public static Pace Dormant(Pace pace, BudgetStatus b, OrchestratorSettings s, int active)
    {
        if (pace is not { IsPaced: true, Stop: false } || pace.Mode == PaceMode.Over || pace.Weekly is { Capped: true }) return pace;
        // A wall Claude reported, or the week at its stop line, already made the pace Over; a peak-relative window has no real percent.
        if (b.BlockLimitIsPeak || b.AtLimitUntilUtc is not null) return pace;
        var line = Math.Clamp(s.PaceGuardStartPercent, 0, 100);
        var five = StopPercentOf(b);
        var week = b.WeeklyPercent ?? 0;
        if (five >= line || week >= line) return pace;
        var used = Math.Max(five, week);
        var max = s.MaxConcurrentSessions;
        return pace with
        {
            Mode = PaceMode.Open,
            SessionCap = max,
            SubagentAllowance = s.MaxSubagents > 0 ? s.MaxSubagents : pace.SubagentAllowance,
            SpareSessions = Math.Max(pace.SpareSessions, max - Math.Max(0, active)),
            CoolOffPercent = null, CoolOffClis = 0, UnderTargetPercent = null,
            DormantPercent = used, GuardStartPercent = line,
            Note = $"Full speed: the 5-hour window is at {five:0.#}% and the week at {week:0.#}%, under the {line:0.#}% line where pacing starts.",
        };
    }

    /// <summary>
    /// How many subagents may run at once: the ones running plus as many more as the spare rate
    /// (<paramref name="sustainable"/> minus the unheld <paramref name="demand"/>) pays for, one
    /// <paramref name="perAgent"/> each; fewer when demand is over, so the excess drains as they finish.
    /// Never below 1 while there's anything left (a held spawn waits, it isn't refused), 0 once the
    /// window is at its target, and never above <paramref name="max"/>.
    /// </summary>
    internal static int SubagentAllowance(double sustainable, double demand, double? perAgent, int running, int max)
    {
        if (max <= 0 || sustainable <= 0) return 0;
        var spare = sustainable - demand;
        var more = perAgent is > 0 and var p ? (int)Math.Clamp(Math.Floor(spare / p), -1000, 1000) : spare > 0 ? 2 : -1;
        return (int)Math.Clamp((long)running + more, 1, max);
    }

    /// <summary>What a draw measured under a hold of <paramref name="heldSeconds"/> per tool call would be
    /// unheld: a <see cref="StepSeconds"/> step plus the wait burns what the step alone would.</summary>
    internal static double Unheld(double measured, double heldSeconds, OrchestratorSettings? s = null)
    {
        var step = StepOf(s);
        return measured * (step + Math.Max(0, heldSeconds)) / step;
    }

    /// <summary>The working time between an agent's tool calls the delay is added to: the <see cref="OrchestratorSettings.PacerStepSeconds"/>
    /// setting (M.ORCH-T3233), the default when it isn't positive.</summary>
    internal static double StepOf(OrchestratorSettings? s) => s is { PacerStepSeconds: > 0 } ? s.PacerStepSeconds : StepSeconds;

    /// <summary>The default working time between an agent's tool calls (<see cref="OrchestratorSettings.DefaultPacerStepSeconds"/>).</summary>
    internal const double StepSeconds = OrchestratorSettings.DefaultPacerStepSeconds;

    /// <summary>
    /// How long each tool call waits so the burn fits <paramref name="sustainable"/>. The measured rate
    /// already reflects the delay agents were under, so the demand they'd burn unheld is estimated first
    /// (a step of <see cref="StepSeconds"/> plus the wait burns what <see cref="StepSeconds"/> alone
    /// would); judging the held rate instead would release the hold the moment it worked, and oscillate.
    /// Zero as soon as that demand fits, and while the login's 5-hour use is under
    /// <see cref="OrchestratorSettings.ThrottleStartPercent"/>; from there it is scaled by <see cref="HoldRamp"/> (M.ORCH-T2943).
    /// </summary>
    /// <param name="usedPercent">The login's 5-hour use; null with no 5-hour window, which holds unramped.</param>
    public static double AgentDelay(double recent, double sustainable, double recentDelaySeconds, double? usedPercent, OrchestratorSettings s)
    {
        var max = Math.Max(0, s.MaxAgentDelaySeconds);
        if (!s.ThrottleAgents || max == 0) return 0;
        var ramp = usedPercent is { } used ? HoldRamp(used, s) : 1;
        if (ramp <= 0) return 0;
        if (sustainable <= 0) return recent > 0 ? max * ramp : 0;
        var demand = Unheld(recent, recentDelaySeconds, s);
        if (demand <= sustainable) return 0;
        return Math.Round(Math.Min(max, StepOf(s) * (demand / sustainable - 1))) * ramp;
    }

    /// <summary>The share of the per-call hold that applies at <paramref name="usedPercent"/> of the 5-hour window (M.ORCH-T2943): 0
    /// under <see cref="OrchestratorSettings.ThrottleStartPercent"/>, ((used - start) / (target - start)) ^
    /// <see cref="OrchestratorSettings.ThrottleRampExponent"/> up to <see cref="OrchestratorSettings.PaceTargetPercent"/>, 1 from there.</summary>
    internal static double HoldRamp(double usedPercent, OrchestratorSettings s)
    {
        var start = double.IsFinite(s.ThrottleStartPercent) ? Math.Clamp(s.ThrottleStartPercent, 0, 97) : 50;
        var target = (double)Math.Clamp(s.PaceTargetPercent, 1, 100);
        if (usedPercent < start) return 0;
        if (target <= start) return 1;
        var exponent = double.IsFinite(s.ThrottleRampExponent) ? Math.Clamp(s.ThrottleRampExponent, 0.5, 4) : 2;
        return Math.Clamp(Math.Pow(Math.Clamp((usedPercent - start) / (target - start), 0, 1), exponent), 0, 1);
    }

    /// <summary>
    /// Your usual burn for one session while it's working: the median uncached tokens per hour over
    /// every 10-minute stretch in which a session (subagents included) was active.
    /// </summary>
    public static double? TypicalPerSession(IEnumerable<IReadOnlyList<UsageEvent>> sessions, DateTime sinceUtc)
    {
        var rates = new List<double>();
        foreach (var events in sessions)
            foreach (var stretch in events.Where(e => e.AtUtc >= sinceUtc).GroupBy(e => e.AtUtc.Ticks / Bucket.Ticks))
                rates.Add(stretch.Sum(e => e.Usage.Fresh) / Bucket.TotalHours);
        if (rates.Count == 0) return null;
        rates.Sort();
        return rates[rates.Count / 2];
    }

    // With the weekday when it falls on another day: an 11:30 PM "until 2:00 AM" reads as today's (M.ORCH-T410).
    private static string Clock(DateTime utc, DateTime nowUtc) => Formatting.ResetTime(utc, nowUtc);
}
