using System.Globalization;
using System.Text.Json;
using MindAttic.SideBar.Settings;
using Microsoft.Data.Sqlite;

namespace MindAttic.SideBar.Budget;

/// <summary>How close a budget's use is to its limit: under the warning line, past it, or at the limit.</summary>
public enum BudgetLevel
{
    /// <summary>Under the warning percent.</summary>
    Ok,
    /// <summary>At or past the warning percent, short of the limit.</summary>
    Warn,
    /// <summary>At or past the limit itself.</summary>
    Over,
}

/// <summary>Where a limit came from: you set it, it was learned from your limit hits, Claude reported it, or (5-hour
/// block only) there is none and the block is compared to your busiest one as context.</summary>
public enum LimitSource
{
    /// <summary>No real limit: the 5-hour block is compared to your busiest one, as context only.</summary>
    Peak,
    /// <summary>Learned from the tokens used when a limit was actually hit.</summary>
    Learned,
    /// <summary>Set by you.</summary>
    Manual,
    /// <summary>Sized from the percent Claude itself reports for the window.</summary>
    Reported,
}

/// <summary>
/// A 5-hour usage block, the unit Claude's subscription limits reset on: it starts at the first
/// response after the previous block ended, rounded down to 10 minutes, and lasts five hours.
/// </summary>
public sealed record UsageBlock(DateTime StartUtc, DateTime EndUtc, TokenUsage Usage, DateTime LastActivityUtc)
{
    /// <summary>Whether the block is still running at <paramref name="nowUtc"/> (its five hours haven't ended).</summary>
    public bool IsActive(DateTime nowUtc) => nowUtc < EndUtc;
}

/// <summary>Where usage stands against the 5-hour and weekly budgets. <c>CurrentBlock</c> is the running 5-hour block (null
/// when none), <c>BlockLimit</c> its limit in uncached tokens (<c>BlockLimitIsPeak</c> when that is only your busiest block, not a
/// real limit) and <c>BlockPercent</c> the share used. <c>Today</c> and <c>Week</c> are the usage since midnight and since the week
/// began; <c>WeeklyLimit</c> and <c>WeeklyPercent</c> are the week's limit and share (null when none is known). <c>FreshPerHour</c> is
/// the block's average burn, <c>ProjectedLimitUtc</c> when that burn reaches the limit (null when it won't) and <c>WarnPercent</c>
/// the percent the budget warns at.</summary>
public sealed record BudgetStatus(
    UsageBlock? CurrentBlock,
    long BlockLimit,
    bool BlockLimitIsPeak,
    double BlockPercent,
    TokenUsage Today,
    TokenUsage Week,
    long? WeeklyLimit,
    double? WeeklyPercent,
    double FreshPerHour,
    DateTime? ProjectedLimitUtc,
    int WarnPercent)
{
    /// <summary>The highest percentage of a real limit. Peak-relative block numbers are context, not a
    /// limit, so they never raise the level on their own.</summary>
    public double WorstPercent => AtLimitUntilUtc is not null ? Math.Max(100, RawWorstPercent) : RawWorstPercent;

    private double RawWorstPercent => Math.Max(BlockLimitIsPeak ? 0 : BlockPercent, WeeklyPercent ?? 0);

    /// <summary>Where the week warns for this login (bughunt 2026-11-01, <see cref="Settings.OrchestratorSettings.WeeklyWarnPercent"/>):
    /// <see cref="WarnPercent"/> unless <see cref="UsageCutoffs.Apply"/> moved it with this login's own weekly cutoff.</summary>
    public int WeeklyWarnPercent { get; init; } = WarnPercent;

    /// <summary>The same, for the 5-hour window.</summary>
    public int FiveHourWarnPercent { get; init; } = WarnPercent;

    /// <summary>Over at a real limit, Warn at a warning line, else Ok; <see cref="WorstPercent"/> and the warn percents decide.</summary>
    public BudgetLevel Level =>
        WorstPercent >= 100 ? BudgetLevel.Over
        : (!BlockLimitIsPeak && BlockPercent >= FiveHourWarnPercent) || (WeeklyPercent ?? 0) >= WeeklyWarnPercent ? BudgetLevel.Warn
        : BudgetLevel.Ok;

    /// <summary>Whichever of <see cref="WeeklyWarnPercent"/>/<see cref="FiveHourWarnPercent"/> a "warns at N%" message should
    /// quote: the week's own line once the week is the one at or past it, else the 5-hour window's.</summary>
    public int ActiveWarnPercent => (WeeklyPercent ?? 0) >= WeeklyWarnPercent ? WeeklyWarnPercent : FiveHourWarnPercent;

    /// <summary>Where the 5-hour limit came from.</summary>
    public LimitSource BlockLimitSource { get; init; } = LimitSource.Peak;

    /// <summary>Where the weekly limit came from; null when there is none.</summary>
    public LimitSource? WeeklyLimitSource { get; init; }

    /// <summary>The 5-hour percent the stop is judged by (M.ORCH-T1110, <see cref="BudgetCalculator.StopPercent"/>): Claude's
    /// percent plus what's been spent since it was first seen and the next minute's burn; never under <see cref="BlockPercent"/>.
    /// Null when the window isn't sized from Claude's reports. Only the stop uses it: every display still shows Claude's number.</summary>
    public double? StopBlockPercent { get; init; }

    /// <summary>The fresh tokens one recent turn costs (the median of the last <see cref="RecentWindow"/>'s turns, else the window's, capped at
    /// <see cref="TurnCap"/>), what a running subagent is assumed to still spend after its last gate pass (M.ORCH-T2002).</summary>
    public long TurnFreshTokens { get; init; }

    /// <summary>True when the window has no percent at all (M.ORCH-T1669): no Claude reading and no earlier block to compare to, so
    /// <see cref="BlockPercent"/> holds 0 only as a safe number for the gates (they never read a peak-relative percent as a limit);
    /// displays (the 5hr pill, the chart) show it as unknown instead of 0%.</summary>
    public bool BlockPercentUnknown { get; init; }

    /// <summary>Uncached tokens per hour over the last <see cref="BudgetCalculator.RecentWindow"/>:
    /// the burn rate to steer by, since the whole-block average lags.</summary>
    public double RecentFreshPerHour { get; init; }

    /// <summary>Uncached tokens per hour over the last <see cref="BudgetCalculator.ControlWindow"/>, every
    /// session and subagent together: what holding running agents steers by, so a hold follows the draw
    /// within minutes instead of lingering on a burst that already ended.</summary>
    public double ControlFreshPerHour { get; init; }

    /// <summary>Set while you're behind a limit Claude Code actually reported hitting.</summary>
    public DateTime? AtLimitUntilUtc { get; init; }
    /// <summary>Which limit <see cref="AtLimitUntilUtc"/> is behind; null when not at one.</summary>
    public LimitKind? AtLimitKind { get; init; }

    /// <summary>Claude's own weekly report while it's at or past <see cref="WeeklyStopPercent"/>, until its reset:
    /// the point the hooks refuse every tool call at, so the pace stops there too (M.ORCH-T438). The week is still never
    /// paced below it.</summary>
    public ReportedWindow? WeeklyStop { get; init; }

    /// <summary>The account's weekly stop line (M.ORCH-T609): 100 minus the weekly reserve setting, 95 by default.</summary>
    public int WeeklyStopPercent { get; init; } = Settings.OrchestratorSettings.WeeklyStopFor(Settings.OrchestratorSettings.DefaultWeeklyReservePercent);

    /// <summary>The login's 5-hour cutoff (its <c>org limit --5h</c>, the pace target): written beside <see cref="WeeklyStopPercent"/>
    /// so the hooks' own stop holds the login's line, not a fixed 99%, while the daemon is down (bughunt 2026-10-27).</summary>
    public int FiveHourStopPercent { get; init; } = UsageCutoffs.DefaultFiveHourPercent;

    /// <summary>Whether Claude's reported week is at the stop line as of <paramref name="nowUtc"/> (its reset not passed).</summary>
    public bool WeeklyStopped(DateTime nowUtc) => WeeklyStop is { } w && w.ResetUtc > nowUtc;

    /// <summary>How the learned limits were worked out (the hits they came from); null when none were learned.</summary>
    public LimitCalibration? Calibration { get; init; }

    /// <summary>This window already spent more than the learned limit without hitting a wall, so the
    /// learned value is stale and isn't used until the next hit relearns it.</summary>
    public bool BlockLimitOutdated { get; init; }

    /// <summary>The same for the weekly limit.</summary>
    public bool WeeklyLimitOutdated { get; init; }

    /// <summary>Claude reported the week's percent, but the token ledger starts part way through that week (it restarts at a
    /// /login account switch), so no weekly limit was sized from it: the percent stands alone (M.ORCH-T485).</summary>
    public bool WeeklyLedgerPartial { get; init; }

    /// <summary>Uncached tokens left in the 5-hour block before <see cref="BlockLimit"/>; 0 once past it.</summary>
    public long BlockRemaining => Math.Max(0, BlockLimit - (CurrentBlock?.Usage.Fresh ?? 0));

    /// <summary>Where <see cref="Week"/> starts counting: the last weekly reset, or 7 days ago.</summary>
    public DateTime WeekStartUtc { get; init; }

    /// <summary>The next weekly reset; null when the week is a rolling 7 days.</summary>
    public DateTime? WeekResetUtc { get; init; }

    /// <summary>Whether no weekly reset is known, so <see cref="Week"/> is a rolling 7 days.</summary>
    public bool WeekIsRolling => WeekResetUtc is null;
}

