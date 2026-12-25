using MindAttic.SideBar.Activity;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Status;
using MindAttic.SideBar.Ui.Dashboard.Live;
using MindAttic.SideBar.Ui.Dashboard.Tabs;

namespace MindAttic.SideBar.Ui.Dashboard.Logins;

/// <summary>What one pass of the login cards reads (M.ORCH-T4020): the snapshot, every login's tab, the roster, the settings, each
/// login's cutoffs and allowance past its weekly one, the locks, each per-CLI login's plan and the API key's tail.</summary>
public sealed record LoginCardsRead(Snapshot Snapshot, IReadOnlyList<LoginTab> Tabs, IReadOnlyList<AccountRow> Rows,
    OrchestratorSettings Settings, IReadOnlyList<UsageCutoff> Cutoffs, IReadOnlyList<WeeklyAllowance> Allowances,
    IReadOnlyList<LoginLock> Locks, IReadOnlyDictionary<string, string> Plans, string? KeyTail)
{
    /// <summary>The logins let run into the usage credits and the estimate of credit spent (M.ORCH-T5368); null: none read.</summary>
    public UsageCreditBook? Credits { get; init; }
}

/// <summary>
/// The login cards and charts worked out in Core (M.ORCH-T4020), so UiHost publishes the logins and charts slices with no WPF: each
/// login's tab as <see cref="LoginScope.Tabs(Snapshot, AccountDirs, IEnumerable{Member}?, bool?, IReadOnlySet{string}?)"/> lists them,
/// its own share of the snapshot, its roster row, its lock and its cutoffs, by the rules the WPF tab draws by. <see cref="DashboardModel"/>
/// runs it as a <see cref="BackgroundPoll"/> while it's started, every
/// <see cref="OrchestratorSettings.DashboardPollSeconds"/> when that is longer than the poll interval. In a mesh a login's colour is the one the
/// shared UI state holds for it (<see cref="SharedColors"/>, M.ORCH-T4137), and the cards are worked out again when that row changes.
/// </summary>
public sealed class LoginCardsFeed(DashboardModel model, Func<DateTime, LoginCardsRead?> read) : IDisposable
{
    private BackgroundPoll? poll;
    private readonly object ticking = new(), passing = new();
    private readonly LiveReadings readings = new();
    private LoginCardsRead? lastRead;

    /// <summary>Raised on the pass's thread after each pass with what it read and when, so what else is worked out from the same
    /// snapshot (the work slices, M.ORCH-T4024) reads it once.</summary>
    public event Action<LoginCardsRead, DateTime>? Passed;

    /// <summary>What the last pass read, null before the first.</summary>
    public LoginCardsRead? Last => Volatile.Read(ref lastRead);

    /// <summary>Runs a pass now and then every poll interval, and works the cards out
    /// again whenever a login's colour row of the shared UI replica changes.</summary>
    public void Start()
    {
        if (poll is not null) return;
        model.MeshUi.Replica.Changed += OnRowChanged;
        poll = new(Tick, Interval);
    }

    private void OnRowChanged(object? sender, MeshUiReplica.Change change)
    {
        if (SharedColors.LoginOf(change.Key) is null) return;
        try
        {
            Update(null, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "A shared login colour couldn't be laid over the login cards");
        }
    }

