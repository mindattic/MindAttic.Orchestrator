using System.ComponentModel;
using System.Globalization;
using MindAttic.SideBar;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Foreman;
using MindAttic.SideBar.Health;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Ui.Dashboard;
using Spectre.Console;
using Spectre.Console.Cli;

internal static class Ctx
{
    public static (StatusAggregator Aggregator, JsonStore Store, Snapshot Snapshot, SchedulePlan Plan) Load(int? cli = null)
    {
        cli ??= CallingCli();
        var store = Ctx.Store();
        var aggregator = new StatusAggregator(OrchestratorOptions.Load(), store, new RateLimitStatusWriter(), Lease(store));
        var snapshot = OnOwnLogin(aggregator.Refresh(), CurrentLogin is { } seam ? seam() : LoginOfCli(cli) ?? new AccountDirs().Current());
        var plan = Scheduler.Plan(snapshot, store.LoadSettings(), store.LoadAssignments());
        return (aggregator, store, snapshot, plan);
    }

    /// <summary>The calling CLI, as the pace gate finds it: MINDATTIC_CLI_PID, else the claude.exe this runs under (M.ORCH-T195).</summary>
    internal static int? CallingCli() => int.TryParse(Environment.GetEnvironmentVariable("MINDATTIC_CLI_PID"), out var envPid) && envPid > 0 ? envPid
        : MindAttic.SideBar.Sessions.ProcessTree.ClaudeAncestor(Environment.ProcessId);

    /// <summary>The login the CLI with process id <paramref name="cli"/> runs on, from its session's state (M.ORCH-T673), for a command
    /// (its recorded login is authoritative over this process's environment); null when it's on the global login or isn't known.</summary>
    internal static AccountDir? LoginOfCli(int? cli)
    {
        if (cli is not { } pid) return null;
        try { return new AccountDirs().Of(new MindAttic.SideBar.Sessions.ContextCycler().LoginOfCli()(pid)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The per-CLI login this command runs under (its CLI's CLAUDE_CONFIG_DIR); tests set their own.</summary>
    internal static Func<AccountDir?>? CurrentLogin { get; set; }

    /// <summary>
    /// <paramref name="snapshot"/> as a CLI on <paramref name="login"/>'s own login sees it (M.ORCH-T559): its account's budget and
    /// pace in place of the global login's, so <c>/allocate</c>'s <c>next</c>, <c>dryrun</c> and <c>queue</c> hand out what that
    /// account's allowance and window have room for. Unchanged on the global login. An account the snapshot hasn't paced yet
    /// (signed in moments ago) is planned unpaced, as with no daemon, never on the global login's room; its hooks still stop
    /// it at Claude's own 99%.
    /// </summary>
    /// <para>The API key's person (M.ORCH-T906) has no 5-hour or weekly window: it's planned unpaced on its own allowance, never a
    /// Claude login's, and held (no session slot) only once its starting credit is spent.</para>
    internal static Snapshot OnOwnLogin(Snapshot snapshot, AccountDir? login)
    {
        if (login is null) return snapshot;
        if (MindAttic.SideBar.Billing.ApiKeyPerson.Is(login.Email))
            return snapshot with
            {
                Budget = null, Utilization = null, Account = ClaudeAccount.ApiKey,
                Pace = snapshot.ApiSpend is { OutOfCredit: true } spend
                    ? new Pace(PaceMode.Over, 0, 0, 0, null, "API credit", null,
                        $"API key: its starting credit is spent ({spend.Line}); orchestrator billing credit <usd> sets a new one.")
                    : null,
            };
        var own = snapshot.Accounts.FirstOrDefault(a => a.Email.Equals(login.Email, StringComparison.OrdinalIgnoreCase));
        return snapshot with { Budget = own?.Budget, Pace = own?.Pace, Utilization = own?.Utilization, Account = own?.Account };
    }

    /// <summary>Where the store lives; null is the user's own (%APPDATA%). Tests point it at a temp folder.</summary>
    public static string? StoreDirectory { get; set; }

    /// <summary>The settings store every command reads and writes (<see cref="StoreDirectory"/>).</summary>
    public static JsonStore Store() => new(StoreDirectory);

    /// <summary>The status lease the daemon and dashboards share: a one-off command only writes rl-status.json while
    /// nobody else holds it, so it never overwrites the running daemon's pace. Released when the command exits.</summary>
    public static DispatchLease Lease(JsonStore store) => new(store.Directory, db: store.Db);

    /// <summary>A ticket id as stored and compared everywhere (upper case), so "m.orch-t5" isn't silently a different ticket.</summary>
    public static string Id(string typed) => typed.Trim().ToUpperInvariant();

    public static OrchestratorSettings Settings => Ctx.Store().LoadSettings();

    /// <param name="provider">What it will start: a Codex ticket opens as a chat in ChatHost when it runs (M.ORCH-T5629).</param>
    public static Dispatcher Dispatcher(JsonStore store, string? provider = null) =>
        new(new SessionControl(OrchestratorOptions.Load()), store)
        {
            OpenChat = provider == Providers.Codex
                ? request => MindAttic.SideBar.Chats.ChatHostDirect.OpenAsync(request).GetAwaiter().GetResult()
                : null,
        };

    /// <summary>A typed --provider as its known name, or null (said in red) when the Launcher wouldn't start it: an unknown
    /// one opens a tab that closes at once, while the ticket would read as assigned.</summary>
    public static string? Provider(string typed)
    {
        if (SessionControl.Providers.FirstOrDefault(p => p.Equals(typed.Trim(), StringComparison.OrdinalIgnoreCase)) is { } known) return known;
        AnsiConsole.MarkupLine($"[red]No provider \"{Markup.Escape(typed)}\"; use one of {Markup.Escape(string.Join(", ", SessionControl.Providers))}.[/]");
        return null;
    }
}

internal sealed class QueueCommand : Command<QueueCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--top <N>")]
        [DefaultValue(25)]
        public int Top { get; init; } = 25;

        [CommandOption("--groom")]
        [Description("Only old open tickets nobody is on: re-prioritize them, or close them as wont-do.")]
        public bool Groom { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var (_, _, snapshot, plan) = Ctx.Load();
        AnsiConsole.MarkupLine($"{plan.Queue.Count} open tickets · {plan.Occupied} of {plan.Slots} session slots in use" +
            (plan.Cap < plan.Slots ? $" · pacing allows {plan.Cap}" : ""));
        AnsiConsole.MarkupLine("[grey]Order: an explicit priority (tickets ticket bump, a failing-test fix) first, then fixes and the active milestone, " +
            (Ctx.Settings.WaveOrder ? "then the build wave (fewest levels of open prerequisites first), " : "") +
            "then graph weight, then newest created first (same date: the higher ticket number); each ticket's open prerequisites ('requires' links) come just before it and it waits for them.[/]");
        if (plan.Hold is not null) AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(plan.Hold)}[/]");
        foreach (var p in plan.Proposals)
            AnsiConsole.MarkupLine($"[green]next:[/] {p.Item.Id} in {Markup.Escape(p.Item.Repo)} [grey]({Markup.Escape(p.Reason)})[/]  → orchestrator dispatch {p.Item.Id}");
        if (plan.Groom.Count > 0)
            AnsiConsole.MarkupLine($"[grey]{plan.Groom.Count} open tickets are over {Ctx.Settings.GroomAfterDays} days old with nobody on them: `orchestrator queue --groom` lists them.[/]");
        foreach (var q in plan.TooBig)
            AnsiConsole.MarkupLine($"[yellow]too big:[/] {q.Id} is {Markup.Escape(q.Estimate!.ToString())}, more than the {Formatting.Tokens((long)(plan.RoomForRest ?? 0))} left before the reset{(plan.RoomForRest < plan.Pace?.RoomTokens ? " that isn't reserved" : "")}: split it, or it waits for the reset");
        foreach (var q in plan.Stale)
            AnsiConsole.MarkupLine($"[yellow]stale:[/] {q.Id} was dispatched {Formatting.Ago(q.Assignment!.StartedUtc, DateTime.UtcNow)} but nothing has happened in {Markup.Escape(q.Assignment.Directory)} since {Formatting.Ago(q.StaleSinceUtc, DateTime.UtcNow)}; it's back in the queue");
        foreach (var f in plan.Finished)
            AnsiConsole.MarkupLine($"[aqua]done:[/] {f.TicketId} is closed{(OldWorktree(f, snapshot) ? $"; its old worktree {Markup.Escape(f.Directory)} can go: orchestrator release {f.TicketId} --remove-worktree" : "")}");
        // Went dark mid-task (M.ORCH-T748): apart from an ordinary open ticket, at once rather than at the next session's start.
        var orphaned = WriteOrphans(Ctx.Store()).Where(r => r.Open).ToDictionary(r => r.TicketId, StringComparer.OrdinalIgnoreCase);

        var table = new Table().Border(TableBorder.Rounded).AddColumns("#", "Ticket", "Repo", "Type", "Pri", "Opened", "Summary", "");
        var i = 0;
        foreach (var q in (settings.Groom ? plan.Groom : plan.Queue).Take(settings.Top))
        {
            var note = orphaned.TryGetValue(q.Id, out var orphan) ? (orphan.State == OrphanRecord.NeedsYou ? "[red]orphaned: needs you[/]" : "[red]orphaned[/]")
                : q.BlockedBy.Count > 0 ? $"[grey]waits for {string.Join(", ", q.BlockedBy)}[/]"
                : q.Reserved > 0 && !q.IsAssigned ? $"[aqua]{Formatting.Tokens(q.Reserved)} reserved[/]"
                : q.TooBig ? "[yellow]too big for now[/]" : q.IsStale ? $"[yellow]stale since {Formatting.Ago(q.StaleSinceUtc, DateTime.UtcNow)}[/]"
                : q.IsAssigned ? $"[aqua]assigned {Formatting.Ago(q.Assignment!.StartedUtc, DateTime.UtcNow)}[/]"
                : plan.Proposals.Any(p => p.Item == q) ? "[green]next[/]"
                : q.RequiredBy.Count > 0 ? $"[grey]required by {string.Join(", ", q.RequiredBy)}[/]"
                : q.Milestone is { } ms ? $"[grey]milestone {ms.Id}[/]" : "";
            table.AddRow((++i).ToString(), Markup.Escape(q.Id), Markup.Escape(q.Repo), Markup.Escape(q.Ticket.Type), q.Priority == 0 ? "" : q.Priority.ToString("+#;-#"),
                Markup.Escape(q.Ticket.Date), Markup.Escape(Trim(q.Ticket.Summary, 60)), note);
        }
        AnsiConsole.Write(table);
        return 0;
    }

    private static string Trim(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";

    /// <summary>Whether a finished assignment has a worktree of its own to remove: only one made before M.ORCH-T1122.</summary>
    private static bool OldWorktree(Assignment a, Snapshot snapshot) =>
        snapshot.Repos.FirstOrDefault(r => r.Path.Length > 0 && r.Name.Equals(a.Repo, StringComparison.OrdinalIgnoreCase)) is { } repo && a.InOwnWorktree(repo.Path);

    /// <summary>Says each ticket that went dark mid-task and what became of it (M.ORCH-T748): waiting or given up on in red,
    /// redispatched in grey. Returns the records.</summary>
    internal static IReadOnlyList<OrphanRecord> WriteOrphans(JsonStore store)
    {
        var records = OrphanWatch.Load(store);
        foreach (var r in records.OrderByDescending(r => r.Open).ThenBy(r => r.TicketId, StringComparer.OrdinalIgnoreCase))
            AnsiConsole.MarkupLine(r.Open ? $"[red]orphaned:[/] {Markup.Escape(OrphanWatch.Describe(r, DateTime.UtcNow))}"
                : $"[grey]redispatched: {Markup.Escape(OrphanWatch.Describe(r, DateTime.UtcNow))}[/]");
        return records;
    }
}

internal sealed class DispatchCommand : Command<DispatchCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<TICKET>")]
        public string Ticket { get; init; } = "";

        [CommandOption("--provider <PROVIDER>")]
        public string? Provider { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var (_, store, _, plan) = Ctx.Load();
        var item = plan.Queue.FirstOrDefault(q => q.Id.Equals(settings.Ticket, StringComparison.OrdinalIgnoreCase));
        // An unapproved one gone stale is still in the queue, and waits for your yes like the rest (M.ORCH-T394).
        if (item is null or { IsAssigned: false, MayWork: false } && plan.AwaitingApproval.FirstOrDefault(q => q.Id.Equals(settings.Ticket, StringComparison.OrdinalIgnoreCase)) is { } waiting)
        {
            // Open, but only fixes are worked without your yes: say that, not that the ticket doesn't exist.
            AnsiConsole.MarkupLine($"[yellow]{waiting.Id} waits for your approval: tickets ticket approve {waiting.Id} (or approve it in Tickets Desktop)[/]");
            return 1;
        }
        if (item is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(settings.Ticket)} isn't an open ticket.[/]"); return 1; }
        if (item.IsAssigned) { AnsiConsole.MarkupLine($"[yellow]{item.Id} is already assigned; release it first.[/]"); return 1; }

        if (Ctx.Provider(settings.Provider ?? store.LoadSettings().DefaultProvider) is not { } provider) return 1;
        // In the repo's own checkout on main, whatever else runs there (M.ORCH-T1122): no worktree, no branch.
        var r = Ctx.Dispatcher(store, provider).Dispatch(item, provider);
        AnsiConsole.MarkupLine(r.Ok ? Markup.Escape(r.Message) : $"[red]{Markup.Escape(r.Message)}[/]");
        return r.Ok ? 0 : 1;
    }
}

internal sealed class ReleaseCommand : Command<ReleaseCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<TICKET>")]
        public string Ticket { get; init; } = "";

        [CommandOption("--remove-worktree")]
        [Description("Also remove its old worktree (one made before M.ORCH-T1122; nothing makes one now).")]
        public bool RemoveWorktree { get; init; }

        [CommandOption("--waiting-on-owner")]
        [Description("Also park it as waiting on the owner (label waiting-on-owner): allocate, next and the Stop hook skip it until the label is removed (tickets ticket label remove <ID> waiting-on-owner).")]
        public bool WaitingOnOwner { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var code = Release(settings);
        // Parked only once the release went through, so a failed one leaves no hidden park behind (M.ORCH-T1425).
        if (code != 0 || !settings.WaitingOnOwner) return code;
        {
            using var tdb = MindAttic.Tickets.Data.TicketsDb.OpenIfMigrated(OrchestratorOptions.Load(Ctx.Store()).WorkspaceRoot);
            var id = Ctx.Id(settings.Ticket);
            if (tdb is null || tdb.Ticket(id) is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(id)} isn't in the ticket database, so it can't be parked.[/]"); return 1; }
            tdb.AddLabels(id, [MindAttic.SideBar.Tickets.OpenTicketSource.WaitingOnOwnerLabel]);
            AnsiConsole.MarkupLine($"{Markup.Escape(id)} is parked as waiting on the owner; nothing hands it out until that label is removed.");
        }
        return 0;
    }

    private static int Release(Settings settings)
    {
        var store = Ctx.Store();
        var a = store.LoadAssignments().FirstOrDefault(x => x.TicketId.Equals(settings.Ticket, StringComparison.OrdinalIgnoreCase));
        // An orphaned ticket released is yours (M.ORCH-T748): the daemon no longer redispatches or holds it back. Forgotten
        // only once the release went through, or when there's no assignment to release (M.ORCH-T1968).
        bool ForgetOrphan()
        {
            var was = OrphanWatch.Forget(store, settings.Ticket);
            if (was) AnsiConsole.MarkupLine($"{Markup.Escape(settings.Ticket)} is no longer tracked as orphaned; its work is left as it is.");
            return was;
        }
        if (a is null)
        {
            if (ForgetOrphan()) return 0;
            AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(settings.Ticket)} isn't assigned.[/]");
            return 1;
        }
        var dispatcher = Ctx.Dispatcher(store);
        if (!settings.RemoveWorktree)
        {
            var root = OrchestratorOptions.Load(store).WorkspaceRoot;
            dispatcher.Release(a.TicketId, root);
            // The CLI giving back its own claim isn't handed it again right away (M.ORCH-T5582).
            if (Ctx.CallingCli() is { } cli)
                ReleasedTickets.Record(store, store.LoadSettings(), a, cli, new MindAttic.SideBar.Sessions.ContextCycler().LatestSessionOf(cli),
                    ReleasedTickets.ChangesOf(root, a.TicketId), DateTime.UtcNow);
            ForgetOrphan();
            AnsiConsole.MarkupLine($"{a.TicketId} is back in the queue.");
            return 0;
        }
        var repo = new MindAttic.Tickets.Workspace(OrchestratorOptions.Load().WorkspaceRoot).Find(a.Repo);
        if (repo is null) { AnsiConsole.MarkupLine($"[red]Repo {Markup.Escape(a.Repo)} not found.[/]"); return 1; }
        var r = dispatcher.RemoveWorktree(a, repo.Path);
        if (r.Ok) ForgetOrphan();
        AnsiConsole.MarkupLine(r.Ok ? Markup.Escape(r.Message) : $"[red]{Markup.Escape(r.Message)}[/]");
        return r.Ok ? 0 : 1;
    }
}

internal sealed class DaemonCommand : Command<DaemonCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--interval <SECONDS>")]
        [DefaultValue(15)]
        public int Interval { get; init; } = 15;