/// <summary>
/// Measures usage against budgets. The budget metric is uncached tokens (input + cache write +
/// output): cache reads are cheap and dominate raw totals, so counting them would make every
/// percentage meaningless. Blocks follow the convention community tools such as ccusage use, since
/// Anthropic doesn't publish the limit or the window to clients.
/// </summary>
public static class BudgetCalculator
{
    /// <summary>How long a usage block lasts: the 5-hour window.</summary>
    public static readonly TimeSpan BlockLength = TimeSpan.FromHours(5);
    /// <summary>The span <see cref="BudgetStatus.RecentFreshPerHour"/> averages over.</summary>
    public static readonly TimeSpan RecentWindow = TimeSpan.FromMinutes(30);
    /// <summary>The span <see cref="BudgetStatus.ControlFreshPerHour"/> averages over.</summary>
    public static readonly TimeSpan ControlWindow = TimeSpan.FromMinutes(10);

    // Claude Code's own reset times land on 10-minute marks just before the window's first message
    // (checked against 20 recorded session-limit hits); flooring to the hour put resets up to 50 minutes early.
    private static readonly long BlockGrain = TimeSpan.FromMinutes(10).Ticks;

    /// <summary>Groups <paramref name="events"/> into 5-hour usage blocks, oldest first: each starts at the first response after
    /// the last block ended, rounded down to 10 minutes.</summary>
    public static IReadOnlyList<UsageBlock> Blocks(IEnumerable<UsageEvent> events)
    {
        var blocks = new List<UsageBlock>();
        DateTime start = default, end = default, last = default;
        TokenUsage sum = default;
        var open = false;
        foreach (var e in events.OrderBy(e => e.AtUtc))
        {
            if (!open || e.AtUtc >= end)
            {
                if (open) blocks.Add(new UsageBlock(start, end, sum, last));
                start = new DateTime(e.AtUtc.Ticks - e.AtUtc.Ticks % BlockGrain, DateTimeKind.Utc);
                end = start + BlockLength;
                sum = default;
                open = true;
            }
            sum += e.Usage;
            last = e.AtUtc;
        }
        if (open) blocks.Add(new UsageBlock(start, end, sum, last));
        return blocks;
    }

