using MindAttic.Orchestrator.Budget;

namespace MindAttic.Orchestrator.Ui.Dashboard.Logins;

/// <summary>
/// The login cards and their usage charts, UI-neutral (M.ORCH-T3681): the logins slice (each login's 5-hour and weekly bars,
/// reset times, lock/off state, billing and org) and the charts slice (each login's series with its cutoffs), held here and
/// changed on the <see cref="IUiScheduler"/>, with the card and chart rules the WPF dashboard draws by. A host publishes them
/// through <see cref="LoginsSource"/> and <see cref="ChartsSource"/> (M.ORCH-T3772).
/// </summary>
public sealed class LoginCardsModel(IUiScheduler scheduler)
{
    private IReadOnlyList<LoginCard> logins = [];
    private IReadOnlyList<LoginChart> charts = [];

    /// <summary>The logins slice.</summary>
    public IReadOnlyList<LoginCard> Logins => Volatile.Read(ref logins);

    /// <summary>The charts slice.</summary>
    public IReadOnlyList<LoginChart> Charts => Volatile.Read(ref charts);

    /// <summary>The logins slice as a host publishes it, set with each <see cref="Update"/> that changed it.</summary>
    public UiSliceValue<LoginsSlice> LoginsSource { get; } = new(Contract.OrchestratorStatePaths.Logins, new([]));

    /// <summary>The charts slice as a host publishes it, set with each <see cref="Update"/> that changed it.</summary>
    public UiSliceValue<ChartsSlice> ChartsSource { get; } = new(Contract.OrchestratorStatePaths.Charts, new([]));

    /// <summary>Raised on the scheduler after <see cref="Update"/> changed either slice.</summary>
    public event EventHandler? Changed;

    /// <summary>Replaces both slices on the scheduler, raising <see cref="Changed"/> when either differs from what it holds.</summary>
    public void Update(IReadOnlyList<LoginCard> nextLogins, IReadOnlyList<LoginChart> nextCharts)
    {
        ArgumentNullException.ThrowIfNull(nextLogins);
        ArgumentNullException.ThrowIfNull(nextCharts);
        scheduler.Post(() =>
        {
            if (logins.SequenceEqual(nextLogins) && charts.SequenceEqual(nextCharts)) return;
            Volatile.Write(ref logins, nextLogins);
            Volatile.Write(ref charts, nextCharts);
            LoginsSource.Set(new(nextLogins));
            ChartsSource.Set(new(nextCharts));
            Changed?.Invoke(this, EventArgs.Empty);
        });
    }

    /// <summary><paramref name="row"/>'s card as of <paramref name="nowUtc"/>; a login the roster has no row for has no readings.</summary>
    public static LoginCard Card(string email, string displayName, string? color, AccountRow? row, DateTime nowUtc,
        bool signedIn, bool locked, bool off, string? billing) =>
        new(email, displayName, color, signedIn, locked, off,
            new UsageWindow(row?.FiveHourUsedAt(nowUtc), row?.FiveHourResetAt(nowUtc)),
            new UsageWindow(row?.WeekUsedAt(nowUtc), row?.WeekResetAt(nowUtc)),
            billing, row?.Org);

    /// <summary><paramref name="email"/>'s charts with its own cutoffs from <paramref name="cutoffs"/>, else the global ones
    /// (<paramref name="fiveHourFallback"/>, <paramref name="weeklyFallback"/>: the live settings when the caller has them).
    /// <paramref name="hasFiveHourWindow"/> is false for a solo Ultra login, which gets no 5-hour series.</summary>
    public static LoginChart Chart(string email, Utilization? fiveHour, Utilization? weekly, bool hasFiveHourWindow,
        IEnumerable<UsageCutoff>? cutoffs, bool compact = false,
        int fiveHourFallback = UsageCutoffs.DefaultFiveHourPercent, int weeklyFallback = UsageCutoffs.DefaultWeeklyPercent) =>
        new(email, hasFiveHourWindow && fiveHour is { } f ? LoginCharts.FiveHour(f, compact) : null,
            weekly is { } w ? LoginCharts.Weekly(w, compact) : null,
            UsageCutoffs.FiveHourFor(cutoffs, email, fiveHourFallback), UsageCutoffs.WeeklyFor(cutoffs, email, weeklyFallback));

    /// <summary>A usage bar's fill: the used percent, never below 0; 0 before any reading.</summary>
    public static double BarPercent(double? usedPercent) => Math.Max(0, usedPercent ?? 0);

    /// <summary>The usage band (M.ORCH-T1191): Low under a third, Mid through the middle third, High from two-thirds up, a fixed
    /// band on the raw percentage, unlike the tab light's cutoff-relative status. No reading yet is Low.</summary>
    public static UsageBand BandOf(double? usedPercent) => usedPercent switch
    {
        { } u when u >= 67 => UsageBand.High,
        { } u when u >= 34 => UsageBand.Mid,
        _ => UsageBand.Low,
    };

    /// <summary>A tab's login's roster row (M.ORCH-T628): by <paramref name="email"/>, any case, or with none the account
    /// <paramref name="current"/> (whoever is signed in to the global login). Null when the roster doesn't know it.</summary>
    public static AccountRow? RowFor(IReadOnlyList<AccountRow> rows, string? email, string? current) => email is null
        ? rows.FirstOrDefault(r => r.Account == current)
        : rows.FirstOrDefault(r => string.Equals(r.Email, email, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a login's "+ Add" is enabled (M.ORCH-T2185): signed in and not locked.</summary>
    public static bool CanAddCli(bool signedIn, bool locked) => signedIn && !locked;

    /// <summary>"+ Add"'s tooltip while locked; null otherwise, so each button keeps its own wording.</summary>
    public static string? AddCliLockedTip(bool locked) => locked ? "Locked: right-click > Unlock to use this login" : null;

    /// <summary>The weekly chart in words (M.ORCH-T1403); empty only before the first snapshot.</summary>
    public static string WeeklyCaption(Utilization? utilization, bool loaded, string login = "this login") => utilization switch
    {
        null => loaded ? "No weekly reset known yet, so there's no pace to draw this week against." : "",
        { HasLastWindow: true } u =>
            $"No week running: the last ended at {Formatting.ResetTime(u.EndUtc, DateTime.UtcNow)} at {Formatting.FiveHourPercent(u.NowPercent)}; " +
            $"the next starts with {login}'s next prompt.",
        { Ended: true } => "No week running: the next starts with your next prompt.",
        { } u => RunningWeek(u),
    };

    private static string RunningWeek(Utilization u) =>
        $"{Formatting.FiveHourPercent(u.NowPercent)} of the week used, {(u.OverNow ? "over" : "under")} pace ({u.PaceAt(u.NowUtc):0}% by now). " +
        $"At the recent rate it ends near {u.ProjectedEndPercent:0}% at {Formatting.ResetTime(u.EndUtc, u.NowUtc)}; the target is {u.TargetPercent:0}%.";
}