    /// <summary>One pass: reads, works out the cards and charts and puts them into the model. Never throws. One pass runs at a time,
    /// read and <see cref="Passed"/> included, so a slow read never lands after a newer one.</summary>
    public void Tick()
    {
        lock (ticking)
        {
            try
            {
                var now = DateTime.UtcNow;
                if (read(now) is { } r)
                {
                    Update(r, now);
                    Passed?.Invoke(r, now);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                OrchestratorLog.For("Dashboard").Warning(ex, "The login cards couldn't be read");
            }
        }
    }

    /// <summary>Keeps a status stream message's meter readings (M.ORCH-T4051) for the next pass, which lays each login's newest over
    /// its 5-hour and weekly figures while it's newer than the snapshot. The cards and charts aren't drawn for it: they change once
    /// every poll interval, however often readings are pushed (M.ORCH-T5539).</summary>
    public void ApplyStatus(StatusMessage message)
    {
        if (message.Readings.Count == 0) return;
        lock (passing) readings.Apply(message.Readings);
    }

    /// <summary>Rebuilds the cards from <paramref name="read"/>, a new read (only <see cref="Tick"/> gives one), else from the newest
    /// read as it stands inside the lock, so a meter reading or a colour change never lays an older read over a newer one.</summary>
    private void Update(LoginCardsRead? read, DateTime nowUtc)
    {
        var options = model.Aggregator.Options;
        lock (passing)
        {
            if (read is not null) lastRead = read;
            if (lastRead is not { } r) return;
            var (cards, charts) = Build(r, options.WorkingWindow, options.WaitingWindow, nowUtc, readings.Get, model.MeshFeed.Last is null ? null : Shared);
            model.Logins.Update(cards, charts);
        }
    }

    private (bool Shared, string? Hex) Shared(string email) => SharedColors.From(model.MeshUi.Replica.Get(SharedColors.LoginKey(email)));

    private TimeSpan Interval() =>
        OrchestratorSettings.SecondsSpan(model.Store.TryLoadSettings(out var s) ? s.DashboardPollSeconds : new OrchestratorSettings().DashboardPollSeconds, 1);

    /// <summary>Stops the passes.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref poll, null) is not { } running) return;
        model.MeshUi.Replica.Changed -= OnRowChanged;
        running.Dispose();
    }

    /// <summary>What <paramref name="model"/>'s stores hold now, as the WPF refresh reads it. Off the UI thread.</summary>
    public static LoginCardsRead Read(DashboardModel model, DateTime nowUtc) =>
        Read(model.Aggregator, model.Store, model.Aggregator.Refresh(), model.MeshFeed.Last?.Accounts, nowUtc);

    /// <summary>What <paramref name="store"/> holds now beside <paramref name="snapshot"/>, read through <paramref name="aggregator"/>'s
    /// database and billing switch, with the mesh's account rows <paramref name="meshAccounts"/> when known: the daemon's logins kind
    /// (<see cref="Status.AppBus.Logins"/>, M.ORCH-T4978) reads the same as the dashboard's cards.</summary>
    public static LoginCardsRead Read(StatusAggregator aggregator, JsonStore store, Snapshot snapshot, IEnumerable<AccountRow>? meshAccounts,
        DateTime nowUtc)
    {
        var dirs = new AccountDirs();
        var settings = store.TryLoadSettings(out var s) ? s : new OrchestratorSettings();
        IReadOnlyList<Member> members = [];
        try { members = MemberRoster.Load(aggregator.Db); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException) { }
        string? keyTail = null;
        try { keyTail = aggregator.BillingSwitch.KeyTail; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        var tabs = LoginScope.Tabs(snapshot, dirs, members, keyTail is not null, MemberUntil.Lapsed(settings.MemberUntil, DateTime.Now));
        IReadOnlyList<AccountRow> rows = [];
        try { rows = AccountRoster.Load(aggregator.Db, snapshot.Account, meshAccounts); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException) { }
        var plans = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var dir in dirs.All())
                if (dir.SignedInPlan is { } plan) plans[dir.Email] = plan;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new(snapshot, tabs, rows, settings, UsageCutoffs.Load(store), WeeklyAllowances.Active(store, nowUtc),
            LoginLocks.Load(store), plans, keyTail) { Credits = UsageCreditOptIns.Load(store) };
    }