    /// <summary>
    /// Limits come from settings first, then from <paramref name="learned"/> limit hits; with
    /// neither, the 5-hour block is compared to your busiest block as context only.
    /// </summary>
    /// <param name="reportedSeenUtc">When <paramref name="reported"/>'s 5-hour percent was first seen (<see cref="ReportedLimit.FirstSeen"/>),
    /// for <see cref="BudgetStatus.StopBlockPercent"/> (M.ORCH-T1110); null takes the report's own time.</param>
    public static BudgetStatus Compute(IReadOnlyList<UsageEvent> events, OrchestratorSettings settings, DateTime nowUtc, DateTime startOfTodayUtc,
        TimeZoneInfo? zone = null, LimitCalibration? learned = null, ReportedUsage? reported = null, long? reportedLimit = null,
        DateTime? ledgerFromUtc = null, DateTime? reportedSeenUtc = null)
    {
        var blocks = Blocks(events);
        var current = blocks.Count > 0 && blocks[^1].IsActive(nowUtc) ? blocks[^1] : null;

        // Behind a reported wall, or with Claude's own reset time, the block's real end is known; trust it over the estimate.
        var sessionWall = learned?.Active(LimitKind.Session, nowUtc);
        var reported5h = ReportedUsage.Usable(reported?.FiveHour, nowUtc);
        if ((sessionWall?.ResetUtc ?? reported5h?.ResetUtc) is { } blockEnd)
        {
            var start = blockEnd - BlockLength;
            var inBlock = events.Where(e => e.AtUtc >= start && e.AtUtc <= nowUtc).ToList();
            current = new UsageBlock(start, blockEnd, Sum(inBlock),
                inBlock.Count > 0 ? inBlock.Max(e => e.AtUtc) : sessionWall?.HitUtc ?? start);
        }
        // Claude's 5-hour window reset after its last reading: the block guessed from the transcripts can run on past it, carrying
        // the old window's tokens into the new one until a reading comes. The new one starts at the first message after the reset.
        var lapsed5h = reported5h is null && sessionWall is null && reported?.FiveHour is { } r5 && r5.ResetUtc <= nowUtc ? r5 : null;
        if (lapsed5h is not null && current is not null && current.StartUtc < lapsed5h.ResetUtc)
        {
            var next = Blocks(events.Where(e => e.AtUtc >= lapsed5h.ResetUtc && e.AtUtc <= nowUtc));
            current = next.Count > 0 && next[^1].IsActive(nowUtc) ? next[^1] : null;
        }
        var currentFresh = current?.Usage.Fresh ?? 0;

        // Limits move. Spending past a learned limit without hitting a wall proves it's out of date,
        // so drop it until the next hit relearns it rather than report a wall that isn't there.
        var learned5h = learned?.Learned5h;
        var blockRefuted = learned5h is { } l5 && sessionWall is null && currentFresh > l5;
        if (blockRefuted) learned5h = null;

        // With Claude's own percent, the limit's size comes from how the percent moved between reports
        // (reportedLimit), else the learned one (unless this window disproved it), else (5%+) this window's tokens over its percent.
        // Just past the reset the size learned from the last window's reports still holds: the limit didn't change with it.
        var reportedLimit5h = reported5h is null ? lapsed5h is null ? null : reportedLimit
            : reportedLimit ?? Raised(learned5h, reported5h.Percent >= settings.ReportedMinPercent ? ImpliedLimit(events, reported5h, BlockLength, reported?.AtUtc, ledgerFromUtc) : null);

        // Without a budget, compare against the heaviest earlier block: "how hard am I going vs usual".
        // It can pass 100%, and it isn't a limit, so it never warns or projects.
        var peak = blocks.Where(b => b.EndUtc <= (current?.StartUtc ?? nowUtc)).Select(b => b.Usage.Fresh).DefaultIfEmpty(0).Max();

        var (blockSource, blockLimit) = settings.BlockBudget is { } manual ? (LimitSource.Manual, manual)
            : reportedLimit5h is { } rep5 ? (LimitSource.Reported, rep5)
            : learned5h is { } lim5 ? (LimitSource.Learned, lim5)
            : (LimitSource.Peak, peak > 0 ? peak : currentFresh);
        var isPeak = blockSource == LimitSource.Peak;
        var limit = blockLimit;

        // Pacing reads straight off Claude's own live rate_limits percent while its report is fresh (M.ORCH-T788): with
        // the block sized from its reports, the percent used is exactly what it reported, whoever spent it (another
        // account, claude.ai, another machine) -- not padded by a point of margin, which drifted the dashboard's own
        // number past Claude's, the same number the weekly percent below already takes unpadded. Past
        // ReportFreshMinutes old (nothing redraws claude-usage.json while no interactive session is open), the hard
        // cutoff would otherwise be blind to real spend until the next report, so the local tokens spent since it are
        // added back, as before (M.ORCH-T783, M.ORCH-T179).
        double? reportedBlockPercent = null;
        if (blockSource == LimitSource.Reported && reported5h is not null && reported is not null && current is not null)
        {
            var since = nowUtc - reported.AtUtc <= TimeSpan.FromMinutes(settings.ReportFreshMinutes) ? 0
                : events.Where(e => e.AtUtc > reported.AtUtc && e.AtUtc <= nowUtc).Sum(e => e.Usage.Fresh);
            currentFresh = (long)(Math.Min(100, reported5h.Percent) / 100 * limit) + since;
            current = current with { Usage = new TokenUsage(currentFresh, 0, 0, 0) };
            // Taken straight from Claude's own percent (plus the since fraction), not re-derived from currentFresh:
            // that round-trips the percent through a whole-token count, and flooring it there (1,639 tokens of 60% can only
            // floor to 983, not land back on 983.4) silently drifted the shown percent under what was actually reported
            // (M.ORCH-T794).
            reportedBlockPercent = Math.Min(100, reported5h.Percent) + (limit > 0 ? 100.0 * since / limit : 0);
        }
        // Whatever sized the limit (your budget, a learned one), Claude's own percent is what's already used in its
        // window: the local count never shows less (it read 26% while Claude said 36%, M.ORCH-T179).
        else if (!isPeak && limit > 0 && reported5h is not null && current is not null &&
                 (long)(reported5h.Percent / 100 * limit) is var floor && floor > currentFresh)
        {
            currentFresh = floor;
            current = current with { Usage = new TokenUsage(currentFresh, 0, 0, 0) };
            // Claude's own percent again, not re-derived from the floor above: the same round-trip through a whole-token
            // count that M.ORCH-T794 fixed for the Reported source would silently drift this shown percent under what
            // Claude actually reported too (M.ORCH-T801).
            reportedBlockPercent = Math.Min(100, reported5h.Percent);
        }
        // No limit known yet (under 5% Claude's percent can't size one) but Claude did report this window: its own percent is
        // the truth, not this window's spend over the busiest earlier block, which read far past Claude's 0-2% (M.ORCH-T1664).
        else if (isPeak && reported5h is not null && current is not null)
            reportedBlockPercent = Math.Min(100, reported5h.Percent);
        // With no reading and no earlier block to compare against, the "limit" is this window's own spend (peak is 0), which made any
        // fresh window read exactly 100% of itself (M.ORCH-T1664: a login's new window showed "5hr limit: 100%" and a chart
        // jump to 100% two minutes in, while Claude's meter said 0-2%). With nothing to compare to, there is no percent yet.
        var blockPercent = reportedBlockPercent ?? (isPeak && peak <= 0 ? 0 : limit > 0 ? 100.0 * currentFresh / limit : 0);

        // The week Claude itself reports (its seven_day reset) comes first; failing that, the configured reset
        // day/time, then the one your weekly hits taught; otherwise it rolls. An unparseable setting is skipped
        // rather than failing the whole refresh.
        DateTime weekStart;
        DateTime? weekReset = null;
        var resetSetting = WeeklyReset.TryParse(settings.WeeklyReset, out var reset) ? reset : null;
        var reportedWeek = ReportedUsage.Usable(reported?.Week, nowUtc);
        if (reportedWeek is not null)
            (weekStart, weekReset) = (reportedWeek.ResetUtc - TimeSpan.FromDays(7), reportedWeek.ResetUtc);
        // Claude's week reset after its last reading: the new week starts at that reset, never at a reset learned from older hits
        // (maybe another account's) or a rolling 7 days that would count the old week's tokens into the new one.
        else if (reported?.Week is { } lapsedWeek && lapsedWeek.ResetUtc <= nowUtc)
        {
            var from = lapsedWeek.ResetUtc;
            while (from + TimeSpan.FromDays(7) <= nowUtc) from += TimeSpan.FromDays(7);
            (weekStart, weekReset) = (from, from + TimeSpan.FromDays(7));
        }
        else if ((resetSetting ?? learned?.LearnedWeeklyReset(zone)) is { } r)
            (weekStart, weekReset) = r.Window(nowUtc, zone);
        else
            weekStart = nowUtc - TimeSpan.FromDays(7);
        var week = Sum(events.Where(e => e.AtUtc >= weekStart));
        var weeklyWall = learned?.Active(LimitKind.Weekly, nowUtc);
        var learnedWeekly = learned?.LearnedWeekly;
        var weeklyRefuted = learnedWeekly is { } lw && weeklyWall is null && week.Fresh > lw;
        if (weeklyRefuted) learnedWeekly = null;
        // A ledger that starts after the week did (it restarts at a /login) holds only part of what the percent measured:
        // 43.5k against 77% sized the week at 11.5k, under the 5-hour limit. The percent then stands alone (M.ORCH-T485).
        var weeklyLedgerPartial = reportedWeek is not null && !Covers(ledgerFromUtc, reportedWeek.ResetUtc - TimeSpan.FromDays(7));
        var (weeklySource, weeklyLimit) = settings.WeeklyBudget is > 0 ? (LimitSource.Manual, settings.WeeklyBudget)
            : reportedWeek is { } rw && rw.Percent >= settings.ReportedMinPercent && ImpliedLimit(events, reportedWeek, TimeSpan.FromDays(7), reported?.WeekAt, ledgerFromUtc) is { } repW ? (LimitSource.Reported, repW)
            : learnedWeekly is { } limW ? (LimitSource.Learned, limW)
            : ((LimitSource?)null, (long?)null);
        double? weeklyPercent = reportedWeek is not null && settings.WeeklyBudget is not > 0 ? reportedWeek.Percent
            : weeklyLimit is > 0 ? 100.0 * week.Fresh / weeklyLimit.Value : null;

        var wall = weeklyWall ?? sessionWall;
        var recentFrom = nowUtc - RecentWindow;
        var recent = events.Where(e => e.AtUtc >= recentFrom && e.AtUtc <= nowUtc).Sum(e => e.Usage.Fresh);

        // Burn rate over the current block (at least 10 minutes, so one burst isn't extrapolated).
        double perHour = 0;
        DateTime? projected = null;
        if (current is not null)
        {
            var hours = Math.Max((nowUtc - current.StartUtc).TotalHours, 10.0 / 60);
            perHour = currentFresh / hours;
            if (!isPeak && limit > 0 && currentFresh >= limit)
            {
                projected = nowUtc;
            }
            else if (!isPeak && perHour > 0)
            {
                projected = Projection.Before(nowUtc, (limit - currentFresh) / perHour, current.EndUtc);
            }
        }

        var control = events.Where(e => e.AtUtc >= nowUtc - ControlWindow && e.AtUtc <= nowUtc).Sum(e => e.Usage.Fresh) / ControlWindow.TotalHours;
        // What the stop goes by (M.ORCH-T1110): Claude's percent is a whole number read a minute or more apart, so the 98% stop
        // only landed at the first refresh that saw 99%, two points late at ~1 point a minute.
        double? stopPercent = blockSource == LimitSource.Reported && reported5h is not null && reported is not null && current is not null && limit > 0
            ? StopPercent(reported5h.Percent, reportedSeenUtc is { } seen && seen <= reported.AtUtc ? seen : reported.AtUtc, events, limit, control, nowUtc)
            : null;

        return new BudgetStatus(current, limit, isPeak, blockPercent, Sum(events.Where(e => e.AtUtc >= startOfTodayUtc)),
            week, weeklyLimit, weeklyPercent, perHour, projected, settings.WarnPercent)
        {
            StopBlockPercent = stopPercent is { } sp ? Math.Max(sp, blockPercent) : null,
            TurnFreshTokens = TurnTokens(events, nowUtc),
            BlockPercentUnknown = reportedBlockPercent is null && isPeak && peak <= 0,
            WeekStartUtc = weekStart,
            WeekResetUtc = weekReset,
            BlockLimitSource = blockSource,
            WeeklyLimitSource = weeklySource,
            RecentFreshPerHour = recent / RecentWindow.TotalHours,
            ControlFreshPerHour = control,
            AtLimitUntilUtc = wall?.ResetUtc,
            AtLimitKind = wall?.Kind,
            WeeklyStop = reportedWeek is not null && reportedWeek.Percent >= settings.WeeklyStopPercent ? reportedWeek : null,
            WeeklyStopPercent = settings.WeeklyStopPercent,
            FiveHourStopPercent = Math.Clamp(settings.PaceTargetPercent, 1, 100),
            WeeklyWarnPercent = Math.Clamp(settings.WeeklyWarnPercent, 1, 100),
            FiveHourWarnPercent = Math.Clamp(settings.FiveHourWarnPercent, 1, 100),
            Calibration = learned,
            BlockLimitOutdated = blockRefuted,
            WeeklyLimitOutdated = weeklyRefuted,
            WeeklyLedgerPartial = weeklyLedgerPartial && weeklySource is null,
        };
    }