        [CommandOption("--here")]
        [Description("Run the daemon in this console, printing its log lines, instead of handing off to the installed MindAttic.Orchestrator.Daemon.exe.")]
        public bool Here { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (MindAttic.SideBar.Setup.Installer.OrchestratorDaemonRunning())
        {
            AnsiConsole.MarkupLine($"[yellow]Not starting: {Markup.Escape(MindAttic.SideBar.Setup.Installer.OrchestratorDaemonDefers)}.[/]");
            return 1;
        }
        // Handed off to the installed headless daemon exe when it is there (M.ORCH-T1943), so the one daemon always runs from the
        // same exe whoever started it; --here (or an install from before M.ORCH-T1942) runs it in this console as before.
        if (!settings.Here && new MindAttic.SideBar.Setup.Installer().InstalledDaemonExe is var exe && File.Exists(exe))
            return HandOff(exe);
        return RunHere(settings);
    }

    private static int HandOff(string exe)
    {
        if (MindAttic.SideBar.Setup.Installer.DaemonRunning())
        {
            AnsiConsole.MarkupLine("[yellow]A daemon is already running (the logon one, or another `orchestrator daemon`); this one won't start beside it.[/]");
            return 1;
        }
        try
        {
            // Through the daemon's owner, Scheduler's job (M.ORCH-T4999); a direct start is outside this CLI's job (M.ORCH-T1691).
            var did = new MindAttic.SideBar.Setup.Installer().EnsureDaemon(exe) ?? "the daemon is already running";
            AnsiConsole.MarkupLine($"{Markup.Escape(did)} ({Markup.Escape(exe)}). [grey]Log: {Markup.Escape(OrchestratorLog.DbPath)}; `orchestrator daemon --here` runs one in this console instead.[/]");
            return 0;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            AnsiConsole.MarkupLine($"[red]Couldn't start {Markup.Escape(exe)}: {Markup.Escape(ex.Message)}[/]");
            return 1;
        }
    }

    private static int RunHere(Settings settings)
    {
        // The daemon's own mutex, as the installed one takes (M.ORCH-T1000): a second daemon beside the logon one split the status
        // inbox with it, so about half of what writers sent went to one that acted on none of it.
        using var mutex = new Mutex(initiallyOwned: true, MindAttic.SideBar.Setup.Installer.DaemonMutex, out var first);
        if (!first)
        {
            AnsiConsole.MarkupLine("[yellow]A daemon is already running (the logon one, or another `orchestrator daemon`); this one won't start beside it.[/]");
            return 1;
        }
        try { return Run(settings); }
        finally { mutex.ReleaseMutex(); }
    }

    private static int Run(Settings settings)
    {
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onCtrlC = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += onCtrlC;
        AnsiConsole.MarkupLine($"[grey]Ctrl+C to stop. Log: {Markup.Escape(OrchestratorLog.DbPath)}[/]");
        try
        {
            new Daemon(Ctx.Store(), (level, line) =>
            {
                var color = level switch { Serilog.Events.LogEventLevel.Error => "red", Serilog.Events.LogEventLevel.Warning => "yellow", _ => "default" };
                AnsiConsole.MarkupLine($"[grey]{DateTime.Now:T}[/] [{color}]{Markup.Escape(line)}[/]");
            }).Run(TimeSpan.FromSeconds(Math.Max(5, settings.Interval)), stop.Token);
        }
        finally { Console.CancelKeyPress -= onCtrlC; } // a Ctrl+C during shutdown would cancel a disposed source
        return 0;
    }
}