    /// <summary>Every tab's card and charts in <paramref name="read"/>, in its order, as of <paramref name="nowUtc"/>; each login's
    /// share of the snapshot cut with the working and waiting windows, and each login's pushed meter reading from <paramref name="live"/>
    /// (by <see cref="MeterReading.Key"/>) laid over its 5-hour and weekly figures while it's newer than the snapshot. A login's
    /// colour is the one <paramref name="shared"/> holds for its email when it holds a row (the email's own colour for a cleared
    /// one), else its tab's.</summary>
    public static (IReadOnlyList<LoginCard> Cards, IReadOnlyList<LoginChart> Charts) Build(LoginCardsRead read, TimeSpan workingWindow,
        TimeSpan waitingWindow, DateTime nowUtc, Func<string, MeterReading?>? live = null, Func<string, (bool Shared, string? Hex)>? shared = null)
    {
        var all = read.Snapshot;
        var current = all.Account == ClaudeAccount.ApiKey ? null : all.Account;
        var cards = new List<LoginCard>(read.Tabs.Count);
        var charts = new List<LoginChart>(read.Tabs.Count);
        foreach (var tab in read.Tabs)
        {
            var email = tab.Email ?? all.GlobalEmail ?? "";
            var scoped = LoginScope.For(all, tab.Email, workingWindow, waitingWindow);
            var row = LoginCardsModel.RowFor(read.Rows, tab.Email, current);
            var cutoffEmail = row?.Email ?? tab.Email;
            var plan = row?.Plan ?? (cutoffEmail is { } pe && read.Plans.TryGetValue(pe, out var p) ? p : null);
            var hasFiveHour = !tab.IsApiKey && !AccountPacer.HasNoFiveHourWindow(plan);
            var fiveHourUsed = SnapshotFiveHourOf(scoped.Budget, row?.FiveHourUsedAt(nowUtc));
            var weekUsed = scoped.Budget?.WeeklyPercent ?? row?.WeekUsedAt(nowUtc);
            var fiveHourReset = scoped.Budget?.CurrentBlock?.EndUtc ?? row?.FiveHourResetAt(nowUtc);
            var weekReset = scoped.Budget?.WeekResetUtc ?? row?.WeekResetAt(nowUtc);
            if (!tab.IsApiKey && LiveOf(live, tab.Email, all) is { } l)
            {
                if (LiveReadings.Window(l.FiveHourPercent, l.FiveHourResetUtc, fiveHourUsed, fiveHourReset, nowUtc) is { } liveFiveHour)
                    (fiveHourUsed, fiveHourReset) = (liveFiveHour, l.FiveHourResetUtc);
                if (LiveReadings.Window(l.WeekPercent, l.WeekResetUtc, weekUsed, weekReset, nowUtc) is { } liveWeek)
                    (weekUsed, weekReset) = (liveWeek, l.WeekResetUtc);
            }
            var weeklyCutoff = WeeklyAllowances.For(read.Allowances, cutoffEmail, nowUtc) is not null
                ? 100 : UsageCutoffs.WeeklyFor(read.Cutoffs, cutoffEmail, read.Settings.WeeklyStopPercent);
            var fiveHourCutoff = UsageCutoffs.FiveHourFor(read.Cutoffs, cutoffEmail, (int)read.Settings.PaceTargetPercent);
            var locked = !tab.IsApiKey && AccountDirs.Normalize(cutoffEmail) is { } lockEmail && LoginLocks.For(read.Locks, lockEmail) is not null;
            var credit = tab.IsApiKey ? null : UsageCreditOptIns.For(read.Credits, AccountDirs.Normalize(cutoffEmail));
            var pastCutoff = !tab.IsApiKey && TabStatusRules.PastCutoffOf(weekUsed, weeklyCutoff, fiveHourUsed, fiveHourCutoff);
            var intoCredits = pastCutoff && credit is not null && (credit.StopUsd is not { } stop || credit.SpentUsd < stop);
            var off = !tab.SignedIn || (tab.IsApiKey ? all.ApiSpend is { OutOfCredit: true } : pastCutoff && !intoCredits);
            var colour = !tab.IsApiKey && email.Length > 0 && shared?.Invoke(email) is (true, var hex)
                ? hex ?? LoginLook.OwnColor(email) : LoginLook.CleanColor(tab.Color);
            cards.Add(new(email, tab.IsApiKey ? ApiKeyTitleOf(tab.Title, read.KeyTail) : tab.Title, colour, tab.SignedIn, locked, off,
                new UsageWindow(fiveHourUsed, fiveHourReset), new UsageWindow(weekUsed, weekReset), plan, row?.Org)
            {
                WeeklyPace = tab.IsApiKey ? WeeklyPaceLine.None : WeeklyPaceLine.Of(scoped.Pace, scoped.WeeklyUtilization, !hasFiveHour, !hasFiveHour),
                ApiSpend = tab.IsApiKey && tab.SignedIn ? all.ApiSpend?.Face : null,
                TeamCredit = tab.IsApiKey ? all.TeamCredit?.Face : null,
                UsageCredits = credit is null ? null : new(credit.StopUsd, credit.SpentUsd, intoCredits && tab.SignedIn),
            });
            var utilization = IsLoginIdle(scoped) ? IdleUtilization(scoped, row, read.Settings.PaceTargetPercent, nowUtc) : scoped.Utilization;
            charts.Add(LoginCardsModel.Chart(email, utilization, tab.IsApiKey ? null : scoped.WeeklyUtilization, hasFiveHour, read.Cutoffs,
                    fiveHourFallback: (int)read.Settings.PaceTargetPercent, weeklyFallback: read.Settings.WeeklyStopPercent)
                with { FiveHourCutoffPercent = fiveHourCutoff, WeeklyCutoffPercent = weeklyCutoff });
        }
        return (cards, charts);
    }