    /// <summary>How far ahead the stop looks (M.ORCH-T1110): a stop worked out now reaches the hooks at the next refresh, a minute
    /// or more on (longer behind a slow tick), while every running subagent keeps spending.</summary>
    public static readonly TimeSpan StopLead = TimeSpan.FromMinutes(1);

    /// <summary>
    /// The 5-hour percent the stop is judged by (M.ORCH-T1110): Claude's <paramref name="reportedPercent"/>, plus the tokens spent
    /// since <paramref name="seenUtc"/> (when that percent was first seen: it was at least that much then, so what's spent after it
    /// is on top), plus <see cref="StopLead"/> of the recent <paramref name="perHour"/> burn, the spend before the stop can land.
    /// The Oct 26 window read 97% at 04:49Z and 99% at the next refresh (04:52Z, behind an 80 s tick) while five subagents spent a
    /// point a minute, so the 98% stop came at 99% and the window reached 100%. Nothing is held below the cutoff: it is only where
    /// the cutoff is judged to be.
    /// </summary>
    internal static double StopPercent(double reportedPercent, DateTime seenUtc, IEnumerable<UsageEvent> events, long limit, double perHour, DateTime nowUtc)
    {
        if (limit <= 0) return Math.Min(100, reportedPercent);
        var since = events.Where(e => e.AtUtc > seenUtc && e.AtUtc <= nowUtc).Sum(e => e.Usage.Fresh);
        return Math.Min(100, reportedPercent) + 100.0 * (since + Math.Max(0, perHour) * StopLead.TotalHours) / limit;
    }

