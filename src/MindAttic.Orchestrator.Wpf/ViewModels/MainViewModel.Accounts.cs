using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Sessions;
using System.Windows.Input;
using MindAttic.Components.Wpf.Mvvm;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>
/// The account roster the daemon keeps (every Claude account signed in to here, how much of its week and 5-hour window it
/// has left and when each resets). There's no account menu any more (M.ORCH-T628): every person is signed in at once, each
/// with a tab of their own (M.ORCH-T613) whose stat tiles carry that login's own numbers (<see cref="OwnRow"/>), and what
/// only the menu did moved to the Accounts view (the API key's billing switch there is gone: it's a person of its own,
/// M.ORCH-T906, and <c>orchestrator billing</c> is the command-line tool, M.ORCH-T956).
/// </summary>
public sealed partial class MainViewModel
{
    private IReadOnlyList<AccountRow> accountRows = [];
    private string? currentAccount;

    /// <summary>Each account's weekly stop line (M.ORCH-T609), from the weekly reserve setting as of the last refresh.</summary>
    private int weeklyStopPercent = MindAttic.Orchestrator.Settings.OrchestratorSettings.WeeklyStopFor(MindAttic.Orchestrator.Settings.OrchestratorSettings.DefaultWeeklyReservePercent);

    /// <summary>The pace target (M.ORCH-T629's idle chart's target line when the login has no utilization of its own).</summary>
    private double paceTargetPercent = new MindAttic.Orchestrator.Settings.OrchestratorSettings().PaceTargetPercent;
    private bool autoOpenLaunchers = new MindAttic.Orchestrator.Settings.OrchestratorSettings().AutoOpenLaunchers;

    /// <summary>This tab's login's roster row (M.ORCH-T628): on the global login's tab, whoever's signed in to it; on a per-CLI
    /// login's tab, the account with its email. Null when the roster doesn't know it.</summary>
    internal AccountRow? OwnRow => RowFor(accountRows, ScopeEmail, currentAccount);

    internal static AccountRow? RowFor(IReadOnlyList<AccountRow> rows, string? email, string? current) => email is null
        ? rows.FirstOrDefault(r => r.Account == current)
        : rows.FirstOrDefault(r => string.Equals(r.Email, email, StringComparison.OrdinalIgnoreCase));

    /// <summary>What <see cref="ApplyAccounts"/> shows, read from the database, the settings and the logins' files; each part
    /// null when it couldn't be read now, so what is shown stays.</summary>
    private sealed record AccountsRead(string? Account, IReadOnlyList<AccountRow>? Rows, MindAttic.Orchestrator.Settings.OrchestratorSettings? Settings,
        (IReadOnlyList<UsageCutoff> Cutoffs, IReadOnlyList<WeeklyAllowance> Allowances)? Limits);

    /// <summary>The read a refresh made off the UI thread for the next <see cref="ApplyAccounts"/> (M.ORCH-T1735): these reads
    /// ran on the UI thread at every refresh, and typing into a CLI tab waited behind them.</summary>
    private volatile AccountsRead? accountsRead;

    /// <summary>The settings as of the last refresh, for what is shown between refreshes; null before the first.</summary>
    private MindAttic.Orchestrator.Settings.OrchestratorSettings? shownSettings;

    /// <summary>The settings shown: the last refresh's (the global login's tab reads them for every tab), read now before the first.</summary>
    private MindAttic.Orchestrator.Settings.OrchestratorSettings ShownSettings => (root ?? this).shownSettings ?? store.LoadSettings();

    /// <summary>Reads what <see cref="ApplyAccounts"/> shows, and each login's meter state; safe off the UI thread. Never throws.</summary>
    private AccountsRead ReadAccounts(string? account, DateTime nowUtc)
    {
        IReadOnlyList<AccountRow>? rows = null;
        MindAttic.Orchestrator.Settings.OrchestratorSettings? settings = null;
        (IReadOnlyList<UsageCutoff>, IReadOnlyList<WeeklyAllowance>)? limits = null;
        try { rows = AccountRoster.Load(aggregator.Db, account, (root ?? this).meshAccountsRead); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Data.Common.DbException) { }
        try { settings = store.LoadSettings(); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException) { }
        try { limits = (UsageCutoffs.Load(store), WeeklyAllowances.Active(store, nowUtc)); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Data.Common.DbException) { }
        LoadMeterStates(nowUtc);
        return new(account, rows, settings, limits);
    }

