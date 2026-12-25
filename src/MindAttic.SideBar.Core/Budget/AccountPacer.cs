using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Budget;

/// <summary>One per-CLI Claude login's own budget and pace (M.ORCH-T559), as <see cref="Snapshot.Accounts"/> lists them.</summary>
/// <param name="Email">The account (its folder's name).</param>
/// <param name="Account">Its key as <see cref="ClaudeAccount.Current"/> keys it (the ledger's account); null when unreadable.</param>
/// <param name="Sessions">CLIs and subagents that spent on it in the last <see cref="BudgetCalculator.RecentWindow"/>.</param>
public sealed record AccountPace(string Email, string Directory, string? Account, BudgetStatus Budget, Pace Pace, Utilization? Utilization, int Sessions)
{
    /// <summary>This login's current week against its pace (M.ORCH-T1403), for the dashboard's weekly graph.</summary>
    public Utilization? WeeklyUtilization { get; init; }

    /// <summary>In a mesh, this login's cluster total and each machine's share of it (M.ORCH-T2572); null outside one.</summary>
    public SideBar.Mesh.MeshPace.ClusterUsage? Cluster { get; init; }

    /// <summary>The login has no 5-hour window (Ultra, <see cref="AccountPacer.HasNoFiveHourWindow"/>): nothing may act on its
    /// 5-hour reading or trend (owner 2026-12-08).</summary>
    public bool NoFiveHourWindow { get; init; }

    /// <summary>The login's plan has no 5-hour window (Ultra): unlike <see cref="NoFiveHourWindow"/>, not also true for a login that
    /// only lacks a current reading; for display (M.ORCH-T4803).</summary>
    public bool PlanHasNoFiveHourWindow { get; init; }
}

/// <summary>
/// Paces each per-CLI Claude login on its own (M.ORCH-T559): its 5-hour and weekly windows are its token pool's, not the global
/// login's, so each gets its own budget (from Claude's meter in its folder and the transcripts of the sessions on it), its own
/// pace and subagent allowance (from its own subagents' marks), written to its folder's <c>rl-status.json</c> for the hooks of
/// the CLIs on it, and its own week of readings, which size its limit and grade its windows in the pace ledger. The global
/// login's pace leaves those sessions out (<see cref="ContextCycler.OnOwnLogin"/>).
/// </summary>
public sealed class AccountPacer
{
    /// <summary>The login folders whose accounts are paced, each on its own.</summary>
    public AccountDirs Dirs { get; init; } = new();

    /// <summary>Where each login's readings are also kept (<c>usage_samples</c>, under its email, M.ORCH-T3113); null keeps
    /// them only in the login's samples file.</summary>
    public Settings.OrchestratorDb? Db { get; init; }

    /// <summary>Where transcripts are, to tell a subagent's mark from one whose transcript went quiet.</summary>
    public string? ProjectsDir { get; init; }

    /// <summary>Asks Claude's meter for an account none of whose CLIs has drawn a statusline lately; off in tests.</summary>
    public bool Probe { get; init; } = true;

    /// <summary>The logins the user let past their weekly target (M.ORCH-T694, <see cref="WeeklyAllowances"/>): each is paced to
    /// its week's wall, not the weekly target, until its allowance ends. Null holds every login to the target.</summary>
    public Func<IReadOnlyList<WeeklyAllowance>>? Allowances { get; init; }

    /// <summary>The members' own usage cutoffs (M.ORCH-T707, <see cref="UsageCutoffs"/>); null: the defaults for every login.</summary>
    public Func<IReadOnlyList<UsageCutoff>>? Cutoffs { get; init; }

    /// <summary>The logins locked by hand or by their own weekly cutoff (M.ORCH-T2117, <see cref="LoginLocks"/>); null: none
    /// locked.</summary>
    public Func<IReadOnlyList<LoginLock>>? Locks { get; init; }

    /// <summary>The organization's members (M.ORCH-T5720), which say whether the login on the API key's folder is the owner's own
    /// (<see cref="Billing.ApiKeyPerson.OwnerSignedIn"/>); null knows none, so any login there is borrowed.</summary>
    public Func<IReadOnlyList<Member>>? Members { get; init; }

    /// <summary>Where the logins the owner let run into the Team's usage credits are kept (M.ORCH-T5368, <see cref="UsageCreditOptIns"/>),
    /// and their credit spend counted; null: every login stays within its plan.</summary>
    public JsonStore? UsageCreditStore { get; init; }

    /// <summary>Whether a live Claude CLI runs on the login (by email) right now (M.ORCH-T1119); null counts every login as having one.</summary>
    public Func<string, bool>? CliOnLogin { get; init; }

    /// <summary>The cluster's burn per login (M.ORCH-T2570, M.ORCH-T2571): published and read off the tick by the process
    /// writing the statuses. Null, or no mesh config, paces each login on this machine alone, as before.</summary>
    public SideBar.Mesh.MeshBurn.Keeper? Mesh { get; init; }

    /// <summary>Whether the login's tabs bill its long-lived token (<see cref="LoginTokens.TabEnv"/>: kept, unexpired and unsealable here),
    /// so none of its CLIs holds the folder's own sign-in (M.ORCH-T1119).</summary>
    public Func<string, bool> TabsUseToken { get; init; } = email =>
        LoginTokens.Default.For(email) is { } t && t.Valid(DateTime.UtcNow) && LoginTokens.Reveal(t) is not null;