    /// <summary>The most one turn is assumed to cost (M.ORCH-T2002): the Nov 22 resumed turns rewrote 180-410k of context each.</summary>
    public const long TurnCap = OrchestratorSettings.DefaultBudgetTurnCap;

    /// <summary>The median fresh cost of the turns in the last <see cref="RecentWindow"/>, capped at <see cref="TurnCap"/>; 0 with none.</summary>
    internal static long TurnTokens(IEnumerable<UsageEvent> events, DateTime nowUtc)
    {
        List<long> Turns(TimeSpan back) => events.Where(e => e.AtUtc >= nowUtc - back && e.AtUtc <= nowUtc && e.Usage.Fresh > 0)
            .Select(e => e.Usage.Fresh).Order().ToList();
        // While every call is held nothing lands in the last half hour: fall back to the whole window's turns, so the lead holds.
        var turns = Turns(RecentWindow);
        if (turns.Count == 0) turns = Turns(BlockLength);
        return turns.Count == 0 ? 0 : Math.Min(BudgetTunables.TurnCap, turns[turns.Count / 2]);
    }

    /// <summary>The points the stop adds for <paramref name="subagents"/> running now (M.ORCH-T2002): each is assumed to finish one more
    /// turn after its last gate pass (the stop is read only at a tool call), at <see cref="BudgetStatus.TurnFreshTokens"/> of the limit.</summary>
    internal static double SubagentLead(BudgetStatus b, int subagents) =>
        b.BlockLimit > 0 && subagents > 0 && !b.BlockLimitIsPeak && !b.BlockPercentUnknown && b.StopBlockPercent is not null ? 100.0 * subagents * b.TurnFreshTokens / b.BlockLimit : 0;

    /// <summary>The highest stop percent seen in a window (M.ORCH-T2002).</summary>
    internal sealed record StopHold(DateTime WindowEndUtc, double Percent);

    /// <summary>
    /// Keeps <see cref="BudgetStatus.StopBlockPercent"/> from falling inside a window: a fresh whole-percent report re-bases the
    /// spend-since term and dropped the judged 97.8 to 95.0, lifting the stop while held calls could not rebuild it. The higher
    /// figure stands until the window resets (or the report itself passes it).
    /// </summary>
    internal static BudgetStatus HoldStopPercent(BudgetStatus b, ref StopHold? held)
    {
        if (b.CurrentBlock is not { } block)
        {
            held = null;
            return b;
        }
        if (held is not null && Math.Abs((held.WindowEndUtc - block.EndUtc).TotalMinutes) > 30) held = null;
        // One refresh with the window unsized (no fresh report) leaves the hold standing, unapplied; it drops at the window's end.
        if (b.StopBlockPercent is not { } now) return b;
        var top = Math.Max(now, held?.Percent ?? 0);
        held = new StopHold(block.EndUtc, top);
        return top > now ? b with { StopBlockPercent = top } : b;
    }

    /// <summary>The larger of the learned limit and the one this window's own tokens over Claude's percent imply (M.ORCH-T5776): a
    /// limit raised since it was learned (a 2x promotion) is paced at its real size at once, not at the old one until the spend
    /// passes it. A smaller implied one proves nothing: spend this machine didn't record moves the percent too.</summary>
    internal static long? Raised(long? learned, long? implied) =>
        learned is { } l && implied is { } i ? Math.Max(l, i) : learned ?? implied;

    /// <summary>A window's limit in tokens from Claude's own percent: what the window had spent by the
    /// report, over the fraction it said that was. Claude reports whole percents, so the fraction is
    /// taken a point high: the limit errs small (by under 1% near the end), never large enough to walk
    /// into the wall. Null when there's nothing to size it by, or when the ledger (from <paramref name="ledgerFromUtc"/>) starts
    /// after the window did: the tokens it holds are only part of what the percent measured (M.ORCH-T485).</summary>
    internal static long? ImpliedLimit(IEnumerable<UsageEvent> events, ReportedWindow? window, TimeSpan length, DateTime? reportedAtUtc,
        DateTime? ledgerFromUtc = null)
    {
        if (window is null || reportedAtUtc is not { } at) return null;
        var start = window.ResetUtc - length;
        if (!Covers(ledgerFromUtc, start)) return null;
        var spent = events.Where(e => e.AtUtc >= start && e.AtUtc <= at).Sum(e => e.Usage.Fresh);
        return spent > 0 ? (long)(spent / ((window.Percent + 1) / 100)) : null;
    }

    private static bool Covers(DateTime? ledgerFromUtc, DateTime windowStartUtc) => ledgerFromUtc is not { } from || from <= windowStartUtc;

    private static TokenUsage Sum(IEnumerable<UsageEvent> events) =>
        events.Aggregate(default(TokenUsage), (s, e) => s + e.Usage);
}

/// <summary>
/// Keeps the pace status current: the <c>rl-status</c> row of orchestrator.db's <c>state</c> (M.ORCH-T526), which the pace
/// and context gates read, and <c>~/.claude/rl-status.json</c>, the same status exported for what reads it outside this repo
/// (the global <c>rl-check.py</c> prompt hook, the Launcher's status block). The row is left out of the dump: it changes every tick.
/// </summary>
public sealed class RateLimitStatusWriter(string? path = null)
{
    /// <summary>The status's row in <c>state</c>.</summary>
    public const string StateName = "rl-status";