    /// <summary>The process tree for the CLI tabs' update, when a tab is open to want it; null when it can't be read. Off the UI thread.
    /// Their Launcher and claude.exe working sets are sampled with it, for the tabs' callouts (M.ORCH-T2198), and the tickets'
    /// friendly names read, for the tabs' auto-names and the Queue's captions (M.ORCH-T2193).</summary>
    private IReadOnlyDictionary<int, int>? ReadParents()
    {
        ReadTicketNames();
        if (AllTerminals.Panes.Count == 0) return null;
        AllTerminals.WorkingSetsRead = AllTerminals.ReadWorkingSets();
        try { return MindAttic.Orchestrator.Sessions.ProcessTree.ParentMap(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private void ApplyAccounts(Snapshot next, DateTime nowUtc)
    {
        using var stall = MindAttic.Orchestrator.Term.Wpf.UiStallProbe.Doing("a refresh: reading accounts, settings and meters");
        // The roster is read once a refresh, by the global login's tab, which is applied first; every login's tab shows the same.
        if (root is not null)
        {
            accountRows = root.accountRows;
            weeklyStopPercent = root.weeklyStopPercent;
            paceTargetPercent = root.paceTargetPercent;
            // The global login's account is the global tab's: a per-CLI tab's snapshot names its own login's.
            currentAccount = root.currentAccount;
        }
        else
        {
            // Read off the UI thread with the snapshot when the refresh did (M.ORCH-T1735); read here otherwise.
            var read = accountsRead is { } ready && ready.Account == next.Account ? ready : ReadAccounts(next.Account, nowUtc);
            accountsRead = null;
            // Kept as it was when the roster can't be read now (M.ORCH-T1280): the settings/cutoffs/allowances/currentAccount
            // loads below are independent of it and must still run, and RaiseOwnNumbers() must still fire, so a transient
            // failure here doesn't also stall every other tile this method keeps current.
            if (read.Rows is { } rows) accountRows = rows;
            if (read.Settings is { } settings)
            {
                shownSettings = settings;
                weeklyStopPercent = settings.WeeklyStopPercent; paceTargetPercent = settings.PaceTargetPercent;
                tabBlinkTokens = settings.TabBlinkTokens;
                symbolTabLabels = settings.SymbolTabLabels;
                treeMenuLayout = settings.TreeMenuLayout;
                autoOpenLaunchers = settings.AutoOpenLaunchers;
                autoOpenGeneralPrompts = settings.AutoOpenGeneralPrompts;
                AllTerminals.ConfirmCloseEnabled = settings.ConfirmCliClose;
                // Each CLI in its own window (M.ORCH-T3332): this machine's own setting, the phone layout forcing tabs.
                AllTerminals.CliWindowsSetting = settings.CliWindows;
                AllTerminals.EndedLifetime = TimeSpan.FromMinutes(Math.Max(0, settings.EndedTabMinutes));
                AllTerminals.EndedMenuLifetime = TimeSpan.FromMinutes(Math.Max(0, settings.EndedLauncherTabMinutes));
                // Workspace CLI tabs named for their work (M.ORCH-T1817): the interval and the name's length, live from the Vault.
                AllTerminals.AutoNameEvery = TimeSpan.FromMinutes(Math.Max(0, settings.AutoTabNameMinutes));
                AllTerminals.AutoNameMaxChars = (int)Math.Max(14, settings.AutoTabNameMaxChars);
                AllTerminals.WorkspaceRoot = WorkspaceRoot;
                AllTerminals.TicketName ??= id => FriendlyNameOf(id);
                // The dashboard's intervals, live from the Vault (M.ORCH-T1595): the poll and resync timers read them at their next tick.
                DashboardTimings.Apply(settings);
                launcherRespawn.Spacing = DashboardTimings.LauncherSpacing;
                // Idle CLIs parked (M.ORCH-T2074): the idle time, live from the Vault; 0 never parks one.
                idleParker?.SetSettings(settings);
                idleParker?.SetIdleFor(TimeSpan.FromMinutes(Math.Clamp(settings.ParkIdleCliMinutes, 0, Settings.OrchestratorSettings.MaxParkIdleCliMinutes)));
            }
            // Each login's own cutoffs and who's allowed past the weekly one, for the tabs' disabled icon (M.ORCH-T757); kept as
            // they were when the store can't be read now.
            if (read.Limits is { } limits) (cutoffs, allowances) = limits;
            currentAccount = next.Account == ClaudeAccount.ApiKey ? null : next.Account;
            LoadMeterStates(nowUtc);
        }
        RaiseOwnNumbers();
    }

    /// <summary>When each per-CLI login's meter was last read (its <c>claude-usage.json</c>, as <c>org usage</c> reads it), and which
    /// logins' meters can't be read until the person signs in again (M.ORCH-T1119); the global login's tab keeps them for every tab.</summary>
    private IReadOnlyDictionary<string, DateTime> meterReadUtc = new Dictionary<string, DateTime>();
    private IReadOnlySet<string> signInAgain = new HashSet<string>();

    /// <summary>Each per-CLI login's plan as its own folder's sign-in names it (M.ORCH-T1751), read with the meter states.</summary>
    private IReadOnlyDictionary<string, string> loginPlans = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Each per-CLI login folder's signed-in email as its own <c>.claude.json</c> has it (M.ORCH-T1956), read with the
    /// meter states off the UI thread, so the login node's wrong-account line sees any other email, on the roster or not.</summary>
    private IReadOnlyDictionary<string, string> loginSignedInAs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private DateTime meterStatesReadUtc;

    /// <summary>How often <see cref="LoadMeterStates"/> rereads them: well inside <see cref="UsageReport.StaleAfter"/> (30s by
    /// default, the Vault setting MeterStatesSeconds, M.ORCH-T1595).</summary>
    private static TimeSpan MeterStatesEvery => DashboardTimings.MeterStates;

    private void LoadMeterStates(DateTime nowUtc)
    {
        if (nowUtc - meterStatesReadUtc < MeterStatesEvery) return;
        meterStatesReadUtc = nowUtc;
        try
        {
            var read = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            var plans = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var signedInAs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in OwnLoginDirs().All())
            {
                if (ReportedUsage.LoadAnyAge(dir.UsagePath) is { } r) read[dir.Email] = r.AtUtc;
                if (dir.SignedInPlan is { } plan) plans[dir.Email] = plan;
                if (dir.SignedInEmail is { Length: > 0 } who) signedInAs[dir.Email] = who;
            }
            meterReadUtc = read;
            loginPlans = plans;
            loginSignedInAs = signedInAs;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
        signInAgain = UsageReport.NeedingSignIn(ReportedUsage.DefaultDb);
    }

    /// <summary>Whether the Vault's API key bills every CLI right now.</summary>
    public bool IsOnApiKey => billing?.Mode == BillingModes.Api;

    private bool signingInAll;
    private RelayCommand? signInAllCommand;

    /// <summary>"Sign in all" (M.ORCH-T604): every account in the roster with no per-CLI login yet gets its own folder and its
    /// login, in turn, so every Claude Team seat stays signed in side by side and the global login is only the default.</summary>
    public ICommand SignInAllCommand => signInAllCommand ??= new RelayCommand(async () => await SignInAllAsync(), () => !signingInAll);

    /// <summary>Where the per-CLI logins' folders are; tests point it elsewhere (never the real ~/.claude-accounts).</summary>
    internal Func<AccountDirs> OwnLoginDirs { get; set; } = () => new AccountDirs();

    /// <summary>Runs <see cref="OwnLogins.SignInAll"/> off the UI thread (each login waits on the browser), saying each account
    /// as its login opens and finishes, a toast for each that failed, and the tally at the end.</summary>
    public async Task SignInAllAsync()
    {
        if (signingInAll) return;
        signingInAll = true;
        CommandManager.InvalidateRequerySuggested();
        void Say(string text)
        {
            billingMessage = text;
            billingMessageUtc = DateTime.UtcNow;
            Raise(nameof(BillingDetail));
        }
        Say("Signing every account in to its own login…");
        var opening = new Progress<string>(email => Say($"Opening {email}'s login in the browser…"));
        var finished = new Progress<OwnLoginResult>(r =>
        {
            Say(r.Message);
            if (r.Outcome == OwnLoginOutcome.Failed)
                Toasts.Insert(0, new ToastViewModel($"{r.Label} not signed in", r.Message, Palette.Over, null));
        });
        try
        {
            var rows = accountRows;
            var dirs = OwnLoginDirs();
            var results = await Task.Run(() => OwnLogins.SignInAll(dirs, rows,
                (dir, _) => ((IProgress<string>)opening).Report(dir.Email), r => ((IProgress<OwnLoginResult>)finished).Report(r),
                new TokenMinting(LoginTokens.Default)));
            var summary = OwnLogins.Summary(results);
            Say(summary);
            Toasts.Insert(0, new ToastViewModel("Sign in all", summary,
                results.Any(r => r.Outcome == OwnLoginOutcome.Failed) ? Palette.Waiting : Palette.Working, null));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Say($"Couldn't sign the accounts in: {ex.Message}");
            OrchestratorLog.For("Dashboard").Error(ex, "sign in all failed");
        }
        finally
        {
            signingInAll = false;
            CommandManager.InvalidateRequerySuggested();
            NoteLocalChange();
        }
        await RefreshAsync();
    }
}