    /// <summary><paramref name="email"/>'s pushed reading while it's newer than <paramref name="snapshot"/>; the global login's tab (no
    /// email) also reads its person's per-CLI login, the newer winning, as WPF's tab does.</summary>
    public static MeterReading? LiveOf(Func<string, MeterReading?>? live, string? email, Snapshot snapshot)
    {
        if (live is null) return null;
        var r = live(MeterReading.KeyOf(email));
        if (email is null && snapshot.GlobalEmail is { Length: > 0 } global && live(MeterReading.KeyOf(global)) is { } own
            && (r is null || own.ReadUtc > r.ReadUtc))
            r = own;
        return r is not null && r.ReadUtc > snapshot.TakenUtc ? r : null;
    }

    /// <summary>"API key (…4921)"; "API key (none)" with no key in the Vault; the bare title for a key too short to show part of.</summary>
    public static string ApiKeyTitleOf(string title, string? tail) =>
        tail is null ? $"{title} (none)" : tail.Length == 0 ? title : $"{title} (…{tail})";

    /// <summary>A login's 5-hour % used: its own pace's block percent whenever one is running, else the roster's last reading.</summary>
    public static double? SnapshotFiveHourOf(BudgetStatus? budget, double? rosterFiveHourUsed) =>
        budget is { CurrentBlock: not null, BlockPercentUnknown: false } b ? b.BlockPercent : rosterFiveHourUsed;

    /// <summary>Nothing running on the login (M.ORCH-T629): none of its repos working and none of its agents working or with a
    /// subagent running.</summary>
    public static bool IsLoginIdle(Snapshot s) =>
        s.Working == 0 && !s.Agents.Any(a => a.State == AgentState.Working || a.Subagents.Count > 0);

    /// <summary>The login's window while it's idle (M.ORCH-T629): a real running window keeps its actual climb, just marked
    /// idle (M.ORCH-T787: a momentary idle read mustn't flatten a window that genuinely climbed); without one, the roster's
    /// last reading of it, or the next 5 hours from now at 0% once it has reset or was never read.</summary>
    public static Utilization IdleUtilization(Snapshot s, AccountRow? row, double targetPercent, DateTime nowUtc)
    {
        var target = s.Utilization?.TargetPercent ?? targetPercent;
        // A real window is already drawn (its own Actual readings): keep that climb rather than replacing it with a flat
        // line at the current %, which would erase genuine history whenever "idle" is read for only a moment.
        if (s.Utilization is { Ended: false, Idle: false } u && u.EndUtc > nowUtc) return u with { Idle = true };
        if (s.Budget is { CurrentBlock: { } ublock, BlockPercentUnknown: true } && row?.FiveHourUsedAt(nowUtc) is null && ublock.EndUtc > nowUtc)
            // No reading anywhere and nothing to compare to (M.ORCH-T1669): unknown, not a flat 0% line.
            return new Utilization(ublock.StartUtc, ublock.EndUtc, nowUtc, target, [], 0, 0, 0, TimeSpan.Zero, Unknown: true);
        if (s.Budget is { CurrentBlock: { } block } b && block.EndUtc > nowUtc)
            // Peak/no-limit-yet prefers the roster's own reported % (more authoritative than our rough peak-relative
            // guess) but the roster only ever holds the global ~/.claude sign-in, never a per-CLI AccountDir: without a
            // row for this login (M.ORCH-T806), fall back to the block's own rough BlockPercent, not 0.
            return UtilizationSeries.IdleWindow(block.EndUtc,
                b.BlockLimitIsPeak || b.BlockLimit <= 0 ? row?.FiveHourUsedAt(nowUtc) ?? (b.BlockPercentUnknown ? 0 : b.BlockPercent) : b.BlockPercent, target, nowUtc);
        return UtilizationSeries.IdleWindow(row?.FiveHourResetAt(nowUtc), row?.FiveHourUsedAt(nowUtc) ?? 0, target, nowUtc);
    }
}