    /// <summary>The status file's path: the one given, else <c>rl-status.json</c> in the user's <c>.claude</c> folder.</summary>
    public string Path { get; } = path ?? System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "rl-status.json");

    private OrchestratorDb? db;
    private bool dbSet;

    /// <summary>The database the status row is kept in: the store's for the real file (the default), none for a file of a
    /// test's own unless it sets one.</summary>
    public OrchestratorDb? Db
    {
        get => dbSet ? db : path is null ? db ??= new OrchestratorDb(OrchestratorDb.StatePath(Settings.JsonStore.LiveDirectory)) : null;
        init { db = value; dbSet = true; }
    }

    /// <summary>The clock the writer stamps and dedupes by; tests move it.</summary>
    internal Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    private string? lastWritten;
    private DateTime lastWrittenUtc;

    /// <summary>With a <paramref name="pace"/>, also tells running agents whether to conserve: rl-check.py
    /// prints <c>pace_note</c> into every prompt while the pace isn't open. <paramref name="settings"/> are the lines the memory
    /// guard judged by, published for the hooks' own live check of commit charge and handles (M.ORCH-T3157). A login with
    /// <paramref name="noFiveHourWindow"/> gets no 5-hour figure, reset, cutoff or stop at all, and says so for the hooks
    /// (M.ORCH-T4556): nothing reading the file can hold, stop or warn it on a 5-hour window.</summary>
    public void Write(BudgetStatus status, Pace? pace = null, OrchestratorSettings? settings = null, bool noFiveHourWindow = false)
    {
        if (noFiveHourWindow)
        {
            status = Pacer.WithoutFiveHour(status);
            if (pace is { Stop: true, StopKind: null } && pace.Governing != "weekly") pace = pace with { Stop = false, Governing = null, ResetUtc = null };
        }
        // The file means "this much of a limit is used". With no budget there's no limit to report,
        // so withdraw a file this writer produced rather than leave stale numbers behind. A stop still has to reach the
        // pace gate (a weekly wall, say, with no 5-hour limit known): then the file carries the stop and no numbers.
        if (status.BlockLimitIsPeak && pace is not { Stop: true })
        {
            RemoveOwnFile();
            return;
        }

        var reset = status.AtLimitKind == LimitKind.Session && status.AtLimitUntilUtc is { } wall ? Clock(wall)
            : status.CurrentBlock is { } b ? Clock(b.EndUtc)
            : "no active block";
        var percentUsed = status.AtLimitKind == LimitKind.Session ? Math.Max(100, status.BlockPercent) : status.BlockPercent;
        var body = new Dictionary<string, object>
        {
            ["percent_used"] = Math.Round(percentUsed, 1),
            // The same figure as every other display shows it (whole below 90%, a decimal from there): rl-check.py's
            // "RATE LIMIT ... used" line prints this when present (M.ORCH-T594).
            ["percent_text"] = Formatting.FiveHourPercent(percentUsed),
            ["reset_time"] = reset,
            ["tokens_remaining"] = status.AtLimitKind == LimitKind.Session ? 0 : status.BlockRemaining,
            ["basis"] = status.BlockLimitSource switch
            {
                LimitSource.Reported => "Claude Code's own 5h usage percent",
                LimitSource.Learned => $"uncached tokens vs the 5h limit learned from your last {status.Calibration?.Basis(LimitKind.Session)} limit hits",
                _ => "uncached tokens vs your 5h block budget",
            },
            ["source"] = MindAttic.SideBar.Platform.SideBarNames.Engine,
        };
        if (status.BlockLimitIsPeak && pace?.StopKind is not null)
        {
            // Here only for a lock or a borrowed sign-in (M.ORCH-T4945): no limit is reached, so no figure says one is.
            foreach (var field in new[] { "percent_used", "percent_text", "reset_time", "tokens_remaining", "basis" }) body.Remove(field);
        }
        else if (status.BlockLimitIsPeak)
        {
            // Only here for the stop: no 5-hour limit is known to count against, and nothing more may be spent.
            body["percent_used"] = 100.0;
            // The stop's own reset (a weekly wall's), not a 5-hour block's end or "no active block".
            if (pace?.ResetUtc is { } stopReset) body["reset_time"] = Clock(stopReset);
            body.Remove("tokens_remaining");
            body.Remove("basis");
        }
        if (noFiveHourWindow)
        {
            foreach (var field in new[] { "percent_used", "percent_text", "reset_time", "tokens_remaining", "basis" }) body.Remove(field);
            if (pace?.ResetUtc is { } weekReset) body["reset_time"] = Clock(weekReset);
            body["no_five_hour_window"] = true;
        }
        if (status.WeeklyPercent is { } wp) body["weekly_percent"] = Math.Round(wp, 1);
        // The account's weekly stop line (M.ORCH-T609): the hooks read it live, so a changed weekly reserve applies at the next
        // write without reinstalling them.
        body["weekly_stop_percent"] = status.WeeklyStopPercent;
        // And the login's 5-hour cutoff, which the hooks' own stop holds while the daemon is down (bughunt 2026-10-27).
        if (!noFiveHourWindow) body["five_hour_stop_percent"] = status.FiveHourStopPercent;
        // The percent the stop is judged by, with the lead for the subagents in flight (M.ORCH-T2009): the gate logs it and
        // holds exempt calls at the cutoff by it, not by percent_used (Claude's last whole number).
        if (status.StopBlockPercent is not null && !status.BlockLimitIsPeak)
            body["stop_percent"] = Math.Round(Pacer.StopPercentOf(status, pace?.Subagents ?? 0), 1);
        // pace-gate.py refuses tool calls while this is set (after holding them its longest), so nothing passes the limit;
        // written paced or not, since the stop doesn't depend on pacing.
        if (pace is { Stop: true, StopKind: { } kind })
        {
            // A lock or a borrowed sign-in (M.ORCH-T4945): said as what it is, with what lifts it; no stop_until, since no
            // reset ends it (a fresh status without the stop, once it's lifted, ends the hooks' latch).
            body["stop"] = true;
            body["stop_note"] = pace.StopText ?? $"This login's stop is {kind}; tool calls are refused. End your turn now.";
            body["stop_window"] = kind;
        }
        else if (pace is { Stop: true })
        {
            body["stop"] = true;
            body["stop_note"] = (pace.Governing == "weekly" && status.WeeklyStop is not null
                    ? $"The weekly window is at its {status.WeeklyStopPercent}% stop line (the weekly reserve)"
                    : $"The {pace.Governing ?? "5-hour"} window is at its target") +
                (pace.ResetUtc is { } r ? $" until {Formatting.ResetTime(r, UtcNow())}" : "") + "; no more tokens are spent before the reset, so tool calls are refused. " +
                "End your turn now with one short line saying where you stopped; your uncommitted work stays where it is.";
            // The hooks latch the stop until then, so a daemon that stalls once it's set can't lift it (M.ORCH-T196).
            if (pace.ResetUtc is { } until)
            {
                body["stop_until"] = until.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "Z";
                // What a prompt refused at the stop is told: the stop's own window and reset (a weekly wall's can be days
                // off), not the 5-hour block's end.
                body["reset_time"] = Formatting.ResetTime(until, UtcNow());
            }
            body["stop_window"] = pace.Governing ?? "5-hour";
        }
        if (pace is { IsPaced: true })
        {
            body["pace"] = pace.Key;
            if (pace.Advise) body["pace_note"] = pace.AgentNote;
            // pace-gate.py holds a new subagent while this many run; context-gate.py tells each turn.
            if (pace.SubagentAllowance is { } allowed)
            {
                body["subagent_allowance"] = allowed;
                body["subagents_running"] = pace.Subagents;
                // The gates add marks started since the count: those newer than the newest one it saw, to the 100 ns of
                // the file times (st_mtime_ns), not the file's timestamp, which is cut to the second and only rewritten
                // once a minute while nothing else changes, so marks already counted were counted again (M.ORCH-T320).
                // It's part of the key, so a count that saw a new mark is always written.
                body["subagents_seen_through_ns"] = pace.SubagentsSeenThroughUtc is { } seen
                    ? (seen.ToUniversalTime().Ticks - DateTime.UnixEpoch.Ticks) * 100 : 0L;
                body["subagent_note"] = pace.SubagentNote;
                // When it's the week's pace that holds (M.ORCH-T4545): the gates' refusals name the week, its line and its cutoff.
                if (pace.WeeklyWindDownPercent is { } wound)
                {
                    body["weekly_wind_down_percent"] = Math.Round(wound, 1);
                    body["weekly_cutoff_percent"] = Math.Round(pace.TargetPercent, 1);
                }
                else if (pace is { WeeklyPaceLinePercent: { } line, WeeklyPaceUsedPercent: { } weekUsed })
                {
                    body["weekly_pace_line_percent"] = Math.Round(line, 1);
                    body["weekly_pace_used_percent"] = Math.Round(weekUsed, 1);
                    body["weekly_cutoff_percent"] = Math.Round(pace.TargetPercent, 1);
                }
                // The cool-off's abort gate (M.ORCH-T1253): the Stop hook sends nobody on to claim while it would fire.
                if (pace.CoolOffPercent is { } hot) body["cool_off_percent"] = Math.Round(hot, 1);
                // Each CLI's fair share is worked out from what each runs (M.ORCH-T495); marks newer than the count are added by CLI.
                body["subagents_by_cli"] = pace.SubagentsByCli.OrderBy(c => c.Key)
                    .ToDictionary(c => c.Key.ToString(CultureInfo.InvariantCulture), c => c.Value);
            }
        }
        // The memory guard (M.ORCH-T1494), paced or not: the gates hold new subagents while it's past ok and refuse tool calls at
        // an emergency, and check free RAM live against these lines themselves, so a stale file can't hide a fall.
        if (pace?.Memory is { } memory)
        {
            body["memory_level"] = memory.Key;
            // To the half GB, so the file isn't rewritten for every few MB that move.
            body["memory_free_gb"] = Math.Round(memory.Reading.FreeGb * 2, MidpointRounding.AwayFromZero) / 2;
            if (memory.Reading.CommitCounted) body["memory_commit_percent"] = Math.Round(memory.Reading.CommitPercent);
            if (memory.Level > Activity.MemoryLevel.Ok) body["memory_note"] = Activity.MemoryGuard.Note(memory, pace.Subagents);
            var lines = new Dictionary<string, double>
            {
                ["tight_gb"] = memory.Lines.TightGb, ["critical_gb"] = memory.Lines.CriticalGb,
                ["emergency_gb"] = memory.Lines.EmergencyGb, ["per_subagent_gb"] = memory.Lines.PerSubagentGb,
                ["start_percent"] = memory.Lines.StartPercent, ["reserve_percent"] = memory.Lines.ReservePercent,
                // The fixed-pagefile commit lines count only while the commit does (a fixed pagefile) and RAM is past the start
                // line; the gate reads both live itself (M.ORCH-T3157).
                ["fixed_commit_tight_percent"] = memory.Lines.TightCommitPercent, ["fixed_commit_critical_percent"] = memory.Lines.CriticalCommitPercent,
                ["fixed_commit_emergency_percent"] = memory.Lines.EmergencyCommitPercent, ["commit_counted"] = memory.Reading.CommitCounted ? 1 : 0,
            };
            // Commit charge and kernel handles are judged always (NodeAdmission, M.ORCH-T3155), never dormant on commit: the gate
            // checks both live against these (M.ORCH-T3157). Without the settings it uses their defaults.
            if (settings is not null)
            {
                lines["commit_tight_percent"] = settings.AdmissionCommitTightPercent;
                lines["commit_critical_percent"] = settings.AdmissionCommitCriticalPercent;
                lines["commit_emergency_percent"] = settings.AdmissionCommitEmergencyPercent;
                lines["handles_tight"] = settings.AdmissionHandleTightCount;
                lines["handles_critical"] = settings.AdmissionHandleCriticalCount;
                lines["handles_emergency"] = settings.AdmissionHandleEmergencyCount;
            }
            body["memory_lines"] = lines;
        }
        // The disk floor (M.ORCH-T1692), paced or not: the gates hold new subagents while the daemon holds for disk, and check
        // free disk live against these lines themselves, as they do RAM. No lines is a floor that's off.
        if (pace?.DiskFloor is { } floor)
        {
            body["disk_lines"] = new Dictionary<string, double> { ["floor_gb"] = floor.FloorGb, ["resume_gb"] = floor.ResumeGb };
            body["disk_roots"] = floor.Roots;
            if (pace.Disk is { } disk) body["disk_hold"] = disk.Short;
        }
        // pace-gate.py holds each tool call this long; the average is what the next refresh corrects the
        // measured rate by (Pacer.AgentDelay), so it's kept until it decays even once the hold is off.
        var nowUtc = UtcNow();
        var average = AgentDelay(nowUtc);
        var delay = pace?.AgentDelaySeconds ?? 0;
        if (delay > 0) body["pace_delay_seconds"] = delay;
        if (average >= 0.5) body["pace_delay_avg"] = Math.Round(average, 1);
        // While this file is stale (a stalled or dead daemon) the gate keeps holding at its last pace until this reset,
        // rather than letting every call through unheld (M.ORCH-T205).
        if ((pace?.ResetUtc ?? (noFiveHourWindow ? null : status.CurrentBlock?.EndUtc)) is { } windowReset)
            body["window_reset"] = windowReset.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "Z";
        var key = JsonSerializer.Serialize(body);
        // Readers show the file's age, so refresh it at least once a minute even when nothing changed.
        if (key == lastWritten && nowUtc - lastWrittenUtc < TimeSpan.FromMinutes(1)) return;

        body["timestamp"] = nowUtc.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "Z";
        // The row first: it's what the gates read. The file after it, for the readers outside this repo; the gates read
        // whichever of the two is newer, so either one landing keeps them paced.
        var json = JsonSerializer.Serialize(body, new JsonSerializerOptions { WriteIndented = true });
        string? rowError = null;
        try { Db?.SaveState(StateName, json); }
        catch (Exception ex) when (ex is System.Data.Common.DbException or IOException or UnauthorizedAccessException) { rowError = ex.Message; }
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            var temp = Path + ".tmp";
            File.WriteAllText(temp, json);
            Replace(temp);
            lastWritten = key;
            lastWrittenUtc = nowUtc;
            FailingSinceUtc = null;
            LastError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not silent any more: the daemon reports it, since a file that can't be replaced goes stale (M.ORCH-T205).
            FailingSinceUtc ??= nowUtc;
            LastError = rowError is null ? ex.Message : $"{ex.Message}; the database's row: {rowError}";
        }
    }

    /// <summary>The status as last written: the database's row or the file, whichever is newer; null when neither is there.</summary>
    internal string? ReadLatest()
    {
        string? row = null, file = null;
        try { row = Db?.LoadState(StateName)?.Value; }
        catch (Exception ex) when (ex is System.Data.Common.DbException or IOException or UnauthorizedAccessException) { }
        try { if (File.Exists(Path)) file = File.ReadAllText(Path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (row is null || file is null) return row ?? file;
        return string.CompareOrdinal(Stamp(row), Stamp(file)) >= 0 ? row : file;

        static string Stamp(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                return doc.RootElement.TryGetProperty("timestamp", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : "";
            }
            catch (JsonException) { return ""; }
        }
    }

    /// <summary>Since when every write has failed (the file couldn't be replaced); null while writes land.</summary>
    public DateTime? FailingSinceUtc { get; private set; }

    /// <summary>Why the last write failed; null once one lands.</summary>
    public string? LastError { get; private set; }

    /// <summary>How long a replace is retried while the file is held open; tests shorten it.</summary>
    internal TimeSpan ReplaceRetry { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Moves <paramref name="temp"/> over the file, retrying while it's held open. Every pace gate re-reads this file every
    /// few seconds while it holds a call, and Python opens it without delete sharing, so a replace that lands while any one
    /// of them has it open fails. Under heavy load (dozens of held calls) one try after another failed and the file went
    /// stale for minutes while the daemon kept ticking (M.ORCH-T205, 2026-10-17 04:47-04:52Z); one quick try was the whole
    /// write, and its failure was swallowed.
    /// </summary>
    private void Replace(string temp)
    {
        var giveUp = DateTime.UtcNow + ReplaceRetry;
        for (var wait = 10; ; wait = Math.Min(wait * 2, 100))
        {
            try
            {
                File.Move(temp, Path, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && DateTime.UtcNow < giveUp)
            {
                Thread.Sleep(wait);
            }
        }
    }

    private static string Clock(DateTime utc) => utc.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture);

    /// <summary>How long the gate stops honoring a file nobody refreshes: the orchestrator isn't running, so nothing paces.</summary>
    public static readonly TimeSpan GateStale = TimeSpan.FromMinutes(3);

    /// <summary>
    /// The agent delay averaged over <see cref="BudgetCalculator.ControlWindow"/> as of <paramref name="nowUtc"/>
    /// (an exponential average of the delay the file has been asking for), which is how much the recent
    /// burn rate was slowed. 0 when no file of ours, or one too old to have been obeyed.
    /// </summary>
    public double AgentDelay(DateTime nowUtc)
    {
        try
        {
            if (ReadLatest() is not { } latest) return 0;
            using var doc = JsonDocument.Parse(latest);
            var root = doc.RootElement;
            if (!root.TryGetProperty("source", out var s) || !IsOurSource(s.GetString())) return 0;
            if (!root.TryGetProperty("timestamp", out var t) ||
                !DateTime.TryParse(t.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at))
                return 0;
            var held = root.TryGetProperty("pace_delay_seconds", out var d) ? d.GetDouble() : 0;
            var average = root.TryGetProperty("pace_delay_avg", out var a) ? a.GetDouble() : 0;
            // The gate holds at a stale file's pace until its window resets (M.ORCH-T205), and ignores one without that
            // reset once it's stale; past either the agents weren't held at all.
            var trusted = root.TryGetProperty("window_reset", out var w) && w.ValueKind == JsonValueKind.String &&
                DateTime.TryParse(w.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var reset)
                ? Math.Max((reset - at).TotalMinutes, GateStale.TotalMinutes) : GateStale.TotalMinutes;
            var obeyed = Math.Clamp((nowUtc - at).TotalMinutes, 0, trusted);
            var idle = Math.Max(0, (nowUtc - at).TotalMinutes - obeyed);
            var window = BudgetCalculator.ControlWindow.TotalMinutes;
            average += (held - average) * (1 - Math.Exp(-obeyed / window));
            return average * Math.Exp(-idle / window);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
        {
            return 0;
        }
    }

    /// <summary>Whether a status file's <c>source</c> is this app's: the engine's name, which it writes (M.ORCH-T4971), or the SideBar
    /// name an interim build wrote (M.ORCH-T4939).</summary>
    private static bool IsOurSource(string? source) =>
        source is MindAttic.SideBar.Platform.SideBarNames.Engine or MindAttic.SideBar.Platform.SideBarNames.Product;

    private void RemoveOwnFile()
    {
        lastWritten = null;
        try { Db?.DeleteState(StateName); }
        catch (Exception ex) when (ex is System.Data.Common.DbException or IOException or UnauthorizedAccessException) { }
        try
        {
            if (!File.Exists(Path)) return;
            using (var doc = JsonDocument.Parse(File.ReadAllText(Path)))
            {
                if (!doc.RootElement.TryGetProperty("source", out var s) || !IsOurSource(s.GetString())) return;
            }
            File.Delete(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }
}