    /// <summary>Whether the meter probe may refresh <paramref name="email"/>'s folder sign-in (M.ORCH-T1119).</summary>
    private bool MayRefreshLogin(string email)
    {
        try { return MayRefresh(TabsUseToken(email), CliOnLogin?.Invoke(email) ?? true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Refreshing a folder's sign-in rotates its refresh token, signing out a CLI still holding the old one (M.ORCH-T684),
    /// so it's refreshed only when no CLI holds it: none runs on the login, or every tab on it bills the long-lived token instead.</summary>
    internal static bool MayRefresh(bool tabsUseToken, bool cliOnLogin) => tabsUseToken || !cliOnLogin;

    private sealed class State(AccountDir dir, AccountPacer owner)
    {
        public RateLimitStatusWriter Writer { get; } = new(dir.StatusPath) { Db = null };
        public ContextCycler Marks { get; } = owner.ProjectsDir is { } p ? new(dir.MarksDirectory) { ProjectsDir = p } : new(dir.MarksDirectory);
        private ClaudeMeterProbe? meter;
        public ClaudeMeterProbe? Meter => owner.Probe
            ? meter ??= new ClaudeMeterProbe
            {
                UsagePath = dir.UsagePath, CredentialsPath = dir.CredentialsPath, AccountKey = () => Account, Label = dir.Email,
                // Refreshed here too (M.ORCH-T1119): before, only the global login's probe was, so a login whose CLIs bill its
                // long-lived token, which never refreshes the folder's sign-in, went blind once that sign-in's 8-hour token expired.
                MayRefresh = () => owner.MayRefreshLogin(dir.Email),
                TabsOnToken = () => Sessions.LoginTokens.Default.For(dir.Email)?.Valid(DateTime.UtcNow) == true,
            }
            : null;
        public List<UsageSample>? Samples;
        /// <summary>Whether the week of <see cref="Samples"/> is in the database (the backfill after a start went through).</summary>
        public bool SamplesInDb;
        /// <summary>Who's signed in to the folder, as of this tick.</summary>
        public string? Account;
        /// <summary>Claude's week at this login's stop line, held until its reset as the hooks latch it, and the account it was
        /// seen for (bughunt 2026-10-27: the global login's hold, M.ORCH-T438, per login).</summary>
        public ReportedWindow? WeekStop;
        public string? WeekStopAccount;
        /// <summary>The highest stop percent seen in this login's current window (M.ORCH-T2002).</summary>
        public BudgetCalculator.StopHold? StopHold;
        /// <summary>The signed-in account's plan ("Ultra" has no 5-hour window, M.ORCH-T1885), read once per account signed in:
        /// its .claude.json can run to megabytes.</summary>
        public string? Plan;
        public string? PlanAccount;
        /// <summary>The other member the folder is signed in as (M.ORCH-T1896); null when it's its own.</summary>
        public string? BorrowedFrom;
        /// <summary>The owner's own login the API key's folder is signed in to (M.ORCH-T5720), whose cutoffs, allowance and lock
        /// it's paced by; null for any other folder.</summary>
        public string? OwnerLogin;
        /// <summary>When the folder's signed-in account last changed (M.ORCH-T1976): its sessions' hits and spend from before
        /// are a previous account's, never this one's. Null: unknown, everything counts. Kept with its limit hits.</summary>
        public DateTime? SignedInSince;
        public bool SignedInSinceKnown;
    }

    /// <summary>The pace of a login whose folder is signed in as <paramref name="other"/>, not its own <paramref name="email"/>
    /// (M.ORCH-T1896): stopped, no subagents, so nothing more spends the other member's allowance through it.</summary>
    internal static Pace Borrowed(Pace pace, string email, string other) => pace with
    {
        Mode = PaceMode.Over,
        SessionCap = 0,
        SubagentAllowance = 0,
        Stop = true,
        // Not a window's stop (M.ORCH-T4945): no reset ends it, and it's said as what it is, never "the 5-hour window".
        StopKind = "borrowed",
        ResetUtc = null,
        StopText = $"This login is signed in as {other}, not {email}, so tool calls are refused: every call would spend {other}'s allowance. " +
            $"Sign it in as {email} (orchestrator login --account {email}). End your turn now with one short line saying where you stopped.",
        Note = $"{email}'s login is signed in as {other}: its usage is {other}'s, so nothing runs on it until it's signed in as {email} (orchestrator login --account {email}).",
        AgentNote = $"This login is signed in as {other}, not {email}: every call spends {other}'s allowance. Finish the current step and stop.",
    };

    /// <summary>The pace of a locked login (M.ORCH-T2117, <see cref="LoginLocks"/>): stopped, no subagents, as
    /// <see cref="Borrowed"/> is, until it's unlocked by hand.</summary>
    internal static Pace LockedPace(Pace pace, string email, LoginLock @lock) => pace with
    {
        Mode = PaceMode.Over,
        SessionCap = 0,
        SubagentAllowance = 0,
        Stop = true,
        // Not a window's stop (M.ORCH-T4945): its usage may be 0%, so it's said as a lock with its unlock command, and no
        // reset ends it.
        StopKind = "locked",
        ResetUtc = null,
        StopText = $"{email}'s login is locked{(@lock.Reason == LoginLocks.ReasonWeeklyCutoff ? " (its weekly cutoff)" : "")}, so tool calls are refused " +
            $"whatever its usage. Unlock it with: orchestrator org unlock {email}. End your turn now with one short line saying where you stopped.",
        Note = $"{email}'s login is locked{(@lock.Reason == LoginLocks.ReasonWeeklyCutoff ? " (its weekly cutoff)" : "")}: " +
            $"nothing runs on it until it's unlocked (orchestrator org unlock {email}).",
        AgentNote = $"{email}'s login is locked: finish the current step and stop.",
    };

    /// <summary>Whether <paramref name="plan"/> has no 5-hour window (a solo Ultra account), as the dashboard reads it.</summary>
    /// The one place this rule is decided (owner 2026-12-08: an Ultra login is never stopped by a 5-hour window); the hooks'
    /// no_five_hour_window() reads the plan the same way.
    public static bool HasNoFiveHourWindow(string? plan) => string.Equals(plan, "Ultra", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a login has a 5-hour window, on positive evidence only (owner 2026-12-09, M.ORCH-T4556): Claude's own meter
    /// reported one in <paramref name="latest"/>, its newest reading, and the plan isn't one without. No reading, or one with no
    /// 5-hour window, is none, so no learned 5-hour limit, pace, cool-off, hold or stop applies.</summary>
    public static bool HasFiveHourWindow(string? plan, ReportedUsage? latest) => latest?.FiveHour is not null && !HasNoFiveHourWindow(plan);

    /// <summary>Claude's meter for a login on <paramref name="plan"/>, its 5-hour reading dropped when the plan has no 5-hour
    /// window, so a reader (the rebalancer's "low" test, the cutoff alerts, the login picker's headroom) can't act on one.</summary>
    public static ReportedUsage? ForPlan(ReportedUsage? usage, string? plan) =>
        usage is not null && HasNoFiveHourWindow(plan) ? usage with { FiveHour = null } : usage;

    /// <summary>A pace stopped by a 5-hour window (or by no named window) with the stop lifted, for a login that has no 5-hour
    /// window (owner 2026-12-08, hard rule): a weekly stop stands.</summary>
    internal static Pace LiftFiveHourStop(Pace pace) =>
        pace is { Stop: true, StopKind: null } && pace.Governing != "weekly"
            ? pace with { Stop = false, Governing = null, ResetUtc = null, HoldProjectedPercent = null, AgentDelaySeconds = 0,
                Note = "No 5-hour window on this plan (Ultra): only the week is paced.", AgentNote = "" }
            : pace;

    /// <summary>A window's stop lifted for a login let run into the usage credits (M.ORCH-T5368); a lock or a borrowed sign-in stands.</summary>
    internal static Pace LiftForUsageCredits(Pace pace, UsageCreditOptIn credit) =>
        pace is { Stop: true, StopKind: null }
            ? pace with { Stop = false, Governing = null, ResetUtc = null, HoldProjectedPercent = null, AgentDelaySeconds = 0,
                Note = UsageCreditOptIns.Note(credit), AgentNote = "" }
            : pace with { Note = $"{pace.Note} {UsageCreditOptIns.Note(credit)}" };

    private readonly Dictionary<string, State> states = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Every signed-in account's budget and pace as of <paramref name="nowUtc"/>. With <paramref name="write"/> (the process
    /// keeping the global status, under its lease) each is written for its CLIs' hooks, its readings saved and its meter read.
    /// </summary>
    /// <param name="sessions">Every Claude session the transcripts hold.</param>
    /// <param name="onOwnLogin">Session → the config folder it runs under (<see cref="ContextCycler.OnOwnLogin"/>).</param>
    /// <param name="global">The global login's account key and its reading, already judged its own (M.ORCH-T4804): a folder
    /// signed in to that same account takes it too.</param>
    /// <remarks>Each account's typical per-session burn (for its own pace's session cap) is worked out here from its own
    /// sessions alone (M.ORCH-T1469): a CLI moved onto a fresh or lightly-used login must never read the global login's (or
    /// the login it moved from) typical burn as what one more session would cost, or a login with real room left coasts at
    /// low utilization and 0 recent burn, reading as stuck on someone else's budget. With no sessions of its own yet, it's
    /// null, which <see cref="Pacer.Compute"/> reads as "start one and measure it", never a borrowed rate.</remarks>
    public IReadOnlyList<AccountPace> Tick(IReadOnlyList<TranscriptSession> sessions, IReadOnlyDictionary<string, string> onOwnLogin,
        OrchestratorSettings settings, DateTime nowUtc, DateTime startOfTodayUtc, bool write, (string Account, ReportedUsage Reading)? global = null)
    {
        // Each folder's sign-in read once a tick: an account's .claude.json can run to megabytes.
        var accounts = Dirs.All().Select(d => (Dir: d, Account: d.Account)).Where(a => a.Account is { } k && k != ClaudeAccount.ApiKey).ToList();
        foreach (var gone in states.Keys.Where(k => accounts.All(a => a.Dir.Email != k)).ToList()) states.Remove(gone);
        if (accounts.Count == 0) return [];
        var byEmail = onOwnLogin
            .Select(o => (Session: o.Key, Dir: Dirs.Of(o.Value)))
            .Where(o => o.Dir is not null)
            .ToLookup(o => o.Dir!.Email, o => o.Session, StringComparer.OrdinalIgnoreCase);
        var result = new List<AccountPace>(accounts.Count);
        IReadOnlyList<WeeklyAllowance>? allowed = null;
        try { allowed = Allowances?.Invoke(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        IReadOnlyList<UsageCutoff>? cutoffs = null;
        try { cutoffs = Cutoffs?.Invoke(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        // Locked logins (M.ORCH-T2117), read once a tick: paced to a stop like a borrowed login.
        IReadOnlyList<LoginLock>? locks = null;
        try { locks = Locks?.Invoke(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        // The logins let run into the usage credits (M.ORCH-T5368), read once a tick.
        var credits = UsageCreditOptIns.Load(UsageCreditStore);
        foreach (var (dir, account) in accounts)
        {
            if (!states.TryGetValue(dir.Email, out var state)) states[dir.Email] = state = new State(dir, this);
            // The folder's signed-in account changed since the last tick (a /login switch, or another account sharing this
            // CLI's folder, M.ORCH-T1404): its samples are a previous account's own week of readings, not this one's, so
            // ReportedLimit.Highest/RaiseWeek must never be let raise this account's fresh, genuinely lower reading to match
            // them. Dropped here (the in-memory cache) and by LoadSamples below (the persisted file, same guard as
            // LoadLimits already uses for M.ORCH-T774).
            if (state.Account is not null && state.Account != account)
            {
                state.Samples = null;
                state.StopHold = null; // the old account's held stop isn't this one's (M.ORCH-T2010)
                // The probe asks again at once for the new account, not after the old one's backoff.
                state.Meter?.Reset();
                (state.SignedInSince, state.SignedInSinceKnown) = (nowUtc, true);
            }
            state.Account = account;
            if (state.PlanAccount != account)
            {
                AccountProfile? profile = null;
                try { profile = AccountProfile.Read(dir.ConfigPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
                state.Plan = profile?.Plan;
                // Signed in as another member (M.ORCH-T1896), read with the plan: once per account signed in.
                state.BorrowedFrom = profile?.Email is { } signed && !signed.Equals(dir.Email, StringComparison.OrdinalIgnoreCase) ? signed : null;
                state.OwnerLogin = null;
                state.PlanAccount = account;
            }
            // The API key's folder signed in by the owner to one of their own logins isn't borrowed: they chose to bill it
            // (M.ORCH-T5720). Asked until it's known, so members that can't be read just now don't leave it refused.
            if (state.BorrowedFrom is { } chosen && Billing.ApiKeyPerson.Is(dir.Email) && Members is { } readMembers)
            {
                try { if (Billing.ApiKeyPerson.OwnerSignedIn(dir.Email, chosen, readMembers())) (state.BorrowedFrom, state.OwnerLogin) = (null, chosen); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Data.Common.DbException) { }
            }
            var payer = state.OwnerLogin ?? dir.Email;
            var ids =byEmail[dir.Email].ToHashSet(StringComparer.Ordinal);
            var mine = sessions.Where(s => ids.Contains(s.SessionId)).ToList();
            // Let past its weekly target by the user (M.ORCH-T694): its week stops at the wall until the allowance ends.
            var (own, allowedWhy) = WeeklyAllowances.Apply(allowed, payer, UsageCutoffs.Apply(cutoffs, payer, settings), nowUtc);
            // Let run into the usage credits by the owner (M.ORCH-T5368): past both cutoffs to the walls, and past them while it may.
            var optIn = UsageCreditOptIns.For(credits, dir.Email);
            var mayCredit = UsageCreditOptIns.May(optIn, credits, settings);
            if (mayCredit) own = UsageCreditOptIns.Apply(own);
            result.Add(Pace(dir, state, mine, own, nowUtc, startOfTodayUtc, write, allowedWhy, LoginLocks.For(locks, payer), global,
                mayCredit ? optIn : null));
        }
        if (write) Mesh?.Tick(settings);
        return result;
    }

    private AccountPace Pace(AccountDir dir, State state, List<TranscriptSession> sessions, OrchestratorSettings settings,
        DateTime now, DateTime startOfTodayUtc, bool write, string? why = null, LoginLock? locked = null,
        (string Account, ReportedUsage Reading)? global = null, UsageCreditOptIn? credit = null)
    {
        // Since the folder's last sign-in change (M.ORCH-T1976), read back from its limits file after a restart: a transcript
        // mapped to this folder may hold a previous account's spend and walls, which must never stop the one signed in now.
        var stored = ReadLimits(dir);
        if (!state.SignedInSinceKnown)
        {
            state.SignedInSince = stored is null || stored.Account == "" || stored.Account == state.Account ? stored?.SignedInSinceUtc : now;
            state.SignedInSinceKnown = true;
        }
        var since = state.SignedInSince;
        var events = sessions.SelectMany(s => s.Events).Where(e => since is null || e.AtUtc >= since).OrderBy(e => e.AtUtc).ToList();
        // A reading the probe tagged with another account (the folder since re-signed, M.ORCH-T1404) is that account's, never
        // this one's: before, the old account's 99% landed in the freshly emptied samples and stopped the new account.
        bool Theirs(ReportedUsage? r) => r?.Account is { } a && state.Account is { } mine && a != mine;
        var reported = ReportedUsage.Load(now, dir.UsagePath);
        if (Theirs(reported)) reported = null;
        if (state.Meter?.LastReading is { } probed && !Theirs(probed)) reported = ClaudeMeterProbe.Fresher(reported, probed, now);
        // In a mesh (M.ORCH-T2571) the login's newest meter reading from any machine stands for it: the meter is account-wide.
        var mesh = write ? Mesh?.View(dir.Email, settings, now) : null;
        if (mesh is { Online: true } && SideBar.Mesh.MeshPace.NewestReading(mesh.Others) is { } elsewhere)
            reported = ClaudeMeterProbe.Fresher(reported, elsewhere, now);
        // A folder signed in to the global login's own account (M.ORCH-T4804), matched by account key, never by email: the
        // global meter is that account's too, so its fresh reading stands in when the folder's own is too old to pace on. With
        // no 5-hour window on either (Ultra), the newer reading wins, where Fresher would keep the folder's.
        if (global is { } g && state.Account is { } key && key == g.Account && !Theirs(g.Reading))
            reported = reported is null || ReportedUsage.Usable(reported.FiveHour, now) is null && ReportedUsage.Usable(g.Reading.FiveHour, now) is null
                && g.Reading.AtUtc > reported.AtUtc ? g.Reading : ClaudeMeterProbe.Fresher(reported, g.Reading, now);
        var noFiveHour = !HasFiveHourWindow(state.Plan, reported);
        var samples = state.Samples ??= LoadSamples(dir, state.Account);
        // The week's percent is kept with each reading, to learn how much of the week a 5-hour point costs (M.ORCH-T666).
        var recorded = ReportedLimit.Record(samples, reported, events, now, withWeek: true);
        if (recorded && write) SaveSamples(dir, state.Account, samples);
        if (write) KeepInDb(dir.Email, state, samples, recorded ? reported : null, now);
        var limit = ReportedLimit.Estimate(samples, settings);
        reported = ReportedLimit.Highest(samples, reported, now);
        // This account's own limit hits (M.ORCH-T774), read from its own sessions' transcripts: before this, a wall Claude
        // actually reported to one of this account's CLIs never reached BudgetCalculator (no LimitCalibration was ever
        // passed here), so the only thing stopping it was the percent-based target, and the pace ledger could only ever
        // say "Claude reported 100%", never "hit the 5-hour limit", for a per-CLI login. The file is small (pruned to
        // LimitCalibration.Keep), so it's read fresh every tick rather than cached on State, which would otherwise hold a
        // stale, wrongly-tagged merge across a live /login switch within this process's life. Tagged with the account, so a
        // folder re-signed to a different one (its own .claude.json changed under the same folder) starts fresh rather than
        // being held to the old account's wall, which for a weekly one could otherwise block it for days.
        var before = stored is null || (state.Account is not null && stored.Account != state.Account) ? [] : stored.Observations;
        // Covered only from where its events actually start, the polled history or the sign-in, whichever is later (M.ORCH-T2294).
        var historyStartUtc = startOfTodayUtc.AddDays(-StatusAggregator.HistoryDays);
        var coverageStartUtc = since is { } s0 && s0 > historyStartUtc ? s0 : historyStartUtc;
        var observed = LimitCalibration.Observe(sessions.SelectMany(s => s.Hits).Where(h => since is null || h.AtUtc >= since), events, coverageStartUtc);
        var limits = LimitCalibration.Merge(before, observed, now);
        var restamp = stored is null ? since is not null : stored.Account != (state.Account ?? "") || stored.SignedInSinceUtc != since;
        if (write && (restamp || !limits.SequenceEqual(before))) SaveLimits(dir, state.Account, limits, since);
        var calibration = new LimitCalibration(limits);
        // The stop counts what's been spent since Claude's percent was first seen, not since a statusline last restamped it (M.ORCH-T1110).
        var budget = BudgetCalculator.Compute(events, settings, now, startOfTodayUtc, learned: calibration, reported: reported, reportedLimit: limit,
            ledgerFromUtc: since, reportedSeenUtc: ReportedLimit.FirstSeen(samples, reported));
        budget = HoldWeeklyStop(state, budget, now);
        budget = BudgetCalculator.HoldStopPercent(budget, ref state.StopHold);

        var recentFrom = now - BudgetCalculator.RecentWindow;
        var active = sessions.Count(s => s.Events.Count > 0 && s.Events[^1].AtUtc >= recentFrom);
        var subagents = state.Marks.Subagents(out var seenThrough);
        // This login's own typical burn, from its own sessions alone (M.ORCH-T1469): never the global login's (or the one it
        // moved from), which could read a much heavier rate onto a fresh or lightly-spent login and make it look like not
        // even one more session fits when the window is barely touched.
        var ownTypicalPerSession = Pacer.TypicalPerSession(sessions.Select(s => s.Events), startOfTodayUtc.AddDays(-StatusAggregator.HistoryDays));
        // In a mesh the allowance is the cluster's, worked out on every machine's running subagents (M.ORCH-T2571), then split below.
        var clusterSubagents = subagents + (mesh is { Online: true } ? mesh.Others.Sum(r => r.Subagents) : 0);
        // A login with no 5-hour window (Ultra, owner 2026-12-08) gets no 5-hour pace, hold, stop or session cap (M.ORCH-T4543).
        var paceBudget = noFiveHour ? Pacer.WithoutFiveHour(budget) : budget;
        var pace = Pacer.Compute(paceBudget, active, ownTypicalPerSession, settings, now, state.Writer.AgentDelay(now), clusterSubagents) with
        {
            SubagentsSeenThroughUtc = seenThrough,
            SubagentsByCli = state.Marks.AliveSubagents(now).Where(x => x.Cli is not null)
                .GroupBy(x => x.Cli!.Value).ToDictionary(g => g.Key, g => g.Count()),
        };
        // No 5-hour window: no 5-hour trend, so no cool-off, abort, alert or chart reads one (M.ORCH-T4556).
        var utilization = noFiveHour ? null : UtilizationSeries.Build(samples, budget, settings.PaceTargetPercent,
            now, settings.PaceExponent, settings.UtilizationMinSpacingSeconds);
        // No 5-hour window (Ultra): no 5-hour trend raises or cools anything (owner 2026-12-08).
        pace = Pacer.UnderTarget(pace, noFiveHour ? null : utilization, settings.MaxSubagents);
        // Split across many CLIs whose live trend together crossed the pace line: new subagents start slower until it bends back (M.ORCH-T785).
        pace = Pacer.CoolOff(pace, noFiveHour ? null : utilization, Math.Max(active, pace.SubagentsByCli.Count), settings);
        // Under the pace guards' start line on both windows, none of the above holds anything: full speed (M.ORCH-T1592).
        pace = Pacer.Dormant(pace, paceBudget, settings, active);
        // No 5-hour window to spread its spend (a solo Ultra account, M.ORCH-T1885): its week is paced along a straight line to
        // its own weekly cutoff instead (M.ORCH-T4540), as a 5-hour window is paced to its 5-hour cutoff.
        // Hard rule (owner 2026-12-08): a login with no 5-hour window (Ultra) is never stopped, held or capped by a 5-hour
        // window, whatever a 5-hour reading, a learned block limit or a latch says. Only its week can stop it.
        var weekly = WeeklyUtilizationSeries.Build(samples, budget, settings.WeeklyStopPercent, now);
        if (noFiveHour)
        {
            pace = Pacer.WeeklyPace(pace, weekly, state.Writer.AgentDelay(now), settings.MaxSubagents, settings);
            pace = LiftFiveHourStop(pace);
        }
        // A login with a 5-hour window whose week binds (M.ORCH-T4541): every window to come run to the 5-hour pace target would
        // pass its weekly cutoff before the week resets, so the week is paced to its line beside the 5-hour pace, the stricter
        // governing. The target is the one Compute paces the 5-hour window to.
        else if (WeeklyBind.Projected(samples, reported, Math.Clamp(settings.PaceTargetPercent, 1, 100), settings.WeeklyStopPercent, now,
                     settings) is { Binds: true } bind)
            pace = Pacer.WeeklyPace(pace, weekly, state.Writer.AgentDelay(now), settings.MaxSubagents, settings, bind.ProjectedPercent);
        var fiveHourPercent = noFiveHour ? null : ReportedUsage.Usable(reported?.FiveHour, now)?.Percent;
        // A login with no limit learned yet is Unpaced with SubagentAllowance null, which otherwise falls back (Allocate.More)
        // to MaxConcurrentSessions minus every busy ticket across the whole workspace, leaving a fresh account no room of its
        // own (M.ORCH-T660). Its room is its own: the session setting, bounded by MaxSubagents, counted against its own marks.
        if (pace is { IsPaced: false, SubagentAllowance: null, Stop: false })
            // Max subagents 0 holds every new one (its help says so), not one (M.ORCH-T5431).
            pace = pace with { SubagentAllowance = settings.MaxSubagents <= 0 ? 0 : Math.Max(1, Math.Min(settings.MaxConcurrentSessions, settings.MaxSubagents)), Subagents = subagents };
        // Above the week's line no more sessions start than its rate pays for (M.ORCH-T4543); just under its weekly cutoff a
        // login starts nothing new while the work in flight finishes (M.ORCH-T4542).
        pace = Pacer.WeeklySessions(pace, weekly, active);
        // A login that may spend the usage credits (M.ORCH-T5368) has no cutoff to wind down short of, week or 5-hour.
        if (credit is null) pace = Pacer.WeeklyWindDown(pace, weekly, active, settings);
        // From the pace guards' start line the login works single-threaded: no new subagents (M.ORCH-T5420).
        pace = Pacer.SingleThread(pace, paceBudget, settings);
        // The room under the stop limits a burst of new subagents (M.ORCH-T959): they spend past the stop while it waits for a tool call.
        if (credit is null) pace = Pacer.CapByStopHeadroom(pace, fiveHourPercent, Pacer.StopPercent(settings), settings);
        // The cluster's allowance split between the machines running this login by demand, the same on every peer; or, with the
        // shared database unreadable, this machine's slice of it and a stop short of each cutoff (M.ORCH-T2571).
        var demand = subagents + active;
        SideBar.Mesh.MeshPace.ClusterUsage? cluster = null;
        var (fiveMargin, weekMargin) = mesh is null ? (0d, 0d) : OfflineMargins(mesh, pace.RecentPerHour / 60, budget, settings);
        if (mesh is { Online: true })
            (pace, cluster) = SideBar.Mesh.MeshPace.Online(pace, mesh, subagents, demand);
        else if (mesh is not null)
        {
            pace = SideBar.Mesh.MeshPace.Offline(pace, mesh.MachinesLastSeen, fiveHourPercent,
                Pacer.StopPercent(settings), ReportedUsage.Usable(reported?.Week, now)?.Percent, settings.WeeklyStopPercent,
                fiveMargin, weekMargin);
            cluster = new(false, pace.RecentPerHour / 60, subagents, pace.SubagentAllowance, []);
        }
        if (cluster is not null) cluster = cluster with { FiveHourMarginPercent = fiveMargin, WeekMarginPercent = weekMargin };
        // Short of RAM, nothing new starts, whatever the windows allow (M.ORCH-T1494).
        pace = Pacer.CapByMemory(pace, Activity.NodeAdmission.Observe(settings, now), settings);
        // Under the disk floor even after a self-cleanup, nothing new starts either (M.ORCH-T1679): the pace carries why.
        pace = Pacer.HoldForDisk(pace, Activity.DiskGuard.Shared.Observe(settings, now), settings);
        // Let past its weekly target by the user (M.ORCH-T694): said in its pace note, which its tab shows.
        if (why is not null) pace = pace with { Note = $"{pace.Note} {why}" };
        // Let run into the usage credits (M.ORCH-T5368): what it spends past 100% of either window is counted against them, and
        // no window's stop holds it while it's under its own dollar stop.
        if (credit is not null)
        {
            if (write && UsageCreditStore is { } creditStore && events.Count > 0 && events[^1].AtUtc > credit.CountedThroughUtc)
            {
                var pastPlan = ReportedUsage.Usable(reported?.FiveHour, now)?.Percent >= 100 || ReportedUsage.Usable(reported?.Week, now)?.Percent >= 100;
                try { credit = UsageCreditOptIns.Count(creditStore, dir.Email, events, pastPlan, settings) ?? credit; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
            }
            if (credit.StopUsd is not { } stop || credit.SpentUsd < stop) pace = LiftForUsageCredits(pace, credit);
        }
        // Signed in as another member (M.ORCH-T1896): every token its CLIs spend is that member's, so it gets no room at all.
        if (state.BorrowedFrom is { } other) pace = Borrowed(pace, dir.Email, other);
        // A locked login (M.ORCH-T2117): nothing new on it at all, until it's unlocked.
        if (locked is not null) pace = LockedPace(pace, state.OwnerLogin ?? dir.Email, locked);
        if (write)
        {
            state.Writer.Write(budget, pace, settings, noFiveHour);
            state.Marks.PruneSubagentMarks();
            // No statusline on this login has reported lately while it spends (a CLI waiting on its subagents): ask Claude.
            state.Meter?.Tick(ClaudeMeterProbe.SeenAt(reported, samples, now), events, now, samples: samples);
            if (state.Meter is { } probe) Observe(dir, state, probe, sessions.Count, events, now);
            // This machine's burn on the login, for every peer's cluster pace (M.ORCH-T2570).
            Mesh?.Report(new SideBar.Mesh.MeshBurn.Row(Mesh.Machine ?? "", dir.Email, reported?.FiveHour?.Percent, reported?.FiveHour?.ResetUtc,
                reported?.Week?.Percent, reported?.Week?.ResetUtc, reported?.AtUtc, pace.RecentPerHour / 60, subagents, demand));
        }
        // The weekly chart (M.ORCH-T1403): the same samples the 5-hour chart reads, against the login's own weekly stop.
        var weeklyUtilization = WeeklyUtilizationSeries.Build(samples, budget, settings.WeeklyStopPercent, now);
        return new AccountPace(dir.Email, dir.Directory, state.Account, budget, pace, utilization, active) { WeeklyUtilization = weeklyUtilization, Cluster = cluster, NoFiveHourWindow = noFiveHour, PlanHasNoFiveHourWindow = HasNoFiveHourWindow(state.Plan) };
    }

    /// <summary>The offline margins on a login's 5-hour and weekly windows (M.ORCH-T2636, <see cref="Orchestrator.Mesh.MeshPace.Margin"/>):
    /// each machine last seen on it at its peak burn in that window (this machine at least at its burn now), for the stale time
    /// plus the meter's reading interval, over the window's limit; a peak-relative 5-hour limit counts as unknown.</summary>
    internal static (double FiveHour, double Week) OfflineMargins(SideBar.Mesh.MeshPace.View mesh, double localPerMinute, BudgetStatus budget,
        OrchestratorSettings settings)
    {
        var peaks = (mesh.Peaks ?? []).ToList();
        if (!peaks.Any(p => p.Machine.Equals(mesh.Machine, StringComparison.OrdinalIgnoreCase)))
            peaks.Add(new(mesh.Machine, null, localPerMinute, null, localPerMinute));
        double Mine(SideBar.Mesh.MeshPace.Peak p, double peak) =>
            p.Machine.Equals(mesh.Machine, StringComparison.OrdinalIgnoreCase) ? Math.Max(peak, localPerMinute) : peak;
        var horizon = settings.MeshPaceStaleSeconds + ClaudeMeterProbe.StaleAfter.TotalSeconds;
        var five = SideBar.Mesh.MeshPace.Margin(peaks.Select(p => Mine(p, p.FiveHourPerMinute)), budget.BlockLimitIsPeak ? null : budget.BlockLimit,
            horizon, settings.MeshOfflinePaceMarginPercent, settings.MeshOfflinePaceMarginMaxPercent);
        var week = SideBar.Mesh.MeshPace.Margin(peaks.Select(p => Mine(p, p.WeekPerMinute)), budget.WeeklyLimit,
            horizon, settings.MeshOfflinePaceMarginPercent, settings.MeshOfflinePaceMarginMaxPercent);
        return (five, week);
    }

    /// <summary>
    /// The login's weekly stop held until its reset (bughunt 2026-10-27), as <see cref="StatusAggregator.HoldWeeklyStop"/> holds the
    /// global login's (M.ORCH-T438): an idle tab's statusline restamps an older, lower weekly percent, which would otherwise lift
    /// the stop while the week is past its line. Lifted at the reset, below the line as it is now (a raised cutoff or an
    /// allowance), or when another account signs in to the folder.
    /// </summary>
    private static BudgetStatus HoldWeeklyStop(State state, BudgetStatus budget, DateTime now)
    {
        if (state.WeekStop is { } held && (held.ResetUtc <= now || held.Percent < budget.WeeklyStopPercent || state.WeekStopAccount != state.Account))
            state.WeekStop = null;
        if (budget.WeeklyStopped(now) && budget.WeeklyStop is { } seen &&
            (state.WeekStop is null || seen.ResetUtc != state.WeekStop.ResetUtc || seen.Percent >= state.WeekStop.Percent))
            (state.WeekStop, state.WeekStopAccount) = (seen, state.Account);
        return state.WeekStop is null ? budget : budget with { WeeklyStop = state.WeekStop };
    }

    /// <summary>The <c>state</c> row (this machine's, left out of the dump) holding each login's meter probe: when it last asked
    /// and what came of it, so a window that went unseen can be traced afterwards (M.ORCH-T659).</summary>
    public const string ProbeStateName = "meter-probe";

    private readonly Dictionary<string, JsonObject> probeRows = new(StringComparer.OrdinalIgnoreCase);
    private string? probeRowsWritten;
    private readonly Dictionary<string, DateTime> notAskedSince = new(StringComparer.OrdinalIgnoreCase);

    private void Observe(AccountDir dir, State state, ClaudeMeterProbe probe, int sessions, List<UsageEvent> events, DateTime now) =>
        Observe(dir.Email, probe, sessions, events, now);

    /// <summary>Records the global login's probe in the same row as the own logins' (M.ORCH-T687), under <paramref name="key"/>
    /// (its email): the usage report found no row for it and said the meter "wasn't asked" while it asked every few minutes.</summary>
    public void ObserveGlobal(string key, ClaudeMeterProbe probe, int sessions, IReadOnlyList<UsageEvent> events, DateTime now) =>
        Observe(key, probe, sessions, [.. events], now);

    private void Observe(string email, ClaudeMeterProbe probe, int sessions, List<UsageEvent> events, DateTime now)
    {
        // Due but not asked for a while says why, once, in the log: that's the gap the next blind window would be.
        if (probe.IsDue && probe.Skipped is { } why)
        {
            if (!notAskedSince.TryGetValue(email, out var since)) notAskedSince[email] = since = now;
            if (now - since >= TimeSpan.FromMinutes(10))
            {
                ClaudeMeterProbe.Say?.Invoke(Serilog.Events.LogEventLevel.Warning, $"meter probe [{email}]: due for {(now - since).TotalMinutes:0} min but not asking: {why}");
                notAskedSince[email] = now;
            }
        }
        else notAskedSince.Remove(email);
        probeRows[email] = new JsonObject
        {
            ["asks"] = probe.Asks,
            ["lastAskUtc"] = probe.LastAskUtc?.ToString("O"),
            ["lastResult"] = probe.LastResult,
            ["failuresInRow"] = probe.FailuresInRow,
            ["needsSignIn"] = probe.NeedsSignIn,
            ["due"] = probe.IsDue,
            ["skipped"] = probe.Skipped,
            ["sessions"] = sessions,
            ["lastEventUtc"] = events.Count == 0 ? null : events[^1].AtUtc.ToString("O"),
        };
        var json = new JsonObject(probeRows.Select(r => KeyValuePair.Create(r.Key, (JsonNode?)r.Value.DeepClone()))).ToJsonString();
        if (json == probeRowsWritten) return;
        try
        {
            ReportedUsage.DefaultDb.SaveState(ProbeStateName, json);
            probeRowsWritten = json;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException) { }
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>The account's week of Claude's readings (<see cref="AccountDir.SamplesPath"/>, M.ORCH-T666), tagged with the
    /// account they were kept for; empty when there are none yet, or (<paramref name="account"/> given) when the folder's
    /// signed-in account has changed since they were saved, so ReportedLimit.Highest/RaiseWeek never raises a freshly
    /// signed-in account's genuinely lower reading to match a previous account's higher one (M.ORCH-T1404, the same guard
    /// <see cref="LoadLimits"/> already has for M.ORCH-T774). Old, untagged files (saved before this guard existed) are
    /// read as a bare array and kept, since there's no account to compare them against.</summary>
    public static List<UsageSample> LoadSamples(AccountDir dir, string? account = null)
    {
        try
        {
            if (!File.Exists(dir.SamplesPath)) return [];
            var text = File.ReadAllText(dir.SamplesPath);
            if (text.TrimStart().StartsWith('[')) return JsonSerializer.Deserialize<List<UsageSample>>(text, Json) ?? [];
            var stored = JsonSerializer.Deserialize<StoredSamples>(text, Json);
            return stored is null || (account is not null && stored.Account != account) ? [] : stored.Observations;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    /// <summary>Keeps <paramref name="email"/>'s readings in <c>usage_samples</c> (M.ORCH-T3113): the whole week once after a
    /// start (a row already kept is left as it was, so a re-run adds none), then each reading just recorded. A held database
    /// never fails the tick; the backfill is tried again on the next.</summary>
    private void KeepInDb(string email, State state, List<UsageSample> samples, ReportedUsage? recorded, DateTime now)
    {
        if (Db is null) return;
        IEnumerable<UsageSample> add = state.SamplesInDb ? samples.Where(s => recorded is not null && s.AtUtc == recorded.AtUtc) : samples;
        if (state.SamplesInDb && recorded is null) return;
        try
        {
            Db.AddUsageSamples(add.ToList(), now - Settings.OrchestratorHistory.KeepSamples, email);
            state.SamplesInDb = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException) { }
    }

    private static void SaveSamples(AccountDir dir, string? account, List<UsageSample> samples)
    {
        try
        {
            var temp = dir.SamplesPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new StoredSamples(account ?? "", samples), Json));
            File.Move(temp, dir.SamplesPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>What <see cref="AccountDir.SamplesPath"/> holds: the account it was kept for, and that account's own samples
    /// (M.ORCH-T1404, the same shape as <see cref="StoredLimits"/>: a bare array couldn't say whose readings they were, so a
    /// re-signed folder would keep reading the previous account's and could raise its own genuinely low reading to match them).</summary>
    private sealed record StoredSamples(string Account, List<UsageSample> Observations);

    /// <summary>This account's own limit hits (<see cref="AccountDir.LimitsPath"/>, M.ORCH-T774), tagged with the account
    /// they were kept for; empty when there are none yet, or (<paramref name="account"/> given) when the folder's signed-in
    /// account has changed since they were saved, so a previous account's wall (a weekly one could otherwise block a new
    /// sign-in for days) is never read as this one's.</summary>
    public static List<LimitObservation> LoadLimits(AccountDir dir, string? account = null)
    {
        var stored = ReadLimits(dir);
        return stored is null || (account is not null && stored.Account != account) ? [] : stored.Observations;
    }

    private static StoredLimits? ReadLimits(AccountDir dir)
    {
        try
        {
            if (!File.Exists(dir.LimitsPath)) return null;
            return JsonSerializer.Deserialize<StoredLimits>(File.ReadAllText(dir.LimitsPath), Json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static void SaveLimits(AccountDir dir, string? account, List<LimitObservation> limits, DateTime? signedInSince)
    {
        try
        {
            var temp = dir.LimitsPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new StoredLimits(account ?? "", limits) { SignedInSinceUtc = signedInSince }, Json));
            File.Move(temp, dir.LimitsPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>What <see cref="AccountDir.LimitsPath"/> holds: the account it was kept for, and that account's own observed
    /// hits (M.ORCH-T774 review: a bare array couldn't say whose hits they were, so a re-signed folder would keep reading the
    /// previous account's).</summary>
    private sealed record StoredLimits(string Account, List<LimitObservation> Observations)
    {
        /// <summary>When <see cref="Account"/> was signed in to the folder (M.ORCH-T1976); null when unknown.</summary>
        public DateTime? SignedInSinceUtc { get; init; }
    }
}
