using System.Text.RegularExpressions;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using Serilog.Events;

namespace MindAttic.SideBar;

/// <summary>
/// The always-on loop Scheduler's Orchestrator.Daemon job runs at logon: keeps <c>rl-status.json</c> and the pace current, notices
/// stale assignments, cycles context, and feeds the CLIs where /allocate is on (holding <see cref="DispatchLease"/>). Every
/// event goes to MindAttic.Log; <c>echo</c> also gets it when someone is watching (the CLI's console).
/// Runs until cancelled; a failed refresh is logged and retried, since nobody sees a headless crash.
/// </summary>
public sealed partial class Daemon(JsonStore store, Action<LogEventLevel, string>? echo = null)
{
    private readonly Serilog.ILogger log = OrchestratorLog.For("Daemon");
    private readonly Notifier notifier = new();
    private string? notifyUrl;
    private DateTime intakeUtc;

    /// <summary>Brings the settings row and the MindAttic Vault file into agreement (<see cref="JsonStore.SyncVaultSettings"/>);
    /// a failure is said and tried again next tick, never thrown into the loop.</summary>
    private bool SyncVaultSettings()
    {
        try
        {
            if (!store.SyncVaultSettings()) return false;
            Say(LogEventLevel.Information, "settings: a MindAttic Vault change is now in the settings row and on every dashboard");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            Say(LogEventLevel.Warning, $"settings: couldn't sync the MindAttic Vault settings (retrying next tick): {ex.Message}");
            return false;
        }
    }