internal sealed class SettingsCommand : Command<SettingsCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--max-sessions <N>")]
        public int? MaxSessions { get; init; }

        [CommandOption("--allocate <ON>")]
        [Description("false pauses every CLI where /allocate is on (their marks stay); true lets them go again.")]
        public bool? Allocate { get; init; }

        [CommandOption("--throttle-agents <ON>")]
        [Description("true: while the burn won't last until the reset, running Claude agents wait before each tool call (up to --max-delay seconds).")]
        public bool? ThrottleAgents { get; init; }

        [CommandOption("--main-tests <ON>")]
        [Description("false: the daemon starts no test run of its own (main-line suites, their bisect, the feature gate's); a run in flight finishes and finished runs are still reported. orchestrator branches test runs either way.")]
        public bool? MainTests { get; init; }

        [CommandOption("--max-delay <SECONDS>")]
        public int? MaxDelay { get; init; }

        [CommandOption("--max-subagents <N>")]
        [Description("The most subagents running at once across every CLI; under it the pace decides, live (0 holds every new one).")]
        public int? MaxSubagents { get; init; }

        [CommandOption("--heavy-processes <N>")]
        [Description("How many heavy processes (a game player, a Unity/Unreal/s&box build or editor, a long soak) may run on the machine at once: a heavy shell command takes a machine-wide lease first and is refused while that many are held (default 1; 0 turns the lease off). orchestrator clis shows who holds it.")]
        public int? HeavyProcesses { get; init; }

        [CommandOption("--pace-start-percent <PERCENT>")]
        [Description("A login's 5-hour or weekly use under which no pace guard is considered: no pace holds, no subagent allowance cap, no cool-off (default 90).")]
        public double? PaceGuardStartPercent { get; init; }

        [CommandOption("--wind-down-percent <PERCENT>")]
        [Description("The 5-hour use at which a login winds down: its CLIs finish what's in hand and start no new ticket, subagent or session until the reset (default 96; never past the login's own stop).")]
        public double? WindDownPercent { get; init; }

        [CommandOption("--drag-ceiling-percent <PERCENT>")]
        [Description("The projection ceiling: while a login's 5-hour window is on course past this percent at its reset, running agents wait between tool calls just long enough to land it here; under it they're never slowed (default 100; the 5-hour stop still refuses calls once reached).")]
        public double? DragCeilingPercent { get; init; }

        [CommandOption("--pace-target-percent <PERCENT>")]
        [Description("How much of the 5-hour or weekly limit pacing aims to use by the reset, for a login with no cutoff of its own (org limit --5h overrides it per member); the rest is margin for usage the orchestrator can't see (default 98). There was no flag for this before M.ORCH-T1754: an already-initialized settings store keeps whatever value it last persisted, so a source default change alone never reaches it.")]
        public int? PaceTargetPercent { get; init; }

        [CommandOption("--agent-abort <ON>")]
        [Description("true (default): when a login's live 5-hour trend stays past its pace line with new subagents already slowed for --agent-abort-after minutes, the orchestrator aborts just enough of that login's ticket subagents to bend it back under, releasing their claims and putting their tickets first in the queue; false leaves the cool-off to slow new starts only.")]
        public bool? AgentAbort { get; init; }

        [CommandOption("--agent-abort-after <MINUTES>")]
        [Description("How long the new-start cool-off gets to bend a login's trend back under before --agent-abort steps in, 0 to 60 (default 3).")]
        public int? AgentAbortAfterMinutes { get; init; }

        [CommandOption("--uihost-idle-exit <MINUTES>")]
        [Description("Minutes the Electron dashboard's UiHost keeps running with no window connected before it exits, 1 to 1440 (default 10).")]
        public int? UiHostIdleExitMinutes { get; init; }

        [CommandOption("--uihost-slice-coalesce <MS>")]
        [Description("Milliseconds UiHost gathers a burst of changes to one dashboard slice into one update, 0 to 1000 (default 33).")]
        public int? UiHostSliceCoalesceMs { get; init; }

        [CommandOption("--chathost-reconnect-min <MS>")]
        [Description("Milliseconds UiHost first waits before reaching ChatHost again after losing it, 50 to 60000 (default 500).")]
        public int? ChatHostReconnectMinMs { get; init; }

        [CommandOption("--chathost-reconnect-max <MS>")]
        [Description("The longest UiHost waits between tries to reach ChatHost, 100 to 300000 ms (default 10000).")]
        public int? ChatHostReconnectMaxMs { get; init; }

        [CommandOption("--chathost-list-poll <SECONDS>")]
        [Description("Seconds between UiHost's chat.list calls to ChatHost, 1 to 600 (default 5).")]
        public int? ChatHostListPollSeconds { get; init; }

        [CommandOption("--chathost-flow-report <MS>")]
        [Description("Milliseconds between ChatHost's flow.report calls to UiHost, 250 to 60000 (default 2000).")]
        public int? ChatHostFlowReportMs { get; init; }

        [CommandOption("--flow-stall-degraded <SECONDS>")]
        [Description("Seconds a Flow link may hold queued data with nothing sent before flow.health reads it degraded, 1 to 3600 (default 10).")]
        public int? FlowStallDegradedSeconds { get; init; }

        [CommandOption("--flow-stall-unhealthy <SECONDS>")]
        [Description("Seconds a Flow link may hold queued data with nothing sent before flow.health reads it unhealthy, 1 to 3600 (default 30).")]
        public int? FlowStallUnhealthySeconds { get; init; }

        [CommandOption("--flow-chat-silent-degraded <MINUTES>")]
        [Description("Minutes a chat turn may run with no event from Claude before flow.health reads it degraded, 1 to 1440 (default 5).")]
        public int? FlowChatSilentDegradedMinutes { get; init; }

        [CommandOption("--flow-chat-silent-unhealthy <MINUTES>")]
        [Description("Minutes a chat turn may run with no event from Claude before flow.health reads it unhealthy, 1 to 1440 (default 15).")]
        public int? FlowChatSilentUnhealthyMinutes { get; init; }

        [CommandOption("--flow-login-margin <PERCENT>")]
        [Description("Percentage points under a login's cutoff at which flow.health reads it degraded, 0 to 50 (default 5).")]
        public int? FlowLoginMarginPercent { get; init; }

        [CommandOption("--flow-host-restart <SECONDS>")]
        [Description("Seconds after a host starts during which flow.health reads it restarting, 0 to 3600 (default 60).")]
        public int? FlowHostRestartSeconds { get; init; }

        [CommandOption("--flow-notice-after <SECONDS>")]
        [Description("Seconds a Flow node, edge or login must stay unhealthy before the person gets a notice about it, 0 to 3600 (default 30).")]
        public int? FlowNoticeAfterSeconds { get; init; }

        [CommandOption("--chathost-restart <SECONDS>")]
        [Description("Seconds UiHost waits after starting ChatHost before it starts one again, 5 to 3600 (default 30); doubles while ChatHost keeps stopping soon after starting.")]
        public int? ChatHostRestartSeconds { get; init; }

        [CommandOption("--chathost-restart-max <SECONDS>")]
        [Description("Longest wait between ChatHost restarts, 30 to 86400 (default 300).")]
        public int? ChatHostRestartMaxSeconds { get; init; }

        [CommandOption("--timelapse <ON>")]
        [Description("true (default): while the dashboard is open, minimized included, it captures its own window every 15 minutes and stitches each 5-hour window's frames into a GIF at its reset; false captures nothing.")]
        public bool? Timelapse { get; init; }

        [CommandOption("--timelapse-fps <FPS>")]
        [Description("The timelapse GIF's frame rate: 2 (default) or 4 frames per second.")]
        public int? TimelapseFps { get; init; }

        [CommandOption("--provider <PROVIDER>")]
        public string? Provider { get; init; }

        [CommandOption("--spillover <PROVIDER>")]
        [Description("codex: while every Claude login is at its cutoff, the daemon starts the next tickets on Codex as long as Codex's own limits are under its cap, and on Claude again once a login has room; off (default): they wait for Claude.")]
        public string? Spillover { get; init; }

        [CommandOption("--pace-profile <PROFILE>")]
        [Description("linear (default): what's left of the target spread evenly to the reset; front-loaded: aim at target x elapsed^k (--pace-curve-k), faster early, and no new subagent or ticket past 85%. Applies at the next pace check, mid-window too.")]
        public string? PaceProfile { get; init; }

        [CommandOption("--pace-curve-k <K>")]
        [Description("The front-loaded curve's exponent, 0.1 to 1 (default 0.55; lower front-loads more, 1 is a straight line).")]
        public double? PaceCurveK { get; init; }

        [CommandOption("--quiet <WINDOWS>")]
        [Description("Local times /allocate pauses, comma-separated: \"22:00-07:00,12:00-13:00\"; \"none\" clears.")]
        public string? Quiet { get; init; }

        [CommandOption("--repo-cap <REPO=PERCENT>")]
        [Description("Most of the 5-hour limit one repo may spend per block, like Prose=40 (0 clears). Repeatable.")]
        public string[] RepoCap { get; init; } = [];

        [CommandOption("--repo-sessions <REPO=N>")]
        [Description("Sessions one repo may run at once, like Prose=3 (0 clears). Repeatable.")]
        public string[] RepoSessions { get; init; } = [];

        [CommandOption("--keep-going <ON>")]
        [Description("true (default): a CLI that typed /allocate and ends its turn while its repos have workable tickets is told to carry on; false lets it stop.")]
        public bool? KeepGoing { get; init; }

        [CommandOption("--new-clis-paced <ON>")]
        [Description("true: a new CLI starts with pacing on; false (default): it starts as if /pacing off was typed, and /pacing on turns it on. The stops at its login's cutoffs hold either way.")]
        public bool? NewClisPaced { get; init; }

        [CommandOption("--allocate-switch-repos <true|false>")]
        [Description("true (default): a CLI with /allocate on whose own repos have nothing approved left for it is handed another repo's approved tickets, one repo at a time and its own first; false keeps it to its own repos.")]
        public bool? AllocateSwitchRepos { get; init; }

        [CommandOption("--resume-after-reset <ON>")]
        [Description("true (default): once the window a CLI stopped for resets, a resume nudge is left for its hook to add at its next prompt (nothing is typed into its box); false only alerts you that it's waiting.")]
        public bool? ResumeAfterReset { get; init; }

        [CommandOption("--resume-after-reset-minutes <M>")]
        [Description("Minutes past its reset before the work of a CLI stopped at its 5-hour cutoff is resumed: its resume is queued and typed once it settles idle (0 to 1440, default 1; never less than the wake grace). The weekly cutoff isn't resumed past.")]
        public double? ResumeAfterResetMinutes { get; init; }

        [CommandOption("--orphan-redispatches <N>")]
        [Description("How many times a ticket whose CLI or tab exited mid-task (orphaned) is redispatched, handed back to its repo's /allocate CLI or started again in a new tab in its repo's checkout, before it's left for you as one that keeps dying (default 3; 0 only shows it as orphaned).")]
        public int? OrphanRedispatches { get; init; }

        [CommandOption("--orphan-quiet <MINUTES>")]
        [Description("Minutes a dispatch's CLI or tab must be gone, with nothing working its ticket, before it counts as orphaned (default 10).")]
        public int? OrphanQuiet { get; init; }

        [CommandOption("--tab-blink-tokens <N>")]
        [Description("The dashboard's person tabs: a busy login's green play arrow blinks once for every N tokens it spends, uncached (default 1000; 1 to 10000000).")]
        public int? TabBlinkTokens { get; init; }

        [CommandOption("--park-idle-cli-minutes <MINUTES>")]
        [Description("Minutes a CLI's turn must have been idle before the dashboard parks it: closes its claude process (~1.2 GB) and keeps its tab as a stub that resumes the conversation when shown. Only a CLI with /allocate off, no pending ScheduleWakeup, CronCreate or /loop, no pace hold, nothing running and not on a /goal, never the tab on screen (default 60; 0 never parks one; 0 to 10080).")]
        public int? ParkIdleCliMinutes { get; init; }

        [CommandOption("--unit-token-budget <N>")]
        [Description("The size of one task (one unit of work) in uncached tokens (default 80000; 20000 to 400000).")]
        public int? UnitTokenBudget { get; init; }

        [CommandOption("--first-load-wait <SECONDS>")]
        [Description("How long the dashboard's first load waits on the ticket database before it shows anyway, saying tickets are loading (default 20; 1 to 600).")]
        public int? FirstLoadWaitSeconds { get; init; }

        [CommandOption("--symbol-tab-labels <ON>")]
        [Description("The dashboard's tab trailing text: true (default), symbols, \"Σ: 15% | λ: 29%\"; false, words, \"wk: 15% | 5h: 29%\". Same figures either way.")]
        public bool? SymbolTabLabels { get; init; }

        [CommandOption("--tree-menu-layout <ON>")]
        [Description("The dashboard's login sidebar: true (default), a collapsible tree (each login expands to its own Usage " +
            "entry and open CLI/Launcher panes, body spans the whole right side); false, the old flat person-tab strip plus a " +
            "fixed CLI tab bar.")]
        public bool? TreeMenuLayout { get; init; }

        [CommandOption("--exclude-launcher-team-wall <ON>")]
        [Description("The Team Wall: false (default), the Launcher's own menu pane shows as a tile like any other CLI; true, it's left out.")]
        public bool? ExcludeLauncherFromTeamWall { get; init; }

        [CommandOption("--auto-login <ON>")]
        [Description("true (default): a Claude tab started without a login chosen (dashboard Auto, start without --account, Queue starts, accounts pick) goes on a signed-in per-CLI login no CLI runs on yet, most headroom first; false: no per-CLI login is picked. Either way, with no login of its own a start uses the API key while API billing is on, else it isn't started (never the global login).")]
        public bool? AutoLogin { get; init; }

        [CommandOption("--rebalance <ON>")]
        [Description("true (default): a CLI whose login crosses its 5-hour pace target or weekly stop line is moved by the daemon to a signed-in per-CLI login with no CLI and more headroom, at its next idle point, and you're toasted; false leaves every CLI on its login.")]
        public bool? Rebalance { get; init; }

        [CommandOption("--failover <ON>")]
        [Description("true (default): a CLI whose login runs out with no other login to rebalance it onto is moved onto the Vault's API key on its own (the billing mode unchanged), resuming its session, and moved back once its login resets; false leaves it waiting for the reset.")]
        public bool? Failover { get; init; }

        [CommandOption("--weekly-reserve <PERCENT>")]
        [Description("The share of each account's week kept back, 0 to 50 (default 10): every CLI on an account stops at 100 minus this of that account's week (90% by default), each login on its own.")]
        public int? WeeklyReserve { get; init; }

        [CommandOption("--weekly-target <PERCENT>")]
        [Description("The weekly target, 50 to 100 (default 90): 100 minus the weekly reserve, so this sets --weekly-reserve to 100 minus it. Every CLI on an account stops there, and weekly-aware pacing lands each login's week on it.")]
        public int? WeeklyTarget { get; init; }

        [CommandOption("--weekly-aware <ON>")]
        [Description("true: weekly-aware pacing, per login: from its take-in line (--weekly-line, 75% by default) of its week a 5-hour window is held only when the week, spent as it's being spent, would reach the weekly target (100 minus --weekly-reserve, 90% by default) before its reset, and then only as far as needed, so the week lands on the target as it resets; scarce room goes to higher-priority tickets first, a ticket its login can't fit goes to another signed-in login with room (else the fallback login), and the week stops at the target; false (default): only the 5-hour target paces.")]
        public bool? WeeklyAware { get; init; }

        [CommandOption("--weekly-line <PERCENT>")]
        [Description("Weekly-aware pacing's take-in line: from this percent of a login's week (default 75) its 5-hour windows are capped by the week. Below the weekly target.")]
        public int? WeeklyLine { get; init; }

        [CommandOption("--weekly-wind-down <POINTS>")]
        [Description("Weekly-aware pacing's wind-down margin, 0 to 20 (default 3): this many points under the weekly target, while there's no plan for the week, only what can finish starts.")]
        public int? WeeklyWindDown { get; init; }
        [CommandOption("--alert-to <CONTACT>")]
        [Description("Who an urgent owner alert (a login reaching its own cutoff) is texted to through Psst: a Psst contact or a US number, overriding Vault Global's alert recipient; \"global\" follows Global again (default; ryan when Global names nobody); \"none\" stops it.")]
        public string? AlertTo { get; init; }

        [CommandOption("--hand-minutes <N>")]
        [Description("Kept for older setups; it has no effect now: /allocate hands tickets to the typing CLI's own subagents, all in the repo's own checkout on main.")]
        public int? HandMinutes { get; init; }

        [CommandOption("--allocate-skip <REPOS>")]
        [Description("Repos /allocate never starts agents in, comma-separated: \"GTFO.EZ,Prose\"; \"none\" clears.")]
        public string? AllocateSkip { get; init; }

        [CommandOption("--exempt <COMMANDS>")]
        [Description("Slash commands whose turns skip every pace gate (no hold, no subagent wait, no stop), comma-separated: \"/deploy,/run\"; \"none\" clears, \"default\" restores /pacing,/deploy,/run,/allocate,/commit,/quicksave,/quickload.")]
        public string? Exempt { get; init; }

        [CommandOption("--github-intake <ON>")]
        [Description("true: hourly, file GitHub issues labelled 'orchestrator' and CI failures on main as tickets.")]
        public bool? GitHubIntake { get; init; }

        [CommandOption("--notify <URL>")]
        [Description("Where alerts go off the desktop (an ntfy.sh topic URL for phone pushes, or any webhook); \"none\" stops them.")]
        public string? Notify { get; init; }

        [CommandOption("--groom-days <N>")]
        public int? GroomDays { get; init; }

        [CommandOption("--stale-hours <N>")]
        [Description("Hours with no activity where a ticket was dispatched before it goes back in the queue (0 never).")]
        public int? StaleHours { get; init; }

        [CommandOption("--released-hold-hours <N>")]
        [Description("Hours a ticket a CLI claimed and released itself is held back from that CLI, unless the ticket changes first (0 to 8760, default 24; 0 hands it straight back).")]
        public int? ReleasedHoldHours { get; init; }

        [CommandOption("--disk-warn-gb <GB>")]
        [Description("Free GB on any drive the work writes to (system, worktree, workspace, Temp, Release) under which the daemon alerts, naming what fills %TEMP% (default 20; 0 turns it off).")]
        public double? DiskWarnGb { get; init; }

        [CommandOption("--disk-critical-gb <GB>")]
        [Description("Free GB under which that alert is urgent (default 5).")]
        public double? DiskCriticalGb { get; init; }

        [CommandOption("--disk-cleanup-gb <GB>")]
        [Description("Free GB on the temp drive under which agent-made temp (ended sessions' folders, stale scratch builds) is deleted, oldest first (default 30; 0 turns it off).")]
        public double? DiskCleanupGb { get; init; }

        [CommandOption("--disk-hold-gb <GB>")]
        [Description("The hard disk floor: free GB on any drive the work writes to (system, worktree, workspace, Temp, Release) under which no new work starts (tickets, CLIs, main-line tests, branch builds), once a self-cleanup has run and it's still under it; running work is never stopped (default 5; 0 turns it off).")]
        public double? DiskHoldGb { get; init; }

        [CommandOption("--disk-hold-resume-margin-gb <GB>")]
        [Description("GB a held drive must be clear of --disk-hold-gb before new work starts again, so it doesn't flap (default 2).")]
        public double? DiskHoldResumeMarginGb { get; init; }

        [CommandOption("--temp-retention-hours <H>")]
        [Description("Hours a %TEMP%\\claude session folder is kept whatever the free space: older, and quiet as long, it goes once its session isn't running; a running session loses only scratchpad entries that old and quiet (default 48; 0 turns it off).")]
        public double? TempRetentionHours { get; init; }

        [CommandOption("--temp-root <PATH>")]
        [Description("Where every temp file goes: the daemon, dashboard and each CLI host move TEMP and TMP here at start when they point elsewhere, and the machine probe warns when the user, machine or SYSTEM TEMP isn't under it (default Temp in the Temp folder chosen at setup, C:\\MindAttic\\Temp unless setup chose another; a folder that doesn't exist leaves TEMP alone).")]
        public string? TempRoot { get; init; }

        [CommandOption("--scratch-lease-hours <H>")]
        [Description("Hours a claimed ticket's own scratch dir (ORCH_SCRATCH) is leased for in the resource ledger; claiming it again renews it, and past it the ledger sweep may reclaim it once the ticket is no longer claimed (default 48; 0 means no expiry).")]
        public double? ScratchLeaseHours { get; init; }

        [CommandOption("--ledger-sweep-dry-run <ON>")]
        [Description("true (the default): the ledger sweep deletes nothing and only writes what it would delete, with bytes, to the disk-cleanup log. false lets the daemon delete. orchestrator disk-cleanup --ledger shows the plan; --ledger-run runs it once for real.")]
        public bool? LedgerSweepDryRun { get; init; }

        [CommandOption("--ledger-sweep-quiet-minutes <M>")]
        [Description("Minutes nothing may have been written in a ledger entry's folder before the sweep deletes it, even once its owner is gone or its ticket is delivered (default 30; 0: no wait).")]
        public double? LedgerSweepQuietMinutes { get; init; }

        [CommandOption("--ledger-sweep-leftover-hours <H>")]
        [Description("Hours a crash leftover in %TEMP% no ledger row covers (orchestrator-review-*.txt, mindattic-token-check-*) must be old and quiet before the sweep deletes it (default 24; 0 turns it off).")]
        public double? LedgerSweepLeftoverHours { get; init; }

        [CommandOption("--ledger-sweep-build-output-hours <H>")]
        [Description("Hours the bin and obj folders of a daemon worktree (main-tests, main-bisect, local-tests, merge-main, branch-*) must have gone unwritten, with no build or test running there, before the sweep deletes them (default 72; 0 turns it off).")]
        public double? LedgerSweepBuildOutputHours { get; init; }

        [CommandOption("--ledger-sweep-history-days <D>")]
        [Description("Days a released resource-ledger row whose folder is gone is kept as history before the sweep drops it (default 30; 0 keeps them).")]
        public double? LedgerSweepHistoryDays { get; init; }

        [CommandOption("--cli-windows <ON>")]
        [Description("true: each CLI this machine hosts shows in its own window and the dashboard brings it up; false (the default) keeps every CLI as a tab inside the dashboard. This machine only.")]
        public bool? CliWindows { get; init; }

        [CommandOption("--claude-exe <PATH>")]
        [Description("The claude.exe this machine runs: the file, or the folder holding it. \"\" (the default) finds it on PATH, then %USERPROFILE%\\.local\\bin, then %APPDATA%\\npm. This machine only.")]
        public string? ClaudeExe { get; init; }

        [CommandOption("--prompt-image-max-kb <KB>")]
        [Description("The largest image, in KB, a queued prompt may carry (default 5120, 1..51200). Shared across the mesh.")]
        public int? PromptImageMaxKB { get; init; }

        [CommandOption("--prompt-image-chip-timeout-ms <MS>")]
        [Description("How long, in ms, delivering a queued prompt waits for an image's [[Image #N]] chip after pasting its path (default 3000, 250..30000). Shared across the mesh.")]
        public int? PromptImageChipTimeoutMs { get; init; }

        [CommandOption("--prompt-image-replay <ON>")]
        [Description("true (the default): a queued image whose pasted path got no chip goes through the clipboard and Alt+V; false leaves the path in the prompt as text. Shared across the mesh.")]
        public bool? PromptImageReplay { get; init; }

        [CommandOption("--clone-timeout-seconds <SECONDS>")]
        [Description("Seconds opening a repo not on this machine yet may spend cloning it (default 600, 30..7200). Shared across the mesh.")]
        public int? CloneTimeoutSeconds { get; init; }

        [CommandOption("--memory-guard <ON>")]
        [Description("true (the default): when RAM runs low, hold new subagents, CLIs and test runs and let running work finish; lower still, shed the newest subagent, then refuse tool calls. false turns it off.")]
        public bool? MemoryGuard { get; init; }

        [CommandOption("--memory-start-percent <PERCENT>")]
        [Description("Physical RAM in use under which the memory guard does nothing: no holds, no subagent cap by free RAM; at it, the guard collects garbage and trims working sets first (default 98).")]
        public double? MemoryGuardStartPercent { get; init; }

        [CommandOption("--memory-reserve-percent <PERCENT>")]
        [Description("Percent of all RAM kept free for running work and the PC itself: while less is free, nothing new starts, however little --memory-start-percent says is in use (default 15; 0 turns it off).")]
        public double? MemoryReservePercent { get; init; }

        [CommandOption("--memory-reserve-resume-percent <POINTS>")]
        [Description("Points past --memory-reserve-percent that must be free before new work starts again (default 2).")]
        public double? MemoryReserveResumePercent { get; init; }

        [CommandOption("--memory-tight-gb <GB>")]
        [Description("Free RAM under which nothing new starts (default 4).")]
        public double? MemoryTightGb { get; init; }

        [CommandOption("--memory-critical-gb <GB>")]
        [Description("Free RAM under which the newest /allocate subagent is shed each minute (default 2).")]
        public double? MemoryCriticalGb { get; init; }

        [CommandOption("--memory-emergency-gb <GB>")]
        [Description("Free RAM under which every tool call is refused until memory recovers (default 1).")]
        public double? MemoryEmergencyGb { get; init; }

        [CommandOption("--memory-per-subagent-gb <GB>")]
        [Description("RAM one more subagent is assumed to take (default 1).")]
        public double? MemoryPerSubagentGb { get; init; }

        [CommandOption("--memory-tight-commit-percent <PERCENT>")]
        [Description("Commit charge percent at or past which nothing new starts, even with free RAM over --memory-tight-gb (default 80).")]
        public double? MemoryTightCommitPercent { get; init; }

        [CommandOption("--memory-critical-commit-percent <PERCENT>")]
        [Description("Commit charge percent at or past which the newest /allocate subagent is shed (default 88).")]
        public double? MemoryCriticalCommitPercent { get; init; }

        [CommandOption("--memory-emergency-commit-percent <PERCENT>")]
        [Description("Commit charge percent at or past which every tool call is refused until memory recovers (default 94).")]
        public double? MemoryEmergencyCommitPercent { get; init; }

        [CommandOption("--memory-resume-margin-gb <GB>")]
        [Description("How far clear of a level's free-GB line a reading must be before stepping back down from it (default 2).")]
        public double? MemoryResumeMarginGb { get; init; }

        [CommandOption("--memory-resume-margin-commit <POINTS>")]
        [Description("How far clear of a level's commit-percent line a reading must be before stepping back down from it (default 5).")]
        public double? MemoryResumeMarginCommit { get; init; }

        // Node admission's lines (M.ORCH-T3155), judged always, settable here (M.ORCH-T3158).
        [CommandOption("--admission-commit-tight-percent <PERCENT>")]
        [Description("Commit charge percent at or past which no new work starts, judged always, even below --memory-start-percent (default 95).")]
        public double? AdmissionCommitTightPercent { get; init; }

        [CommandOption("--admission-commit-critical-percent <PERCENT>")]
        [Description("Always-judged commit charge percent at or past which the newest /allocate subagent is shed each minute (default 97).")]
        public double? AdmissionCommitCriticalPercent { get; init; }

        [CommandOption("--admission-commit-emergency-percent <PERCENT>")]
        [Description("Always-judged commit charge percent at or past which every tool call is refused (default 99).")]
        public double? AdmissionCommitEmergencyPercent { get; init; }

        [CommandOption("--admission-handle-tight <COUNT>")]
        [Description("Kernel handles open on the whole machine at or past which no new work starts (default 2000000).")]
        public int? AdmissionHandleTightCount { get; init; }

        [CommandOption("--admission-handle-critical <COUNT>")]
        [Description("Machine-wide kernel handles at or past which the newest /allocate subagent is shed each minute (default 2500000).")]
        public int? AdmissionHandleCriticalCount { get; init; }

        [CommandOption("--admission-handle-emergency <COUNT>")]
        [Description("Machine-wide kernel handles at or past which every tool call is refused (default 3000000).")]
        public int? AdmissionHandleEmergencyCount { get; init; }

        [CommandOption("--admission-resume-margin-handles <COUNT>")]
        [Description("How far under a level's handle line a reading must be before stepping back down from it (default 100000).")]
        public int? AdmissionResumeMarginHandles { get; init; }

        [CommandOption("--admission-per-subagent-commit-gb <GB>")]
        [Description("Commit charge one more subagent is assumed to take, for how many more fit under the commit hold line (default 1.5).")]
        public double? AdmissionPerSubagentCommitGb { get; init; }

        [CommandOption("--admission-per-subagent-handles <COUNT>")]
        [Description("Kernel handles one more subagent is assumed to open, for how many more fit under the handle hold line (default 20000).")]
        public int? AdmissionPerSubagentHandles { get; init; }

        [CommandOption("--health-ram-degraded-gb <GB>")]
        [Description("Free RAM under which the health screen grades RAM degraded (default 4).")]
        public double? HealthRamDegradedGb { get; init; }

        [CommandOption("--health-ram-unhealthy-gb <GB>")]
        [Description("Free RAM under which the health screen grades RAM unhealthy (default 2).")]
        public double? HealthRamUnhealthyGb { get; init; }

        [CommandOption("--health-commit-degraded-percent <PERCENT>")]
        [Description("Commit charge percent at or past which the health screen grades commit degraded (default 80).")]
        public double? HealthCommitDegradedPercent { get; init; }

        [CommandOption("--health-commit-unhealthy-percent <PERCENT>")]
        [Description("Commit charge percent at or past which the health screen grades commit unhealthy (default 90).")]
        public double? HealthCommitUnhealthyPercent { get; init; }

        [CommandOption("--health-disk-degraded-gb <GB>")]
        [Description("Free space on a drive under which the health screen grades that disk degraded (default 20).")]
        public double? HealthDiskFreeDegradedGb { get; init; }

        [CommandOption("--health-disk-unhealthy-gb <GB>")]
        [Description("Free space on a drive under which the health screen grades that disk unhealthy (default 5).")]
        public double? HealthDiskFreeUnhealthyGb { get; init; }

        [CommandOption("--health-link-degraded-ms <MS>")]
        [Description("Round-trip milliseconds at or past which the health screen grades a link degraded (default 1000).")]
        public double? HealthLinkLatencyDegradedMs { get; init; }

        [CommandOption("--health-link-unhealthy-ms <MS>")]
        [Description("Round-trip milliseconds at or past which the health screen grades a link unhealthy (default 5000).")]
        public double? HealthLinkLatencyUnhealthyMs { get; init; }

        [CommandOption("--health-learn <BOOL>")]
        [Description("Learn the health lines from the probes' history, each within its bound (default true).")]
        public bool? HealthLearn { get; init; }

        [CommandOption("--health-learn-min-samples <N>")]
        [Description("The fewest readings of a check its lines are learned from (default 60).")]
        public int? HealthLearnMinSamples { get; init; }

        [CommandOption("--health-learn-margin-percent <PERCENT>")]
        [Description("How far past the normal reading (percent of it) a learned degraded line goes (default 5).")]
        public double? HealthLearnMarginPercent { get; init; }

        [CommandOption("--health-learn-percentile <PERCENT>")]
        [Description("Which reading of the history counts as normal: this percentile, worst first, 50 up to 100 (default 90).")]
        public double? HealthLearnPercentile { get; init; }

        [CommandOption("--health-learn-changes-kept <N>")]
        [Description("How many learned-line moves are kept to read back (default 200).")]
        public int? HealthLearnChangesKept { get; init; }

        [CommandOption("--health-tick-degraded-seconds <SECONDS>")]
        [Description("A daemon tick this long reads degraded (default 60).")]
        public double? HealthTickDegradedSeconds { get; init; }

        [CommandOption("--health-tick-unhealthy-seconds <SECONDS>")]
        [Description("A daemon tick this long reads unhealthy (default 180).")]
        public double? HealthTickUnhealthySeconds { get; init; }

        [CommandOption("--health-ram-learn-floor-gb <GB>")]
        [Description("The lowest free RAM a learned RAM line may go (default 1).")]
        public double? HealthRamLearnFloorGb { get; init; }

        [CommandOption("--health-commit-learn-ceiling-percent <PERCENT>")]
        [Description("The highest commit percent a learned commit line may go (default 97).")]
        public double? HealthCommitLearnCeilingPercent { get; init; }

        [CommandOption("--health-disk-learn-floor-gb <GB>")]
        [Description("The lowest free GB a learned disk line may go (default 2).")]
        public double? HealthDiskFreeLearnFloorGb { get; init; }

        [CommandOption("--health-link-learn-ceiling-ms <MS>")]
        [Description("The highest round-trip milliseconds a learned link line may go (default 15000).")]
        public double? HealthLinkLatencyLearnCeilingMs { get; init; }

        [CommandOption("--health-probe-machine-seconds <SECONDS>")]
        [Description("Seconds between the daemon's runs of orchestrator probe machine; 0 never runs it (default 30).")]
        public double? HealthProbeMachineSeconds { get; init; }

        [CommandOption("--health-probe-links-seconds <SECONDS>")]
        [Description("Seconds between the daemon's runs of orchestrator probe links; 0 never runs it (default 30).")]
        public double? HealthProbeLinksSeconds { get; init; }

        [CommandOption("--health-alerts <BOOL>")]
        [Description("Text the alert recipient through Psst when a health check turns unhealthy, and when it recovers (default true).")]
        public bool? HealthAlerts { get; init; }

        [CommandOption("--health-failure-threshold <N>")]
        [Description("Unhealthy results in a row before a health check alerts, 1 to 100 (default 2).")]
        public int? HealthFailureThreshold { get; init; }

        [CommandOption("--health-success-threshold <N>")]
        [Description("Results in a row back out of unhealthy before an alerted check alerts its recovery, 1 to 100 (default 1).")]
        public int? HealthSuccessThreshold { get; init; }

        [CommandOption("--foreman <MODE>")]
        [Description("What the Foreman, which keeps every open CLI busy, does: off (default), watch (decides and shows, types nothing) or on.")]
        public string? ForemanMode { get; init; }

        [CommandOption("--foreman-idle-limit-seconds <SECONDS>")]
        [Description("How long an open CLI may sit idle before the Foreman counts it as over the limit (10 to 3600, default 60).")]
        public int? ForemanIdleLimitSeconds { get; init; }

        [CommandOption("--foreman-act-after-seconds <SECONDS>")]
        [Description("How long a CLI has been idle when the Foreman acts on it (1 to 3600, default 40).")]
        public int? ForemanActAfterSeconds { get; init; }

        [CommandOption("--foreman-tick-seconds <SECONDS>")]
        [Description("How often the Foreman looks at every open CLI (1 to 300, default 5).")]
        public int? ForemanTickSeconds { get; init; }

        [CommandOption("--foreman-starts-per-minute <N>")]
        [Description("The most CLIs the Foreman sets to work in one minute (1 to 60, default 2).")]
        public int? ForemanStartsPerMinute { get; init; }

        [CommandOption("--foreman-cooldown-seconds <SECONDS>")]
        [Description("The least time between two of the Foreman's prompts to one CLI (1 to 86400, default 120).")]
        public int? ForemanCooldownSeconds { get; init; }

        [CommandOption("--foreman-backoff-seconds <SECONDS>")]
        [Description("How long a CLI is left alone after a Foreman prompt that led to no claim; it doubles each time (1 to 86400, default 600).")]
        public int? ForemanBackoffSeconds { get; init; }

        [CommandOption("--foreman-backoff-max-seconds <SECONDS>")]
        [Description("The longest the back-off grows to (1 to 604800, default 3600).")]
        public int? ForemanBackoffMaxSeconds { get; init; }

        [CommandOption("--foreman-typing-quiet-seconds <SECONDS>")]
        [Description("How long after the owner's last key in a CLI the Foreman leaves it alone (0 to 86400, default 120).")]
        public int? ForemanTypingQuietSeconds { get; init; }

        [CommandOption("--foreman-wake-wait-seconds <SECONDS>")]
        [Description("A CLI whose own scheduled wake is due within this isn't idle (0 to 86400, default 300).")]
        public int? ForemanWakeWaitSeconds { get; init; }

        [CommandOption("--foreman-park-after-minutes <MINUTES>")]
        [Description("With the Foreman on, a CLI idle this long with no approved work in its repos is closed, its sidebar row kept to resume it (0 to 10080, default 0: never).")]
        public int? ForemanParkAfterMinutes { get; init; }

        [CommandOption("--foreman-review-hours <HOURS>")]
        [Description("How often the Foreman reviews the stories of each repo with an open CLI (1 to 720, default 6).")]
        public int? ForemanReviewHours { get; init; }

        [CommandOption("--foreman-review-min-minutes <MINUTES>")]
        [Description("The least time between two reviews of one repo, which a repo out of approved work is held to too (1 to 10080, default 30).")]
        public int? ForemanReviewMinMinutes { get; init; }

        [CommandOption("--foreman-review-timeout-seconds <SECONDS>")]
        [Description("How long one review may run before it is stopped (150 to 3600, default 600).")]
        public int? ForemanReviewTimeoutSeconds { get; init; }

        [CommandOption("--foreman-judge-hours <HOURS>")]
        [Description("How often a review also asks a small model about a repo's doubtful tickets (1 to 8760, default 24).")]
        public int? ForemanJudgeHours { get; init; }

        [CommandOption("--foreman-close-max <N>")]
        [Description("The most tickets one review closes (0 to 1000, default 10).")]
        public int? ForemanCloseMax { get; init; }

        [CommandOption("--foreman-judge-max <N>")]
        [Description("The most tickets one review asks the model about (1 to 500, default 40).")]
        public int? ForemanJudgeMax { get; init; }

        [CommandOption("--foreman-done-quiet-hours <HOURS>")]
        [Description("How long no new commit may have named a ticket before its commits count as finished work (0 to 8760, default 24).")]
        public int? ForemanDoneQuietHours { get; init; }

        [CommandOption("--foreman-stale-days <DAYS>")]
        [Description("How long nothing has happened to a ticket when it becomes worth a judgement (1 to 3650, default 30).")]
        public int? ForemanStaleDays { get; init; }

        [CommandOption("--foreman-judge-model <MODEL>")]
        [Description("The model a Foreman's review asks about the doubtful tickets; \"\" is the provider's smallest (default).")]
        public string? ForemanJudgeModel { get; init; }

        [CommandOption("--model <REPO_OR_TICKET=MODEL>")]
        [Description("The model /allocate starts a repo's (or one ticket's) subagents on, overriding the pick: Prose=opus, M.ORCH-T12=sonnet, GTFO.*=sonnet; =auto clears. A ticket's wins over its repo's. Repeatable.")]
        public string[] Model { get; init; } = [];

        [CommandOption("--review-lines <N>")]
        [Description("Lines changed past which a Sonnet ticket's diff gets one Opus review before it lands (default 300; 0 reviews every one, -1 none for size).")]
        public int? ReviewLines { get; init; }

        [CommandOption("--cross-review <true|false>")]
        [Description("Whether the vendor that didn't write a ticket's commits (Codex for Claude's, Claude for Codex's) reviews them when it closes, filing its findings under it as proposed fixes (default false).")]
        public bool? CrossReview { get; init; }

        [CommandOption("--risky-files <GLOBS>")]
        [Description("Files whose change by a Sonnet ticket always gets that review, comma-separated wildcards: \"*AgentGate*.cs,*/Budget/Pacer.cs\"; \"default\" restores the gates, pacing and git landing; \"none\" clears.")]
        public string? RiskyFiles { get; init; }
    }

    /// <summary>Why a retired option is refused (M.ORCH-T706): the owner's usage rules are hard-coded, so these can't be set.</summary>
    internal static string? LockedRule(Settings settings) =>
        settings.WeeklyAware is not null ? "--weekly-aware is locked off: no weekly-aware pacing, ever (the owner's rule, M.ORCH-T706)."
        : settings.Failover is not null ? "--failover is locked off: API billing is for emergencies and only the owner switches it on (M.ORCH-T706)."
        : settings.PaceProfile is not null || settings.PaceCurveK is not null ? "Pace profiles are gone: hard cutoffs only, no front-loaded or throttled curve (M.ORCH-T706)."
        // The weekly and 5-hour cutoffs are per user, and org limit is the only way to change one (M.ORCH-T707): rejected
        // here, before anything is staged, so these can never half-apply or swallow other options given alongside them.
        : settings.WeeklyTarget is not null || settings.WeeklyReserve is not null || settings.WeeklyLine is not null || settings.WeeklyWindDown is not null
            ? "The weekly line is each member's own cutoff now (90% of the week, 98% of the 5-hour window by default): orchestrator org limit <who> --weekly <pct> --5h <pct>."
        : null;

    /// <summary><paramref name="s"/> with every node-admission flag that was given (M.ORCH-T3158); the same instance when none was.</summary>
    internal static OrchestratorSettings WithAdmission(OrchestratorSettings s, Settings f) =>
        f.AdmissionCommitTightPercent is null && f.AdmissionCommitCriticalPercent is null && f.AdmissionCommitEmergencyPercent is null
        && f.AdmissionHandleTightCount is null && f.AdmissionHandleCriticalCount is null && f.AdmissionHandleEmergencyCount is null
        && f.AdmissionResumeMarginHandles is null && f.AdmissionPerSubagentCommitGb is null && f.AdmissionPerSubagentHandles is null
            ? s
            : s with
            {
                AdmissionCommitTightPercent = f.AdmissionCommitTightPercent ?? s.AdmissionCommitTightPercent,
                AdmissionCommitCriticalPercent = f.AdmissionCommitCriticalPercent ?? s.AdmissionCommitCriticalPercent,
                AdmissionCommitEmergencyPercent = f.AdmissionCommitEmergencyPercent ?? s.AdmissionCommitEmergencyPercent,
                AdmissionHandleTightCount = f.AdmissionHandleTightCount ?? s.AdmissionHandleTightCount,
                AdmissionHandleCriticalCount = f.AdmissionHandleCriticalCount ?? s.AdmissionHandleCriticalCount,
                AdmissionHandleEmergencyCount = f.AdmissionHandleEmergencyCount ?? s.AdmissionHandleEmergencyCount,
                AdmissionResumeMarginHandles = f.AdmissionResumeMarginHandles ?? s.AdmissionResumeMarginHandles,
                AdmissionPerSubagentCommitGb = f.AdmissionPerSubagentCommitGb ?? s.AdmissionPerSubagentCommitGb,
                AdmissionPerSubagentHandles = f.AdmissionPerSubagentHandles ?? s.AdmissionPerSubagentHandles,
            };

    /// <summary>Why node admission's numbers can't stand (M.ORCH-T3158), else null: the commit lines go
    /// 0 &lt; tight &lt;= critical &lt;= emergency &lt;= 100, the handle lines the same way from 10,000, the margin isn't
    /// negative, and a subagent's commit and handle cost are more than 0. The same ranges as the Settings modal's rows.</summary>
    internal static string? AdmissionError(OrchestratorSettings s)
    {
        if (!(s.AdmissionCommitTightPercent > 0 && s.AdmissionCommitTightPercent <= s.AdmissionCommitCriticalPercent
            && s.AdmissionCommitCriticalPercent <= s.AdmissionCommitEmergencyPercent && s.AdmissionCommitEmergencyPercent <= 100))
            return "The admission commit lines go 0 < --admission-commit-tight-percent <= --admission-commit-critical-percent <= --admission-commit-emergency-percent <= 100.";
        if (!(s.AdmissionHandleTightCount >= 10_000 && s.AdmissionHandleTightCount <= s.AdmissionHandleCriticalCount
            && s.AdmissionHandleCriticalCount <= s.AdmissionHandleEmergencyCount && s.AdmissionHandleEmergencyCount <= 100_000_000))
            return "The admission handle lines go 10000 <= --admission-handle-tight <= --admission-handle-critical <= --admission-handle-emergency <= 100000000.";
        if (!(s.AdmissionResumeMarginHandles >= 0 && s.AdmissionResumeMarginHandles <= 100_000_000))
            return "--admission-resume-margin-handles is 0 to 100000000.";
        if (!(s.AdmissionPerSubagentCommitGb >= 0.1 && s.AdmissionPerSubagentCommitGb <= 64))
            return "--admission-per-subagent-commit-gb is 0.1 to 64.";
        if (!(s.AdmissionPerSubagentHandles >= 100 && s.AdmissionPerSubagentHandles <= 10_000_000))
            return "--admission-per-subagent-handles is 100 to 10000000.";
        return null;
    }

    /// <summary>The memory guard's node-admission status line (M.ORCH-T3158): the always-judged commit and handle lines,
    /// their resume margin, and what one more subagent is assumed to cost.</summary>
    internal static string AdmissionStatus(OrchestratorSettings s) =>
        $"node admission (always): new work holds past {s.AdmissionCommitTightPercent:0.#}% commit or {s.AdmissionHandleTightCount:N0} handles, " +
        $"the newest subagent is shed past {s.AdmissionCommitCriticalPercent:0.#}% or {s.AdmissionHandleCriticalCount:N0}, " +
        $"tool calls are refused past {s.AdmissionCommitEmergencyPercent:0.#}% or {s.AdmissionHandleEmergencyCount:N0}; " +
        $"{s.AdmissionPerSubagentCommitGb:0.#} GB commit and {s.AdmissionPerSubagentHandles:N0} handles assumed per subagent; " +
        $"resumes {s.AdmissionResumeMarginHandles:N0} handles clear";

    /// <summary>Whether <paramref name="flags"/> sets any Foreman setting (M.ORCH-T5547).</summary>
    internal static bool SetsForeman(Settings flags) => ForemanFlags(flags).Any(f => f.Value is not null);

    private static IEnumerable<(string Name, string? Value)> ForemanFlags(Settings flags) =>
        [(nameof(Settings.ForemanMode), flags.ForemanMode),
            (nameof(Settings.ForemanIdleLimitSeconds), flags.ForemanIdleLimitSeconds?.ToString(CultureInfo.InvariantCulture)),
            (nameof(Settings.ForemanActAfterSeconds), flags.ForemanActAfterSeconds?.ToString(CultureInfo.InvariantCulture)),
            (nameof(Settings.ForemanTickSeconds), flags.ForemanTickSeconds?.ToString(CultureInfo.InvariantCulture)),
            (nameof(Settings.ForemanStartsPerMinute), flags.ForemanStartsPerMinute?.ToString(CultureInfo.InvariantCulture)),
            (nameof(Settings.ForemanCooldownSeconds), flags.ForemanCooldownSeconds?.ToString(CultureInfo.InvariantCulture)),
            (nameof(Settings.ForemanBackoffSeconds), flags.ForemanBackoffSeconds?.ToString(CultureInfo.InvariantCulture)),
            (nameof(Settings.ForemanBackoffMaxSeconds), flags.ForemanBackoffMaxSeconds?.ToString(CultureInfo.InvariantCulture)),
            (nameof(Settings.ForemanTypingQuietSeconds), flags.ForemanTypingQuietSeconds?.ToString(CultureInfo.InvariantCulture)),
            (nameof(Settings.ForemanWakeWaitSeconds), flags.ForemanWakeWaitSeconds?.ToString(CultureInfo.InvariantCulture)),
            (nameof(Settings.ForemanReviewHours), flags.ForemanReviewHours?.ToString(CultureInfo.InvariantCulture)),
            (nameof(Settings.ForemanReviewMinMinutes), flags.ForemanReviewMinMinutes?.ToString(CultureInfo.InvariantCulture)),
            (nameof(Settings.ForemanReviewTimeoutSeconds), flags.ForemanReviewTimeoutSeconds?.ToString(CultureInfo.InvariantCulture)),
            (nameof(Settings.ForemanJudgeHours), flags.ForemanJudgeHours?.ToString(CultureInfo.InvariantCulture)),
            (nameof(Settings.ForemanCloseMax), flags.ForemanCloseMax?.ToString(CultureInfo.InvariantCulture)),
            (nameof(Settings.ForemanJudgeMax), flags.ForemanJudgeMax?.ToString(CultureInfo.InvariantCulture)),
            (nameof(Settings.ForemanDoneQuietHours), flags.ForemanDoneQuietHours?.ToString(CultureInfo.InvariantCulture)),
            (nameof(Settings.ForemanStaleDays), flags.ForemanStaleDays?.ToString(CultureInfo.InvariantCulture)),
            (nameof(Settings.ForemanJudgeModel), flags.ForemanJudgeModel),
            (nameof(Settings.ForemanParkAfterMinutes), flags.ForemanParkAfterMinutes?.ToString(CultureInfo.InvariantCulture))];

    /// <summary>What's wrong with the Foreman flags given, by the settings' own ranges and choices; null when nothing is.</summary>
    internal static string? ForemanError(Settings flags) => ForemanFlags(flags)
        .Where(f => f.Value is not null)
        .SelectMany(f => SettingChange.Check(new SetSettingCommand(f.Name, f.Value!.ToLowerInvariant())))
        .FirstOrDefault();

    internal static OrchestratorSettings WithForeman(OrchestratorSettings s, Settings flags) => !SetsForeman(flags) ? s : s with
        {
            ForemanMode = ForemanModes.Normalize(flags.ForemanMode) ?? s.ForemanMode,
            ForemanIdleLimitSeconds = flags.ForemanIdleLimitSeconds ?? s.ForemanIdleLimitSeconds,
            ForemanActAfterSeconds = flags.ForemanActAfterSeconds ?? s.ForemanActAfterSeconds,
            ForemanTickSeconds = flags.ForemanTickSeconds ?? s.ForemanTickSeconds,
            ForemanStartsPerMinute = flags.ForemanStartsPerMinute ?? s.ForemanStartsPerMinute,
            ForemanCooldownSeconds = flags.ForemanCooldownSeconds ?? s.ForemanCooldownSeconds,
            ForemanBackoffSeconds = flags.ForemanBackoffSeconds ?? s.ForemanBackoffSeconds,
            ForemanBackoffMaxSeconds = flags.ForemanBackoffMaxSeconds ?? s.ForemanBackoffMaxSeconds,
            ForemanTypingQuietSeconds = flags.ForemanTypingQuietSeconds ?? s.ForemanTypingQuietSeconds,
            ForemanWakeWaitSeconds = flags.ForemanWakeWaitSeconds ?? s.ForemanWakeWaitSeconds,
            ForemanReviewHours = flags.ForemanReviewHours ?? s.ForemanReviewHours,
            ForemanReviewMinMinutes = flags.ForemanReviewMinMinutes ?? s.ForemanReviewMinMinutes,
            ForemanReviewTimeoutSeconds = flags.ForemanReviewTimeoutSeconds ?? s.ForemanReviewTimeoutSeconds,
            ForemanJudgeHours = flags.ForemanJudgeHours ?? s.ForemanJudgeHours,
            ForemanCloseMax = flags.ForemanCloseMax ?? s.ForemanCloseMax,
            ForemanJudgeMax = flags.ForemanJudgeMax ?? s.ForemanJudgeMax,
            ForemanDoneQuietHours = flags.ForemanDoneQuietHours ?? s.ForemanDoneQuietHours,
            ForemanStaleDays = flags.ForemanStaleDays ?? s.ForemanStaleDays,
            ForemanJudgeModel = flags.ForemanJudgeModel?.Trim() ?? s.ForemanJudgeModel,
            ForemanParkAfterMinutes = flags.ForemanParkAfterMinutes ?? s.ForemanParkAfterMinutes,
        };

    internal static string ForemanStatus(OrchestratorSettings s) =>
        $"foreman {s.ForemanMode} (--foreman off|watch|on) · idle limit {s.ForemanIdleLimitSeconds} s, acts after {s.ForemanActAfterSeconds} s, looks every {s.ForemanTickSeconds} s · " +
        $"{s.ForemanStartsPerMinute} starts a minute · {s.ForemanCooldownSeconds} s between prompts to one CLI · back-off {s.ForemanBackoffSeconds} s to {s.ForemanBackoffMaxSeconds} s · " +
        $"quiet {s.ForemanTypingQuietSeconds} s after typing · a CLI waking itself within {s.ForemanWakeWaitSeconds} s isn't idle · " +
        $"reviews each open repo every {s.ForemanReviewHours} h (at most every {s.ForemanReviewMinMinutes} min, {s.ForemanReviewTimeoutSeconds} s each), closing up to {s.ForemanCloseMax}; judges up to {s.ForemanJudgeMax} every {s.ForemanJudgeHours} h" +
        $"{(s.ForemanJudgeModel.Length > 0 ? $" with {s.ForemanJudgeModel}" : "")}; done after {s.ForemanDoneQuietHours} quiet h, stale after {s.ForemanStaleDays} days · " +
        (s.ForemanParkAfterMinutes > 0 ? $"when on, parks a CLI idle {s.ForemanParkAfterMinutes} min with no approved work" : "never parks a CLI (--foreman-park-after-minutes 0)");

    public override int Execute(CommandContext context, Settings settings)
    {
        if (settings.StaleHours is < 0) { AnsiConsole.MarkupLine("[red]--stale-hours can't be negative.[/]"); return 1; }
        if (settings.MaxSessions is < 1) { AnsiConsole.MarkupLine("[red]--max-sessions is at least 1.[/]"); return 1; }
        if (settings.GroomDays is < 1) { AnsiConsole.MarkupLine("[red]--groom-days is at least 1.[/]"); return 1; }
        string? provider = null;
        if (settings.Provider is { } typed &&
            (provider = MindAttic.SideBar.Sessions.SessionControl.Providers.FirstOrDefault(p => p.Equals(typed, StringComparison.OrdinalIgnoreCase))) is null)
        {
            AnsiConsole.MarkupLine($"[red]No provider \"{Markup.Escape(typed)}\"; use one of {Markup.Escape(string.Join(", ", MindAttic.SideBar.Sessions.SessionControl.Providers))}.[/]");
            return 1;
        }
        if (settings.Spillover is { } spill && ProviderChoice.Normalize(spill) is null)
        {
            AnsiConsole.MarkupLine($"[red]--spillover is one of {Markup.Escape(string.Join(", ", ProviderChoice.Names).ToLowerInvariant())}.[/]");
            return 1;
        }
        if (LockedRule(settings) is { } locked) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(locked)}[/]"); return 1; }
        var store = Ctx.Store();
        // Shown as defaults when settings.json can't be read, but never saved over it (that would wipe everything in it).
        var readable = store.TryLoad<OrchestratorSettings>("settings", out var s);
        s = s with
        {
            MaxConcurrentSessions = settings.MaxSessions ?? s.MaxConcurrentSessions,
            Allocate = settings.Allocate ?? s.Allocate,
            DefaultProvider = provider ?? s.DefaultProvider,
            ProviderSpillover = ProviderChoice.Normalize(settings.Spillover) ?? s.ProviderSpillover,
            StaleAfterHours = settings.StaleHours ?? s.StaleAfterHours,
            GroomAfterDays = settings.GroomDays ?? s.GroomAfterDays,
        };
        if (settings.MaxDelay is < 0 or > MindAttic.SideBar.Setup.AgentGate.MaxHoldSeconds) { AnsiConsole.MarkupLine($"[red]--max-delay is 0 to {MindAttic.SideBar.Setup.AgentGate.MaxHoldSeconds}.[/]"); return 1; }
        s = s with
        {
            ThrottleAgents = settings.ThrottleAgents ?? s.ThrottleAgents,
            MainTestsEnabled = settings.MainTests ?? s.MainTestsEnabled,
            MaxAgentDelaySeconds = settings.MaxDelay ?? s.MaxAgentDelaySeconds,
            MaxSubagents = settings.MaxSubagents ?? s.MaxSubagents,
        };
        if (settings.MaxSubagents is < 0) { AnsiConsole.MarkupLine("[red]--max-subagents can't be negative.[/]"); return 1; }
        if (settings.HeavyProcesses is { } heavy)
        {
            if (heavy is < 0 or > 64) { AnsiConsole.MarkupLine("[red]--heavy-processes is 0 to 64.[/]"); return 1; }
            s = s with { HeavyProcessLimit = heavy };
        }
        if (settings.DiskWarnGb is { } dw && !(dw >= 0) || settings.DiskCriticalGb is { } dc && !(dc >= 0)) { AnsiConsole.MarkupLine("[red]--disk-warn-gb and --disk-critical-gb can't be negative.[/]"); return 1; }
        if (settings.DiskWarnGb is not null || settings.DiskCriticalGb is not null)
        {
            s = s with { DiskWarnGb = settings.DiskWarnGb ?? s.DiskWarnGb, DiskCriticalGb = settings.DiskCriticalGb ?? s.DiskCriticalGb };
            if (s.DiskWarnGb > 0 && s.DiskCriticalGb > s.DiskWarnGb) { AnsiConsole.MarkupLine("[red]--disk-critical-gb is at most --disk-warn-gb.[/]"); return 1; }
        }
        if (settings.DiskCleanupGb is { } cg)
        {
            if (!(cg >= 0)) { AnsiConsole.MarkupLine("[red]--disk-cleanup-gb can't be negative.[/]"); return 1; }
            s = s with { DiskCleanupGb = cg };
        }
        if (settings.DiskHoldGb is not null || settings.DiskHoldResumeMarginGb is not null)
        {
            s = s with { DiskHoldGb = settings.DiskHoldGb ?? s.DiskHoldGb, DiskHoldResumeMarginGb = settings.DiskHoldResumeMarginGb ?? s.DiskHoldResumeMarginGb };
            if (!(s.DiskHoldGb >= 0 && s.DiskHoldResumeMarginGb >= 0)) { AnsiConsole.MarkupLine("[red]--disk-hold-gb and --disk-hold-resume-margin-gb can't be negative.[/]"); return 1; }
        }
        if (settings.TempRetentionHours is { } rh)
        {
            if (!(rh >= 0 && rh <= 8760)) { AnsiConsole.MarkupLine("[red]--temp-retention-hours is 0 to 8760.[/]"); return 1; }
            s = s with { TempRetentionHours = rh };
        }
        if (settings.TempRoot is { } tr)
        {
            if (!Path.IsPathFullyQualified(tr.Trim())) { AnsiConsole.MarkupLine("[red]--temp-root is a full path, like C:\\MindAttic\\Temp.[/]"); return 1; }
            s = s with { TempRoot = tr.Trim() };
        }
        if (settings.ClaudeExe is { } ce)
        {
            var exe = ce.Trim().Trim('"');
            if (exe.Length > 0 && !Path.IsPathFullyQualified(Environment.ExpandEnvironmentVariables(exe)))
            { AnsiConsole.MarkupLine("[red]--claude-exe is a full path, like %USERPROFILE%\\.local\\bin\\claude.exe, or \"\" to search.[/]"); return 1; }
            s = s with { ClaudeExe = exe };
        }
        var memoryChanged = settings.MemoryGuard is not null || settings.MemoryTightGb is not null || settings.MemoryCriticalGb is not null
            || settings.MemoryEmergencyGb is not null || settings.MemoryPerSubagentGb is not null
            || settings.MemoryTightCommitPercent is not null || settings.MemoryCriticalCommitPercent is not null || settings.MemoryEmergencyCommitPercent is not null
            || settings.MemoryResumeMarginGb is not null || settings.MemoryResumeMarginCommit is not null
            || settings.MemoryGuardStartPercent is not null || settings.MemoryReservePercent is not null || settings.MemoryReserveResumePercent is not null;
        if (memoryChanged)
        {
            s = s with
            {
                MemoryGuard = settings.MemoryGuard ?? s.MemoryGuard,
                MemoryTightGb = settings.MemoryTightGb ?? s.MemoryTightGb,
                MemoryCriticalGb = settings.MemoryCriticalGb ?? s.MemoryCriticalGb,
                MemoryEmergencyGb = settings.MemoryEmergencyGb ?? s.MemoryEmergencyGb,
                MemoryPerSubagentGb = settings.MemoryPerSubagentGb ?? s.MemoryPerSubagentGb,
                MemoryTightCommitPercent = settings.MemoryTightCommitPercent ?? s.MemoryTightCommitPercent,
                MemoryCriticalCommitPercent = settings.MemoryCriticalCommitPercent ?? s.MemoryCriticalCommitPercent,
                MemoryEmergencyCommitPercent = settings.MemoryEmergencyCommitPercent ?? s.MemoryEmergencyCommitPercent,
                MemoryResumeMarginGb = settings.MemoryResumeMarginGb ?? s.MemoryResumeMarginGb,
                MemoryResumeMarginCommit = settings.MemoryResumeMarginCommit ?? s.MemoryResumeMarginCommit,
                MemoryGuardStartPercent = settings.MemoryGuardStartPercent ?? s.MemoryGuardStartPercent,
                MemoryReservePercent = settings.MemoryReservePercent ?? s.MemoryReservePercent,
                MemoryReserveResumePercent = settings.MemoryReserveResumePercent ?? s.MemoryReserveResumePercent,
            };
            if (!(s.MemoryReservePercent >= 0 && s.MemoryReservePercent <= 90 && s.MemoryReserveResumePercent >= 0 && s.MemoryReserveResumePercent <= 50))
            { AnsiConsole.MarkupLine("[red]--memory-reserve-percent is 0 to 90 and --memory-reserve-resume-percent 0 to 50.[/]"); return 1; }
            if (!(s.MemoryGuardStartPercent >= 0 && s.MemoryGuardStartPercent <= 100))
            { AnsiConsole.MarkupLine("[red]--memory-start-percent is 0 to 100.[/]"); return 1; }
            if (!(s.MemoryEmergencyGb > 0 && s.MemoryEmergencyGb <= s.MemoryCriticalGb && s.MemoryCriticalGb <= s.MemoryTightGb))
            { AnsiConsole.MarkupLine("[red]The memory lines go 0 < --memory-emergency-gb <= --memory-critical-gb <= --memory-tight-gb.[/]"); return 1; }
            if (!(s.MemoryPerSubagentGb > 0)) { AnsiConsole.MarkupLine("[red]--memory-per-subagent-gb is more than 0.[/]"); return 1; }
            if (!(s.MemoryTightCommitPercent > 0 && s.MemoryTightCommitPercent <= s.MemoryCriticalCommitPercent
                && s.MemoryCriticalCommitPercent <= s.MemoryEmergencyCommitPercent && s.MemoryEmergencyCommitPercent <= 100))
            { AnsiConsole.MarkupLine("[red]The commit lines go 0 < --memory-tight-commit-percent <= --memory-critical-commit-percent <= --memory-emergency-commit-percent <= 100.[/]"); return 1; }
            if (!(s.MemoryResumeMarginGb >= 0 && s.MemoryResumeMarginCommit >= 0))
            { AnsiConsole.MarkupLine("[red]--memory-resume-margin-gb and --memory-resume-margin-commit can't be negative.[/]"); return 1; }
        }
        // Node admission's lines (M.ORCH-T3158).
        var admission = WithAdmission(s, settings);
        var admissionChanged = !ReferenceEquals(admission, s);
        if (admissionChanged)
        {
            if (AdmissionError(admission) is { } bad) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(bad)}[/]"); return 1; }
            s = admission;
        }
        // The health probes' lines (M.ORCH-T2035).
        var healthChanged = settings.HealthRamDegradedGb is not null
            || settings.HealthRamUnhealthyGb is not null
            || settings.HealthCommitDegradedPercent is not null
            || settings.HealthCommitUnhealthyPercent is not null
            || settings.HealthDiskFreeDegradedGb is not null
            || settings.HealthDiskFreeUnhealthyGb is not null
            || settings.HealthLinkLatencyDegradedMs is not null
            || settings.HealthLinkLatencyUnhealthyMs is not null
            || settings.HealthLearn is not null
            || settings.HealthLearnMinSamples is not null
            || settings.HealthLearnMarginPercent is not null
            || settings.HealthLearnPercentile is not null
            || settings.HealthLearnChangesKept is not null
            || settings.HealthTickDegradedSeconds is not null
            || settings.HealthTickUnhealthySeconds is not null
            || settings.HealthRamLearnFloorGb is not null
            || settings.HealthCommitLearnCeilingPercent is not null
            || settings.HealthDiskFreeLearnFloorGb is not null
            || settings.HealthLinkLatencyLearnCeilingMs is not null
            || settings.HealthProbeMachineSeconds is not null
            || settings.HealthProbeLinksSeconds is not null
            || settings.HealthAlerts is not null
            || settings.HealthFailureThreshold is not null
            || settings.HealthSuccessThreshold is not null;
        if (healthChanged)
        {
            s = s with
            {
                HealthRamDegradedGb = settings.HealthRamDegradedGb ?? s.HealthRamDegradedGb,
                HealthRamUnhealthyGb = settings.HealthRamUnhealthyGb ?? s.HealthRamUnhealthyGb,
                HealthCommitDegradedPercent = settings.HealthCommitDegradedPercent ?? s.HealthCommitDegradedPercent,
                HealthCommitUnhealthyPercent = settings.HealthCommitUnhealthyPercent ?? s.HealthCommitUnhealthyPercent,
                HealthDiskFreeDegradedGb = settings.HealthDiskFreeDegradedGb ?? s.HealthDiskFreeDegradedGb,
                HealthDiskFreeUnhealthyGb = settings.HealthDiskFreeUnhealthyGb ?? s.HealthDiskFreeUnhealthyGb,
                HealthLinkLatencyDegradedMs = settings.HealthLinkLatencyDegradedMs ?? s.HealthLinkLatencyDegradedMs,
                HealthLinkLatencyUnhealthyMs = settings.HealthLinkLatencyUnhealthyMs ?? s.HealthLinkLatencyUnhealthyMs,
                HealthLearn = settings.HealthLearn ?? s.HealthLearn,
                HealthLearnMinSamples = settings.HealthLearnMinSamples ?? s.HealthLearnMinSamples,
                HealthLearnMarginPercent = settings.HealthLearnMarginPercent ?? s.HealthLearnMarginPercent,
                HealthLearnPercentile = settings.HealthLearnPercentile ?? s.HealthLearnPercentile,
                HealthLearnChangesKept = settings.HealthLearnChangesKept ?? s.HealthLearnChangesKept,
                HealthTickDegradedSeconds = settings.HealthTickDegradedSeconds ?? s.HealthTickDegradedSeconds,
                HealthTickUnhealthySeconds = settings.HealthTickUnhealthySeconds ?? s.HealthTickUnhealthySeconds,
                HealthRamLearnFloorGb = settings.HealthRamLearnFloorGb ?? s.HealthRamLearnFloorGb,
                HealthCommitLearnCeilingPercent = settings.HealthCommitLearnCeilingPercent ?? s.HealthCommitLearnCeilingPercent,
                HealthDiskFreeLearnFloorGb = settings.HealthDiskFreeLearnFloorGb ?? s.HealthDiskFreeLearnFloorGb,
                HealthLinkLatencyLearnCeilingMs = settings.HealthLinkLatencyLearnCeilingMs ?? s.HealthLinkLatencyLearnCeilingMs,
                HealthProbeMachineSeconds = settings.HealthProbeMachineSeconds ?? s.HealthProbeMachineSeconds,
                HealthProbeLinksSeconds = settings.HealthProbeLinksSeconds ?? s.HealthProbeLinksSeconds,
                HealthAlerts = settings.HealthAlerts ?? s.HealthAlerts,
                HealthFailureThreshold = settings.HealthFailureThreshold ?? s.HealthFailureThreshold,
                HealthSuccessThreshold = settings.HealthSuccessThreshold ?? s.HealthSuccessThreshold,
            };
            if (HealthThresholds.Problem(s) is { } healthError) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(healthError)}[/]"); return 1; }
        }
        var changed = settings.GroomDays is not null || settings.GitHubIntake is not null || settings.ThrottleAgents is not null || settings.MainTests is not null || settings.MaxDelay is not null || settings.MaxSubagents is not null
            || settings.DiskWarnGb is not null || settings.DiskCriticalGb is not null || settings.DiskCleanupGb is not null
            || settings.DiskHoldGb is not null || settings.DiskHoldResumeMarginGb is not null
            || settings.TempRetentionHours is not null || settings.TempRoot is not null || memoryChanged || admissionChanged || healthChanged || settings.HeavyProcesses is not null
            || settings.CliWindows is not null || settings.ClaudeExe is not null || settings.PromptImageMaxKB is not null || settings.CloneTimeoutSeconds is not null
            || settings.PromptImageChipTimeoutMs is not null || settings.PromptImageReplay is not null;
        if (settings.GitHubIntake is { } intake) s = s with { GitHubIntake = intake };
        if (ForemanError(settings) is { } foremanError) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(foremanError)}[/]"); return 1; }
        s = WithForeman(s, settings);
        changed |= SetsForeman(settings);
        if (settings.PromptImageMaxKB is { } imageKb)
        {
            if (imageKb is < 1 or > 51200) { AnsiConsole.MarkupLine("[red]--prompt-image-max-kb is 1..51200.[/]"); return 1; }
            s = s with { PromptImageMaxKB = imageKb };
        }
        if (settings.PromptImageChipTimeoutMs is { } chipMs)
        {
            if (chipMs is < 250 or > 30000) { AnsiConsole.MarkupLine("[red]--prompt-image-chip-timeout-ms is 250..30000.[/]"); return 1; }
            s = s with { PromptImageChipTimeoutMs = chipMs };
        }
        if (settings.PromptImageReplay is { } imageReplay) s = s with { PromptImageReplay = imageReplay };
        if (settings.CloneTimeoutSeconds is { } cloneSeconds)
        {
            if (cloneSeconds is < 30 or > 7200) { AnsiConsole.MarkupLine("[red]--clone-timeout-seconds is 30..7200.[/]"); return 1; }
            s = s with { CloneTimeoutSeconds = cloneSeconds };
        }
        if (settings.CliWindows is { } cliWindows) s = s with { CliWindows = cliWindows };
        // The ledger sweep's settings (M.ORCH-T1677) and the lease it reads.
        if (settings.ScratchLeaseHours is not null || settings.LedgerSweepDryRun is not null || settings.LedgerSweepQuietMinutes is not null
            || settings.LedgerSweepLeftoverHours is not null || settings.LedgerSweepBuildOutputHours is not null || settings.LedgerSweepHistoryDays is not null)
        {
            s = s with
            {
                ScratchLeaseHours = settings.ScratchLeaseHours ?? s.ScratchLeaseHours,
                LedgerSweepDryRun = settings.LedgerSweepDryRun ?? s.LedgerSweepDryRun,
                LedgerSweepQuietMinutes = settings.LedgerSweepQuietMinutes ?? s.LedgerSweepQuietMinutes,
                LedgerSweepLeftoverHours = settings.LedgerSweepLeftoverHours ?? s.LedgerSweepLeftoverHours,
                LedgerSweepBuildOutputHours = settings.LedgerSweepBuildOutputHours ?? s.LedgerSweepBuildOutputHours,
                LedgerSweepHistoryDays = settings.LedgerSweepHistoryDays ?? s.LedgerSweepHistoryDays,
            };
            if (!(s.ScratchLeaseHours >= 0 && s.ScratchLeaseHours <= 8760 && s.LedgerSweepLeftoverHours >= 0 && s.LedgerSweepLeftoverHours <= 8760
                && s.LedgerSweepBuildOutputHours >= 0 && s.LedgerSweepBuildOutputHours <= 8760))
            { AnsiConsole.MarkupLine("[red]--scratch-lease-hours, --ledger-sweep-leftover-hours and --ledger-sweep-build-output-hours are 0 to 8760.[/]"); return 1; }
            if (!(s.LedgerSweepQuietMinutes >= 0 && s.LedgerSweepQuietMinutes <= 525600)) { AnsiConsole.MarkupLine("[red]--ledger-sweep-quiet-minutes is 0 to 525600.[/]"); return 1; }
            if (!(s.LedgerSweepHistoryDays >= 0 && s.LedgerSweepHistoryDays <= 3650)) { AnsiConsole.MarkupLine("[red]--ledger-sweep-history-days is 0 to 3650.[/]"); return 1; }
            changed = true;
        }
        if (settings.Notify is { } notify)
        {
            var off = notify.Equals("none", StringComparison.OrdinalIgnoreCase);
            if (!off && !(Uri.TryCreate(notify, UriKind.Absolute, out var u) && u.Scheme is "https" or "http")) { AnsiConsole.MarkupLine("[red]--notify takes an http(s) URL, or none.[/]"); return 1; }
            s = s with { NotifyUrl = off ? null : notify };
            changed = true;
        }
        if (settings.Quiet is { } quiet)
        {
            var windows = quiet.Equals("none", StringComparison.OrdinalIgnoreCase) ? [] : quiet.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
            if (windows.FirstOrDefault(w => !QuietHours.TryParse(w, out _)) is { } bad) { AnsiConsole.MarkupLine($"[red]Couldn't read \"{Markup.Escape(bad)}\"; use 22:00-07:00.[/]"); return 1; }
            s = s with { QuietHours = windows };
            changed = true;
        }
        if (settings.PaceGuardStartPercent is { } guardStart)
        {
            if (!(guardStart >= 0 && guardStart <= 100)) { AnsiConsole.MarkupLine("[red]--pace-start-percent is 0 to 100.[/]"); return 1; }
            s = s with { PaceGuardStartPercent = guardStart };
            changed = true;
        }
        if (settings.WindDownPercent is { } windDown)
        {
            if (!(windDown >= 0 && windDown <= 100)) { AnsiConsole.MarkupLine("[red]--wind-down-percent is 0 to 100.[/]"); return 1; }
            s = s with { WindDownPercent = windDown };
            changed = true;
        }
        if (settings.DragCeilingPercent is { } dragCeiling)
        {
            if (!(dragCeiling >= 1 && dragCeiling <= 100)) { AnsiConsole.MarkupLine("[red]--drag-ceiling-percent is 1 to 100.[/]"); return 1; }
            s = s with { DragCeilingPercent = dragCeiling };
            changed = true;
        }
        if (settings.PaceTargetPercent is { } paceTarget)
        {
            if (!(paceTarget >= 1 && paceTarget <= 100)) { AnsiConsole.MarkupLine("[red]--pace-target-percent is 1 to 100.[/]"); return 1; }
            s = s with { PaceTargetPercent = paceTarget };
            changed = true;
        }
        if (settings.HandMinutes is { } hand)
        {
            if (hand < 0) { AnsiConsole.MarkupLine("[red]--hand-minutes can't be negative.[/]"); return 1; }
            s = s with { AllocateHandMinutes = hand };
            changed = true;
        }
        if (settings.AllocateSwitchRepos is { } switchRepos)
        {
            s = s with { AllocateSwitchRepos = switchRepos };
            changed = true;
        }
        if (settings.NewClisPaced is { } paced)
        {
            s = s with { NewClisPaced = paced };
            changed = true;
        }
        if (settings.KeepGoing is { } keep)
        {
            s = s with { KeepGoing = keep };
            changed = true;
        }
        if (settings.ResumeAfterReset is { } resume)
        {
            s = s with { ResumeAfterReset = resume };
            changed = true;
        }
        if (settings.ResumeAfterResetMinutes is { } resumeDelay)
        {
            if (resumeDelay is < 0 or > 1440) { AnsiConsole.MarkupLine("[red]--resume-after-reset-minutes is 0 to 1440.[/]"); return 1; }
            s = s with { LimitResumeDelayMinutes = resumeDelay };
            changed = true;
        }
        if (settings.ReleasedHoldHours is { } releasedHold)
        {
            if (releasedHold is < 0 or > 8760) { AnsiConsole.MarkupLine("[red]--released-hold-hours is 0 to 8760.[/]"); return 1; }
            s = s with { ReleasedHoldHours = releasedHold };
            changed = true;
        }
        if (settings.OrphanRedispatches is { } redispatches)
        {
            if (redispatches is < 0 or > 20) { AnsiConsole.MarkupLine("[red]--orphan-redispatches is 0 to 20.[/]"); return 1; }
            s = s with { OrphanRedispatches = redispatches };
            changed = true;
        }
        if (settings.OrphanQuiet is { } orphanQuiet)
        {
            if (orphanQuiet is < 1 or > 1440) { AnsiConsole.MarkupLine("[red]--orphan-quiet is 1 to 1440 minutes.[/]"); return 1; }
            s = s with { OrphanQuietMinutes = orphanQuiet };
            changed = true;
        }
        if (settings.TabBlinkTokens is { } blink)
        {
            if (blink is < OrchestratorSettings.MinTabBlinkTokens or > OrchestratorSettings.MaxTabBlinkTokens) { AnsiConsole.MarkupLine($"[red]--tab-blink-tokens is {OrchestratorSettings.MinTabBlinkTokens} to {OrchestratorSettings.MaxTabBlinkTokens}.[/]"); return 1; }
            s = s with { TabBlinkTokens = blink };
            changed = true;
        }
        if (settings.ParkIdleCliMinutes is { } park)
        {
            if (park is < 0 or > OrchestratorSettings.MaxParkIdleCliMinutes) { AnsiConsole.MarkupLine($"[red]--park-idle-cli-minutes is 0 to {OrchestratorSettings.MaxParkIdleCliMinutes} (0 never parks a CLI).[/]"); return 1; }
            s = s with { ParkIdleCliMinutes = park };
            changed = true;
        }
        if (settings.UnitTokenBudget is { } unit)
        {
            if (unit is < OrchestratorSettings.MinUnitTokenBudget or > OrchestratorSettings.MaxUnitTokenBudget) { AnsiConsole.MarkupLine($"[red]--unit-token-budget is {OrchestratorSettings.MinUnitTokenBudget} to {OrchestratorSettings.MaxUnitTokenBudget}.[/]"); return 1; }
            s = s with { UnitTokenBudget = unit };
            changed = true;
        }
        if (settings.FirstLoadWaitSeconds is { } firstWait)
        {
            if (firstWait is < OrchestratorSettings.MinFirstLoadWaitSeconds or > OrchestratorSettings.MaxFirstLoadWaitSeconds) { AnsiConsole.MarkupLine($"[red]--first-load-wait is {OrchestratorSettings.MinFirstLoadWaitSeconds} to {OrchestratorSettings.MaxFirstLoadWaitSeconds}.[/]"); return 1; }
            s = s with { FirstLoadWaitSeconds = firstWait };
            changed = true;
        }
        if (settings.SymbolTabLabels is { } symbolTabLabels)
        {
            s = s with { SymbolTabLabels = symbolTabLabels };
            changed = true;
        }
        if (settings.TreeMenuLayout is { } treeMenuLayout)
        {
            s = s with { TreeMenuLayout = treeMenuLayout };
            changed = true;
        }
        if (settings.ExcludeLauncherFromTeamWall is { } excludeLauncherFromTeamWall)
        {
            s = s with { ExcludeLauncherFromTeamWall = excludeLauncherFromTeamWall };
            changed = true;
        }
        if (settings.AutoLogin is { } autoLogin)
        {
            s = s with { AutoLogin = autoLogin };
            changed = true;
        }
        if (settings.Rebalance is { } rebalance)
        {
            s = s with { RebalanceLogins = rebalance };
            changed = true;
        }
        if (settings.AgentAbort is { } agentAbort)
        {
            s = s with { AgentAbort = agentAbort };
            changed = true;
        }
        if (settings.AgentAbortAfterMinutes is { } agentAbortAfter)
        {
            if (agentAbortAfter is < 0 or > 60) { AnsiConsole.MarkupLine("[red]--agent-abort-after is 0 to 60.[/]"); return 1; }
            s = s with { AgentAbortAfterMinutes = agentAbortAfter };
            changed = true;
        }
        if (settings.UiHostIdleExitMinutes is { } uiHostIdleExit)
        {
            if (uiHostIdleExit is < 1 or > 1440) { AnsiConsole.MarkupLine("[red]--uihost-idle-exit is 1 to 1440.[/]"); return 1; }
            s = s with { UiHostIdleExitMinutes = uiHostIdleExit };
            changed = true;
        }
        if (settings.UiHostSliceCoalesceMs is { } uiHostSliceCoalesce)
        {
            if (uiHostSliceCoalesce is < 0 or > 1000) { AnsiConsole.MarkupLine("[red]--uihost-slice-coalesce is 0 to 1000.[/]"); return 1; }
            s = s with { UiHostSliceCoalesceMs = uiHostSliceCoalesce };
            changed = true;
        }
        if (settings.ChatHostReconnectMinMs is { } chatHostReconnectMin)
        {
            if (chatHostReconnectMin is < 50 or > 60000) { AnsiConsole.MarkupLine("[red]--chathost-reconnect-min is 50 to 60000.[/]"); return 1; }
            s = s with { ChatHostReconnectMinMs = chatHostReconnectMin };
            changed = true;
        }
        if (settings.ChatHostReconnectMaxMs is { } chatHostReconnectMax)
        {
            if (chatHostReconnectMax is < 100 or > 300000) { AnsiConsole.MarkupLine("[red]--chathost-reconnect-max is 100 to 300000.[/]"); return 1; }
            s = s with { ChatHostReconnectMaxMs = chatHostReconnectMax };
            changed = true;
        }
        if (settings.ChatHostListPollSeconds is { } chatHostListPoll)
        {
            if (chatHostListPoll is < 1 or > 600) { AnsiConsole.MarkupLine("[red]--chathost-list-poll is 1 to 600.[/]"); return 1; }
            s = s with { ChatHostListPollSeconds = chatHostListPoll };
            changed = true;
        }
        if (settings.ChatHostFlowReportMs is { } chatHostFlowReport)
        {
            if (chatHostFlowReport is < 250 or > 60000) { AnsiConsole.MarkupLine("[red]--chathost-flow-report is 250 to 60000.[/]"); return 1; }
            s = s with { ChatHostFlowReportMs = chatHostFlowReport };
            changed = true;
        }
        if (settings.FlowStallDegradedSeconds is { } flowStallDegradedSeconds)
        {
            if (flowStallDegradedSeconds is < 1 or > 3600) { AnsiConsole.MarkupLine("[red]--flow-stall-degraded is 1 to 3600.[/]"); return 1; }
            s = s with { FlowStallDegradedSeconds = flowStallDegradedSeconds };
            changed = true;
        }
        if (settings.FlowStallUnhealthySeconds is { } flowStallUnhealthySeconds)
        {
            if (flowStallUnhealthySeconds is < 1 or > 3600) { AnsiConsole.MarkupLine("[red]--flow-stall-unhealthy is 1 to 3600.[/]"); return 1; }
            s = s with { FlowStallUnhealthySeconds = flowStallUnhealthySeconds };
            changed = true;
        }
        if (settings.FlowChatSilentDegradedMinutes is { } flowChatSilentDegradedMinutes)
        {
            if (flowChatSilentDegradedMinutes is < 1 or > 1440) { AnsiConsole.MarkupLine("[red]--flow-chat-silent-degraded is 1 to 1440.[/]"); return 1; }
            s = s with { FlowChatSilentDegradedMinutes = flowChatSilentDegradedMinutes };
            changed = true;
        }
        if (settings.FlowChatSilentUnhealthyMinutes is { } flowChatSilentUnhealthyMinutes)
        {
            if (flowChatSilentUnhealthyMinutes is < 1 or > 1440) { AnsiConsole.MarkupLine("[red]--flow-chat-silent-unhealthy is 1 to 1440.[/]"); return 1; }
            s = s with { FlowChatSilentUnhealthyMinutes = flowChatSilentUnhealthyMinutes };
            changed = true;
        }
        if (settings.FlowLoginMarginPercent is { } flowLoginMarginPercent)
        {
            if (flowLoginMarginPercent is < 0 or > 50) { AnsiConsole.MarkupLine("[red]--flow-login-margin is 0 to 50.[/]"); return 1; }
            s = s with { FlowLoginMarginPercent = flowLoginMarginPercent };
            changed = true;
        }
        if (settings.FlowHostRestartSeconds is { } flowHostRestartSeconds)
        {
            if (flowHostRestartSeconds is < 0 or > 3600) { AnsiConsole.MarkupLine("[red]--flow-host-restart is 0 to 3600.[/]"); return 1; }
            s = s with { FlowHostRestartSeconds = flowHostRestartSeconds };
            changed = true;
        }
        if (settings.FlowNoticeAfterSeconds is { } flowNoticeAfterSeconds)
        {
            if (flowNoticeAfterSeconds is < 0 or > 3600) { AnsiConsole.MarkupLine("[red]--flow-notice-after is 0 to 3600.[/]"); return 1; }
            s = s with { FlowNoticeAfterSeconds = flowNoticeAfterSeconds };
            changed = true;
        }
        if (settings.ChatHostRestartSeconds is { } chatHostRestartSeconds)
        {
            if (chatHostRestartSeconds is < 5 or > 3600) { AnsiConsole.MarkupLine("[red]--chathost-restart is 5 to 3600.[/]"); return 1; }
            s = s with { ChatHostRestartSeconds = chatHostRestartSeconds };
            changed = true;
        }
        if (settings.ChatHostRestartMaxSeconds is { } chatHostRestartMaxSeconds)
        {
            if (chatHostRestartMaxSeconds is < 30 or > 86400) { AnsiConsole.MarkupLine("[red]--chathost-restart-max is 30 to 86400.[/]"); return 1; }
            s = s with { ChatHostRestartMaxSeconds = chatHostRestartMaxSeconds };
            changed = true;
        }
        if (settings.Timelapse is { } timelapse)
        {
            s = s with { Timelapse = timelapse };
            changed = true;
        }
        if (settings.TimelapseFps is { } timelapseFps)
        {
            if (timelapseFps is not (2 or 4)) { AnsiConsole.MarkupLine("[red]--timelapse-fps is 2 or 4.[/]"); return 1; }
            s = s with { TimelapseFps = timelapseFps };
            changed = true;
        }
        if (settings.AlertTo is { } alertTo)
        {
            var off = alertTo.Trim().Equals(OrchestratorVaultSettings.NoAlerts, StringComparison.OrdinalIgnoreCase);
            // Blank or "global": no override, so Vault Global's alert recipient is followed (M.ORCH-T1328).
            var followGlobal = alertTo.Trim().Length == 0 || alertTo.Trim().Equals("global", StringComparison.OrdinalIgnoreCase);
            if (!off && !followGlobal && !MindAttic.SideBar.Reminders.PsstClient.Addressable(alertTo, RemindCommand.ContactsPath))
            {
                AnsiConsole.MarkupLine($"[red]\"{Markup.Escape(alertTo)}\" isn't a Psst contact or a US number, so Psst would refuse it. Add it with: psst contacts add <name> <phone>[/]");
                return 1;
            }
            s = OrchestratorVaultSettings.WithPsstAlertTo(s, off ? OrchestratorVaultSettings.NoAlerts : followGlobal ? "" : alertTo.Trim(), store.LoadGlobal());
            changed = true;
        }
        if (settings.AllocateSkip is { } skip)
        {
            s = s with { AllocateSkip = skip.Equals("none", StringComparison.OrdinalIgnoreCase) ? [] : [.. skip.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)] };
            changed = true;
        }
        if (settings.Exempt is { } exempt)
        {
            s = s with
            {
                ExemptCommands = exempt.Trim().ToLowerInvariant() switch
                {
                    "none" => [],
                    "default" => [.. OrchestratorSettings.DefaultExemptCommands],
                    _ => OrchestratorSettings.ParseCommands(exempt),
                },
            };
            changed = true;
        }
        foreach (var (opt, isCap) in settings.RepoCap.Select(o => (o, true)).Concat(settings.RepoSessions.Select(o => (o, false))))
        {
            var parts = opt.Split('=', 2);
            // A repo named, and a cap that's a share of the limit (over 100% it would never apply) (M.ORCH-T335).
            if (parts.Length != 2 || parts[0].Trim().Length == 0 || !int.TryParse(parts[1], out var n) || n < 0 || (isCap && n > 100))
            {
                AnsiConsole.MarkupLine($"[red]Use REPO={(isCap ? "PERCENT (0-100)" : "NUMBER")}, not \"{Markup.Escape(opt)}\".[/]");
                return 1;
            }
            parts[0] = parts[0].Trim();
            var map = new Dictionary<string, int>(isCap ? s.RepoBudgetPercent : s.RepoMaxSessions, StringComparer.Ordinal);
            // One entry per repo whatever the casing: "prose=0" clears a "Prose" cap, and "prose=1" replaces it.
            foreach (var same in map.Keys.Where(k => k.Equals(parts[0], StringComparison.OrdinalIgnoreCase)).ToList()) map.Remove(same);
            if (n != 0) map[parts[0]] = n;
            s = isCap ? s with { RepoBudgetPercent = map } : s with { RepoMaxSessions = map };
            changed = true;
        }
        // M.ORCH-T563: which model a repo's or a ticket's subagents run on, and when a Sonnet ticket's diff gets its Opus review.
        foreach (var opt in settings.Model)
        {
            var parts = opt.Split('=', 2);
            if (parts.Length != 2 || parts[0].Trim().Length == 0 || ModelChoice.Parse(parts[1]) is not { } model)
            {
                AnsiConsole.MarkupLine($"[red]Use REPO=MODEL or TICKET=MODEL with sonnet, opus or auto, not \"{Markup.Escape(opt)}\".[/]");
                return 1;
            }
            var key = parts[0].Trim();
            var map = new Dictionary<string, string>(s.ModelOverrides, StringComparer.Ordinal);
            foreach (var same in map.Keys.Where(k => k.Equals(key, StringComparison.OrdinalIgnoreCase)).ToList()) map.Remove(same);
            if (model != ModelChoice.Auto) map[key] = model;
            s = s with { ModelOverrides = map };
            changed = true;
        }
        if (settings.ReviewLines is { } reviewLines)
        {
            if (reviewLines < -1) { AnsiConsole.MarkupLine("[red]--review-lines is -1 (none for size), 0 (every one) or more.[/]"); return 1; }
            s = s with { ReviewDiffLines = reviewLines };
            changed = true;
        }
        if (settings.CrossReview is { } crossReview)
        {
            s = s with { CrossReviewOnClose = crossReview };
            changed = true;
        }
        if (settings.RiskyFiles is { } risky)
        {
            s = s with
            {
                RiskyFiles = risky.Trim().ToLowerInvariant() switch
                {
                    "none" => [],
                    "default" => [.. OrchestratorSettings.DefaultRiskyFiles],
                    _ => [.. risky.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct()],
                },
            };
            changed = true;
        }
        changed |= settings.MaxSessions is not null || settings.Allocate is not null || settings.Provider is not null || settings.StaleHours is not null;
        if (changed && !readable)
        {
            AnsiConsole.MarkupLine($"[red]The settings in {Markup.Escape(store.Describe(JsonStore.SettingsName))} couldn't be read, so nothing was saved over them. Try again.[/]");
            return 1;
        }
        // This command never sets the gateway: the one as it reads now, so a peer remote kept meanwhile isn't dropped (M.ORCH-T2603).
        if (changed) MeshSettings.Save(store, cur => s with { Gateway = cur.Gateway });
        // Only once it's saved: a later option refused, or a settings.json that can't be written over, saves nothing.
        if (settings.Notify is not null && s.NotifyUrl is { } url)
        {
            if (new MindAttic.SideBar.Reminders.OwnerMessages(store, ProcessRunner.Default, (level, line) => OrchestratorLog.For("Notify").Write(level, "{Line:l}", line)).Test(url).GetAwaiter().GetResult())
                AnsiConsole.MarkupLine("[green]Sent a test alert.[/]");
            else
                AnsiConsole.MarkupLine($"[red]Couldn't send a test alert to {Markup.Escape(url)}: check the URL and the machine's network access.[/]");
        }

        var clis = new MindAttic.SideBar.Sessions.ContextCycler().AllocateClis();
        AnsiConsole.MarkupLine($"settings: {Markup.Escape(store.Describe(JsonStore.SettingsName))}");
        AnsiConsole.MarkupLine($"  max sessions {s.MaxConcurrentSessions} · provider {Markup.Escape(s.DefaultProvider)} · spillover {Markup.Escape(s.ProviderSpillover.ToLowerInvariant())} · allocate " +
            (clis.Count == 0 ? "off in every CLI (type /allocate in the CLI that should work tickets)"
                : (s.Allocate ? "[green]on[/] in " : "[yellow]paused[/] (--allocate true resumes it) in ") +
                  Markup.Escape(string.Join("; ", clis.Select(c => $"CLI {c.Key} for {string.Join(", ", c.Value)}")))) +
            " · a new CLI starts with it off until /allocate is typed there" +
            (s.KeepGoing ? " · /allocate CLIs keep going through their workable tickets without asking" : " · /allocate CLIs may stop between tickets") +
            (s.AllocateSwitchRepos ? " · one whose repos ran dry works another repo's approved tickets" : " · one whose repos ran dry stays idle") +
            (s.ResumeAfterReset ? $" · a CLI stopped for a window is told to carry on once it resets (a 5-hour stop {s.LimitResumeDelayMinutes:0.#} min after)" : " · you're alerted when a CLI stopped for a window could carry on after its reset") +
            (s.OrphanRedispatches > 0 ? $" · a ticket whose CLI or tab exited mid-task is orphaned after {s.OrphanQuietMinutes} quiet min and redispatched in its repo's checkout, up to {s.OrphanRedispatches} times"
                : $" · a ticket whose CLI or tab exited mid-task is shown as orphaned after {s.OrphanQuietMinutes} quiet min, not redispatched") +
            (s.AutoLogin ? " · a new Claude tab goes on a free per-CLI login (one CLI per account), else the API key while billing is on" : " · a new Claude tab needs --account (or the API key while billing is on)") +
            (s.RebalanceLogins ? " · a CLI on a login that runs low moves to a free login with more headroom" : " · a CLI stays on its login when it runs low") +
            " · a CLI whose login runs out waits for its reset (API billing is only ever switched on by you)" +
            " · CLIs open in Windows Terminal, a window per person" +
            $" · a busy person tab's play arrow blinks once per {s.TabBlinkTokens:N0} tokens" +
            (s.ParkIdleCliMinutes > 0 ? $" · a CLI idle {s.ParkIdleCliMinutes} min that the park check passes is parked (closed, its tab resumes it)" : " · idle CLIs are never parked") +
            $" · one task is {WorkUnits.Size(WorkUnits.Budget(s))} tokens" +
            $" · the dashboard's first load waits {OrchestratorSettings.FirstLoadWait(s).TotalSeconds:0}s on the ticket database" +
            $" · tab trailing text: {(s.SymbolTabLabels ? "symbols (Σ/λ)" : "words (wk/5h)")}" +
            $" · login sidebar: {(s.TreeMenuLayout ? "tree menu" : "flat tabs")}" +
            $" · Team Wall: {(s.ExcludeLauncherFromTeamWall ? "excludes" : "includes")} the Launcher's menu pane" +
            (s.Timelapse ? $" · timelapse [green]on[/]: each 5-hour window becomes a GIF at {s.TimelapseFrameRate} fps" : " · timelapse off (--timelapse true)"));
        AnsiConsole.MarkupLine($"  5h budget {(s.BlockBudget is { } b ? Formatting.Tokens(b) : "none (Claude's report, else learned from limit hits)")} · weekly {(s.WeeklyBudget is { } w ? Formatting.Tokens(w) : "none (Claude's report, else learned)")} · week resets {(WeeklyReset.TryParse(s.WeeklyReset, out var r) && r is { } wr ? wr.Display + " unless Claude reports another" : "as Claude reports, else learned, else rolling 7 days")} · warn at {s.WarnPercent}%" +
            $" · weekly reserve {s.WeeklyReservePercent}% (each account's CLIs stop at {s.WeeklyStopPercent}% of its week) · no weekly-aware pacing, ever");
        AnsiConsole.MarkupLine($"  pacing {(s.Pacing ? $"[green]on[/], aiming for {s.PaceTargetPercent}% of each limit by its reset, full speed until the 5-hour or weekly use reaches {s.PaceGuardStartPercent:0.#}%, single-threaded (no new subagents) from there, winding down (no new tickets, subagents or sessions) from {s.WindDownPercent:0.#}% of the 5-hour window" :"off: the warn line holds new work")}" +
            (s.ThrottleAgents ? $" · running agents wait between tool calls (up to {s.MaxAgentDelaySeconds}s) only while the 5-hour window is on course past {s.DragCeilingPercent:0.#}% at its reset, just enough to land it there; the {s.PaceTargetPercent}% stop still refuses calls" : " · running agents never held (--throttle-agents true restores the per-call wait)") +
            $" · subagents: as many as the pace allows, at most {s.MaxSubagents}" +
            (s.AgentAbort ? $" · cool-off abort [green]on[/]: {s.AgentAbortAfterMinutes} min past the line before aborting subagents to bend it back under"
                : " · cool-off abort off: the new-start cool-off only slows new subagents"));
        if (!s.MainTestsEnabled) AnsiConsole.MarkupLine("  daemon test runs [yellow]off[/] (--main-tests true turns them on): no main-line suite, bisect or feature gate run starts");
        // Global default, app override (M.ORCH-T1328): say which one each resolved value came from.
        var global = store.LoadGlobal();
        var alertOverride = OrchestratorVaultSettings.AlertOverrideOf(s);
        AnsiConsole.MarkupLine("  cutoff alerts " +
            (!string.IsNullOrWhiteSpace(s.PsstAlertTo) ? $"text {Markup.Escape(s.PsstAlertTo!)} through Psst" : "text nobody") +
            $" (alert recipient from {Markup.Escape(OrchestratorVaultSettings.SourceOf(alertOverride, global?.AlertRecipient))}; --alert-to)");
        var workspaceOverride = OrchestratorVaultSettings.WorkspaceOverrideOf(s);
        AnsiConsole.MarkupLine($"  workspace root {Markup.Escape(s.WorkspaceRoot is { Length: > 0 } root ? root : MindAttic.Tickets.Workspace.DefaultRoot)}" +
            $" (from {Markup.Escape(OrchestratorVaultSettings.SourceOf(workspaceOverride, global?.WorkspaceRoot))})");
        AnsiConsole.MarkupLine("  exempt from pacing (their turns skip every gate, spend still counted): " +
            (s.ExemptCommands.Count > 0 ? Markup.Escape(string.Join(", ", s.ExemptCommands)) : "none"));
        AnsiConsole.MarkupLine($"  tickets worked in each repo's own checkout on main; tool worktrees under {Markup.Escape(s.WorktreeRoot)} · " +
            (s.StaleAfterHours > 0 ? $"assignments go stale after {s.StaleAfterHours}h quiet" : "assignments never go stale") + " · " +
            (s.ReleasedHoldHours > 0 ? $"a ticket a CLI released is held back from it for {s.ReleasedHoldHours}h" : "a ticket a CLI released is handed straight back") + " · " +
            (s.DiskWarnGb > 0 ? $"alerts under {s.DiskWarnGb:0.#} GB free disk (urgent under {Math.Min(s.DiskCriticalGb, s.DiskWarnGb):0.#} GB)" : "disk space not watched") + " · " +
            (s.DiskCleanupGb > 0 ? $"agent temp cleaned up under {s.DiskCleanupGb:0.#} GB free" : "no disk self-cleanup") + " · " +
            (s.DiskHoldGb > 0 ? $"new work held under {s.DiskHoldGb:0.#} GB free disk (resumes at {s.DiskHoldGb + s.DiskHoldResumeMarginGb:0.#} GB)" : "no disk floor") + " · " +
            (s.TempRetentionHours > 0 ? $"session temp kept {s.TempRetentionHours:0.#}h" : "session temp kept until its session ends") + " · " +
            $"temp under {Markup.Escape(s.TempRoot)}");
        var claude = MindAttic.SideBar.Sessions.ClaudeExe.Resolve(s.ClaudeExe);
        AnsiConsole.MarkupLine($"  claude.exe {(!string.IsNullOrEmpty(s.ClaudeExe) ? $"set to {Markup.Escape(s.ClaudeExe)}" : "searched for")}: " +
            (claude.Found ? Markup.Escape(claude.Message) : $"[yellow]{Markup.Escape(claude.Message)}[/]"));
        AnsiConsole.MarkupLine($"  ledger sweep {(s.LedgerSweepDryRun ? "dry run (deletes nothing; --ledger-sweep-dry-run false)" : "on")}: " +
            $"ticket scratch leased {(s.ScratchLeaseHours > 0 ? $"{s.ScratchLeaseHours:0.#}h" : "until released")}, deleted once quiet {s.LedgerSweepQuietMinutes:0.#} min · " +
            (s.LedgerSweepLeftoverHours > 0 ? $"crash leftovers after {s.LedgerSweepLeftoverHours:0.#}h" : "crash leftovers kept") + " · " +
            (s.LedgerSweepBuildOutputHours > 0 ? $"daemon worktrees' bin/obj after {s.LedgerSweepBuildOutputHours:0.#}h unwritten" : "daemon worktrees' bin/obj kept") + " · " +
            (s.LedgerSweepHistoryDays > 0 ? $"released rows kept {s.LedgerSweepHistoryDays:0.#}d" : "released rows kept"));
        AnsiConsole.MarkupLine("  memory guard " + (s.MemoryGuard
            ? (s.MemoryReservePercent > 0 ? $"on: new work holds while less than {s.MemoryReservePercent:0.#}% of RAM is free (resumes {s.MemoryReserveResumePercent:0.#} points clear); " : "on: no percent kept free; ") +
              $"from {s.MemoryGuardStartPercent:0.#}% RAM used it also holds under {s.MemoryTightGb:0.#} GB free RAM or past {s.MemoryTightCommitPercent:0.#}% commit, " +
              $"the newest subagent is shed under {s.MemoryCriticalGb:0.#} GB or past {s.MemoryCriticalCommitPercent:0.#}% commit, " +
              $"tool calls are refused under {s.MemoryEmergencyGb:0.#} GB or past {s.MemoryEmergencyCommitPercent:0.#}% commit; " +
              $"{s.MemoryPerSubagentGb:0.#} GB assumed per subagent; resumes {s.MemoryResumeMarginGb:0.#} GB / {s.MemoryResumeMarginCommit:0.#} points clear"
            : "off (--memory-guard true)"));
        AnsiConsole.MarkupLine(Markup.Escape("  " + AdmissionStatus(s)));
        AnsiConsole.MarkupLine($"  health lines (degraded/unhealthy): RAM under {s.HealthRamDegradedGb:0.#}/{s.HealthRamUnhealthyGb:0.#} GB free · " +
            $"commit {s.HealthCommitDegradedPercent:0.#}/{s.HealthCommitUnhealthyPercent:0.#}% · disk under {s.HealthDiskFreeDegradedGb:0.#}/{s.HealthDiskFreeUnhealthyGb:0.#} GB free · " +
            $"links {s.HealthLinkLatencyDegradedMs:0.#}/{s.HealthLinkLatencyUnhealthyMs:0.#} ms");
        AnsiConsole.MarkupLine(Markup.Escape("  " + ForemanStatus(s)));
        // How often the daemon runs each probe CLI (M.ORCH-T2037).
        static string Every(double seconds) => seconds > 0 ? $"every {seconds:0.#} s" : "off";
        AnsiConsole.MarkupLine(Markup.Escape($"  health probes the daemon runs: machine {Every(s.HealthProbeMachineSeconds)} · links {Every(s.HealthProbeLinksSeconds)}"));
        // Change-only health alerts (M.ORCH-T2039).
        AnsiConsole.MarkupLine(Markup.Escape($"  health alerts: unhealthy after {s.HealthFailureThreshold} in a row, recovered after {s.HealthSuccessThreshold} in a row, " +
            (s.HealthAlerts ? "texted through Psst" : "not texted")));
        // What the daemon has learned of them (M.ORCH-T2057), beside what they're set to, and the last move with its reason.
        var learnedLines = store.TryLoad<LearnedHealthLines>(HealthLearning.StoreName, out var learnedBook) ? learnedBook : null;
        AnsiConsole.MarkupLine("  health learning " + (s.HealthLearn
            ? Markup.Escape($"on (from {s.HealthLearnMinSamples}+ readings, normal is p{s.HealthLearnPercentile:0.#}, {s.HealthLearnMarginPercent:0.#}% past normal, {s.HealthLearnChangesKept} moves kept; daemon tick {s.HealthTickDegradedSeconds:0.#}/{s.HealthTickUnhealthySeconds:0.#} s; bounds RAM {s.HealthRamLearnFloorGb:0.#} GB, " +
                $"commit {s.HealthCommitLearnCeilingPercent:0.#}%, disk {s.HealthDiskFreeLearnFloorGb:0.#} GB, " +
                $"links {s.HealthLinkLatencyLearnCeilingMs:0.#} ms): " +
                string.Join(" · ", Enum.GetValues<HealthCheck>().Select(c => HealthLearning.Describe(s, c, learnedLines))))
            : "off (--health-learn true)"));
        if (learnedLines?.Changes is { Count: > 0 } moves && moves[^1] is var last)
            AnsiConsole.MarkupLine(Markup.Escape($"    last move {last.At.ToLocalTime():g} {last.Check} {last.FromDegraded:0.##}/{last.FromUnhealthy:0.##} -> " +
                $"{last.ToDegraded:0.##}/{last.ToUnhealthy:0.##}: {last.Reason}"));
        AnsiConsole.MarkupLine("  heavy-process lease " + (s.HeavyProcessLimit > 0
            ? $"on: {s.HeavyProcessLimit} game player, engine build or long soak at a time across the machine (orchestrator clis shows who holds it)"
            : "off (--heavy-processes 1)"));
        AnsiConsole.MarkupLine($"  quiet hours {(s.QuietHours.Count > 0 ? string.Join(", ", s.QuietHours) : "none")} · {s.MaxSessionsPerRepo} sessions per repo" +
            Markup.Escape(string.Concat(s.RepoMaxSessions.Select(kv => $", {kv.Key} {kv.Value}"))) +
            (s.RepoBudgetPercent.Count > 0 ? " · repo caps " + Markup.Escape(string.Join(", ", s.RepoBudgetPercent.Select(kv => $"{kv.Key} {kv.Value}%"))) : "") +
            $" · groom after {s.GroomAfterDays} days");
        AnsiConsole.MarkupLine("  models: Sonnet for fixes, failed tests and tightly specified changes, Opus for features, design and wide changes" +
            (s.ModelOverrides.Count > 0 ? " · overrides " + Markup.Escape(string.Join(", ", s.ModelOverrides.Select(kv => $"{kv.Key} {kv.Value}"))) : "") +
            " · a Sonnet diff gets one Opus review " + (s.ReviewDiffLines >= 0 ? $"past {s.ReviewDiffLines} lines or " : "") +
            (s.RiskyFiles.Count > 0 ? $"touching {s.RiskyFiles.Count} risky file patterns" : "never for files (no risky files set)") +
            (s.CrossReviewOnClose ? " · a closed ticket's commits are reviewed by the vendor that didn't write them" : " · closed tickets aren't cross-reviewed"));
        return 0;
    }
}