    /// <summary>Runs the daemon on the calling thread, ticking every <paramref name="interval"/> until <paramref name="cancel"/> is signalled.</summary>
    public void Run(TimeSpan interval, CancellationToken cancel)
    {
        var options = OrchestratorOptions.Load(store);
        using var lease = new DispatchLease(store.Directory, db: store.Db);
        StatusAggregator aggregator = null!;
        var statusFile = new RateLimitStatusWriter { Db = store.Db };
        void Build() => aggregator = new StatusAggregator(options, store, statusFile, lease);
        Build();

        Say(LogEventLevel.Information, $"daemon started (pid {Environment.ProcessId}, every {interval.TotalSeconds:0}s, workspace {options.WorkspaceRoot})");
        // With SQL Server the store, the rows only data/orchestrator.db and orchestrator.local.db still hold move into it (its schema
        // brought up to date first) and both files are renamed aside (M.ORCH-T5097); one that can't be is tried again next start.
        try
        {
            foreach (var line in Settings.OrchestratorMigration.RetireFiles(new Settings.OrchestratorDb(Settings.OrchestratorDb.LivePath),
                         OrchestratorSettings.SecondsSpan(store.LoadSettings().SqliteRetireSeconds)))
                Say(LogEventLevel.Information, line);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException or System.Data.Common.DbException)
        {
            Say(LogEventLevel.Warning, $"retiring the SQLite files: {ex.GetType().Name}: {ex.Message}");
        }
        // Disable is gone (M.ORCH-T2183): a member still marked disabled is locked instead (the lock logs it), before anything is picked.
        try { Budget.MemberRoster.MigrateDisabled(store, DateTime.UtcNow); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Data.Common.DbException)
        {
            Say(LogEventLevel.Warning, $"members: couldn't move disabled members to locks: {ex.Message}");
        }
        // Every meter ask and what came of it is on the record (M.ORCH-T659), to trace a window that went unseen.
        ClaudeMeterProbe.Say = (level, line) => Say(level, line);
        // The status stream (M.ORCH-T854): every reading and snapshot pushed to the open dashboards the moment it lands.
        // Each hosted CLI's queued prompts typed once it has settled idle (M.ORCH-T3136); one daemon delivers them.
        using var promptLease = new DispatchLease(store.Directory, Mesh.PromptQueuePump.LeaseName, store.Db);
        var prompts = PromptDelivery(promptLease);
        // A prompt queued (or changed) anywhere in the mesh gets a delivery pass at once, not only on the next badge change or
        // tick (M.ORCH-T3334): any queue/ row this replica applies pokes the pump (image rows, queueimg/, don't).
        MeshUi.Replica.Changed += (_, change) =>
        {
            if (change.Key.StartsWith(Mesh.MeshUiKeys.Queue, StringComparison.Ordinal)) prompts.Poke();
        };
        // Its HTTP calls to mesh peers, the Tailscale path, count per peer on Flow (M.ORCH-T4119); a daemon run without its
        // status stream, a test's, counts nothing.
        if (ServeStatus) Flow.MeshHttpFlow.Use();
        // The daemon's side of the app bus on Flow (M.ORCH-T4121): one counter, taken once, for the stream and the inbox.
        var busFlow = ServeStatus ? Status.AppBusFlow.Use(Status.AppBusFlow.Daemon) : null;
        using var status = ServeStatus ? new Status.StatusStreamServer { Files = WatchedUsage, ReadingsChanged = waiter.Poke, Flow = busFlow } : null;
        status?.Start();
        // Its inbox (M.ORCH-T872): a hook that ended a turn, or a writer of a usage file, says so the moment it does, rather than
        // the daemon noticing the file; any other kind written there is relayed to every subscriber.
        // The app bus (M.ORCH-T879): ticket changes, Orchestrator.Wpf's and Tickets.Desktop's presence and their requests of
        // each other go through the hub, every ticket change read from the database's change feed too, so a ticket filed,
        // approved or closed anywhere reaches every app (and this daemon's next plan) within seconds.
        // Every running CLI on the bus (M.ORCH-T4979), set once the hub exists: poked when a hosted CLI starts or ends.
        Status.CliBusPublisher? clis = null;
        var hub = status is null ? null : new Status.AppBusHub(status, new Tickets.TicketActivityFeed())
        {
            TicketChanged = waiter.Poke,
            // The roster, orgs, settings, cutoffs, allowances and reminders (M.ORCH-T891, M.ORCH-T1397): this store's are kept for
            // connecting dashboards, and a change to one brings the next plan forward at once (PokeNow, not the throttled Poke):
            // a deliberate org command (limit/allow/disallow/...) is rare and should be respected within a poll tick, not sat on
            // behind the floor that keeps routine signals from refreshing too often.
            OwnStore = Status.StateBus.StoreOf(store.Db), StateChanged = waiter.PokeNow,
            // Change-only health alerts (M.ORCH-T2039): each probe report as it lands.
            HealthTaken = r => ReportHealth(r),
            // A preview set from an agent with no desktop of its own and no media viewer present to take it (M.ORCH-T2133): shown
            // from here, the owner's session, off the inbox's thread.
            PreviewUnheard = r => Task.Run(() => Status.ShowPreviewFallback.Show(r)),
            // A hosted CLI here started or ended (M.ORCH-T2693): every paired mesh peer's dashboard reads the mesh at once.
            TermSessionChanged = () =>
            {
                Mesh.MeshPoker.Poke(Term.MeshPokeBus.Sessions, store.LoadSettings);
                clis?.Poke();
            },
            // A peer wrote the shared UI state (M.ORCH-T3021): this machine's replica catches up unless it holds that revision.
            MeshUiHinted = hint => MeshUi.Hinted(hint.Rev, hint.Epoch),
        };
        using var inbox = status is null ? null : new Status.StatusInbox { Relay = e => hub!.Take(e), Flow = busFlow }
            .On(Status.StatusInbox.Poke, _ => waiter.Poke())
            .On(Status.StatusInbox.UsageWritten, _ => status.UsageWritten())
            // A peer's repo push (M.ORCH-T3355), deduped by event id; this node's own pushes go to every peer.
            .On(Term.MeshRepoPushWire.Kind, TakePeerRepoPush)
            // A push GitHub's webhook reported through this machine's gateway (M.ORCH-T3360): taken here and sent to every peer.
            .On(Term.GitHubPushWebhook.Kind, TakeGitHubPush);
        using var repoPushHook = HookRepoPushes();
        inbox?.Start();
        if (hub is not null)
        {
            Status.AppBusClient.Hub = hub;
            // Every CLI running here, its own window and its badge (M.ORCH-T4979): looked at once a second and when poked, sent when
            // it changed, the latest kept for apps that connect.
            clis = new Status.CliBusPublisher(l => hub.Take(Status.StatusEnvelope.Of(Status.AppBus.Clis, l, Status.AppBus.ClisVersion)));
            var clisRun = clis;
            _ = Task.Run(() => clisRun.RunAsync(cancel));
            _ = Task.Run(() => hub.FollowFeedAsync(() => options.WorkspaceRoot, () => TimeSpan.FromSeconds(store.LoadSettings().TicketFeedPollSeconds), cancel));
            // Every change this process writes to them is pushed from now on (through the hub, in this process), and each as it
            // stands now is kept for the dashboards that connect, whatever changed while no daemon ran (M.ORCH-T891).
            Status.StateBus.Enable(background: false);
            Status.StateBus.PublishAll(store);
            // The activity feed (M.ORCH-T962): each CLI session's activity record put on the bus as it changes, coalesced per
            // session, the latest per session kept for every app that connects. Its gap, rescan and end times are Vault settings.
            var activityFeed = new Status.ActivityFeedPublisher(hub, Status.ActivityFeedPublisher.DefaultFolder) { Settings = store.LoadSettings };
            _ = Task.Run(() => activityFeed.RunAsync(cancel));
            // A hosted CLI's busy state, model or ticket changed (M.ORCH-T2790): every paired mesh peer's mirrored tab reads it now.
            // A badge that changed may be a CLI turned idle, so its queued prompts get a delivery pass too (M.ORCH-T3136).
            var badges = new Mesh.TermActivityWatch(() =>
            {
                prompts.Poke();
                Mesh.MeshPoker.Poke(Term.MeshPokeBus.Sessions, store.LoadSettings);
            });
            _ = Task.Run(() => badges.RunAsync(cancel));
        }
        // LAMP (M.ORCH-T1308): the app-level settings live in MindAttic Vault. A Save in Vault.Desktop is copied into the settings
        // row the hooks read, and pushed to every dashboard, as it lands (and by every tick, should the watcher miss one).
        SyncVaultSettings();
        using var vaultWatch = store.WatchVault(() => { if (SyncVaultSettings()) waiter.Poke(); });
        // The life rafts (M.ORCH-T960, back by M.ORCH-T4893 after M.ORCH-T4850 retired them): CLIs run headless, and only when the
        // Orchestrator crashes (UiHost died without a clean exit, UiHostAlive) and no WPF dashboard is up does each hosted CLI get
        // its own TermViewer window, so its work goes on in sight. A frontend closed on purpose, a deploy or an idle exit opens none.
        if (ShowFallbackViewers) StartFallbackViewers(cancel);
        void OnReading(ClaudeMeterProbe probe, ReportedUsage reading) =>
            status?.PublishReadings([Status.MeterReading.Of(probe.Label, reading, signedIn: null, "probe")]);
        var cycler = new ContextCycler();
        var allocate = new Allocate(store, cycler, lease) { WaitingPath = Allocate.DefaultWaitingPath };
        var waker = new LimitWaker(cycler, store) { Queue = QueueResume };
        var pilotWaker = new AllocateWaker(cycler, store);
        var stopResumer = new StopResumer(store) { Queue = QueueStopResume };
        // One daemon wakes the CLIs: an `orchestrator daemon` run beside the logon one would type every resume twice.
        using var wakeLease = new DispatchLease(store.Directory, LimitWaker.LeaseName, store.Db);
        using var ledgerLease = new DispatchLease(store.Directory, PaceLedgerWatch.LeaseName, store.Db);
        using var remindLease = new DispatchLease(store.Directory, Reminders.ReminderSender.LeaseName, store.Db);
        using var costLease = new DispatchLease(store.Directory, Billing.ApiCostWatch.LeaseName, store.Db);
        // The health probe CLIs on their intervals (M.ORCH-T2037); one daemon runs them.
        using var probeLease = new DispatchLease(store.Directory, HealthProbeLeaseName, store.Db);
        var apiCost = new Billing.ApiCostWatch(store.Directory, (level, line) => Say(level, line));
        // Each repo's full suite on its main line after a landing, with no LLM (M.ORCH-T561); one daemon runs them.
        using var testsLease = new DispatchLease(store.Directory, MainlineTests.LeaseName, store.Db);
        // The git-touching chores (audit, db syncs, mirror, GitHub intake) run in one daemon: two in the same checkout collide on
        // index.lock and undo each other's reset and merge --abort (M.ORCH-T722).
        using var gitChoresLease = new DispatchLease(store.Directory, GitChoresLeaseName, store.Db);
        // One suite at a time, and none while RAM is short (M.ORCH-T1496) or the disk is under its floor (M.ORCH-T1679): each
        // is a whole dotnet test of several GB, in its own worktree.
        var mainTests = new MainlineTests(store)
        {
            MaxRunning = 1,
            Held = () => (mainTestsOff ? MainTestsOffReason : null) ?? MachineHeld() ?? (featureGate?.Running is { } gated ? $"the feature gate is running {gated}'s suite" : null),
            StartLock = suiteStartLock,
        };
        // The remote host's work-branch builds (M.ORCH-T1501), off unless RemoteBranchBuilds; one daemon builds them.
        using var branchLease = new DispatchLease(store.Directory, BranchBuilds.LeaseName, store.Db);
        var branchBuilds = new BranchBuilds(store)
        {
            Held = MachineHeld,
        };
        // And their merge into main once a local test run signs one off (M.ORCH-T1636), by the same lease holder.
        var branchMerges = new BranchMerges(store);
        var reminders = new Reminders.ReminderSender(store, new Reminders.PsstClient(Runner), (level, line) => Say(level, line), (title, message, urgent) => Alert(title, message, urgent));
        string? lastPaused = null;
        cycler.Prune(DateTime.UtcNow);
        var prunedUtc = DateTime.UtcNow;
        string? lastHold = null;
        (PaceMode, int)? lastPace = null;
        bool? lastHeldElsewhere = null;
        var ledger = new PaceLedgerWatch(store, options.WorkspaceRoot, (level, line) => Say(level, line), (title, message, urgent) => Alert(title, message, urgent))
            { Account = new ClaudeAccount(), AccountDirs = new AccountDirs(), MeterFailure = () => aggregator.MeterFailure };
        var knownStale = new HashSet<string>(StringComparer.Ordinal);
        var knownStuck = new HashSet<string>(StringComparer.Ordinal);
        var lastStates = new Dictionary<string, RepoState>(StringComparer.OrdinalIgnoreCase);
        var tick = new TickTimer();
        var cliHostsCleanedUtc = DateTime.MinValue;
        var gateway = new GatewaySupervisor((level, line) => Say(level, line));
        // The refresh, also run beside a tick that runs long (M.ORCH-T1111): its main-line tests, audit or allocate took 80s and
        // more, and rl-status.json (the meter the 5-hour stop reads) went that long unrefreshed while subagents spent. One
        // refresh at a time, the tick's and the one beside it, so the two never write the status files at once.
        var refresher = new OffTickRefresh(interval);
        // Every login on this machine on the bus (M.ORCH-T4978): worked out beside each snapshot as the dashboard's cards are, and
        // sent when it changed (a sign-in, a lock, a reading), the latest kept for apps that connect, so none scans .claude-accounts.
        var logins = hub is null ? null : new Status.LoginsPublisher(() => aggregator, store,
            p => hub.Take(Status.StatusEnvelope.Of(Status.AppBus.Logins, p, Status.AppBus.LoginsVersion)))
        {
            Shared = email => SharedColors.From(MeshUi.Replica.Get(SharedColors.LoginKey(email))),
        };
        Snapshot RefreshNow()
        {
            var snapshot = aggregator.Refresh();
            // Built here (this daemon holds the status lease): its figures go to every dashboard now (M.ORCH-T872), which reads
            // the published file only when the rest of it moved.
            if (!aggregator.LastWasShared) status?.PublishFigures(snapshot);
            ReportStatusFile(statusFile);
            logins?.Offer(snapshot, DateTime.UtcNow);
            return snapshot;
        }
        // The team gateway is also kept in step beside a long tick (M.ORCH-T2614): a tick runs minutes (main-line tests, db syncs),
        // and a gateway turned on meanwhile (setup-node.ps1 writes the settings just after it starts the daemon) waited for the
        // next one, so `mesh serve` timed out with nothing listening. Only settings that read; its own trouble contained.
        void GatewayBeside()
        {
            try { if (store.TryLoadSettings(out var side)) gateway.Tick(side.Gateway with { MeshLinks = Mesh.Transport.PeerLinkOptions.From(side), MeshTraversal = Mesh.Transport.MeshTraversalOptions.From(side), MeshChannels = Mesh.Transport.ChannelOptions.From(side), MeshUiSync = Mesh.Transport.UiSyncOptions.From(side), MeshDeploy = Mesh.Transport.DeployOptions.From(side), MeshHub = Mesh.MeshHubOptions.From(side) }, DateTime.UtcNow); }
            catch (Exception ex) { Say(LogEventLevel.Warning, $"team gateway: {ex.Message}"); }
        }
        var beside = StartOffTickRefresh(refresher, () => { RefreshNow(); GatewayBeside(); }, cancel);
        var foreman = StartForeman(cycler, cancel);
        // Subscribed only once setup can no longer throw (every tick below is caught), so a Run that fails and is restarted
        // (M.ORCH-T1615) never leaves a handler on a disposed status stream behind.
        ClaudeMeterProbe.ReadingLanded += OnReading;
        Activity.MemoryReclaim.MayClose = true;
        while (!cancel.IsCancellationRequested)
        {
            tick.Start();
            NoteTick(tick, ended: false);
            try
            {
                // The dashboard's first run may pick the workspace after Scheduler already started this.
                // Only from a settings.json that could be read: an unreadable one's default root would switch the whole tick (and
                // allocate's reap) to another workspace and back, dropping the aggregator's latches each way (M.ORCH-T513).
                if (OrchestratorOptions.TryLoad(store, out var latest) && latest.WorkspaceRoot != options.WorkspaceRoot)
                {
                    options = latest;
                    refresher.Run(() => { Build(); return true; });
                    ledger.WorkspaceRoot = options.WorkspaceRoot;
                    Say(LogEventLevel.Information, $"workspace is now {options.WorkspaceRoot}");
                }
                var snapshot = refresher.Run(RefreshNow);
                refresher.Ticking = true;
                tick.Lap("refresh");
                SyncVaultSettings();
                // Only from settings that could be read: defaults would run allocate, keep-going and the subagent cap on
                // nothing anyone set and rewrite the hooks with them, every tick a bad row stays (M.ORCH-T720).
                if (!store.TryLoadSettings(out var s)) throw new SettingsUnreadableException(store.Describe(JsonStore.SettingsName));
                tunables = s; // the live intervals and caps the helpers below read (M.ORCH-T1595): one reference, no copy
                if (settingsUnreadable)
                {
                    settingsUnreadable = false;
                    Say(LogEventLevel.Information, "settings read again; the tick's work runs again");
                }
                var plan = Scheduler.Plan(snapshot, s, store.LoadAssignments());
                foremanInput = new(snapshot, plan, s, options.WorkspaceRoot);
                notifyUrl = s.NotifyUrl;

                EnsureHooks(s);
                // A /login that landed another account in a login's folder (M.ORCH-T5535), said as it happens.
                try { ReportBorrowedLogins(); }
                catch (Exception ex) { Say(LogEventLevel.Warning, $"logins: couldn't check whose each folder is (retrying next tick): {ex.Message}"); }
                // Each in its own try (M.ORCH-T1009's lesson, missed when these were added M.ORCH-T1591..T1679): a machine
                // reading that throws (a drive remapped, RAM or a pagefile resized, SQL Server capped or down) must not abort
                // the rest of the tick, or the wake/rebalance/cool-off logic below (M.ORCH-T1749: it never ran for a whole
                // 5-hour window, so an idle /allocate CLI stayed idle and a login the last-resort cool-off should have bent
                // back under its pace target instead ran unchecked to 100%).
                try { WatchHealth(allocate); } catch (Exception ex) { Say(LogEventLevel.Warning, $"machine health: couldn't read it (retrying next tick): {ex.Message}"); }
                if (hub is not null)
                    try { LearnHealthLines(hub, s); } catch (Exception ex) { Say(LogEventLevel.Warning, $"health lines: couldn't learn them (retrying next tick): {ex.Message}"); }
                if (hub is not null)
                    try { ProbeLinks(hub, s, () => options.WorkspaceRoot, cancel); } catch (Exception ex) { Say(LogEventLevel.Warning, $"links probe: couldn't run it (retrying next tick): {ex.Message}"); }
                try { if (probeLease.TryAcquire()) RunHealthProbes(s, DateTime.UtcNow); }
                catch (Exception ex) { Say(LogEventLevel.Warning, $"health probes: couldn't run them (retrying next tick): {ex.Message}"); }
                try { WatchMemory(s); } catch (Exception ex) { Say(LogEventLevel.Warning, $"memory guard: couldn't read it (retrying next tick): {ex.Message}"); }
                try { LearnAgentCost(s, cycler); } catch (Exception ex) { Say(LogEventLevel.Warning, $"agent cost: couldn't learn it (retrying next tick): {ex.Message}"); }
                try { if (sqlServerKeeper.Observe() is { } kept) Say(kept.StartsWith("couldn't", StringComparison.Ordinal) ? LogEventLevel.Error : LogEventLevel.Warning, kept); }
                catch (Exception ex) { Say(LogEventLevel.Warning, $"SQL Server keeper: couldn't check it (retrying next tick): {ex.Message}"); }
                try { CapSqlServerMemory(s); } catch (Exception ex) { Say(LogEventLevel.Warning, $"SQL Server memory cap: couldn't apply it (retrying next tick): {ex.Message}"); }
                try { WatchPagefile(); } catch (Exception ex) { Say(LogEventLevel.Warning, $"pagefile check: couldn't read it (retrying next tick): {ex.Message}"); }
                try { WatchDisk(s); } catch (Exception ex) { Say(LogEventLevel.Warning, $"disk space watch: couldn't read it (retrying next tick): {ex.Message}"); }
                try { CleanDiskIfLow(s, DateTime.UtcNow, options.WorkspaceRoot); } catch (Exception ex) { Say(LogEventLevel.Warning, $"disk self-cleanup: couldn't check it (retrying next tick): {ex.Message}"); }
                try { WatchDiskHold(s); } catch (Exception ex) { Say(LogEventLevel.Warning, $"disk floor: couldn't read it (retrying next tick): {ex.Message}"); }
                tick.Lap("hooks, machine health and disk space");
                try { if (ledgerLease.TryAcquire()) ledger.Tick(DateTime.UtcNow); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say(LogEventLevel.Warning, $"pace ledger: couldn't update it (retrying next minute): {ex.Message}"); }
                tick.Lap("pace ledger");
                // Anthropic's own bill for the API key (M.ORCH-T953): only with an Admin API key in the Vault, every
                // ApiCostReadMinutes, off this thread; one daemon reads it.
                try { if (costLease.TryAcquire()) apiCost.Tick(s, DateTime.UtcNow, cancel); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say(LogEventLevel.Warning, $"API key spend: couldn't start a read of Anthropic's bill (retrying next tick): {ex.Message}"); }
                foreach (var r in ReapIfDue())
                    Say(LogEventLevel.Warning, $"reaped pid {r.Process.Pid} ({r.Process.Name}): {r.Reason}" +
                        (string.IsNullOrWhiteSpace(r.Process.CommandLine) ? "" : $" — was running: {r.Process.CommandLine}"));
                tick.Lap("process reaper");
                // M.ORCH-T5428: every Claude CLI exit, with its code, so a CLI killed by something unknown leaves a line naming when and how.
                try { Sessions.CliExitWatch.Track((level, line) => Say(level, line)); }
                catch (Exception ex) { Say(LogEventLevel.Warning, $"CLI exit watch: couldn't scan (retrying next tick): {ex.Message}"); }
                tick.Lap("CLI exit watch");
                foreach (var e in ReapTestHostsIfDue(s))
                    Say(LogEventLevel.Warning, $"ended leaked test CliHost pid {e.Host.Pid} in {e.Cwd}: {e.Reason}");
                tick.Lap("leaked test CliHosts");
                PruneSessionTempInBackground(options.WorkspaceRoot);
                tick.Lap("ended sessions' temp folders");
                SweepLedgerIfDue(options.WorkspaceRoot);
                tick.Lap("ledger sweep");
                // The role catalog (M.ORCH-T2066): the roles table from the role files, the first tick and when they change.
                try { SyncRolesIfChanged(options.WorkspaceRoot, DateTime.UtcNow); }
                catch (Exception ex) { Say(LogEventLevel.Warning, $"roles: couldn't sync them from their files (retrying next tick): {ex.Message}"); }
                tick.Lap("role catalog");
                logPruner.RunIfDue(s, msg => Say(LogEventLevel.Information, msg));
                tick.Lap("old logs");
                // Old side-by-side CliHost versions, once the CLIs still running on them have ended (M.ORCH-T932).
                // Each in its own try (M.ORCH-T1009), as the gateway's is: one that throws no longer skips the rest of the tick
                // (allocate, reminders, orphans, keep-going), and a failed one is tried again in 5 minutes, not 30.
                if (DateTime.UtcNow - cliHostsCleanedUtc >= OrchestratorSettings.SecondsSpan(s.TermHostCleanupMinutes * 60))
                {
                    cliHostsCleanedUtc = DateTime.UtcNow;
                    string? installDir = null;
                    try { installDir = new Setup.Installer().InstallDir; }
                    catch (Exception ex) { Say(LogEventLevel.Warning, $"old side-by-side versions: couldn't find the install folder: {ex.Message}"); }
                    var failed = installDir is null;
                    if (installDir is not null)
                        foreach (var (part, cleanup) in new (string, Func<string, IReadOnlyList<string>>)[]
                        {
                            ("TermHost", dir => [.. Term.CliHostInstalls.Cleanup(Term.CliHostInstalls.Root(dir))]), // legacy runtime name, kept so live CLIs and v163 peers keep working
                            ("Gateway", dir => [.. Term.GatewayInstalls.Cleanup(Term.GatewayInstalls.Root(dir))]),
                            ("TermViewer", dir => [.. Term.TermViewerInstalls.Cleanup(Term.TermViewerInstalls.Root(dir))]),
                        })
                            try
                            {
                                foreach (var name in cleanup(installDir))
                                    Say(LogEventLevel.Information, $"removed the unused {part} {name}");
                            }
                            catch (Exception ex)
                            {
                                failed = true;
                                Say(LogEventLevel.Warning, $"old {part} versions: couldn't clean them up (trying again in {Math.Min(s.TermHostCleanupRetryMinutes, s.TermHostCleanupMinutes):0.#} minutes): {ex.Message}");
                            }
                    if (failed) cliHostsCleanedUtc = DateTime.UtcNow - OrchestratorSettings.SecondsSpan((s.TermHostCleanupMinutes - Math.Min(s.TermHostCleanupRetryMinutes, s.TermHostCleanupMinutes)) * 60);
                }
                // The team gateway (M.ORCH-T933), off unless turned on: started, restarted or stopped to match the settings. Its
                // trouble is contained here: it only ever costs remote viewers, never a tick or a CliHost.
                try { gateway.Tick(s.Gateway with { MeshLinks = Mesh.Transport.PeerLinkOptions.From(s), MeshTraversal = Mesh.Transport.MeshTraversalOptions.From(s), MeshChannels = Mesh.Transport.ChannelOptions.From(s), MeshUiSync = Mesh.Transport.UiSyncOptions.From(s), MeshDeploy = Mesh.Transport.DeployOptions.From(s), MeshHub = Mesh.MeshHubOptions.From(s) }, DateTime.UtcNow); }
                catch (Exception ex) { Say(LogEventLevel.Warning, $"team gateway: {ex.Message}"); }
                PublishGatewayAcl(s);
                tick.Lap("team gateway");

                cycler.PruneMarks();
                var roster = CliRoster.Build(cycler, aggregator.BillingSwitch, [.. snapshot.Repos.SelectMany(r => r.Hosts)], DateTime.UtcNow);
                try { CliRoster.Write(store.Db, roster, DateTime.UtcNow, cycler.Directory); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say(LogEventLevel.Warning, $"CLI roster: couldn't write it: {ex.Message}"); }
                // Not only at start: the logon daemon runs for weeks (M.ORCH-T330).
                if (DateTime.UtcNow - prunedUtc >= OrchestratorSettings.SecondsSpan(s.CliMarksPruneHours * 3600))
                {
                    cycler.Prune(DateTime.UtcNow);
                    prunedUtc = DateTime.UtcNow;
                }
                foreach (var line in cycler.KeepGoingSince())
                {
                    Say(LogEventLevel.Information, line);
                    if (line.StartsWith("keep-going: let the ", StringComparison.Ordinal)) Alert("Needs you", line["keep-going: ".Length..]);
                }
                // With the dashboard closed its badges go stale, so the daemon publishes them from the agent board (M.ORCH-T3336): the
                // prompt queue still sees an idle CLI and delivers to it.
                try { termActivity.Publish(snapshot.Agents, DateTime.UtcNow); }
                catch (Exception ex) { Say(LogEventLevel.Warning, $"CLI badges: couldn't publish them (retrying next tick): {ex.Message}"); }
                // A CLI that stopped for a window is told to carry on (or you're told it's waiting) once that window resets (M.ORCH-T256).
                if (wakeLease.TryAcquire())
                {
                    // A moved CLI that landed on its new login gets its tickets back to start again in their repos' checkouts; one that
                    // didn't land in time is unlocked with its old owner keeping them (M.ORCH-T637).
                    ReportMoves(snapshot.Agents, DateTime.UtcNow);
                    ReportWakes(waker.Tick(snapshot.Pace, s.ResumeAfterReset, DateTime.UtcNow, s));
                    // A hosted CLI frozen mid-work at its login's stop is sent /do once that window resets (M.ORCH-T5033).
                    foreach (var line in stopResumer.Tick(DateTime.UtcNow, s)) Say(LogEventLevel.Information, line);
                    // An idle /allocate CLI let stop when its next handed out nothing is sent back once next has work for it
                    // (M.ORCH-T523): keep-going acts only as a turn ends, so nothing asked it again when room opened.
                    // While the Foreman is on it alone decides (M.ORCH-T5554): both stand down as with keep-going off, their nudges dropped.
                    var waking = ForemanOn(s) ? s with { KeepGoing = false } : s;
                    ReportAllocateWakes(pilotWaker.Tick(plan, waking, DateTime.UtcNow, snapshot));
                    // On course to end under target with room for more: a CLI holding claims no subagent is on is told to start
                    // them now (M.ORCH-T529: two sat unstarted at a projected 65% of 98% until the user asked).
                    ReportAllocateWakes(pilotWaker.TickClaims(snapshot, plan, waking, DateTime.UtcNow), alert: false);
                    // The agent mailbox (M.ORCH-T1745): each live agent's unread mail left for its CLI's next prompt, marked read once taken.
                    try { DeliverMail(cycler, s, DateTime.UtcNow); ReportQueuedWakes(); }
                    catch (Exception ex) { Say(LogEventLevel.Warning, $"mail: couldn't deliver it (retrying next tick): {ex.Message}"); }
                    // A dispatch whose CLI or tab exited mid-task (closed, crashed, slept) is orphaned: said at once, and handed back to
                    // the repo's /allocate CLI or started again in a new tab in its repo's checkout (M.ORCH-T748), as a window's stop is resumed.
                    try
                    {
                        orphans ??= new OrphanWatch(store)
                        {
                            OpenTab = (item, prompt, provider) => new Dispatcher(new SessionControl(options), store) { OpenChat = DaemonChat }.Dispatch(item, provider, submit: true, prompt: prompt),
                        };
                        // Per org (M.ORCH-T758): handed back only to an /allocate CLI of the ticket's org.
                        var allocateClis = cycler.AllocateClis();
                        var orgs = OrgRouting.Load(store, s, snapshot.GlobalEmail);
                        var cliLogins = orgs.Active ? pilotWaker.LoginsOf(allocateClis.Keys, snapshot.GlobalEmail) : null;
                        ReportOrphans(orphans.Tick(plan, snapshot, s, allocateClis, DateTime.UtcNow, orgs, cliLogins));
                        // An org none of whose members runs /allocate has its tickets started in a tab on one of their logins
                        // (M.ORCH-T758), where they'd otherwise wait; and while every Claude login is at its cutoff the next ticket
                        // spills to the provider with room (M.ORCH-T5632), with one org too.
                        orgReach ??= new OrgReach(store)
                        {
                            OpenTab = (item, prompt, provider) => new Dispatcher(new SessionControl(options), store) { OpenChat = DaemonChat }.Dispatch(item, provider, submit: true, prompt: prompt),
                        };
                        foreach (var line in orgReach.Tick(plan, snapshot, s, orgs, allocateClis, cliLogins ?? new Dictionary<int, string?>(), DateTime.UtcNow))
                            Say(LogEventLevel.Information, line);
                        // A branch the owner assigned to a user (M.ORCH-T2397): each of its tasks in its own tab on their login.
                        assignedDispatch ??= new AssignedDispatch(store)
                        {
                            OpenTab = (item, prompt, provider) => new Dispatcher(new SessionControl(options), store) { OpenChat = DaemonChat }.Dispatch(item, provider, submit: true, prompt: prompt),
                        };
                        foreach (var line in assignedDispatch.Tick(plan, snapshot, s, options.WorkspaceRoot, DateTime.UtcNow))
                            Say(LogEventLevel.Information, line);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        Say(LogEventLevel.Warning, $"orphaned: {ex.Message}");
                    }
                    // A held node leaves work to its peers (M.ORCH-T3140): a claim whose subagent hasn't started within the grace
                    // while admission holds is released here and in the mesh, so a machine with room claims it.
                    try { ReleaseHeldClaims(plan, snapshot, s); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        Say(LogEventLevel.Warning, $"held claim: {ex.Message}");
                    }
                    // The billing switch (M.ORCH-T436): a /login to another claude.ai account is noted, not switched back (M.ORCH-T676), and each
                    // open CLI billing the other mode is asked to restart (one daemon asks, as one wakes); one only you can
                    // restart is said to you.
                    try
                    {
                        foreach (var line in aggregator.BillingSwitch.Tick([.. snapshot.Repos.SelectMany(r => r.Hosts)], DateTime.UtcNow))
                        {
                            var yours = Billing.BillingSwitch.NeedsYou(line);
                            Say(yours ? LogEventLevel.Warning : LogEventLevel.Information, $"billing: {line}");
                            if (yours) Alert("Needs you", line);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
                    {
                        Say(LogEventLevel.Warning, $"billing: {ex.Message}");
                    }
                    // The restarts it asked of CliHost's own claude.exe panes (M.ORCH-T3325): each waits for its CLI's idle point, then is
                    // ended and resumed under a new CliHost on the login and billing the request names.
                    try
                    {
                        foreach (var line in Sessions.TermRelaunch.Default.Tick(DateTime.UtcNow))
                        {
                            var yours = Billing.BillingSwitch.NeedsYou(line);
                            Say(yours ? LogEventLevel.Warning : LogEventLevel.Information, $"restart: {line}");
                            if (yours) Alert("Needs you", line);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        Say(LogEventLevel.Warning, $"restart: {ex.Message}");
                    }
                    // Rebalance when an account runs low (M.ORCH-T608): a CLI on a login past its 5-hour pace target or weekly stop
                    // line moves to a free login with more headroom at its next idle point.
                    try
                    {
                        // With no login to move to, it fails over to the API key until its login resets (M.ORCH-T664).
                        rebalancer ??= new AccountRebalancer(AccountMove.Default(billing: aggregator.BillingSwitch, store: store)) { Store = store };
                        ReportRebalance(rebalancer.Tick(snapshot.Pace, snapshot.Accounts, [.. snapshot.Repos.SelectMany(r => r.Hosts)], s, DateTime.UtcNow,
                            [.. snapshot.Repos.SelectMany(r => r.Sessions)]));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
                    {
                        Say(LogEventLevel.Warning, $"rebalance: {ex.Message}");
                    }
                    // The last-resort cool-off (M.ORCH-T786): a login whose trend stays past its pace line with new subagents already
                    // slowed has just enough of its ticket subagents aborted to bend it back under, their tickets first in the queue.
                    try
                    {
                        aborter ??= new AgentAborter(store, cycler.Directory, options.ClaudeProjectsDir);
                        foreach (var a in aborter.Tick(snapshot, s, DateTime.UtcNow))
                            Say(LogEventLevel.Warning, $"agent-abort [{a.Login ?? "global login"}]: aborted subagent {a.AgentId} on {a.TicketId} " +
                                $"(burning ~{a.PercentPerHour:0.#}% of the 5-hour window an hour): the window is on course for {a.ProjectedPercent:0}%, past its " +
                                $"{a.TargetPercent:0}% pace line even with new subagents slowed. It stops at its next tool call, its work kept as it is; " +
                                $"{a.TicketId}'s claim is released and it's first in the queue for the next round.");
                        // The memory guard's last resort (M.ORCH-T1497): RAM critical, the newest ticket subagent is shed each minute.
                        if (aborter.ShedForMemory(snapshot, s, Activity.NodeAdmission.Last, DateTime.UtcNow) is { } shed)
                        {
                            Ui.Dashboard.Guard.GuardSheds.Record(store, new(DateTime.UtcNow, shed.TicketId, shed.AgentId, shed.Login));
                            Say(LogEventLevel.Error, $"memory guard [{shed.Login ?? "global login"}]: RAM is critical, so the newest subagent {shed.AgentId} " +
                                $"on {shed.TicketId} was stopped to free memory. It stops at its next tool call, its work kept as it is; " +
                                $"{shed.TicketId}'s claim is released and it's first in the queue once memory recovers.");
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
                    {
                        Say(LogEventLevel.Warning, $"agent-abort: {ex.Message}");
                    }
                }

                // An agent finished its turn and is waiting on you: the alert worth leaving the desk for.
                foreach (var repo in snapshot.Repos)
                {
                    if (lastStates.TryGetValue(repo.Name, out var was) && was == RepoState.Working && repo.State == RepoState.Waiting)
                        Alert("Needs you", $"{repo.Name}: the agent finished its turn and is waiting.");
                    lastStates[repo.Name] = repo.State;
                }

                if (snapshot.Pace is { } pace && (pace.Mode, pace.SessionCap) != lastPace)
                {
                    if (lastPace is { } prev && pace.Mode is PaceMode.Coast or PaceMode.Over && pace.Mode > prev.Item1)
                        Alert(pace.Mode == PaceMode.Over ? "At the limit" : "Coasting", pace.Note, urgent: pace.Mode == PaceMode.Over);
                    Say(pace.Mode is PaceMode.Open or PaceMode.Unpaced ? LogEventLevel.Information : LogEventLevel.Warning,
                        $"pace: {pace.Key}. {pace.Note}" + (pace.Advise ? " Running agents are asked to conserve." : ""));
                    lastPace = (pace.Mode, pace.SessionCap);
                }

                // Hold text carries live rates; log it when it says something new, not every time a number moves.
                var holdKey = plan.Hold is null ? null : Digits().Replace(plan.Hold, "#");
                if (holdKey != lastHold && plan.Hold is not null) Say(LogEventLevel.Information, plan.Hold);
                lastHold = holdKey;

                foreach (var q in plan.Stale.Where(q => knownStale.Add(q.Id)))
                {
                    Say(LogEventLevel.Warning, $"{q.Id} went stale: nothing in {q.Assignment!.Directory} since {Formatting.Ago(q.StaleSinceUtc, snapshot.TakenUtc)}; it's back in the queue");
                    Alert("Stale ticket", $"{q.Id} in {q.Repo}: its session went quiet without closing it; it's back in the queue.");
                }
                knownStale.IntersectWith(plan.Stale.Select(q => q.Id));
                // The context gate's keep-going reads which claims went stale: `orchestrator next` hands those out again.
                var staleIds = plan.Stale.Select(q => q.Id).Order(StringComparer.Ordinal).ToList();
                // Rewritten each minute even unchanged: the gate trusts it only while it's fresh, i.e. while this daemon runs
                // (rl-status.json can't vouch for that: the dashboard keeps it fresh too).
                if (publishedStale is null || !staleIds.SequenceEqual(publishedStale) || DateTime.UtcNow - publishedStaleUtc >= TimeSpan.FromMinutes(1))
                    try
                    {
                        store.Save(StaleTicketsName, staleIds);
                        // And what else `orchestrator next` holds back that keep-going can't see from the files it reads:
                        // quiet hours, tickets another live session or subagent is working (M.ORCH-T255), and stale claims
                        // whose background agent still runs.
                        store.Save(AllocateHoldsName, new AllocateHolds(
                            QuietHours.Active(s.QuietHours, DateTime.Now) is not null,
                            [.. plan.Worked],
                            [.. plan.Stale.Where(q => q.Assignment is { Pilot: { } p } a && Sessions.BackgroundAgent.IsRunning(p, a.PilotStartedUtc)).Select(q => q.Id)],
                            Activity.DiskGuard.Shared.Last?.Why));
                        publishedStale = staleIds;
                        publishedStaleUtc = DateTime.UtcNow;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

                var stuck = Activity.Watchdog.Stuck(snapshot);
                foreach (var x in stuck.Where(x => knownStuck.Add(x.SessionId + x.Loop.Tool + x.Loop.Input)))
                {
                    Say(LogEventLevel.Warning, $"a session in {x.Repo} looks stuck, repeating {x.Loop.Describe()} since {Formatting.ResetTime(x.Loop.SinceUtc, DateTime.UtcNow)}");
                    Alert("Looks stuck", $"A session in {x.Repo} keeps repeating {x.Loop.Describe()}.", urgent: true);
                }
                knownStuck.IntersectWith(stuck.Select(x => x.SessionId + x.Loop.Tool + x.Loop.Input));

                // Beside the watchdog: every reminder due, missed ones too (the machine slept), is texted through Psst (M.ORCH-T477),
                // with the nags and the owner inbox, on their own task (M.ORCH-T2969).
                RemindInBackground(remindLease, reminders, snapshot, plan, s, options.WorkspaceRoot);

                // An hour and half an hour before the reset: a window on course to end under its target with nothing for any
                // CLI to work is said, never acted on (M.ORCH-T176).
                ReportUnderTarget(snapshot, plan, cycler.AllocateClis());
                tick.Lap("keep-going, alerts and reminders");

                var gitChores = gitChoresLease.TryAcquire();
                if (gitChores) RunAuditIfDue(options, s);
                tick.Lap("audit");
                if (gitChores)
                {
                    SyncTicketsDbInBackground(MindAttic.Tickets.Data.TicketsDb.DefaultPath(options.WorkspaceRoot), options.WorkspaceRoot);
                    // The database everything writes (M.ORCH-T535), committed in the checkout that holds it.
                    if (Settings.OrchestratorDb.LivePath is var live && Settings.OrchestratorDb.RepoOf(live) is { } dbRepo)
                        SyncOrchestratorDbInBackground(dbRepo, live);
                    MirrorIfDue(DateTime.UtcNow);
                    RunSqlFreshnessIfDue(s);
                }
                tick.Lap("tickets db sync");
                if (gitChores && s.GitHubIntake && DateTime.UtcNow - intakeUtc >= OrchestratorSettings.SecondsSpan(s.GitHubIntakeMinutes * 60))
                {
                    intakeUtc = DateTime.UtcNow;
                    // One repo's malformed story file or a locked database ends the intake, not the tick: allocate's reap
                    // and sweep below still run.
                    try
                    {
                        // The engine's intake (M.TIX-T134); the daemon is its one scheduled runner (M.ORCH-T762).
                        foreach (var (repo, ticket) in Tickets.GitHubIntake.Run(options.WorkspaceRoot, gh: args => Tickets.GitHubIntake.Gh(Runner, Tickets.GitHubIntake.GhTimeout, args)))
                            Say(LogEventLevel.Information, $"filed {ticket.Id} in {repo} from GitHub: {ticket.Summary}");
                    }
                    catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or System.Data.Common.DbException)
                    {
                        Say(LogEventLevel.Warning, $"GitHub intake stopped: {ex.Message}", ex);
                    }
                }
                tick.Lap("GitHub intake");

                ReportAllocate(allocate.Tick(plan, snapshot, s, DateTime.UtcNow));
                tick.Lap("allocate");
                // Who works each ticket, in the ticket database for Tickets Desktop's link back (M.ORCH-T766): kept in step with the
                // assignments as they stand after this tick's moves, redispatches and reaping (a claim gone stale is cleared). One
                // daemon writes it, the one that wakes the CLIs, on its own task (M.ORCH-T2969).
                if (wakeLease.TryAcquire()) SyncWorkingInBackground(options.WorkspaceRoot, plan);
                tick.Lap("who works the tickets");
                // M.ORCH-T2565: this machine's claims in the shared mesh database renewed, or released once no CLI here works them.
                if (wakeLease.TryAcquire()) KeepMeshLeases(s, snapshot);
                tick.Lap("mesh leases");
                // M.ORCH-T3021: the shared UI state read above the replica's watermark, off this thread, so a lost poke costs one tick.
                MeshUi.Tick();
                // M.ORCH-T3136: a delivery pass each tick too, so a lost badge change costs one tick.
                prompts.Poke();
                // M.ORCH-T2940: the local login locks imported into the shared book once it's caught up, and mirrored back from it.
                if (wakeLease.TryAcquire()) ShareLoginLocks(s);
                RunMainlineTests(mainTests, testsLease, snapshot, s, options.WorkspaceRoot);
                tick.Lap("main-line tests");
                RunMilestoneChecks(testsLease.TryAcquire(), mainTests.Running.Count > 0, snapshot, s, options.WorkspaceRoot);
                tick.Lap("milestone checks");
                RunFeatureGateInBackground(testsLease.TryAcquire(), mainTests, snapshot, s, options.WorkspaceRoot);
                tick.Lap("feature gate");
                RunReleaseGate(testsLease.TryAcquire(), mainTests.Running.Count > 0, s, options.WorkspaceRoot);
                tick.Lap("release gate");
                // Off (the default): nothing; turned off mid-build, the builds running are still recorded, none start.
                // Where a merged branch's ticket is closed (M.ORCH-T1661): branch tickets stay open until the host's merge.
                branchMerges.WorkspaceRoot = options.WorkspaceRoot;
                if (s.RemoteBranchBuilds || branchBuilds.Running.Count > 0 || branchMerges.Running)
                    RunBranchBuilds(branchBuilds, branchMerges, s.RemoteBranchBuilds && branchLease.TryAcquire(), snapshot, s);
                tick.Lap("branch builds");
                // Keyed without its numbers: a hold whose percent ticks 93 → 94 is the same hold, not a new line (found live: 46 lines in 2h).
                var pausedKey = allocate.Paused is null ? null : Digits().Replace(allocate.Paused, "#");
                if (allocate.On && pausedKey != lastPaused)
                {
                    Say(LogEventLevel.Information, allocate.Paused is { } why ? $"allocate is holding: {why}" : "allocate is starting stories again");
                    lastPaused = pausedKey;
                }
                if (allocate.On && allocate.HeldElsewhere != lastHeldElsewhere)
                {
                    Say(LogEventLevel.Information, allocate.HeldElsewhere
                        ? "another orchestrator (an open dashboard) is running allocate and keeping the budget file fresh; this does neither until it's free"
                        : "running allocate from this process");
                    lastHeldElsewhere = allocate.HeldElsewhere;
                }
            }
            catch (SettingsUnreadableException ex)
            {
                // Said once, not every minute it stays unreadable.
                if (!settingsUnreadable) Say(LogEventLevel.Warning, ex.Message);
                settingsUnreadable = true;
            }
            catch (Exception ex)
            {
                Say(LogEventLevel.Error, $"refresh failed: {ex.Message}", ex);
            }
            // Between ticks the loop's own refresh is next; nothing runs beside it (M.ORCH-T1111).
            refresher.Ticking = false;
            NoteTick(tick, ended: true);
            if (tick.Slow() is { } slow) Say(LogEventLevel.Warning, slow);
            WaitForNextRefresh(interval, cancel);
        }
        // Ended before the leases it refreshes under are let go.
        beside?.Join();
        foreman?.Join();
        DrainChores();
        // A change made since the last sync isn't left for the next start (M.ORCH-T2200).
        try
        {
            orchestratorDbSyncPass?.Wait();
            if (gitChoresLease.TryAcquire() && Settings.OrchestratorDb.LivePath is var lastLive && Settings.OrchestratorDb.RepoOf(lastLive) is { } lastRepo)
                SyncOrchestratorDbIfDue(lastRepo, lastLive, DateTime.UtcNow, final: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say(LogEventLevel.Warning, $"orchestrator db sync at shutdown: {ex.Message}"); }
        ClaudeMeterProbe.ReadingLanded -= OnReading;
        Say(LogEventLevel.Information, "daemon stopped");
    }

    /// <summary>Whether <see cref="Run"/> serves the status stream (M.ORCH-T854); a test's daemon doesn't.</summary>
    internal bool ServeStatus { get; init; } = true;

    /// <summary>Opens a standalone TermViewer for each hosted CLI while the Orchestrator is crashed (M.ORCH-T960, M.ORCH-T4893).
    /// Off since the owner's choice B (M.ORCH-T5116): every CLI already runs standalone and opens in its own Windows Terminal
    /// window from SideBar's sidebar, so a deploy's forced UiHost stop no longer floods the screen with one raft per CLI (28 on
    /// 2026-12-14, 3.3 GB).</summary>
    internal bool ShowFallbackViewers { get; init; }

    /// <summary>Whether an Orchestrator UI is up for the life rafts (M.ORCH-T4893): the old WPF dashboard, or any frontend's
    /// UiHost unless it crashed. With no UI ever started, or every one closed cleanly, it counts as up: rafts are for a crash.</summary>
    internal static bool OrchestratorUp() => DashboardPresence.IsUp() || !UiHostAlive.Crashed();

    /// <summary>The daemon's dispatches open a Claude ticket as a chat straight in ChatHost (M.ORCH-T4858), as UiHost's queue does
    /// (M.ORCH-T4860); with ChatHost down or refusing, the dispatcher falls back to a terminal.</summary>
    private static string DaemonChat(Ui.Dashboard.ChatOpenRequest request) =>
        Task.Run(() => Chats.ChatHostDirect.OpenAsync(request)).GetAwaiter().GetResult();

    /// <summary>Held by the one daemon that runs the fallback viewers: a second daemon (<c>orchestrator daemon</c> beside the logon
    /// one) waits for it, and takes over if it ends.</summary>
    internal const string FallbackViewersMutex = @"Local\MindAttic.Orchestrator.FallbackViewers";

    private void StartFallbackViewers(CancellationToken cancel)
    {
        try
        {
            new Thread(() =>
            {
                try
                {
                    using var role = new Mutex(false, FallbackViewersMutex);
                    var owned = false;
                    while (!owned && !cancel.IsCancellationRequested)
                    {
                        try { owned = role.WaitOne(TimeSpan.FromSeconds(5)); }
                        catch (AbandonedMutexException) { owned = true; } // the daemon that had it died: ours now
                    }
                    if (!owned) return;
                    // CliWindows read by name: the setting lands with its own ticket (M.ORCH-T3331); until then it reads as off.
                    var cliWindows = typeof(OrchestratorSettings).GetProperty("CliWindows");
                    try
                    {
                        new FallbackViewers
                        {
                            Say = (level, line) => Say(level, line),
                            DashboardUp = OrchestratorUp,
                            WentDown = () => Chats.ChatRafts.Raft(new SessionControl(OrchestratorOptions.Load(store)), (level, line) => Say(level, line)),
                            OwnWindows = () => cliWindows is not null && store.TryLoadSettings(out var s) && cliWindows.GetValue(s) is true,
                        }.Run(cancel);
                    }
                    finally { try { role.ReleaseMutex(); } catch (ApplicationException) { } }
                }
                catch (Exception ex) { log.Error(ex, "The fallback viewers stopped; contained, the daemon carries on"); }
            })
            {
                IsBackground = true, Name = "FallbackViewers",
            }.Start();
        }
        catch (Exception ex) { log.Error(ex, "Starting the fallback viewers failed; contained"); }
    }

    private IReadOnlyList<AccountDir>? watchedDirs;

    /// <summary>The usage files the status stream watches: the global login's (the statusline's file; its reading is the later of
    /// that and the probe's row) and each per-CLI login's, with whether it's signed in.</summary>
    private IReadOnlyList<Status.StatusStreamServer.WatchedUsage> WatchedUsage()
    {
        try { watchedDirs = new AccountDirs().All(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // the last list read
        return [new(null, ReportedUsage.DefaultPath, null), .. (watchedDirs ?? []).Select(d => new Status.StatusStreamServer.WatchedUsage(d.Email, d.UsagePath, d.SignedIn))];
    }

    /// <summary>Why the main-line tests hold while <see cref="OrchestratorSettings.MainTestsEnabled"/> is off (M.ORCH-T4325).</summary>
    private const string MainTestsOffReason = "main tests are off by setting (MainTestsEnabled)";

    /// <summary>Whether that setting was off at the last tick: read by the suites' hold, which stops a bisect under way before its
    /// next step, and said in the log once each time it changes.</summary>
    private volatile bool mainTestsOff;

    /// <summary>
    /// Starts each repo's full suite on its main line once something landed there, and reports the runs that finished, failing
    /// tests filed as fix tickets (<see cref="MainlineTests"/>). Runs go on their own threads: the tick only reads refs. Finished
    /// runs are reported whoever holds the lease; only its holder starts new ones.
    /// </summary>
    private void RunMainlineTests(MainlineTests tests, DispatchLease lease, Snapshot snapshot, OrchestratorSettings s, string workspaceRoot)
    {
        try
        {
            if (mainTestsOff != !s.MainTestsEnabled)
            {
                mainTestsOff = !s.MainTestsEnabled;
                Say(LogEventLevel.Information, mainTestsOff
                    ? "main tests: off by setting (MainTestsEnabled): no main-line suite, bisect or feature gate run starts; a run in flight finishes and finished runs are still reported"
                    : "main tests: on again by setting (MainTestsEnabled); suites due start again");
            }
            var repos = snapshot.Repos.Where(r => r.Path.Length > 0 && !r.Name.StartsWith('('))
                .GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Select(g => (g.Key, g.First().Path));
            tests.LockRetries = (int)Math.Clamp(s.MainTestsLockRetries, 0, 10);
            tests.LockRetryDelay = OrchestratorSettings.SecondsSpan(s.MainTestsLockRetrySeconds, 0);
            tests.Timeout = MainlineTests.TimeoutOf(s);
            tests.Runner = MainlineTests.RunnerOf(s);
            tests.BisectMaxSteps = MainlineTests.BisectMaxStepsOf(s);
            tests.BisectTimeout = MainlineTests.BisectTimeoutOf(s);
            foreach (var line in tests.Tick(repos, s.WorktreeRoot, () => MindAttic.Tickets.Data.TicketsDb.OpenIfMigrated(workspaceRoot), DateTime.UtcNow, s.MainTestsEnabled && lease.TryAcquire()))
                Say(line.Warn ? LogEventLevel.Warning : LogEventLevel.Information, line.Text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            Say(LogEventLevel.Warning, $"main tests: {ex.Message}");
        }
    }

    /// <summary>Builds each repo's <c>origin/work/*</c> branches that moved, each in its own worktree, and records the builds that
    /// finished (<see cref="BranchBuilds"/>, M.ORCH-T1501), then merges the ones a local test run signed off into main
    /// (<see cref="BranchMerges"/>, M.ORCH-T1636). Only <paramref name="mayStart"/> (setting on, lease held) starts either.</summary>
    private void RunBranchBuilds(BranchBuilds builds, BranchMerges merges, bool mayStart, Snapshot snapshot, OrchestratorSettings s)
    {
        try
        {
            var repos = snapshot.Repos.Where(r => r.Path.Length > 0 && !r.Name.StartsWith('('))
                .GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Select(g => (g.Key, g.First().Path)).ToList();
            builds.MaxRunning = (int)Math.Clamp(double.IsFinite(s.BranchBuildsMaxRunning) ? s.BranchBuildsMaxRunning : 1, 1, 32);
            builds.Timeout = OrchestratorSettings.SecondsSpan(s.BranchBuildsTimeoutMinutes * 60, 60);
            builds.CheckEvery = OrchestratorSettings.SecondsSpan(s.BranchBuildsCheckSeconds, 5);
            foreach (var line in builds.Tick(repos, s.WorktreeRoot, DateTime.UtcNow, mayStart))
                Say(line.Warn ? LogEventLevel.Warning : LogEventLevel.Information, line.Text);
            merges.CheckEvery = builds.CheckEvery;
            foreach (var line in merges.Tick(repos, s.WorktreeRoot, DateTime.UtcNow, mayStart))
                Say(line.Warn ? LogEventLevel.Warning : LogEventLevel.Information, line.Text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            Say(LogEventLevel.Warning, $"branch builds: {ex.Message}");
        }
    }

    /// <summary>Logs each CLI nudged after its window reset and raises the Needs-you alert: nothing is typed into a CLI's box, so an
    /// idle one only takes its nudge at its next prompt (M.ORCH-T864).</summary>
    internal void ReportWakes(IEnumerable<LimitWaker.Wake> wakes)
    {
        foreach (var w in wakes)
        {
            Say(LogEventLevel.Warning, w.Line);
            Alert("Needs you", w.Line);
        }
    }

    private AccountRebalancer? rebalancer;

    /// <summary>The last-resort cool-off's state (M.ORCH-T786): when each login's cool-off came on.</summary>
    private AgentAborter? aborter;

    private string? lastWorkingFailure;

    /// <summary>Records who works each ticket in the ticket database (<see cref="Tickets.TicketWorking.Sync(string?, SchedulePlan, IReadOnlyList{Assignment}?)"/>,
    /// M.ORCH-T766). A write that fails is logged (once while it keeps failing the same way) and the tick carries on.</summary>
    private void SyncWorking(string workspaceRoot, SchedulePlan plan)
    {
        IReadOnlyList<Assignment> now;
        try { now = store.LoadAssignments(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        var (changed, failed) = Tickets.TicketWorking.Sync(workspaceRoot, plan, now);
        if (changed > 0) Say(LogEventLevel.Debug, $"who works the tickets: {changed} recorded or cleared in the ticket database");
        var failure = failed.Count == 0 ? null : string.Join("; ", failed);
        if (failure is not null && failure != lastWorkingFailure) Say(LogEventLevel.Warning, $"who works the tickets: {failure}");
        lastWorkingFailure = failure;
    }

    private readonly Mesh.MeshLeases.Keeper meshLeases = new(outageFile: Mesh.MeshLeases.Keeper.OutageFilePath);

    // M.ORCH-T3021: this machine's copy of the shared UI state, caught up on each peer's mesh-ui hint and on every tick.
    private Mesh.MeshUiFollower? meshUi;
    private Mesh.MeshUiFollower MeshUi => LazyInitializer.EnsureInitialized(ref meshUi, () =>
    {
        var replica = new Mesh.MeshUiReplica(store);
        MeshSettings.Follow(replica, store);
        return new(replica, store.LoadSettings, new Mesh.MeshUiLatency(store));
    });

    /// <summary>Delivery of the queued prompts of the CLIs this machine hosts against the shared UI replica (M.ORCH-T3136), while
    /// <paramref name="lease"/> is held: the sending mark flushed through the follower before the typing, the removal after it.</summary>
    private Mesh.PromptQueuePump PromptDelivery(DispatchLease lease)
    {
        Mesh.PromptQueueDelivery? delivery = null;
        void Flush()
        {
            var follower = MeshUi;
            follower.Tick();
            follower.Pending.Wait(TimeSpan.FromSeconds(10));
        }
        return new(lease.TryAcquire,
            () => promptDelivery = delivery ??= Mesh.PromptQueueDelivery.ForThisMachine(MeshUi.Replica,
                Mesh.MeshConfig.Load()?.Machine ?? Environment.MachineName.ToLowerInvariant(), Flush, store.LoadSettings),
            () => Mesh.PromptQueueDelivery.Settle(store.LoadSettings()) + TimeSpan.FromMilliseconds(500),
            failed: failure => Say(LogEventLevel.Warning, $"queued prompts: couldn't deliver them (retrying on the next badge change or tick): {failure}"),
            delivered: () => MeshUi.Tick());
    }

    /// <summary>Queues <paramref name="text"/> on the prompt queue of the hosted CLI that runs Claude process <paramref name="pid"/>
    /// (M.ORCH-T3908), typed by <see cref="PromptDelivery"/> once it settles idle; false when no CLI hosted here runs it.</summary>
    private bool QueueResume(int pid, string text)
    {
        try
        {
            var parents = ProcessTree.ParentMap();
            if (Term.TermSessions.Enumerate().FirstOrDefault(r => r.HostPid > 0 && ProcessTree.IsAncestor(r.HostPid, pid, parents)) is not { } host)
                return false;
            Mesh.PromptQueue.Add(MeshUi.Replica, host.Id, text, "orchestrator");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Data.Common.DbException)
        {
            Say(LogEventLevel.Warning, $"resume after reset: couldn't queue it for the CLI (pid {pid}): {ex.Message}");
            return false;
        }
    }

    /// <summary>Queues <paramref name="text"/> on a hosted session's prompt queue unless it holds a prompt already (M.ORCH-T5033).</summary>
    private bool QueueStopResume(string sessionId, string text)
    {
        try
        {
            if (Mesh.PromptQueue.Items(MeshUi.Replica, sessionId).Count > 0) return false;
            Mesh.PromptQueue.Add(MeshUi.Replica, sessionId, text, "orchestrator");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Data.Common.DbException)
        {
            Say(LogEventLevel.Warning, $"stop resume: couldn't queue {text} for {sessionId}: {ex.Message}");
            return false;
        }
    }

    private Task shareLocks = Task.CompletedTask;
    private string? lastShareLocksFailure;

    /// <summary>After the shared UI state's catch-up, imports this machine's login locks into the shared book and mirrors it back
    /// (M.ORCH-T2940, <see cref="Budget.LoginLocks.Share"/>), off this thread, one pass at a time; a failure is said once.</summary>
    private void ShareLoginLocks(OrchestratorSettings settings)
    {
        if (!shareLocks.IsCompleted) return;
        var follower = MeshUi;
        shareLocks = follower.Pending.ContinueWith(_ =>
        {
            string? failure = null;
            try { Budget.LoginLocks.Share(store, follower.Replica, settings); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { failure = ex.Message; }
            if (failure is not null && failure != lastShareLocksFailure) Say(LogEventLevel.Warning, $"sharing the login locks: {failure}");
            lastShareLocksFailure = failure;
        }, TaskScheduler.Default);
    }

    /// <summary>Releases the claims <see cref="HeldClaimRelease"/> finds unstarted past the grace while admission holds (M.ORCH-T3140),
    /// and their mesh leases on a background task, so an unreachable shared database never stalls the tick (the lease lapses then).</summary>
    private void ReleaseHeldClaims(SchedulePlan plan, Snapshot snapshot, OrchestratorSettings s)
    {
        var verdict = Activity.NodeAdmission.Admit(s, DateTime.UtcNow);
        var released = HeldClaimRelease.Release(store, plan, verdict, s, DateTime.UtcNow,
            repo => snapshot.Repos.FirstOrDefault(r => r.Path.Length > 0 && r.Name.Equals(repo, StringComparison.OrdinalIgnoreCase))?.Path is { } path
                ? Path.GetDirectoryName(path) : null);
        foreach (var a in released) Say(LogEventLevel.Warning, HeldClaimRelease.Describe(a, verdict, s.ClaimStartGraceSeconds));
        if (released.Count == 0 || Mesh.MeshLeases.For(s) is not { } mesh) return;
        _ = Task.Run(() =>
        {
            foreach (var a in released)
                try { HeldClaimRelease.ReleaseLease(mesh, a); }
                catch (Exception ex) when (Mesh.MeshLeases.IsOutage(ex) || ex is Mesh.Transport.PeerRpcException)
                {
                    log.Write(LogEventLevel.Warning, "{Line:l}", $"held claim: couldn't release {a.TicketId}'s mesh lease, so it lapses: {ex.Message.Split('\n')[0].Trim()}");
                }
        });
    }

    /// <summary>Renews, releases and fills in this machine's claims in the shared mesh database (M.ORCH-T2565); nothing without
    /// a mesh config.</summary>
    private void KeepMeshLeases(OrchestratorSettings settings, Snapshot snapshot)
    {
        foreach (var (warn, line) in meshLeases.Tick(settings, store.LoadAssignments, DateTime.UtcNow, typeof(Daemon).Assembly.GetName().Version?.ToString(),
                     Mesh.LeaseProgress.For(settings, snapshot)))
            Say(warn ? LogEventLevel.Warning : LogEventLevel.Information, line);
        ReportMeshStalls(meshLeases.Stalled);
        ReportMeshDown(settings, meshLeases.DownSinceUtc, DateTime.UtcNow);
        KeepRepoPushes(settings, meshLeases.DownSinceUtc);
        meshLogins.Tick(settings, DateTime.UtcNow);
        foreach (var (warn, line) in meshStats.Tick(settings, DateTime.UtcNow))
            Say(warn ? LogEventLevel.Warning : LogEventLevel.Information, line);
        foreach (var (warn, line) in meshAgents.Tick(settings, DateTime.UtcNow))
            Say(warn ? LogEventLevel.Warning : LogEventLevel.Information, line);
        foreach (var (warn, line) in meshBuilds.Tick(settings, DateTime.UtcNow))
            Say(warn ? LogEventLevel.Warning : LogEventLevel.Information, line);
        meshResources.Tick(settings, DateTime.UtcNow);
        meshMail ??= new(() => new Mailbox(store.Db));
        foreach (var (warn, line) in meshMail.Tick(settings, DateTime.UtcNow))
            Say(warn ? LogEventLevel.Warning : LogEventLevel.Information, line);
        foreach (var (warn, line) in meshClock.Tick(settings, DateTime.UtcNow))
        {
            Say(warn ? LogEventLevel.Warning : LogEventLevel.Information, line);
            if (warn) Alert("Mesh clock", line);
        }
        meshDoctor ??= new(save: r => Mesh.MeshDoctor.Save(Path.Combine(store.Directory, Mesh.MeshDoctor.FileName), r));
        foreach (var (warn, line) in meshDoctor.Tick(settings, DateTime.UtcNow))
            Say(warn ? LogEventLevel.Warning : LogEventLevel.Information, line);
        meshPairer ??= new(remote => Mesh.MeshJoin.Keep(store, remote),
            refusedPeers: () => Mesh.MeshJoin.Refused(store), repairedPeer: machine => Mesh.MeshJoin.ClearRefused(store, machine),
            keyWorks: async held =>
            {
                using var client = new Sessions.GatewayClient(held);
                return !await client.PeerKeyRefusedAsync(CancellationToken.None).ConfigureAwait(false);
            });
        foreach (var (warn, line) in meshPairer.Tick(settings, DateTime.UtcNow))
            Say(warn ? LogEventLevel.Warning : LogEventLevel.Information, line);
    }

    // The tickets a stalled-lease alert was raised for (M.ORCH-T2633): one alert per stall.
    private readonly HashSet<string> meshStallsAlerted = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Alerts once for each mesh claim whose lease stopped renewing for want of progress or past the lease cap
    /// (M.ORCH-T2633); a stall that ends may alert again if it comes back. True when it alerted.</summary>
    internal bool ReportMeshStalls(IReadOnlyList<(string Ticket, string Why)> stalled)
    {
        meshStallsAlerted.IntersectWith(stalled.Select(s => s.Ticket));
        var alerted = false;
        foreach (var (ticket, why) in stalled.Where(s => meshStallsAlerted.Add(s.Ticket)))
        {
            Alert("Mesh lease stalled", $"{ticket}: {why}. Its lease is no longer renewed, so it lapses and the ticket goes back out after the orphan grace.");
            alerted = true;
        }
        return alerted;
    }

    // The outage start the down alert was last raised for (M.ORCH-T2625): one alert and one text per outage.
    private DateTime? meshDownAlerted;

    /// <summary>The shared mesh database unreachable for <see cref="OrchestratorSettings.MeshServerDownAlertMinutes"/> or longer
    /// (M.ORCH-T2625): an urgent alert, and a Psst text to <see cref="OrchestratorSettings.PsstAlertTo"/> on its own thread, once per
    /// outage; its return is texted too once the outage was. True when it alerted.</summary>
    internal bool ReportMeshDown(OrchestratorSettings settings, DateTime? downSinceUtc, DateTime nowUtc)
    {
        var to = settings.PsstAlertTo is { Length: > 0 } t && !string.IsNullOrWhiteSpace(t) ? t : null;
        if (downSinceUtc is not { } since)
        {
            if (meshDownAlerted is null) return false;
            meshDownAlerted = null;
            const string back = "The shared mesh database answers again; claims are renewed and new tickets go out.";
            Say(LogEventLevel.Information, $"mesh: {back}");
            Alert("Shared database back", back);
            if (to is not null)
            {
                psstAlerts ??= new Reminders.PsstAlerts(new Reminders.PsstClient(Runner), (level, line) => Say(level, line));
                psstAlerts.Send("mesh-down|back", to, $"SideBar: {back}", "the shared database is back");
            }
            return false;
        }
        if (meshDownAlerted == since || nowUtc - since < TimeSpan.FromMinutes(Math.Max(1, settings.MeshServerDownAlertMinutes))) return false;
        meshDownAlerted = since;
        var text = $"The shared mesh database has been unreachable since {since.ToLocalTime():HH:mm} ({(int)(nowUtc - since).TotalMinutes} min): " +
            "no machine claims or closes a ticket until it's back. See docs/MESH_OPERATIONS.md, \"SQL Server down on the shared server\".";
        Say(LogEventLevel.Warning, $"mesh: {text}");
        Alert("Shared database down", text, urgent: true);
        if (to is not null)
        {
            psstAlerts ??= new Reminders.PsstAlerts(new Reminders.PsstClient(Runner), (level, line) => Say(level, line));
            psstAlerts.Send("mesh-down|down", to, $"SideBar: {text}", "the shared database is down");
        }
        return true;
    }

    // M.ORCH-T2592: pairs with new mesh members on its own, and logs members that went quiet.
    private Mesh.MeshLeases.Pairer? meshPairer;

    // M.ORCH-T2593: which logins are signed in here, for every dashboard's machine x login grid.
    private readonly Mesh.MeshLogins.Keeper meshLogins = new();

    // M.ORCH-T2615: this machine's drives and RAM, for every other dashboard's Resources panel.
    private readonly Mesh.MeshStats.Keeper meshStats = new();

    // M.ORCH-T2716: this machine's live CLIs in the shared agent directory, for addressing them from other machines.
    private readonly Mesh.MeshAgents.Keeper meshAgents = new();
    private readonly Mesh.TermActivityPublisher termActivity = new();

    // M.ORCH-T2737: each core app's deployed commit (its .publish.json) in mesh_builds, so every node sees who is behind.
    private readonly Mesh.MeshBuildReport.Keeper meshBuilds = new();

    // M.ORCH-T2771: this machine's own RAM, CPU and physical volumes in mesh_resources, so every dashboard shows each node's figures.
    private readonly Mesh.MeshResources.Keeper meshResources = new();

    // M.ORCH-T2717: takes mail other machines sent to CLIs here into the local mailbox, and sends their read receipts back.
    private Mesh.MeshMailRelay? meshMail;

    // M.ORCH-T2638: warns when this machine's clock is off, or steps against, the shared database's.
    private readonly Mesh.MeshClock.Watch meshClock = new();

    // M.ORCH-T2710: runs the mesh doctor every MeshDoctorIntervalMinutes; the snapshot lists what it finds.
    private Mesh.MeshDoctor.Watch? meshDoctor;

    private OrphanWatch? orphans;
    private OrgReach? orgReach;
    private AssignedDispatch? assignedDispatch;

    /// <summary>Logs what <see cref="OrphanWatch"/> found and did, and raises each alert it carries (M.ORCH-T748).</summary>
    internal void ReportOrphans(IEnumerable<OrphanWatch.Event> events)
    {
        foreach (var e in events)
        {
            Say(e.Warn ? LogEventLevel.Warning : LogEventLevel.Information, e.Line);
            if (e.Alert is { } a) Alert(a.Title, a.Text, a.Urgent);
        }
    }

    /// <summary>Ends the moves in flight that landed, failed or timed out, and hands each one's tickets back (M.ORCH-T637):
    /// logged, and toasted when it didn't land or its CLI has tickets to start again (told at its next prompt, never typed).</summary>
    internal void ReportMoves(IReadOnlyList<Activity.AgentBoardRow> agents, DateTime nowUtc)
    {
        try
        {
            var handback = new MoveHandback(store);
            foreach (var end in new MoveLocks(store) { Tuning = tunables }.Reconcile(agents, nowUtc))
            {
                var result = handback.Deliver(end);
                var warn = !end.Landed || result.Tickets.Count > 0;
                Say(warn ? LogEventLevel.Warning : LogEventLevel.Information, result.Line);
                if (!end.Landed) Alert("Move didn't land", result.Line["move: ".Length..]);
                else if (warn) Alert("Needs you", result.Line["move: ".Length..]);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Say(LogEventLevel.Warning, $"move: {ex.Message}");
        }
    }

    /// <summary>Logs each CLI the rebalancer moved and toasts it; one only asked of its tab (not yet seen to have moved) is only
    /// logged; one it couldn't move is logged as a warning, and toasted as Needs you when only you can fix it (M.ORCH-T681).</summary>
    internal void ReportRebalance(IEnumerable<Rebalanced> moves)
    {
        foreach (var m in moves)
        {
            Say(m.Moved || m.Asked ? LogEventLevel.Information : LogEventLevel.Warning, m.Line);
            var text = m.Line.StartsWith("rebalance: ", StringComparison.Ordinal) ? m.Line["rebalance: ".Length..] : m.Line;
            if (m.NeedsYou) Alert("Needs you", text);
            if (m.Title is { } title)
            {
                Alert(title, text);
                AccountRebalancer.Record(store, text, DateTime.UtcNow);
            }
            // A login at its own weekly or 5-hour cutoff: cut off, and the owner asked what to do (M.ORCH-T742).
            if (m.Cutoff is { } cutoff) ReportCutoff(cutoff);
            if (!m.Moved) continue;
            Alert("Moved a CLI", text);
            AccountRebalancer.Record(store, text, DateTime.UtcNow);
        }
    }

    private Reminders.PsstAlerts? psstAlerts;

    // Whether the last tick skipped its settings-driven work because the settings couldn't be read (M.ORCH-T720).
    private bool settingsUnreadable;

    /// <summary>The settings couldn't be read this tick: its settings-driven work is skipped rather than run on defaults.</summary>
    private sealed class SettingsUnreadableException(string where)
        : Exception($"settings in {where} couldn't be read; skipping this tick's settings-driven work (allocate, keep-going, hooks) rather than running it on defaults");

    /// <summary>A login reached its cutoff (M.ORCH-T742): an urgent alert, and a Psst text to the owner on its own thread.</summary>
    internal Task? ReportCutoff(CutoffCrossing c)
    {
        Alert("Cutoff reached", c.Text, urgent: true);
        if (!store.TryLoadSettings(out var s) || s.PsstAlertTo is not { Length: > 0 } to || string.IsNullOrWhiteSpace(to)) return null;
        psstAlerts ??= new Reminders.PsstAlerts(new Reminders.PsstClient(Runner), (level, line) => Say(level, line));
        return psstAlerts.Send($"cutoff|{c.Email}|{c.Weekly}", to, $"SideBar: {c.Text}", $"{c.Name} reached its {(c.Weekly ? "weekly" : "5-hour")} cutoff");
    }

    private BorrowedLoginAlerts? borrowedLogins;

    /// <summary>Alerts each login folder newly signed in as another account (M.ORCH-T5535), and texts it to the owner through
    /// Psst on its own thread. Returns the ones said.</summary>
    internal IReadOnlyList<BorrowedLogin> ReportBorrowedLogins(AccountDirs? dirs = null)
    {
        var found = (borrowedLogins ??= new BorrowedLoginAlerts(store)).Check((dirs ?? new AccountDirs()).All());
        foreach (var b in found)
        {
            Say(LogEventLevel.Warning, $"logins: {b.Text}");
            Alert("Wrong account signed in", b.Text, urgent: true);
            if (!store.TryLoadSettings(out var s) || s.PsstAlertTo is not { Length: > 0 } to || string.IsNullOrWhiteSpace(to)) continue;
            psstAlerts ??= new Reminders.PsstAlerts(new Reminders.PsstClient(Runner), (level, line) => Say(level, line));
            psstAlerts.Send($"borrowed|{b.Email}|{b.SignedInAs}", to, $"SideBar: {b.Text}", $"{b.Email}'s login is signed in as {b.SignedInAs}");
        }
        return found;
    }

    private readonly UnderTarget underTarget = new();

    /// <summary>Logs each /allocate CLI nudged (through its hook, never typed into its box, M.ORCH-T864) and raises the Needs-you alert, since an idle one only takes it at its next prompt.</summary>
    internal void ReportAllocateWakes(IEnumerable<AllocateWaker.Wake> wakes, bool alert = true)
    {
        // An idle CLI only takes its nudge when you next talk to it, so that's said to you; a busy one with claims to start takes it
        // at its next tool call or stop, and needs nothing from you.
        foreach (var w in wakes)
        {
            Say(alert ? LogEventLevel.Warning : LogEventLevel.Information, w.Line);
            if (alert) Alert("Needs you", w.Line);
        }
    }

    /// <summary>Logs and raises the Needs-you alert when <see cref="UnderTarget"/> says one is due.</summary>
    internal void ReportUnderTarget(Snapshot snapshot, SchedulePlan plan, IReadOnlyDictionary<int, IReadOnlyList<string>> allocateClis)
    {
        // Every tick, once a window: on course to end under target with nothing left for any /allocate CLI to start (M.ORCH-T529).
        if (underTarget.CheckNoWork(snapshot, plan, allocateClis) is { } none)
        {
            Say(LogEventLevel.Warning, $"under target: {none}");
            Alert("Needs you", none);
        }
        if (underTarget.Check(snapshot, plan, allocateClis, snapshot.TakenUtc) is not { } line) return;
        Say(LogEventLevel.Warning, $"under target: {line}");
        Alert("Needs you", line);
    }

    private DateTime? reportedFailing;

    /// <summary>Says once when <c>rl-status.json</c> stops being written (the gates then hold at its last pace) and once
    /// when writes land again, rather than letting it go stale in silence (M.ORCH-T205).</summary>
    internal void ReportStatusFile(RateLimitStatusWriter file)
    {
        if (file.FailingSinceUtc is { } since && reportedFailing != since && DateTime.UtcNow - since >= TickTimer.SlowTick / 2)
        {
            reportedFailing = since;
            Say(LogEventLevel.Warning, $"couldn't write rl-status.json since {since.ToLocalTime():T} ({file.LastError}); " +
                "the pace gates hold calls at the last pace it gave until it's written again");
        }
        else if (file.FailingSinceUtc is null && reportedFailing is not null)
        {
            reportedFailing = null;
            Say(LogEventLevel.Information, "rl-status.json is being written again");
        }
    }

    /// <summary>
    /// Runs the refresh beside a tick that runs long (M.ORCH-T1111): while <see cref="Ticking"/> (the tick is past its own
    /// refresh), <see cref="TryRefresh"/> refreshes once the last one is <c>every</c> old, so <c>rl-status.json</c> keeps the
    /// loop's cadence however long the tick's audit, allocate or main-line tests take. Every refresh, the tick's and the one
    /// beside it, goes through <see cref="Run{T}"/>'s lock: one at a time, never two writers of the status files at once.
    /// </summary>
    internal sealed class OffTickRefresh(TimeSpan every, Func<DateTime>? clock = null)
    {
        private readonly Func<DateTime> now = clock ?? (() => DateTime.UtcNow);
        private readonly object gate = new();
        private DateTime lastUtc = DateTime.MinValue;

        private volatile bool ticking;

        /// <summary>Set when <see cref="Ticking"/> turns on, so the thread beside the tick times its wait again (M.ORCH-T2217).</summary>
        public AutoResetEvent Changed { get; } = new(false);

        /// <summary>Whether a tick is running past its own refresh.</summary>
        public bool Ticking
        {
            get => ticking;
            set
            {
                ticking = value;
                if (value) Changed.Set();
            }
        }

        /// <summary>How long until <see cref="Due"/>: infinite between ticks (<see cref="Changed"/> wakes it), at most <c>every</c>
        /// (M.ORCH-T2217).</summary>
        public TimeSpan UntilDue()
        {
            if (!Ticking) return Timeout.InfiniteTimeSpan;
            var left = every - (now() - lastUtc);
            return left < TimeSpan.Zero ? TimeSpan.Zero : left > every ? every : left;
        }

        /// <summary>Runs <paramref name="refresh"/> under the lock, timing the next one beside the tick from when it ends.</summary>
        public T Run<T>(Func<T> refresh)
        {
            lock (gate)
            {
                // Timed from a refresh that throws too, so a failing one is tried again every interval, not every second
                // (bughunt 2026-10-27: a full Build and an Error line each second for the rest of a long tick).
                try { return refresh(); }
                finally { lastUtc = now(); }
            }
        }

        /// <summary>Whether a refresh beside the tick is due: a tick runs and the last refresh is <c>every</c> old.</summary>
        public bool Due() => Ticking && now() - lastUtc >= every;

        /// <summary>Refreshes when <see cref="Due"/> (checked again under the lock); whether it did.</summary>
        public bool TryRefresh(Action refresh)
        {
            if (!Due()) return false;
            lock (gate)
            {
                if (!Due()) return false;
                Run(() => { refresh(); return true; });
                return true;
            }
        }
    }

    /// <summary>The thread that runs <see cref="OffTickRefresh.TryRefresh"/> whenever one comes due until cancelled (M.ORCH-T1111,
    /// asleep in between, M.ORCH-T2217); a refresh that throws is logged and tried again, never ending the daemon. Null when it
    /// couldn't start.</summary>
    private Thread? StartOffTickRefresh(OffTickRefresh refresher, Action refresh, CancellationToken cancel)
    {
        try
        {
            var thread = new Thread(() =>
            {
                var wake = new WaitHandle[] { cancel.WaitHandle, refresher.Changed };
                while (WaitHandle.WaitAny(wake, refresher.UntilDue()) != 0)
                    try { refresher.TryRefresh(refresh); }
                    catch (Exception ex) { Say(LogEventLevel.Error, $"refresh beside a long tick failed: {ex.Message}", ex); }
            })
            {
                IsBackground = true, Name = "OffTickRefresh",
            };
            thread.Start();
            return thread;
        }
        catch (Exception ex) { log.Error(ex, "Starting the refresh beside long ticks failed; contained"); return null; }
    }

    /// <summary>
    /// Times each part of a tick. A tick that runs long once left the pace gates on a stale <c>rl-status.json</c>; it's now
    /// refreshed beside the tick (<see cref="OffTickRefresh"/>, M.ORCH-T1111), and one past <see cref="SlowTick"/> is still
    /// logged with where its time went, so a stall can be traced to its step (M.ORCH-T205: no sample for 5 minutes and nothing
    /// said why).
    /// </summary>
    internal sealed class TickTimer(Func<DateTime>? clock = null)
    {
        /// <summary>A tick this long is a third of the way to the gates' stale line.</summary>
        public static readonly TimeSpan SlowTick = RateLimitStatusWriter.GateStale / 3;

        private readonly Func<DateTime> now = clock ?? (() => DateTime.UtcNow);
        private readonly List<(string Name, TimeSpan Took)> laps = [];
        private DateTime started, last;

        public void Start()
        {
            laps.Clear();
            started = last = now();
        }

        /// <summary>When the tick began (<see cref="Start"/>).</summary>
        public DateTime StartedUtc => started;

        /// <summary>How long the tick has run so far.</summary>
        public TimeSpan Total => now() - started;

        public void Lap(string name)
        {
            var at = now();
            laps.Add((name, at - last));
            last = at;
        }

        /// <summary>The line to log when the tick since <see cref="Start"/> ran past <see cref="SlowTick"/>; null otherwise.</summary>
        public string? Slow()
        {
            var total = now() - started;
            if (total < SlowTick) return null;
            var parts = laps.Where(l => l.Took >= TimeSpan.FromSeconds(1)).OrderByDescending(l => l.Took)
                .Select(l => $"{l.Name} {l.Took.TotalSeconds:0}s");
            // Only the tick's work after its refresh has one run beside it: a refresh that itself ran long held rl-status.json
            // the whole time, and the line used to say otherwise (M.ORCH-T1937: "refresh 1358s ... refreshed beside it").
            var refresh = laps.FirstOrDefault(l => l.Name == "refresh").Took;
            return $"a tick took {total.TotalSeconds:0}s ({string.Join(", ", parts.DefaultIfEmpty("no one step over a second"))}); " +
                (refresh >= SlowTick
                    ? "rl-status.json waited on its own refresh, which nothing runs beside (M.ORCH-T1937)"
                    : "rl-status.json was refreshed beside it meanwhile (M.ORCH-T1111)");
        }
    }

    // The last tick kept for the links probe (M.ORCH-T2032), so a tick's start carries the one before's length.
    private Health.DaemonTick? keptTick;

    /// <summary>Keeps the tick's timing where <c>orchestrator probe links</c> reads it (<see cref="Health.DaemonTick"/>, M.ORCH-T2032):
    /// at its start, so a tick that stalls shows as running; at its end, with how long it took. A local state row; failing to
    /// write it is logged and never stops the tick.</summary>
    private void NoteTick(TickTimer tick, bool ended)
    {
        var kept = ended
            ? new Health.DaemonTick(Environment.ProcessId, tick.StartedUtc, DateTime.UtcNow, tick.Total.TotalSeconds)
            : new Health.DaemonTick(Environment.ProcessId, tick.StartedUtc, null, keptTick?.LastTookSeconds);
        keptTick = kept;
        try { kept.Save(store.Db); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { log.Debug(ex, "Couldn't keep the tick's timing for the links probe"); }
    }

    /// <summary>Installs the agent hooks; the default writes Claude's and the other providers', then every login folder's
    /// settings.json from Claude's (M.ORCH-T3358). A test's stands in for it.</summary>
    internal Func<int, bool, int, IEnumerable<string?>> InstallHooks { get; init; } = (percent, keepGoing, transcriptKeepDays) =>
        [Setup.AgentGate.Ensure(contextPercent: percent, keepGoing: keepGoing, transcriptKeepDays: transcriptKeepDays), Setup.AgentGate.EnsureOtherProviders(), new Sessions.AccountDirs().RefreshSettings()];

    /// <summary>Runs <c>tickets db sync</c> and <c>gh</c>; a test's stands in for the real one.</summary>
    internal IProcessRunner Runner { get; init; } = ProcessRunner.Default;

    /// <summary>How long <c>tickets db sync</c> may run before it's killed, so a hung push can't stall the loop: the live
    /// <see cref="OrchestratorSettings.SyncTimeoutSeconds"/> (M.ORCH-T1624), unless a test sets one.</summary>
    internal TimeSpan SyncTimeout
    {
        get => syncTimeout ?? OrchestratorSettings.SecondsSpan(tunables.SyncTimeoutSeconds, 1);
        init => syncTimeout = value;
    }

    private readonly TimeSpan? syncTimeout;

    /// <summary>Where alerts go; null sends them through the <see cref="Notifier"/>. A test's records them.</summary>
    internal Action<string, string, bool>? AlertSink { get; init; }

    private (int, bool, int, Setup.AgentGate.GateTunables)? gatePercent; // what the hooks were last written with

    /// <summary>
    /// The hooks carry the cycle point, so they're rewritten when it (or keep-going, or the transcript keep written into
    /// settings.json, M.ORCH-T1681) changes. A write that fails on the file system (a hook file locked by a running CLI) is
    /// logged and left undone, so the next tick tries again.
    /// </summary>
    internal void EnsureHooks(OrchestratorSettings s)
    {
        var want = (s.ContextCyclePercent, s.KeepGoing, s.TranscriptKeepDays, Setup.AgentGate.GateTunables.From(s));
        if (gatePercent == want) return;
        try
        {
            Setup.AgentGate.Tunables = want.Item4;
            foreach (var did in InstallHooks(s.ContextCyclePercent, s.KeepGoing, s.TranscriptKeepDays).ToList())
                if (did is not null) Say(LogEventLevel.Information, did);
            gatePercent = want;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say(LogEventLevel.Warning, $"couldn't install the agent hooks (retrying next tick): {ex.Message}"); }
    }

    /// <summary>Logs allocate's lines; only its "needs you" lines (<see cref="Allocate.NeedsYou"/>) are warnings and raise the
    /// Needs you alert, not a started line whose ticket summary happens to say "needs you".</summary>
    internal void ReportAllocate(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            var needsYou = Allocate.NeedsYou(line);
            Say(needsYou is null ? LogEventLevel.Information : LogEventLevel.Warning, line);
            if (needsYou is not null) Alert("Needs you", needsYou);
        }
    }

    /// <summary>Touched by the context gate whenever a turn or a subagent ends (its reply's tokens are then in its transcript).</summary>
    public static string RefreshSignal { get; } = Path.Combine(Setup.AgentGate.ClaudeDir, "session-context", "refresh.now");

    // The soonest a signal brings the next refresh forward after the last one: the live RefreshMinGapSeconds (M.ORCH-T1624),
    // set before each wait. Each refresh runs the whole tick (a WMI process query for the Launcher's tabs among it), and with a
    // dozen agents a turn ends every second or two: the default 10s keeps typed turns counted well inside the 15s tick without
    // refreshing nonstop.
    private readonly RefreshWaiter waiter = new([RefreshSignal, ReportedUsage.DefaultPath, new ClaudeAccount().ConfigPath, new ClaudeAccount().StatePath], TimeSpan.FromSeconds(10));

    /// <summary>
    /// Waits out <paramref name="interval"/>, but refreshes early when a turn ends anywhere (the context gate's
    /// <see cref="RefreshSignal"/>) or Claude's own usage report is rewritten, so what you type and every reply,
    /// tool calls or not, is in the pace within a couple of seconds rather than at the next tick; and when Claude Code's config
    /// or the sign-in record changes, so a /login is seen (and the new account's meter read) at once (M.ORCH-T486).
    /// </summary>
    private void WaitForNextRefresh(TimeSpan interval, CancellationToken cancel)
    {
        waiter.MinGap = OrchestratorSettings.SecondsSpan(tunables.RefreshMinGapSeconds, 1);
        waiter.Wait(interval, cancel);
    }

    /// <summary>The scheduled audit: when the last one is older than <see cref="OrchestratorSettings.AuditEveryHours"/>, run it and report what's new.</summary>
    private DateTime auditTriedUtc;

    /// <summary>The stale claims' ticket IDs, kept in the store for the context gate (see <see cref="Setup.AgentGate"/>'s workable()).</summary>
    public const string StaleTicketsName = "stale-tickets";

    /// <summary>What else orchestrator next holds back, for the context gate's keep-going (rewritten with the stale list).</summary>
    public const string AllocateHoldsName = "allocate-holds";

    /// <summary>The worked record. <paramref name="Disk"/> is why nothing is handed out while the disk is under its floor
    /// (M.ORCH-T1679: which drive, how much is free and how much to free); null while it has room.</summary>
    public sealed record AllocateHolds(bool Quiet, IReadOnlyList<Scheduling.WorkedTicket> Worked, IReadOnlyList<string> LivePilot, string? Disk = null);
    private IReadOnlyList<string>? publishedStale;
    private DateTime publishedStaleUtc;

    /// <summary>The lease of the git chores: only the daemon holding it audits, syncs the databases, mirrors and files GitHub intake.</summary>
    public const string GitChoresLeaseName = "git-chores.lock";

    private void RunAuditIfDue(OrchestratorOptions options, OrchestratorSettings s)
    {
        if (s.AuditEveryHours <= 0) return;
        // Capped at a century: a huge value typed to mean "never" overflowed and ended every tick here, before allocate's turn.
        var every = TimeSpan.FromHours(Math.Min(s.AuditEveryHours, 36_525 * 24));
        var runner = new Audit.AuditRunner(options, store);
        // A failed read isn't "no audit yet": running now would diff against nothing and hide what's new, so wait for a readable one.
        if (!runner.TryLatest(out var before)) return;
        if (before is not null && DateTime.UtcNow - before.RanUtc < every) return;
        // A run whose save failed isn't retried every tick (it scans the whole workspace), and the failure doesn't end
        // the tick before allocate's turn: it's said, and tried again when the next one is due.
        if (DateTime.UtcNow - auditTriedUtc < every) return;
        auditTriedUtc = DateTime.UtcNow;
        Audit.AuditReport after;
        try { after = runner.Run(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say(LogEventLevel.Warning, $"audit: couldn't save it (trying again in {s.AuditEveryHours}h): {ex.Message}");
            return;
        }
        var news = Audit.AuditNews.Between(before, after);
        if (news.Any)
        {
            Say(LogEventLevel.Warning, $"audit: {news}");
            Alert("Audit found something new", news.ToString());
        }
        else Say(LogEventLevel.Information, $"audit: nothing new ({after.Drift.Count} drifted files, {after.Duplicates.Count} duplicate groups, {after.Took.TotalSeconds:0}s)");
    }

    private DateTime reapedUtc;

    /// <summary>The settings this tick read (M.ORCH-T1595): the live intervals and caps of the helpers that aren't handed the
    /// settings; defaults until the first tick, and in a test that calls a helper straight.</summary>
    private OrchestratorSettings tunables = new();

    /// <summary>Every <see cref="OrchestratorSettings.ReapEverySeconds"/>, kills the tool processes dead agents left behind.</summary>
    private IReadOnlyList<Sessions.ProcessReaper.Reaped> ReapIfDue()
    {
        var t = tunables;
        if (DateTime.UtcNow - reapedUtc < OrchestratorSettings.SecondsSpan(t.ReapEverySeconds)) return [];
        reapedUtc = DateTime.UtcNow;
        // The store keeps what was seen under an agent across restarts (M.ORCH-T1678): the first scan reaps what an earlier daemon saw.
        return Sessions.ProcessReaper.ReapOnce(reapedUtc, Math.Max(1, t.ReapMaxHandles), OrchestratorSettings.SecondsSpan(t.ReapSearchMaxMinutes * 60, 60), store);
    }

    private DateTime testHostsReapedUtc;

    /// <summary>Every <see cref="OrchestratorSettings.TestTermHostSweepMinutes"/> (M.ORCH-T1624), ends CliHosts a test run leaked (M.ORCH-T1623).</summary>
    private IReadOnlyList<Sessions.TestCliHostReaper.Ended> ReapTestHostsIfDue(OrchestratorSettings s)
    {
        if (DateTime.UtcNow - testHostsReapedUtc < OrchestratorSettings.SecondsSpan(s.TestTermHostSweepMinutes * 60, 60)) return [];
        testHostsReapedUtc = DateTime.UtcNow;
        return Sessions.TestCliHostReaper.ReapOnce(testHostsReapedUtc, TimeSpan.FromMinutes(Math.Max(1, s.TestTermHostMaxMinutes)));
    }

    private DateTime? sessionTempPrunedUtc;

    /// <summary>On start and every <see cref="OrchestratorSettings.SessionTempPruneMinutes"/> after, deletes the %TEMP%\claude folders of sessions
    /// that have ended (M.ORCH-T473): Claude Code leaves each one's scratchpad and background-command logs there for good. Judged
    /// by liveness (M.ORCH-T1467, see <see cref="SessionLiveness"/>), plus the age rule of <see cref="OrchestratorSettings.TempRetentionHours"/>
    /// for sessions not running (M.ORCH-T1466); each deletion goes in the disk-cleanup log.</summary>
    private void PruneSessionTempIfDue(string workspaceRoot)
    {
        if (sessionTempPrunedUtc is { } at && DateTime.UtcNow - at < OrchestratorSettings.SecondsSpan(tunables.SessionTempPruneMinutes * 60)) return;
        sessionTempPrunedUtc = DateTime.UtcNow;
        var dir = Path.Combine(TempDir, "claude");
        // With the age rule (TempRetentionHours, M.ORCH-T1466): sessions not running and past it go too, whatever the free space.
        var r = SessionTempPruner.Prune(dir, SessionLiveness.Shared(workspaceRoot, tunables.LivenessScanCacheSeconds), dryRun: false, Activity.DiskCleanup.LogPath, tunables.TempRetentionHours);
        if (r.Deleted > 0 || r.Scratch.Count > 0)
            Say(LogEventLevel.Information, $"deleted {r.Deleted} ended or aged sessions' folders and {r.Scratch.Count} aged scratch entries under {dir} ({r.Bytes / 1048576.0:0.#} MB)");
        // An ended session's folder kept because something still uses it: said when that set changes, not every look.
        var held = string.Join("; ", r.Folders.Where(f => !f.Delete && f.Why.StartsWith("kept: ended", StringComparison.Ordinal))
            .Select(f => $"{f.Path} ({Activity.DiskWatch.Size(f.Bytes)}): {f.Why}"));
        if (held != sessionTempHeld && held.Length > 0) Say(LogEventLevel.Information, $"ended sessions' temp folders kept, still in use: {held}");
        sessionTempHeld = held;
    }

    private string sessionTempHeld = "";

    private readonly LogPruner logPruner = new();

    private Activity.HealthLevel healthLevel;
    private DateTime healthSampledUtc;

    /// <summary>
    /// Every 30 seconds, samples handles, commit charge and free RAM. A change of level is logged and alerted with the
    /// worst offenders. Nothing is held for it (see <see cref="Activity.MachineHealth"/>); it only names the hold in
    /// <see cref="Allocate.Paused"/>, for the daemon's own starting that nothing in production uses.
    /// </summary>
    private void WatchHealth(Allocate allocate)
    {
        if (DateTime.UtcNow - healthSampledUtc < OrchestratorSettings.SecondsSpan(tunables.HealthSampleSeconds)) return;
        healthSampledUtc = DateTime.UtcNow;
        var sample = Activity.MachineHealth.Sample();
        // Judged against the last level, so it only comes down once clearly clear of the line, a step at a time.
        var (level, why) = Activity.MachineHealth.Judge(sample, healthLevel);
        allocate.HealthHold = level == Activity.HealthLevel.Ok ? null : why;
        if (level == healthLevel) return;
        var offenders = sample.Offenders(why);
        if (level == Activity.HealthLevel.Ok)
            Say(LogEventLevel.Information, "machine health is back to normal");
        else
        {
            Say(level == Activity.HealthLevel.Danger ? LogEventLevel.Error : LogEventLevel.Warning,
                // Said, not held: /allocate CLIs hand out tickets through orchestrator next, which a busy machine doesn't
                // stop (heavy load is the point), so the alert mustn't claim allocate is holding (M.ORCH-T357).
                $"machine health {level.ToString().ToLowerInvariant()}: {why} ({offenders})");
            // One alert per episode and per escalation: warn, then danger; not again for every step back down and up.
            if (level > alertedHealth)
                Alert(level == Activity.HealthLevel.Danger ? "Machine in danger" : "Machine running low",
                    $"{why}. {char.ToUpperInvariant(offenders[0])}{offenders[1..]}.", urgent: level == Activity.HealthLevel.Danger);
        }
        alertedHealth = level == Activity.HealthLevel.Ok ? level : (Activity.HealthLevel)Math.Max((int)alertedHealth, (int)level);
        healthLevel = level;
    }

    private Activity.HealthLevel alertedHealth;

    private DateTime healthLearnedUtc;

    /// <summary>
    /// Every health sample period, relearns the health lines from the probes' history the hub keeps (M.ORCH-T2057,
    /// <see cref="Health.HealthLearning"/>): each line held between its configured value and its bound, kept in the store for
    /// the probes to grade on, and each move logged with its reason.
    /// </summary>
    private void LearnHealthLines(Status.AppBusHub hub, OrchestratorSettings s)
    {
        if (DateTime.UtcNow - healthLearnedUtc < OrchestratorSettings.SecondsSpan(s.HealthSampleSeconds)) return;
        healthLearnedUtc = DateTime.UtcNow;
        if (!store.TryLoad<Health.LearnedHealthLines>(Health.HealthLearning.StoreName, out var book)) return;
        var moves = Health.HealthLearning.Pass(book, s, c => hub.HealthReadings(Health.HealthResult.Describe(c).CheckId), DateTimeOffset.UtcNow);
        if (moves.Count == 0) return;
        store.Save(Health.HealthLearning.StoreName, book);
        foreach (var m in moves)
            Say(LogEventLevel.Information, $"health line {m.Check}: {m.FromDegraded:0.##}/{m.FromUnhealthy:0.##} -> {m.ToDegraded:0.##}/{m.ToUnhealthy:0.##} ({m.Reason})");
    }

    private Task gatewayAcl = Task.CompletedTask;

    /// <summary>
    /// The team gateway's viewing ACL (M.ORCH-T934): the members, orgs and grants it decides from, as a snapshot it reads, and its
    /// spooled audit records into orchestrator.db's term_audit (also after it's turned off, so none is left behind). Off the tick's
    /// thread, one run at a time (M.ORCH-T5025): the tick's "team gateway" step measured 38-89 s while a mesh peer was down, and a
    /// tick that finds the last run still going leaves it be.
    /// </summary>
    private void PublishGatewayAcl(OrchestratorSettings s)
    {
        if (!gatewayAcl.IsCompleted) return;
        gatewayAcl = Task.Run(() =>
        {
            try
            {
                // With the hub phase 2 policy on the host (M.ORCH-T1641); null, so unchanged, everywhere it's off.
                if (s.Gateway.Enabled) TermGrants.Publish(store.Db, DateTime.UtcNow, hub: Setup.HubPolicy.Current(s));
                TermGrants.ImportAudit(store.Db);
            }
            catch (Exception ex) { Say(LogEventLevel.Warning, $"team gateway ACL and audit: {ex.Message}"); }
        }, CancellationToken.None);
    }

    private DateTime linksProbedUtc;
    private Task linksProbe = Task.CompletedTask;

    /// <summary>
    /// Every health sample period, runs the daemon's own links probe (<see cref="Health.LinkProbe.ForHub"/>) for Flow
    /// (M.ORCH-T4308): its round trip to its status stream lands on its bus edge and one timed read of the ticket database of
    /// <paramref name="workspaceRoot"/> on its <c>sql</c> edge, in <see cref="Flow.FlowRegistry.Process"/>. Off the tick's
    /// thread, one run at a time; its report isn't published, as <c>orchestrator probe links</c> reports the links.
    /// </summary>
    private void ProbeLinks(Status.AppBusHub hub, OrchestratorSettings s, Func<string?> workspaceRoot, CancellationToken cancel)
    {
        if (!linksProbe.IsCompleted || DateTime.UtcNow - linksProbedUtc < OrchestratorSettings.SecondsSpan(s.HealthSampleSeconds)) return;
        linksProbedUtc = DateTime.UtcNow;
        var probe = Health.LinkProbe.ForHub(hub, flow: Flow.FlowRegistry.Process, workspaceRoot: workspaceRoot);
        linksProbe = Task.Run(async () =>
        {
            try { await probe.RunAsync(cancel).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);
    }

    private DateTime agentCostLearnedUtc;

    /// <summary>
    /// Every health sample period, learns what one running agent costs this machine (M.ORCH-T3159,
    /// <see cref="Activity.AgentCostLearning"/>): the Claude processes' working set, private bytes and handles divided by the
    /// agents running (each CLI plus the subagents <paramref name="cycler"/> counts), smoothed, kept in the store under this
    /// machine's name and handed to <see cref="Activity.NodeAdmission"/>, which holds it to the min/max settings. The first pass
    /// loads what an earlier run learned, so a restart doesn't start over from the configured costs.
    /// </summary>
    private void LearnAgentCost(OrchestratorSettings s, ContextCycler cycler)
    {
        var now = DateTime.UtcNow;
        var first = agentCostLearnedUtc == default;
        if (!first && now - agentCostLearnedUtc < OrchestratorSettings.SecondsSpan(s.HealthSampleSeconds)) return;
        agentCostLearnedUtc = now;
        if (!store.TryLoad<Activity.LearnedAgentCosts>(Activity.AgentCostLearning.StoreName, out var book)) return;
        var machine = Environment.MachineName;
        var had = book.Of(machine);
        if (first) Activity.AgentCostLearning.Current = had;
        if (!s.AgentCostLearn) return;
        if (Activity.AgentCostLearning.ReadMachine(cycler.Subagents(), now) is not { } sample) return;
        var learned = Activity.AgentCostLearning.Learn(had, sample, s.AgentCostLearnWeight);
        book.Machines[machine] = learned;
        store.Save(Activity.AgentCostLearning.StoreName, book);
        Activity.AgentCostLearning.Current = learned;
        // Said only when what admission counts with moves by a tenth or more, so a steady machine stays quiet.
        var before = Activity.AgentCostLearning.Effective(s, had);
        var after = Activity.AgentCostLearning.Effective(s, learned);
        static bool Moved(double a, double b) => Math.Abs(a - b) >= Math.Max(Math.Abs(a), Math.Abs(b)) * 0.1;
        if (had is null || Moved(before.RamGb, after.RamGb) || Moved(before.CommitGb, after.CommitGb) || Moved(before.Handles, after.Handles))
            Say(LogEventLevel.Information, $"agent cost: {Activity.AgentCostLearning.Describe(s, learned)} ({sample.Agents} agents running)");
    }

    private Activity.MemoryLevel memoryLevel;

    private DateTime reclaimLogged;

    /// <summary>Every tick, the memory guard's level (M.ORCH-T1494; it reads the machine at most every 5 seconds): a change is
    /// logged, and a fall to a new level alerted. The holding itself is done where work starts (the pace's allowance, the
    /// gates' live check, allocate, new CLIs, main-line tests).</summary>
    private void WatchMemory(OrchestratorSettings s)
    {
        var observed = Activity.NodeAdmission.Observe(s, DateTime.UtcNow);
        if (Activity.MemoryGuard.Shared.LastReclaim is { Note: { } note } r && r.StartedUtc != reclaimLogged)
        {
            reclaimLogged = r.StartedUtc;
            Say(LogEventLevel.Information, $"memory guard reclaim at {s.MemoryGuardStartPercent:0.#}% RAM used: {note}");
        }
        if (observed is not { } m || m.Level == memoryLevel) return;
        var worse = m.Level > memoryLevel;
        memoryLevel = m.Level;
        var what = m.Level switch
        {
            Activity.MemoryLevel.Tight => "no new subagents, CLIs or test runs start; running work finishes",
            Activity.MemoryLevel.Critical => "nothing new starts, and the newest /allocate subagent is stopped each minute",
            Activity.MemoryLevel.Emergency => "every agent's tool calls are refused until memory recovers",
            _ => "new work may start again",
        };
        var text = $"memory guard {m.Key}: {m.Why}; {what}";
        Say(m.Level >= Activity.MemoryLevel.Critical ? LogEventLevel.Error : m.Level == Activity.MemoryLevel.Tight ? LogEventLevel.Warning : LogEventLevel.Information, text);
        if (worse) Alert(m.Level == Activity.MemoryLevel.Tight ? "RAM low: holding new work" : "RAM critical", text, urgent: m.Level >= Activity.MemoryLevel.Critical);
    }

    private readonly Activity.SqlServerMemory sqlServerMemory = new();
    private readonly Activity.SqlServerKeeper sqlServerKeeper = new();

    /// <summary>When <see cref="OrchestratorSettings.SqlServerMaxMemoryMb"/> changes (and once at start), keeps localhost's SQL
    /// Server at it (M.ORCH-T1621), never under the 4096 MB floor; 0 leaves it alone. A failure is logged, never thrown.</summary>
    private void CapSqlServerMemory(OrchestratorSettings s)
    {
        if (sqlServerMemory.Observe(s) is { } said)
            Say(said.StartsWith("couldn't", StringComparison.Ordinal) ? LogEventLevel.Warning : LogEventLevel.Information, said);
    }

    private DateTime pagefileCheckedUtc;

    /// <summary>Once a day, alerts while the pagefile is system-managed: out of RAM it grows until the disk is full and only a
    /// hard restart recovers (M.ORCH-T1493). set-pagefile.ps1 at the repo root fixes its size.</summary>
    private void WatchPagefile()
    {
        if (DateTime.UtcNow - pagefileCheckedUtc < OrchestratorSettings.SecondsSpan(tunables.PagefileCheckHours * 3600)) return;
        pagefileCheckedUtc = DateTime.UtcNow;
        if (!Activity.MachineHealth.PagefileUnbounded()) return;
        const string text = "The pagefile is system-managed, so when RAM runs out it grows until the disk is full. "
            + "Run set-pagefile.ps1 from MindAttic.Orchestrator (fixes it at 16 GB) and restart Windows.";
        Say(LogEventLevel.Warning, text);
        Alert("Pagefile can fill the disk", text, urgent: false);
    }

    private readonly Activity.DiskWatch disk = new();

    /// <summary>Reads free space on the drives to watch; a test's stands in for the real drives.</summary>
    internal Func<OrchestratorSettings, IReadOnlyList<Activity.DriveFree>> ReadDrives { get; init; } =
        s => Activity.DiskWatch.Read(Activity.DiskWatch.Roots(s.WorktreeRoot));

    /// <summary>The %TEMP% whose biggest folders, and whose claude folder's biggest files, a disk alert names.</summary>
    internal string TempDir { get; init; } = Path.GetTempPath();

    /// <summary>
    /// Every tick, reads free space on every drive the work writes to (<see cref="Activity.DiskWatch.Roots"/>; a drive read is cheap). Below
    /// <see cref="OrchestratorSettings.DiskWarnGb"/> it alerts, naming what fills %TEMP%, so a runaway writer is caught while
    /// it's still writing (M.ORCH-T471); %TEMP% is only walked when there's an alert to send.
    /// </summary>
    internal void WatchDisk(OrchestratorSettings s)
    {
        if (s.DiskWarnGb <= 0) return;
        if (disk.Observe(ReadDrives(s), s.DiskWarnGb, Math.Min(s.DiskCriticalGb, s.DiskWarnGb)) is not { } e) return;
        if (e.Alert)
        {
            var text = Activity.DiskWatch.Describe(e, s.DiskWarnGb, s.DiskCriticalGb,
                Activity.DiskWatch.LargestFolders(TempDir), Activity.DiskWatch.LargestFiles(Path.Combine(TempDir, "claude")));
            Say(e.Level == Activity.HealthLevel.Danger ? LogEventLevel.Error : LogEventLevel.Warning, $"disk space low: {text}");
            Alert(e.Level == Activity.HealthLevel.Danger ? "Disk almost full" : "Disk space low", text, urgent: e.Level == Activity.HealthLevel.Danger);
        }
        else if (e.Changed)
            Say(LogEventLevel.Information, e.Level == Activity.HealthLevel.Ok
                ? $"disk space is back to normal ({e.Drive.Root} has {e.Drive.FreeGb:0.0} GB free)"
                : $"disk space is still low but recovering ({e.Drive.Root} has {e.Drive.FreeGb:0.0} GB free)");
    }

    private DateTime cleanedUtc;
    private int cleaning;

    /// <summary>
    /// Disk self-cleanup (M.ORCH-T1449): under <see cref="OrchestratorSettings.DiskCleanupGb"/> free on %TEMP%'s drive, deletes
    /// agent-made temp oldest first (<see cref="Activity.DiskCleanup"/>), at most every 5 minutes and off the tick's thread, and
    /// alerts with what it freed and what big things it left alone. A drive at or over the line costs one free-space read.
    /// </summary>
    internal void CleanDiskIfLow(OrchestratorSettings s, DateTime nowUtc, string? workspaceRoot = null)
    {
        if (s.DiskCleanupGb <= 0 || nowUtc - cleanedUtc < OrchestratorSettings.SecondsSpan(s.DiskCleanupEveryMinutes * 60)) return;
        if (Activity.DiskCleanup.FreeGb(TempDir) >= s.DiskCleanupGb) return;
        if (Interlocked.Exchange(ref cleaning, 1) == 1) return;
        cleanedUtc = nowUtc;
        _ = Task.Run(() =>
        {
            try
            {
                var r = Activity.DiskCleanup.Run(SessionLiveness.Shared(workspaceRoot, s.LivenessScanCacheSeconds), dryRun: false, Activity.DiskCleanup.LogPath, TempDir, out _, s.TempRetentionHours);
                var text = Activity.DiskCleanup.Describe(r);
                Say(r.FreedBytes > 0 ? LogEventLevel.Warning : LogEventLevel.Information, $"disk self-cleanup: {text}");
                if (r.FreedBytes > 0 || r.NotOurs.Count > 0) Alert("Disk self-cleanup", text, urgent: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Say(LogEventLevel.Warning, $"disk self-cleanup failed: {ex.Message}");
            }
            finally { Interlocked.Exchange(ref cleaning, 0); }
        });
    }

    /// <summary>The CLI that syncs the ticket database.</summary>
    internal const string TicketsCli = "tickets";

    private DateTime syncedDbWriteUtc;
    private DateTime syncTriedUtc;

    /// <summary>
    /// Every 10 minutes, when the ticket database has changed since the last sync, commits it (and its readable dump)
    /// in the MindAttic.Tickets repo and pushes, so tickets are backed up and reach other machines.
    /// </summary>
    private DateTime mirroredUtc;

    /// <summary>With SQL Server the store of record (M.ORCH-T658), copies the settings, assignments and saved state into
    /// data/orchestrator.db once a minute, where the hooks read them: every write copies what it changed, and this makes good
    /// a copy that couldn't be made then (the file held past its timeout).</summary>
    private void MirrorIfDue(DateTime nowUtc)
    {
        if (nowUtc - mirroredUtc < OrchestratorSettings.SecondsSpan(tunables.MirrorSeconds)) return;
        mirroredUtc = nowUtc;
        try { new Settings.OrchestratorDb(Settings.OrchestratorDb.LivePath).SyncMirror(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Data.Common.DbException)
        {
            Say(LogEventLevel.Warning, $"mirroring SQL Server into orchestrator.db: {ex.Message}");
        }
    }

    /// <summary>The sync for the database at <paramref name="path"/>. One that runs past <see cref="SyncTimeout"/> is killed and
    /// logged, and the database isn't counted as synced, so the next try (10 minutes on) runs it again. The sync is told
    /// <paramref name="root"/>, the workspace the database was checked in: the tickets CLI's own default is D:\Projects\MindAttic (M.ORCH-T402).</summary>
    internal void SyncTicketsDbIfDue(string path, DateTime nowUtc, string? root = null)
    {
        if (!File.Exists(path) || nowUtc - syncTriedUtc < OrchestratorSettings.SecondsSpan(tunables.TicketsDbSyncMinutes * 60)) return;
        var written = File.GetLastWriteTimeUtc(path);
        if (written == syncedDbWriteUtc) return;
        syncTriedUtc = nowUtc;
        string[] args = root is { Length: > 0 } ? ["db", "sync", "--root", root] : ["db", "sync"];
        try
        {
            var r = Runner.Run(TicketsCli, args, SyncTimeout);
            if (r.TimedOut) { Say(LogEventLevel.Warning, $"tickets db sync took over {SyncTimeout.TotalSeconds:0}s; stopped it (retrying in {tunables.TicketsDbSyncMinutes:0.#} minutes)"); return; }
            if (r.ExitCode == 0) syncedDbWriteUtc = written;
            Say(r.ExitCode == 0 ? LogEventLevel.Information : LogEventLevel.Warning, $"tickets db sync: {(r.Output + r.Error).Trim()}");
        }
        catch (System.ComponentModel.Win32Exception ex) { Say(LogEventLevel.Warning, $"couldn't run 'tickets db sync': {ex.Message}"); }
    }

    private string? orchestratorDbSynced;
    private bool orchestratorDbPushWarned;
    private DateTime orchestratorDbTriedUtc;

    private Task? orchestratorDbSyncPass;

    /// <summary>Runs <see cref="SyncOrchestratorDbIfDue"/> on a background task, as the mesh lease keeper does, when none is running:
    /// its <c>dump_commit</c> lease and the shared-table read ask the shared database (each connect waiting up to
    /// <c>MeshConnectTimeoutSeconds</c>), and its git runs take seconds, none of which may stall the daemon's tick (M.ORCH-T2598).</summary>
    private void SyncOrchestratorDbInBackground(string repo, string dbPath)
    {
        if (orchestratorDbSyncPass is { IsCompleted: false }) return;
        orchestratorDbSyncPass = Task.Run(() =>
        {
            try { SyncOrchestratorDbIfDue(repo, dbPath, DateTime.UtcNow); }
            catch (Exception ex) { Say(LogEventLevel.Warning, $"orchestrator db sync failed: {ex.GetType().Name}: {ex.Message}"); }
        });
    }

    /// <summary>The commit subject of <see cref="SyncOrchestratorDbIfDue"/>: the ticket that put the database in the repo.</summary>
    internal const string OrchestratorDbSyncSubject = "Sync data/orchestrator.db: the orchestrator's settings, state and history (M.ORCH-T524)";

    /// <summary>
    /// Every 10 minutes, when <c>data/orchestrator.sql</c> (rewritten with each change to the database) differs from the commit's,
    /// commits <c>data/orchestrator.db</c> and the dump from the main checkout at <paramref name="repo"/> onto origin/main and pushes, as
    /// <c>tickets db sync</c> does for Tickets.db (M.ORCH-T490). Only those two paths go in the commit, built by
    /// <see cref="GitPlumbingCommit"/> without touching the checkout's HEAD, index or working tree (M.ORCH-T2856). A database <see cref="Settings.OrchestratorDb.EnvVar"/> (<paramref name="dbPath"/>)
    /// moves elsewhere isn't committed. <paramref name="final"/> (the daemon stopping) doesn't wait out the interval.
    /// </summary>
    internal void SyncOrchestratorDbIfDue(string repo, string dbPath, DateTime nowUtc, bool final = false)
    {
        var db = Path.Combine(repo, Settings.OrchestratorDb.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        var sql = Path.Combine(repo, Settings.OrchestratorDb.DumpRelativePath.Replace('/', Path.DirectorySeparatorChar));
        if (!final && nowUtc - orchestratorDbTriedUtc < OrchestratorSettings.SecondsSpan(tunables.OrchestratorDbSyncMinutes * 60) || !File.Exists(db) || !File.Exists(sql)) return;
        if (!string.Equals(Path.GetFullPath(dbPath), Path.GetFullPath(db), StringComparison.OrdinalIgnoreCase)) return;
        // M.ORCH-T2586: in a mesh only the shared tables are committed, the dump read afresh from the shared database; never the .db.
        bool shared;
        try { shared = new Settings.OrchestratorDb(dbPath).WriteSharedDump(); }
        catch (Exception ex) when (ex is System.Data.Common.DbException or IOException or UnauthorizedAccessException)
        {
            orchestratorDbTriedUtc = nowUtc;
            Say(LogEventLevel.Warning, $"orchestrator db sync: couldn't read the shared tables: {ex.Message}");
            return;
        }
        if (shared) orchestratorDbTriedUtc = nowUtc;
        string dump;
        try { dump = File.ReadAllText(sql); }
        catch (IOException) { return; }
        if (dump == orchestratorDbSynced) return;
        orchestratorDbTriedUtc = nowUtc;
        string[] files = shared ? [Settings.OrchestratorDb.DumpRelativePath] : [Settings.OrchestratorDb.RelativePath, Settings.OrchestratorDb.DumpRelativePath];
        // M.ORCH-T2569: in a mesh one machine at a time commits the file, holding the dump_commit lease; without it, nothing is staged.
        var mesh = Mesh.MeshLeases.For(tunables);
        var dumpKey = Mesh.MeshLeases.DumpCommitKey(Path.GetFileName(Path.TrimEndingDirectorySeparator(repo)));
        long? lease = null;
        string? refused = null;
        if (mesh is not null && (lease = Mesh.MeshLeases.TakeDumpCommit(mesh, dumpKey, out refused)) is null)
        {
            Say(LogEventLevel.Information, $"orchestrator db sync skipped: {refused}");
            return;
        }
        try
        {
            // M.ORCH-T2856: the commit is built on origin/main in a private index and pushed by hash, never merged, reset or
            // checked out here: agents keep uncommitted edits in this checkout, and the old merge --abort (reset --merge)
            // wiped them. The local main just falls behind until an agent's own merge takes the sync commit in.
            // The blobs are written under the database's write lock, so they never take a write's half-applied pages (M.ORCH-T536).
            (string Path, string Blob)[]? entries;
            string error;
            try { (entries, error) = new Settings.OrchestratorDb(dbPath).HoldingWrites(() => (GitPlumbingCommit.HashFiles(Runner, repo, files, SyncTimeout, out var e), e)); }
            catch (System.Data.Common.DbException ex) { Say(LogEventLevel.Warning, $"orchestrator db sync: couldn't lock the database: {ex.Message}"); return; }
            if (entries is null) { Say(LogEventLevel.Warning, $"orchestrator db sync: {error}"); return; }
            // Only a push that lands counts the dump as synced (M.ORCH-T538): a failed one is tried again on the next try.
            var outcome = GitPlumbingCommit.CommitBlobsTo(Runner, repo, "main", entries, OrchestratorDbSyncSubject, SyncTimeout, out var message);
            if (outcome == GitPlumbingOutcome.Failed)
            {
                if (!orchestratorDbPushWarned)
                    Say(LogEventLevel.Warning, $"orchestrator db sync: data/orchestrator.db isn't pushed (retrying every {tunables.OrchestratorDbSyncMinutes} minutes, not warning again): {message}");
                orchestratorDbPushWarned = true;
                return;
            }
            orchestratorDbPushWarned = false;
            orchestratorDbSynced = dump;
            // M.ORCH-T3109: the checkout's copy now equals origin/main's new sync commit; say so in its index, or an agent's
            // 'git merge origin/main' aborts on the dirty file. Not mid-merge, and only files still byte-identical to the blobs.
            if (!GitOperationInProgress(repo)) GitPlumbingCommit.MarkMatchingFilesStaged(Runner, repo, entries, SyncTimeout);
            if (outcome == GitPlumbingOutcome.Pushed) Say(LogEventLevel.Information, "orchestrator db sync: committed and pushed data/orchestrator.db");
        }
        catch (System.ComponentModel.Win32Exception ex) { Say(LogEventLevel.Warning, $"couldn't run git for the orchestrator db sync: {ex.Message}"); }
        finally { if (mesh is not null && lease is { } held) Mesh.MeshLeases.ReleaseDumpCommit(mesh, dumpKey, held); }
    }

    private Task? sqlFreshnessRun;

    /// <summary>
    /// Once a day at <see cref="OrchestratorSettings.SqlFreshnessCheckAt"/>, while <see cref="OrchestratorSettings.SqlFreshnessCheck"/>
    /// is on (M.ORCH-T1488): <see cref="Setup.SqlServerFreshness"/> on the main checkout's setup-host.ps1, on its own thread (winget
    /// can take minutes). What changed is texted through Psst to <see cref="OrchestratorSettings.PsstAlertTo"/>, as a cutoff alert
    /// is, and raised as an alert (the dashboard and the push URL).
    /// </summary>
    private void RunSqlFreshnessIfDue(OrchestratorSettings s)
    {
        if (!s.SqlFreshnessCheck || sqlFreshnessRun is { IsCompleted: false }) return;
        if (Settings.OrchestratorDb.RepoOf(Settings.OrchestratorDb.LivePath) is not { } repo) return;
        var check = new Setup.SqlServerFreshness(Runner, store);
        if (!check.Due(s.SqlFreshnessCheckAt, DateTime.Now)) return;
        var to = s.PsstAlertTo;
        sqlFreshnessRun = Task.Run(() =>
        {
            try
            {
                foreach (var (warn, text) in check.Run(repo, DateTime.Now, (key, message) =>
                {
                    Alert("Host stack changed", message);
                    if (to is { Length: > 0 } && !string.IsNullOrWhiteSpace(to))
                    {
                        psstAlerts ??= new Reminders.PsstAlerts(new Reminders.PsstClient(Runner), (level, line) => Say(level, line));
                        psstAlerts.Send(key, to, $"SideBar: {message}", "the host stack's dependencies changed");
                    }
                }))
                    Say(warn ? LogEventLevel.Warning : LogEventLevel.Information, text);
            }
            catch (Exception ex) { Say(LogEventLevel.Warning, $"sql check: {ex.Message}", ex); }
        });
    }

    /// <summary>True while the checkout is mid-merge, rebase, cherry-pick or revert, which a daemon merge or abort must not touch.</summary>
    internal static bool GitOperationInProgress(string repo)
    {
        var gitDir = Path.Combine(repo, ".git");
        if (File.Exists(gitDir)) // a linked worktree: ".git" is a "gitdir: <path>" file
        {
            var line = File.ReadLines(gitDir).FirstOrDefault(l => l.StartsWith("gitdir:", StringComparison.Ordinal));
            if (line is null) return false;
            gitDir = Path.GetFullPath(line["gitdir:".Length..].Trim(), repo);
        }
        if (!Directory.Exists(gitDir)) return false;
        return new[] { "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD" }.Any(f => File.Exists(Path.Combine(gitDir, f)))
            || new[] { "rebase-merge", "rebase-apply" }.Any(d => Directory.Exists(Path.Combine(gitDir, d)));
    }

    private void Alert(string title, string message, bool urgent = false)
    {
        if (AlertSink is { } sink) sink(title, message, urgent);
        else _ = notifier.SendAsync(notifyUrl, title, message, urgent);
    }

    private void Say(LogEventLevel level, string line, Exception? ex = null)
    {
        log.Write(level, ex, "{Line:l}", line);
        echo?.Invoke(level, line);
    }

    [GeneratedRegex(@"[\d.,]+")]
    private static partial Regex Digits();
}
