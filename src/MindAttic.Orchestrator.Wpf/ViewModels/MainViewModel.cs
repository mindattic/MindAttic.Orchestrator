using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using MindAttic.Components.Wpf.Mvvm;
using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Setup;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Live;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>Which kind of work the dashboard narrows its list to.</summary>
public enum Focus
{
    /// <summary>No narrowing: every non-empty group shows (Quiet still needs Show quiet or a search).</summary>
    All,
    /// <summary>Only the Needs you group: sessions waiting on the user.</summary>
    Waiting,
    /// <summary>Only the Working group: sessions mid-turn.</summary>
    Working,
    /// <summary>Only repos with open tickets and no session.</summary>
    Tickets,
}

/// <summary>One section of the Repos view (Needs you, Working, Open tickets, Quiet): its heading, hint, colour and repo
/// cards.</summary>
public sealed class TileGroupViewModel(string title, string hint, Brush accent) : ObservableObject
{
    /// <summary>Whether the section shows, set by each regroup.</summary>
    private bool isVisible;

    /// <summary>The section's heading ("Needs you").</summary>
    public string Title { get; } = title;
    /// <summary>The line under the heading saying what the section holds.</summary>
    public string Hint { get; } = hint;
    /// <summary>The section's colour, from <see cref="Palette"/>.</summary>
    public Brush Accent { get; } = accent;
    /// <summary>The repo cards in the section, in its order.</summary>
    public ObservableCollection<RepoTileViewModel> Tiles { get; } = [];
    /// <summary>How many repo cards the section holds.</summary>
    public int Count => Tiles.Count;
    /// <summary>The section shows: it has cards and the focus, Show quiet and the search let it.</summary>
    public bool IsVisible { get => isVisible; set => Set(ref isVisible, value); }
    /// <summary>Re-reads <see cref="Count"/> after a regroup changed <see cref="Tiles"/>.</summary>
    public void Touch() => Raise(nameof(Count));
}

/// <summary>A toast in the window's corner: a title, a body, a colour and the repo card it opens, if any.</summary>
public sealed class ToastViewModel(string title, string body, Brush accent, RepoTileViewModel? target)
{
    /// <summary>When it was raised, in UTC; its lifetime counts from here.</summary>
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;

    /// <summary>How long it stays up; null uses the default two minutes.</summary>
    public TimeSpan? Lifetime { get; init; }

    /// <summary>The dashboard tab it was raised on (M.ORCH-T613), the login's name; set as it's shown, and only while there's
    /// more than one tab.</summary>
    public string? Tab { get; set; }

    /// <summary>Its id, the <c>{id}</c> of its shared row <c>banner/toast-{id}</c> (M.ORCH-T3118).</summary>
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    /// <summary>Built from a shared row, not raised by a tab here (M.ORCH-T3118): it lives only in <see cref="MainViewModel.AllToasts"/>,
    /// doesn't flash the window, and isn't pruned by this machine's view of its repo.</summary>
    public bool IsShared { get; init; }

    /// <summary>Its title without the tab tag.</summary>
    public string RawTitle => title;

    /// <summary>Its title, tagged with its <see cref="Tab"/> ("Jordan · Repo needs you") when it has one.</summary>
    public string Title => Tab is null ? title : $"{Tab} · {title}";
    /// <summary>The toast's message under its title.</summary>
    public string Body { get; } = body;
    /// <summary>The toast's colour, from <see cref="Palette"/>.</summary>
    public Brush Accent { get; } = accent;
    /// <summary>The repo card clicking it opens; null for a toast with nowhere to go. It's pruned once that repo stops
    /// waiting.</summary>
    public RepoTileViewModel? Target { get; } = target;

    /// <summary>The one ticket an alert with no repo to open is about (M.ORCH-T762): clicking it opens that ticket in Tickets Desktop.
    /// Null when it names none, or more than one.</summary>
    public string? TicketId => SharedTicketId ?? ticketId;

    private readonly string? ticketId = target is null ? MindAttic.Orchestrator.Tickets.TicketsDesktop.OnlyTicketIn(title + " " + body) : null;

    /// <summary>The <see cref="MindAttic.Orchestrator.Sessions.WallSession.Key"/> of the mesh peer's CLI it is about (M.ORCH-T3499):
    /// clicking it opens that CLI as a tab here. Null for any other toast.</summary>
    public string? PeerKey { get; init; }

    /// <summary>The ticket its shared row named (M.ORCH-T3118), for a toast built from one.</summary>
    public string? SharedTicketId { get; init; }
}

public sealed partial class MainViewModel : ObservableObject, IExpandableNode
{
    private static readonly TimeSpan ToastLifetime = Ui.Dashboard.Notices.SharedToastRows.DefaultLifetime;

    /// <summary>The global login's tab, which owns the one shared refresh, the lease, allocate and every login's tab; null on
    /// the global login's tab itself (M.ORCH-T613).</summary>
    private readonly MainViewModel? root;
    private MainViewModel Root => root ?? this;

    /// <summary>The UI-neutral model under every login's tab (M.ORCH-T3679): the store, lease, aggregator, session control, bus
    /// presences and shared UI state, made by the global login's tab and shared by the rest.</summary>
    private readonly DashboardModel dashboard;

    /// <summary>The UI-neutral model every login's tab shares.</summary>
    internal DashboardModel Dashboard => dashboard;
    private readonly JsonStore store;

    /// <summary>The settings store every login's tab shares (the window saves the theme switch to it, M.ORCH-T678).</summary>
    internal JsonStore Store => store;
    // Shared with the headless daemon (same lock file): whichever process grabs it first is the one that
    // dispatches allocate and writes rl-status.json, so every open window doesn't race to overwrite it
    // (M.ORCH-T112); released when this process exits, same as the daemon's own.
    private readonly DispatchLease lease;
    private readonly StatusAggregator aggregator;
    private readonly SessionControl control;
    private readonly Dictionary<string, RepoTileViewModel> tiles = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The snapshot as this tab sees it: only its login's CLIs, tabs and sessions, and its login's meter (M.ORCH-T613).</summary>
    private Snapshot? snapshot;

    /// <summary>The snapshot of this tab's org (M.ORCH-T655; the whole workspace's with one org), for what reads the same in
    /// every tab of it (billing, the Accounts view).</summary>
    private Snapshot? full;

    /// <summary>The whole workspace's snapshot, every org's, on the global login's tab: the queue is planned from it.</summary>
    private Snapshot? workspace;
    private bool refreshing;
    private string search = "";
    private bool showQuiet;
    private string repoSort = SortByName;
    private Focus focus;
    private RepoTileViewModel? selected;
    private string provider = "Claude";
    private string prompt = "";
    private string statusMessage = "";

    /// <summary>The global login's tab with no root: the one that makes the store, lease, aggregator and session
    /// control.</summary>
    public MainViewModel() : this(null, null) { }

    /// <summary>A login's tab under <paramref name="root"/> (the global login's), sharing its store, lease, refresh and
    /// allocate; or, with no root, the global login's tab, which makes them.</summary>
    private MainViewModel(MainViewModel? root, LoginTab? tab)
    {
        this.root = root;
        this.tab = tab ?? new LoginTab(null, GlobalLogin, "The global login (~/.claude), its member's own seat", "");
        isLoading = root is null;
        dashboard = root?.dashboard ?? NewDashboard();
        store = dashboard.Store;
        lease = dashboard.Lease;
        aggregator = dashboard.Aggregator;
        control = dashboard.Control;
        Zoom = root?.Zoom ?? new();
        if (root is null) { loginTabs = [this]; orgTabs.Add(this); isExpanded = true; }
        Toasts.CollectionChanged += OnToastsChanged;
        PropertyChanged += OnNoticeSourceChanged;
        Waiting = new("Needs you", "Sessions that stopped and are waiting for input, longest wait first", Palette.Waiting);
        Working = new("Working", "Agents mid-turn right now", Palette.Working);
        Tickets = new("Open tickets, no session", "Work that's queued but nobody's on", Palette.Tickets);
        Quiet = new("Quiet", "No session and no open tickets", Palette.Quiet);
        Groups = [Waiting, Working, Tickets, Quiet];

        SelectCommand = new RelayCommand(p => Select(p as RepoTileViewModel));
        RefreshCommand = new RelayCommand(async () => await RefreshAsync());
        StartCommand = new RelayCommand(async () => await StartSessionAsync(), () => Selected is { HasFolder: true } && !IsSigningIn);
        OpenFolderCommand = new RelayCommand(() => SessionControl.OpenFolder(Selected!.Path), () => Selected is { HasFolder: true });
        // Off for a ticket a CLI moving to another login holds (M.ORCH-T637): it's handed back to that CLI once it lands.
        UseTicketCommand = new RelayCommand(p => { if (p is TicketRowViewModel { IsMoving: false } t) Prompt = $"Work on ticket {t.Id}: {t.Summary}"; },
            p => p is not TicketRowViewModel { IsMoving: true });
        DismissToastCommand = new RelayCommand(p => { if (p is ToastViewModel t) RemoveToast(t); });
        OpenToastCommand = new RelayCommand(async p =>
        {
            if (p is not ToastViewModel t) return;
            // From every tab's view (M.ORCH-T1574, M.ORCH-T2241): the notifications list shows all tabs' toasts, so it may be another tab's.
            RemoveToast(t);
            // To the CLI's own tab (M.ORCH-T619); failing that, the repo's detail, from whichever view: not Select, a
            // toggle that only shows in the Repos view.
            await OpenToastAsync(t);
        });
        ClearSearchCommand = new RelayCommand(() => Search = "");
        // One command for every tab (M.ORCH-T654): every ticket link in the window binds it, so a tab of its own re-bound
        // each of them, the whole queue's, on every tab switch. It acts on the tab on screen.
        OpenInTicketsCommand = root?.OpenInTicketsCommand ?? new RelayCommand(p =>
        {
            if (MindAttic.Orchestrator.Tickets.TicketsDesktop.IsTicketId(p as string)) Shown.RunCommand(Ui.Dashboard.OpenTicketCommand.Name, new Ui.Dashboard.OpenTicketCommand((string)p!));
            else Shown.OpenInTickets(p as string);
        });
        OpenTicketsAppCommand = root?.OpenTicketsAppCommand ?? new RelayCommand(() => Shown.RunCommand(Ui.Dashboard.OpenTicketsAppCommand.Name));
        InitPhases();
        InitSave();
        InitTerminals();
        PendingMoves.Changed += OnMovesChanged;
        if (store.Load<ReposView>(ReposViewName).Sort is { } sort && RepoSorts.Contains(sort)) repoSort = sort;
    }

    /// <summary>The Needs you section: repos whose session stopped and waits for input, longest wait first.</summary>
    public TileGroupViewModel Waiting { get; }
    /// <summary>The Working section: repos with an agent mid-turn.</summary>
    public TileGroupViewModel Working { get; }
    /// <summary>The Open tickets section: repos with open tickets and no session.</summary>
    public TileGroupViewModel Tickets { get; }
    /// <summary>The Quiet section: repos with no session and no open tickets.</summary>
    public TileGroupViewModel Quiet { get; }
    /// <summary>The four sections in the order the view shows them.</summary>
    public IReadOnlyList<TileGroupViewModel> Groups { get; }
    /// <summary>This tab's own toasts: what it raised (a toast's tab tag and the window's notification come from here).</summary>
    public ObservableCollection<ToastViewModel> Toasts { get; } = [];

    /// <summary>Every tab's toasts, newest first, capped like each tab's (M.ORCH-T1574): what the toolbar's Notifications
    /// list shows (M.ORCH-T2241), so one raised on another tab (the menu bar's tools run on the global login's) is seen
    /// whichever tab is on screen. The same list on every tab.</summary>
    public ObservableCollection<ToastViewModel> AllToasts => Root.allToasts;

    private readonly ObservableCollection<ToastViewModel> allToasts = [];

    /// <summary>Drops this tab's subscription to the static <see cref="PendingMoves.Changed"/>, so a login tab removed on
    /// sign-out isn't kept alive handling every move (M.ORCH-T734).</summary>
    public void Detach() => PendingMoves.Changed -= OnMovesChanged;

    /// <summary>The window's zoom, 80-200% (WCAG 1.4.4): the library's ZoomLevel, which MainWindow attaches to its content
    /// with Ctrl+Plus / Ctrl+Minus / Ctrl+0; the tiles and cards wrap and the views scroll, so nothing is cut off as it grows.</summary>
    public ZoomLevel Zoom { get; }
    /// <summary>The LLM CLIs a session can be started with (<see cref="SessionControl.Providers"/>).</summary>
    public IReadOnlyList<string> Providers => SessionControl.Providers;

    /// <summary>Selects a repo card (the parameter), or deselects it when it's the one selected.</summary>
    public ICommand SelectCommand { get; }
    /// <summary>Refreshes the snapshot now.</summary>
    public ICommand RefreshCommand { get; }
    /// <summary>Starts a session on the selected repo with the chosen provider, login and prompt; off without a folder or
    /// while signing in.</summary>
    public ICommand StartCommand { get; }
    /// <summary>Opens the selected repo's folder; off when it has none.</summary>
    public ICommand OpenFolderCommand { get; }
    /// <summary>Fills the prompt with "Work on ticket ID: summary" for the ticket row passed, unless it's held by a
    /// move.</summary>
    public ICommand UseTicketCommand { get; }

    /// <summary>A ticket id anywhere in the window opens that ticket in Tickets Desktop, to view, approve, prioritize or
    /// close it there (M.ORCH-T500); the parameter is the id.</summary>
    public ICommand OpenInTicketsCommand { get; }

    // OpenInTickets: MainViewModel.AppBus.cs (M.ORCH-T879: over the app bus when Tickets Desktop listens).

    /// <summary>The upper-right Tickets button (M.ORCH-T878): opens Tickets Desktop, or brings it forward if it's running.</summary>
    public ICommand OpenTicketsAppCommand { get; }

    /// <summary>Opens Tickets Desktop, or brings it forward; toasts the error when it can't.</summary>
    private void OpenTicketsApp()
    {
        if (TicketsApp.OpenOrFocus(aggregator.Options) is { } error)
            Toasts.Insert(0, new ToastViewModel("Couldn't open Tickets Desktop", error, Palette.Over, null));
    }

    private ICommand? showRoadmapCommand;

    /// <summary>The Dashboard menu's Roadmap item: the Roadmap lives in Tickets Desktop (M.ORCH-T2618), opened where it was left.</summary>
    public ICommand ShowRoadmapCommand => Root.showRoadmapCommand ??= new RelayCommand(() => RunCommand(Ui.Dashboard.ShowRoadmapCommand.Name));

    private void OpenRoadmap()
    {
        if (MindAttic.Orchestrator.Tickets.TicketsDesktop.OpenRoadmap(null, aggregator.Options) is { } error)
            Toasts.Insert(0, new ToastViewModel("Couldn't open the Roadmap in Tickets Desktop", error, Palette.Over, null));
    }

    /// <summary>Closes the toast passed.</summary>
    public ICommand DismissToastCommand { get; }
    /// <summary>Closes the toast passed and goes where it points: the CLI's own tab, else the repo's detail.</summary>
    public ICommand OpenToastCommand { get; }
    /// <summary>Empties <see cref="Search"/>.</summary>
    public ICommand ClearSearchCommand { get; }

    /// <summary>The search box's text: repo cards that don't match it are hidden, and typing it regroups.</summary>
    public string Search { get => search; set { if (Set(ref search, value)) Regroup(); } }
    /// <summary>Show the Quiet section (it shows anyway while a search is typed); changing it regroups.</summary>
    public bool ShowQuiet { get => showQuiet; set { if (Set(ref showQuiet, value)) Regroup(); } }
    /// <summary>Which kind of work the Repos view narrows to; the stat tiles set it.</summary>
    public Focus Focus
    {
        get => focus;
        private set
        {
            if (!Set(ref focus, value)) return;
            Raise(nameof(IsWaitingFocus)); Raise(nameof(IsWorkingFocus)); Raise(nameof(IsTicketsFocus));
        }
    }

    /// <summary>Which stat tile filters the repos right now: the library's MaTile.IsSelected outlines it (M.ORCH-T667).</summary>
    public bool IsWaitingFocus => Focus == Focus.Waiting;
    /// <summary>The Working stat tile is the focus (see <see cref="IsWaitingFocus"/>).</summary>
    public bool IsWorkingFocus => Focus == Focus.Working;
    /// <summary>The Open tickets stat tile is the focus (see <see cref="IsWaitingFocus"/>).</summary>
    public bool IsTicketsFocus => Focus == Focus.Tickets;

    /// <summary>The constants sort by name, sort by tickets.</summary>
    public const string SortByName = "Name", SortByTickets = "Open tickets";
    /// <summary>The orders <see cref="RepoSort"/> can take, for its pills.</summary>
    public IReadOnlyList<string> RepoSorts => RepoSortNames;
    /// <summary>The orders the repo cards can be sorted by, behind <see cref="RepoSorts"/>.</summary>
    private static readonly IReadOnlyList<string> RepoSortNames = [SortByName, SortByTickets];

    /// <summary>The store key <see cref="RepoSort"/> is saved under.</summary>
    private const string ReposViewName = "dashboard-repos";
    private sealed class ReposView { public string? Sort { get; init; } }

    /// <summary>How the repo cards are ordered within each section (M.ORCH-T593); kept for the next time the window opens.</summary>
    public string RepoSort
    {
        get => repoSort;
        set
        {
            // Ctrl+click on the selected pill deselects it, writing null: it stays on the one it was.
            if (value is null || !Set(ref repoSort, value)) return;
            try { store.Save(ReposViewName, new ReposView { Sort = value }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Regroup();
        }
    }

    /// <summary>The repo card whose detail shows; setting it clears the prompt and status message and reloads the logins to
    /// start with.</summary>
    public RepoTileViewModel? Selected
    {
        get => selected;
        private set
        {
            if (selected == value) return;
            if (selected is not null) selected.IsSelected = false;
            selected = value;
            if (selected is not null) selected.IsSelected = true;
            Prompt = "";
            StatusMessage = "";
            if (selected is not null) RefreshLogins();
            Raise();
            Raise(nameof(HasSelection));
        }
    }

    /// <summary>A repo card is selected: its detail shows.</summary>
    public bool HasSelection => Selected is not null;
    // Ctrl+click on the selected pill deselects it, writing null: Start would crash the dashboard on it.
    /// <summary>The LLM CLI a new session starts with ("Claude" by default); a null write (deselecting its pill) is
    /// ignored.</summary>
    public string Provider { get => provider; set { if (value is not null && Set(ref provider, value)) Raise(nameof(ShowLogins)); } }

    /// <summary>What <see cref="Logins"/> lists for the global login (~/.claude), its member's own seat.</summary>
    public const string GlobalLogin = "Global login";

    /// <summary>The global login's tab's other choice (M.ORCH-T605): one CLI per account, a per-CLI login no CLI runs on yet
    /// (most headroom first), else the global login (<see cref="LoginPicker"/>).</summary>
    public const string AutoLogin = "Auto";

    private readonly AccountDirs accountDirs = new();
    private string login = GlobalLogin;

    /// <summary>The logins Start can open a Claude tab on from this dashboard tab (M.ORCH-T613): a login's own tab starts on
    /// its login and offers no choice; the global login's tab starts on the global login, or on Auto while it's on in
    /// Settings. Every other login has a tab of its own to start from.</summary>
    public IReadOnlyList<string> Logins { get; private set; } = [GlobalLogin];

    /// <summary>The <see cref="Logins"/> pills on the global login's tab: the global login, then Auto when <paramref name="auto"/>.</summary>
    internal static IReadOnlyList<string> GlobalTabLogins(bool auto) => auto ? [GlobalLogin, AutoLogin] : [GlobalLogin];

    /// <summary>Shown only for Claude, and only while there's a choice.</summary>
    public bool ShowLogins => Provider == "Claude" && Logins.Count > 1;

    // Ctrl+click on the selected pill deselects it, writing null: it stays on the one it was.
    /// <summary>The login a new Claude session starts on; a null write (deselecting its pill) is ignored.</summary>
    public string Login { get => login; set { if (value is not null) Set(ref login, value); } }

    /// <summary>Reloads the logins a session can start on (this tab's own, or every signed-in one on the global tab),
    /// keeping the choice when it's still there.</summary>
    private void RefreshLogins()
    {
        IReadOnlyList<string> found = [];
        if (ScopeEmail is null)
        {
            var auto = true;
            try { auto = store.LoadSettings().AutoLogin; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
            found = GlobalTabLogins(auto);
        }
        if (found.SequenceEqual(Logins)) return;
        Logins = found;
        // A choice gone falls back to the tab's own login.
        if (!found.Contains(Login)) Login = found.Count > 0 ? found[0] : GlobalLogin;
        Raise(nameof(Logins));
        Raise(nameof(ShowLogins));
    }
    /// <summary>The text a new session starts with; empty starts it with none.</summary>
    public string Prompt { get => prompt; set => Set(ref prompt, value); }
    /// <summary>The result of the last session start, shown in the repo detail; cleared when the selection
    /// changes.</summary>
    public string StatusMessage { get => statusMessage; private set => Set(ref statusMessage, value); }

    /// <summary>Whether this window is the one process building snapshots (no daemon got the lease first), so it has to
    /// keep refreshing even while hidden: rl-status.json and allocate depend on it.</summary>
    public bool HoldsLease => lease.IsHeld;

    /// <summary>How many sessions are mid-turn, from the latest snapshot.</summary>
    public int WorkingCount => snapshot?.Working ?? 0;
    /// <summary>How many sessions wait on the user, from the latest snapshot.</summary>
    public int WaitingCount => snapshot?.Waiting ?? 0;
    /// <summary>How many hosted CLIs are live, from the latest snapshot.</summary>
    public int HostCount => snapshot?.LiveHosts ?? 0;
    /// <summary>How many tickets are open across the workspace, from the latest snapshot.</summary>
    public int TicketCount => snapshot?.OpenTickets ?? 0;
    /// <summary>How many repos the snapshot lists, leaving out its "(...)" pseudo-repos.</summary>
    public int RepoCount => snapshot?.Repos.Count(r => !r.Name.StartsWith('(')) ?? 0;
    /// <summary>The folder that holds every repo, from the options.</summary>
    public string WorkspaceRoot => aggregator.Options.WorkspaceRoot;
    /// <summary>Today's tokens across the workspace, formatted ("1.2M").</summary>
    public string TokensToday => Formatting.Tokens(snapshot?.UsageToday.Total ?? 0);
    /// <summary>Today's split: "N uncached · N out".</summary>
    public string TokensDetail
    {
        get
        {
            var u = snapshot?.UsageToday ?? default;
            return $"{Formatting.Tokens(u.Fresh)} uncached · {Formatting.Tokens(u.Output)} out";
        }
    }
    /// <summary>The snapshot's warnings (billing, ticket files and the like); empty before the first one.</summary>
    public IReadOnlyList<string> Warnings => snapshot?.Warnings ?? [];
    /// <summary>The warnings that aren't the mesh doctor's, which have their own Mesh heading (M.ORCH-T2731).</summary>
    public IReadOnlyList<string> WorkspaceProblems => [.. Warnings.Where(w => Orchestrator.Mesh.MeshDoctor.VerdictOf(w) is null)];
    /// <summary>The snapshot has workspace problems to show.</summary>
    public bool HasWarnings => WorkspaceProblems.Count > 0;

    /// <summary>The count of them: not only ticket files go wrong (billing, the approvals' move into the ticket
    /// database), and calling every one a ticket file problem sent you looking in the wrong place (M.ORCH-T465).</summary>
    public string WarningsText => WarningLine(WorkspaceProblems.Count);

    internal static string WarningLine(int count) =>
        count == 1 ? "1 problem reading the workspace, hover for details" : $"{count} problems reading the workspace, hover for details";

    private bool isLoading;

    /// <summary>True until the first refresh finishes, either way (a failure shows in the status message): the full-screen
    /// loader covers the dashboard until then, so it never shows empty or half-filled panels (M.ORCH-T184).</summary>
    public bool IsLoading { get => isLoading; private set => Set(ref isLoading, value); }

    private bool ticketsLoading;

    /// <summary>True while the loader was lifted before the first refresh finished (M.ORCH-T1936): the ticket database held it
    /// past the FirstLoadWaitSeconds setting (a pegged database kept the loader up 20 minutes, M.ORCH-T1922), so the dashboard
    /// shows and says tickets are loading until that refresh lands and fills it in.</summary>
    public bool TicketsLoading
    {
        get => ticketsLoading;
        private set
        {
            if (ticketsLoading == value) return;
            Set(ref ticketsLoading, value);
            Raise(nameof(TicketsLoadingText));
        }
    }

    /// <summary>The menu bar's "tickets loading" readout (M.ORCH-T1936); empty once the first refresh is in.</summary>
    public string TicketsLoadingText => TicketsLoadingLine(TicketsLoading);

    internal static string TicketsLoadingLine(bool loading) => loading ? "Tickets loading…" : "";

    /// <summary>Whether the first snapshot is still to land, loader up or lifted early (M.ORCH-T1936): what --start and --show wait on.</summary>
    private bool FirstSnapshotPending => IsLoading || TicketsLoading;

    /// <summary>Lifts the first load's loader once the FirstLoadWaitSeconds setting has passed with the refresh still reading
    /// (M.ORCH-T1936); the refresh itself carries on, and its finally clears <see cref="TicketsLoading"/>.</summary>
    private async Task LiftLoaderAfterWaitAsync()
    {
        try
        {
            var wait = await Task.Run(() => OrchestratorSettings.FirstLoadWait(store.TryLoadSettings(out var s) ? s : null));
            await Task.Delay(wait);
            if (!IsLoading) return;
            TicketsLoading = true;
            IsLoading = false;
            OrchestratorLog.For("Dashboard").Warning("The first refresh passed {Seconds}s; the dashboard shows while tickets load", wait.TotalSeconds);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "lifting the loader early failed");
        }
    }

    /// <summary>The one refresh every tab shares (M.ORCH-T613): a login's tab asks the global login's, which builds the
    /// workspace's snapshot once, keeps a tab per login, and hands each its own view of it.</summary>
    public Task RefreshAsync() => RefreshPassAsync(null);

    /// <summary>One pass of <see cref="RefreshAsync"/>; <paramref name="done"/>, when given, completes once this pass has
    /// applied what it read (before any follow-up it starts), so the callers that queued it read the fresh plan.</summary>
    private async Task RefreshPassAsync(TaskCompletionSource? done)
    {
        if (root is not null)
        {
            await root.RefreshAsync();
            done?.TrySetResult();
            return;
        }
        // One asked for mid-refresh (a snapshot the status stream just announced, M.ORCH-T854) runs once this one is done,
        // rather than being dropped until the next push; and while a pushed snapshot's figures are being laid over the last
        // read (ApplyFiguresAsync), whose background read writes the same accountsRead/ParentsRead fields (M.ORCH-T1977).
        // The caller waits for that queued pass rather than returning at once, so what it reads next (the Inbox's Work it
        // now reads the plan) is the refreshed one, not the one before its change (M.ORCH-T1977).
        if (refreshing || applyingFigures)
        {
            refreshQueued = true;
            await (queuedPass ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            done?.TrySetResult();
            return;
        }
        refreshing = true;
        // The first load never waits without limit on the ticket database (M.ORCH-T1936): past the setting the loader lifts.
        if (IsLoading) _ = LiftLoaderAfterWaitAsync();
        // The digest of the rest of the snapshot the stream last said (M.ORCH-T872): the published file read now holds at least it.
        var rest = restWanted;
        try
        {
            var clock = Stopwatch.StartNew();
            var dirs = OwnLoginDirs();
            IReadOnlyList<Member> readMembers = [];
            (Snapshot, SchedulePlan, IReadOnlyDictionary<string, string>)? planned = null;
            var globalTab = tab;
            ScopedViews? views = null;
            var (next, tabs, nextOrgs, driveReads, ram, allocatePausedNow) = await BuiltAfterChanges(() => Task.Run(() =>
            {
                var built = aggregator.Refresh();
                // Each login's name and color, read with the snapshot, off the UI thread; and the organization's members, so
                // every one has its tab, one not signed in here yet a tab to sign in from (M.ORCH-T615, M.ORCH-T670); and the orgs,
                // which person tabs each one's switcher shows (M.ORCH-T655).
                IReadOnlyList<Member> members = [];
                try { members = MemberRoster.Load(aggregator.Db); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException) { }
                readMembers = members;
                var orgDirectory = aggregator.Db.TryLoadOrgs();
                // The API key's person (M.ORCH-T906): its tab is "signed in" while the Vault holds a Claude key.
                var hasKey = false;
                string? keyTail = null;
                try { keyTail = aggregator.BillingSwitch.KeyTail; hasKey = keyTail is not null; }
                catch (Exception ex) when (ex is not OutOfMemoryException) { }
                lastApiKey = hasKey;
                lastApiKeyTail = keyTail;
                // The menu bar's own host readout (M.ORCH-T1499): every local drive's free space and RAM load, not any
                // login's, reused from the same cheap stat calls the disk-space and memory alerts already read
                // (M.ORCH-T471/M.ORCH-T1494). Each ready local drive, fixed or removable, found anew (M.ORCH-T2169, M.ORCH-T2687), not a fixed list, so one
                // added or removed later just appears or disappears.
                var driveReads = HostStatsModel.ReadDrives();
                var ram = HostStatsModel.ReadRam();
                // The master switch for /allocate (M.ORCH-T1491): only a setting that was read and is off shows the banner.
                var settingsRead = store.TryLoadSettings(out var settingsNow);
                var paused = settingsRead && !settingsNow.Allocate;
                // Members whose until date has passed (M.ORCH-T1401): kept on the tree, marked lapsed (only disabled hides one, M.ORCH-T1952).
                var lapsed = MemberUntil.Lapsed(settingsNow?.MemberUntil, DateTime.Now);
                // On the host, the org members connected to it now (hub phase 1, M.ORCH-T1640): the menu bar's chip.
                connectedMembersRead = ConnectedMembersNow(settingsNow);
                // The mesh's machine x login grid (M.ORCH-T2593): read in the background when due.
                if (settingsRead && settingsNow is not null) MeshTick(settingsNow);
                // On a member's PC, consent requests on their own CLIs on the host (hub phase 2, M.ORCH-T1641): toasts.
                consentsRead = ConsentsNow(settingsNow);
                // The checkouts here a peer's push couldn't fast-forward (M.ORCH-T3356): the notifications icon's notice.
                ReadStaleCheckouts();
                // The machines waiting to join the mesh on this node's codes (M.ORCH-T3781): the notifications icon's notice.
                ReadPendingJoins();
                // What ApplyAccounts shows, read here rather than on the UI thread (M.ORCH-T1735).
                accountsRead = ReadAccounts(built.Account, DateTime.UtcNow);
                AllTerminals.ParentsRead = ReadParents();
                planned = PlanOffUi(built);
                // The owner inbox (M.ORCH-T1689): everything waiting on the owner, from the snapshot and plan just made.
                if (InboxNow(built, planned?.Item2, settingsNow) is { } inbox) inboxRead = inbox;
                // The saved plans (M.ORCH-T1826): the markdown files under docs\plans in the workspace and each repo just read.
                plansRead = PlansNow(built, settingsNow);
                // Each login's agents (M.ORCH-T1747): the agents table, spread over the tabs when they're applied.
                if (AgentsNow() is { } agents) agentsRead = agents;
                var loginTabsRead = LoginScope.Tabs(built, dirs, members, hasKey, lapsed);
                // Each tab's view, cut here rather than on the UI thread (M.ORCH-T2195).
                views = CutViews(built, loginTabsRead, globalTab, orgDirectory);
                return (built, loginTabsRead, orgDirectory, driveReads, ram, paused);
            }), () => localChanges);
            precomputedPlan = planned;
            await ApplyTabsAsync(next, tabs, nextOrgs, views);
            using (MindAttic.Orchestrator.Term.Wpf.UiStallProbe.Doing("a refresh: applying what it read"))
            {
                // The memory guard's level (M.ORCH-T1498): the daemon's, stepped, as the snapshot's pace carries it; else this process's own.
                // And the disk floor's hold (M.ORCH-T1692): the daemon's, as the snapshot's pace carries it; else this process's own.
                SetHostStats(driveReads, ram, next.Pace?.Memory ?? MemoryGuard.Shared.Last, allocatePausedNow, next.Pace?.Disk ?? DiskGuard.Shared.Last);
                ApplyInbox();
                ApplyPlans();
                ApplyStaleCheckouts();
                ApplyPendingJoins();
                // What a pushed snapshot's figures are laid over until the next read (M.ORCH-T872).
                (lastMembers, lastOrgs, restShown) = (readMembers, nextOrgs, rest);
            }
            await TickAllocateAsync(next);
            using (MindAttic.Orchestrator.Term.Wpf.UiStallProbe.Doing("a refresh: clearing its failure messages"))
                foreach (var tab in LoginTabs)
                    if (tab.StatusMessage.StartsWith("Refresh failed:", StringComparison.Ordinal)) tab.StatusMessage = "";
            // Found dead (bughunt, M.ORCH-T1538): clock was started and never read, so a slow refresh never left a trace.
            if (clock.Elapsed > SlowRefreshThreshold)
                OrchestratorLog.For("Dashboard").Warning("A refresh took {Ms}ms", clock.ElapsedMilliseconds);
        }
        // Any failure is shown and retried next tick: this runs from an async void timer, so an escaped exception would
        // close the dashboard, and with it allocate and rl-status.json if this window holds the lease.
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            foreach (var tab in LoginTabs) tab.StatusMessage = $"Refresh failed: {ex.Message}";
            OrchestratorLog.For("Dashboard").Error(ex, "refresh failed");
        }
        finally
        {
            // The first time, keep the loader up until the dashboard behind it has been laid out (layout runs at Render
            // priority, ahead of Loaded), so it lifts on a finished window rather than one still drawing (M.ORCH-T200).
            if (IsLoading && System.Windows.Application.Current?.Dispatcher is { } ui && ui.CheckAccess())
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
            refreshing = false;
            IsLoading = false;
            TicketsLoading = false;
            done?.TrySetResult();
        }
        await RunQueuedRefreshAsync();
    }

    /// <summary>Runs the refresh asked for while a refresh or a figures pass ran (M.ORCH-T1977), if one was and neither still
    /// runs, completing the callers waiting on it once that pass has applied its read.</summary>
    private async Task RunQueuedRefreshAsync()
    {
        if (!refreshQueued || refreshing || applyingFigures) return;
        refreshQueued = false;
        var waiting = queuedPass ?? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        queuedPass = null;
        try { await RefreshPassAsync(waiting); }
        finally { waiting.TrySetResult(); }
    }

    /// <summary>What the callers that hit a running refresh await (M.ORCH-T1977): completed when the queued pass has run.</summary>
    private TaskCompletionSource? queuedPass;

    /// <summary>Whether the Vault held a Claude key at the last read (M.ORCH-T906): the API key's person tab's "signed in",
    /// reused when the stream's figures are laid over the last read.</summary>
    private bool lastApiKey;

    /// <summary>The Vault key's last four characters at the last read (M.ORCH-T1816), null with no key: the API key's row
    /// shows them so it's clear which key is billed.</summary>
    private volatile string? lastApiKeyTail;

    /// <summary>A refresh was asked for while one ran.</summary>
    private bool refreshQueued;

    /// <summary>The digest of the repos this tab's cards were last built from (M.ORCH-T2195); null when not known.</summary>
    private string? appliedReposKey;

    /// <summary>How long a refresh may take before it's logged (M.ORCH-T1538): generous, so only a real stall is noisy.</summary>
    private static readonly TimeSpan SlowRefreshThreshold = TimeSpan.FromSeconds(5);

    /// <summary>Counts the changes made here that a snapshot reads back (a billing switch, a priority bump).</summary>
    private int localChanges;

    /// <summary>A change made here is in every snapshot built from now on.</summary>
    private void NoteLocalChange() => Root.localChanges++;

    /// <summary>
    /// A snapshot built after the last change made here: one whose build began before a billing switch or a bump landed read
    /// the old mode or priority, and applied after it snapped the toggle and the header back to the old billing, or the row
    /// back to its old place, until the next refresh (M.ORCH-T462). Built again then, a few times at most.
    /// </summary>
    internal static async Task<T> BuiltAfterChanges<T>(Func<Task<T>> build, Func<int> changes, int tries = 3)
    {
        while (true)
        {
            var before = changes();
            var built = await build();
            if (changes() == before || --tries <= 0) return built;
        }
    }

    /// <summary>This tab's view of the workspace's snapshot <paramref name="all"/>: <paramref name="next"/>, the part on its login.
    /// <paramref name="reposKey"/>, when known, digests <paramref name="next"/>'s repos (M.ORCH-T2195): the same as the last
    /// applied, the repo cards are left as they are and only their "ago" labels move to the snapshot's time. Between its steps
    /// it gives the UI thread's turn up whenever <paramref name="slices"/>' budget is spent (M.ORCH-T3013).</summary>
    private async Task ApplyAsync(Snapshot all, Snapshot next, string? reposKey, UiSlices slices)
    {
        full = all;
        var first = snapshot is null;
        var reposSame = !first && reposKey is not null && reposKey == appliedReposKey;
        appliedReposKey = reposKey;
        if (reposSame)
            foreach (var tile in tiles.Values.ToList())
            {
                tile.Tick(next.TakenUtc);
                await slices.Check();
            }
        else
        {
            foreach (var repo in next.Repos)
            {
                if (!tiles.TryGetValue(repo.Name, out var tile)) tiles[repo.Name] = tile = new RepoTileViewModel(repo.Name);
                var before = first ? (RepoState?)null : tile.State;
                tile.Update(repo, next.TakenUtc);
                if (before == RepoState.Working && repo.State == RepoState.Waiting)
                    Toasts.Insert(0, new ToastViewModel($"{repo.Name} needs you", "The agent finished its turn and is waiting.", Palette.Waiting, tile));
                await slices.Check();
            }
            foreach (var gone in tiles.Keys.Except(next.Repos.Select(r => r.Name), StringComparer.OrdinalIgnoreCase).ToList())
            {
                if (tiles[gone] == Selected) Selected = null;
                tiles.Remove(gone);
            }
        }
        snapshot = next;
        using (Probe("SyncLiveActivity")) SyncLiveActivity(next);
        await slices.Check();
        if (!reposSame) Regroup();
        await slices.Check();
        using (Probe("ApplyPhases")) ApplyPhases(next);
        await slices.Check();
        using (Probe("ApplyBilling")) ApplyBilling(next);
        using (Probe("ApplyAccounts")) ApplyAccounts(all, DateTime.UtcNow);
        await slices.Check();
        // Who's out of room is read with the roster, just above (M.ORCH-T668).
        if (IsGlobalTab)
        {
            using (Probe("ApplyUserTickets")) ApplyUserTickets();
            await slices.Check();
            // Each terminal learns its CLI and follows it to the login it runs on (M.ORCH-T810).
            using (Probe("AllTerminals.Update")) AllTerminals.Update(all);
            await slices.Check();
            // Shared toasts (M.ORCH-T3118) expire here too, with none of their rows changing.
            QueueSharedToasts();
        }
        // After the phases' own toasts (pace, budget, stuck, audit, Needs you), or they'd go past the cap (M.ORCH-T340).
        PruneToasts(Toasts, DateTime.UtcNow);
        Raise(nameof(WorkingCount)); Raise(nameof(WaitingCount)); Raise(nameof(HostCount));
        Raise(nameof(TicketCount)); Raise(nameof(RepoCount)); Raise(nameof(TokensToday));
        await slices.Check();
        Raise(nameof(TokensDetail)); Raise(nameof(Warnings)); Raise(nameof(WorkspaceProblems)); Raise(nameof(HasWarnings)); Raise(nameof(WarningsText));
        Raise(nameof(TabTrailing)); Raise(nameof(TabTip)); Raise(nameof(TabHoverTip)); Raise(nameof(CliTooltipDelayMs));
        Raise(nameof(LoginTreeGutter));
    }

    /// <summary>Names a step of this tab's apply for the stall probe (M.ORCH-T3443), so a stall in it says which step, not only which tab.</summary>
    private static MindAttic.Orchestrator.Term.Wpf.UiStallProbe.Scope Probe(string step) =>
        MindAttic.Orchestrator.Term.Wpf.UiStallProbe.Doing($"applying a refresh to the tabs: {step}");

    /// <summary>The most toasts shown at once; the oldest (last) go first (<see cref="DashboardTimings.MaxToasts"/>, a setting: M.ORCH-T3194).</summary>
    internal static int MaxToasts => DashboardTimings.MaxToasts;

    /// <summary>Drops toasts past their lifetime (two minutes unless set), those whose repo is no longer waiting on you,
    /// and then the oldest past <see cref="MaxToasts"/>.</summary>
    internal static void PruneToasts(IList<ToastViewModel> toasts, DateTime nowUtc)
    {
        // A shared toast (M.ORCH-T3118) isn't dropped for its repo here: that repo's state on this machine says nothing about the node that raised it.
        foreach (var stale in toasts.Where(t => nowUtc - t.CreatedUtc > (t.Lifetime ?? ToastLifetime) ||
                                                t is { IsShared: false, Target.State: not RepoState.Waiting }).ToList())
            toasts.Remove(stale);
        while (toasts.Count > MaxToasts) toasts.RemoveAt(toasts.Count - 1);
    }

    /// <summary>Which groups show: a non-empty group in the focus (All shows every one), and Quiet only unfocused and
    /// only with Show quiet ticked or a search typed.</summary>
    internal static (bool Waiting, bool Working, bool Tickets, bool Quiet) GroupVisibility(
        int waiting, int working, int tickets, int quiet, Focus focus, bool showQuiet, string search) =>
        (waiting > 0 && focus is Focus.All or Focus.Waiting,
         working > 0 && focus is Focus.All or Focus.Working,
         tickets > 0 && focus is Focus.All or Focus.Tickets,
         quiet > 0 && focus is Focus.All && (showQuiet || !string.IsNullOrWhiteSpace(search)));

    /// <summary>A section's cards in <paramref name="sort"/>'s order: by name, or most open tickets first and then by name.</summary>
    internal static IEnumerable<RepoTileViewModel> Sorted(IEnumerable<RepoTileViewModel> tiles, string sort) =>
        (sort == SortByTickets ? tiles.OrderByDescending(t => t.OpenTicketCount) : tiles.OrderBy(_ => 0))
            .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase);

    private void Regroup()
    {
        var visible = tiles.Values.Where(t => t.Matches(Search)).ToList();
        // Needs you keeps longest wait first whatever the sort: the one waiting longest is the one to answer next.
        Waiting.Tiles.ReorderTo([.. visible.Where(t => t.State == RepoState.Waiting)
            .OrderBy(t => t.Status?.LastActivityUtc ?? DateTime.MaxValue)]);
        Working.Tiles.ReorderTo([.. Sorted(visible.Where(t => t.State == RepoState.Working), RepoSort)]);
        Tickets.Tiles.ReorderTo([.. Sorted(visible.Where(t => t.State == RepoState.Dormant && t.OpenTicketCount > 0), RepoSort)]);
        Quiet.Tiles.ReorderTo([.. Sorted(visible.Where(t => t.State == RepoState.Dormant && t.OpenTicketCount == 0), RepoSort)]);

        (Waiting.IsVisible, Working.IsVisible, Tickets.IsVisible, Quiet.IsVisible) =
            GroupVisibility(Waiting.Count, Working.Count, Tickets.Count, Quiet.Count, Focus, ShowQuiet, Search);
        foreach (var g in Groups) g.Touch();
        Raise(nameof(IsEmpty));
    }

    /// <summary>No section shows anything: nothing matches the search and focus.</summary>
    public bool IsEmpty => Groups.All(g => !g.IsVisible);

    private void Select(RepoTileViewModel? tile) => Selected = Selected == tile ? null : tile;

    private async Task StartSessionAsync()
    {
        if (Selected is null) return;
        // What Start was pressed with: a sign-in first can take minutes, and the selection may change meanwhile.
        await StartSessionAsync(Selected, Provider, Login, string.IsNullOrWhiteSpace(Prompt) ? null : Prompt);
    }

    /// <summary>
    /// <c>MindAttic.Orchestrator.Wpf.exe --start &lt;repo&gt;</c> (M.ORCH-T767, the Tickets desktop's Repos tab Start link): on the global
    /// login's tab, once the first snapshot is in, a Claude CLI in that repo the way Start opens one on Auto (the login picker
    /// and its cutoffs, never a member's own seat, the API key only while API billing is on). Only a repo the workspace has
    /// starts; anything else is refused and said in the status line.
    /// </summary>
    public async Task StartRepoAsync(string name)
    {
        if (root is not null) { await root.StartRepoAsync(name); return; }
        SelectedTab = this;
        for (var waited = 0; FirstSnapshotPending && waited < 600; waited++) await Task.Delay(100);
        var log = OrchestratorLog.For("Dashboard");
        if (StartTarget(name, tiles) is not { } tile)
        {
            log.Warning("--start {Repo}: not a repo in the workspace; nothing started", name);
            StatusMessage = $"Not started: {name} isn't a repo in the workspace.";
            return;
        }
        log.Information("--start {Repo:l}: starting a CLI", tile.Name);
        await StartSessionAsync(tile, "Claude", AutoLogin, null);
    }

    /// <summary>The workspace repo <paramref name="name"/> names, by its own name: a plain repo name (<see cref="StartRequest.IsRepoName"/>)
    /// with a folder; null for anything else.</summary>
    internal static RepoTileViewModel? StartTarget(string name, IReadOnlyDictionary<string, RepoTileViewModel> known) =>
        StartRequest.IsRepoName(name) && known.GetValueOrDefault(name) is { HasFolder: true } tile ? tile : null;

    private async Task StartSessionAsync(RepoTileViewModel tile, string kind, string login, string? text)
    {
        if (await StartSessionAsync(tile.Name, tile.Path, kind, login, text) && Selected == tile) Prompt = "";
    }

    /// <summary>Opens a <paramref name="kind"/> CLI for the repo <paramref name="name"/> at <paramref name="path"/> on this tab's
    /// login (or a free one); true once it's asked to start.</summary>
    private async Task<bool> StartSessionAsync(string name, string path, string kind, string login, string? text)
    {
        string? configDir = null;
        string? email = null;
        var on = login;
        if (kind == "Claude" && ScopeEmail is { } own)
        {
            // Locked (M.ORCH-T2125): a locked login can't open a new CLI, only reattach to one already running.
            if (IsLocked(store, own, IsApiKeyTab))
            {
                StatusMessage = $"Not started: {own} is locked.";
                return false;
            }
            // This tab's login (M.ORCH-T613): the CLI opens on it, and shows on this tab.
            if (await OwnLoginDirAsync(own, m => StatusMessage = m) is not { } dir) return false;
            configDir = dir;
            email = own;
            on = TabTitle;
        }
        else if (kind == "Claude" && login == AutoLogin)
        {
            // Auto (M.ORCH-T605): a free per-CLI login (never the global one, a member's own seat); held for this tab so the next Start goes elsewhere.
            var now = DateTime.UtcNow;
            IReadOnlyList<WeeklyAllowance> allowances;
            IReadOnlyList<UsageCutoff> cutoffs;
            try { (allowances, cutoffs) = await Task.Run(() => (WeeklyAllowances.Active(store, now), UsageCutoffs.Load(store))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Data.Common.DbException)
            {
                StatusMessage = $"Not started: couldn't read the usage cutoffs ({ex.Message}).";
                return false;
            }
            var auto = new LoginPicker(accountDirs) { Settings = shownSettings, Allowances = () => allowances, Cutoffs = () => cutoffs }.ForNewTab(kind, autoLogin: true, now, out _, weeklyStopPercent);
            configDir = auto?.Directory;
            if (auto is null && full?.Billing?.Mode != MindAttic.Orchestrator.Billing.BillingModes.Api)
            {
                // Never the global login, a member's own seat (M.ORCH-T747): the API key when billing is on, else it waits.
                StatusMessage = "No login of its own has room and API billing is off: not started on the global login. Pick a login's tab, or switch API billing on.";
                return false;
            }
            email = auto?.Email;
            on = email ?? GlobalLogin;
        }
        // Short of RAM (M.ORCH-T1496) a CLI you start yourself asks first; automated starts are simply held.
        if (MindAttic.Orchestrator.Activity.NodeAdmission.StartHeld(store.LoadSettings()) is { } low
            && MindAttic.Components.Wpf.Controls.MaMessageBox.Show(System.Windows.Application.Current?.MainWindow,
                low + " Another CLI can push it into paging, which grows the pagefile until the disk is full.",
                "Start a CLI anyway?", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning,
                System.Windows.MessageBoxResult.No) != System.Windows.MessageBoxResult.Yes)
        {
            StatusMessage = $"Not started: {low}";
            return false;
        }
        // Under the disk floor (M.ORCH-T1692) it's refused outright, with why: a full drive has no "anyway". Read off the UI
        // thread, since under the floor the guard runs a self-cleanup first; the daemon's hold (the snapshot's pace) counts too.
        var settingsForStart = store.LoadSettings();
        var heldByDaemon = full?.Pace?.Disk is not null;
        if (await Task.Run(() => DiskGuard.Shared.Observe(settingsForStart, DateTime.UtcNow, heldByDaemon)?.Why) is { } diskFull)
        {
            StatusMessage = $"Not started: {diskFull}.";
            return false;
        }
        // Embedded (M.ORCH-T1730), not a Windows Terminal tab scanned for and tracked afterward: it's a dashboard tab the
        // moment it's asked for, not "within a few seconds".
        var error = OpenTerminal(control.RepoPaneRequest(name, path, kind, text, configDir, email));
        StatusMessage = error ?? $"Opened a {kind} tab for {name}" + (configDir is null ? "" : $" on {on}'s own login") + ".";
        return error is null;
    }

    /// <summary>
    /// <paramref name="email"/>'s own login folder, signed in and made ready for a CLI to start on; null, with why said through
    /// <paramref name="say"/>, when it can't be. A login signed out since its tab opened gets its own sign-in first (M.ORCH-T610),
    /// in a private window of its own browser profile, and the CLI opens once the folder is signed in as that account.
    /// </summary>
    private async Task<string?> OwnLoginDirAsync(string email, Action<string> say)
    {
        var dir = accountDirs.For(email);
        // A login's .claude.json can run to megabytes: read off the UI thread.
        if (!await Task.Run(() => dir.SignedIn))
        {
            say($"{dir.Email} isn't signed in yet: sign in as {dir.Email} in the browser window that opens, and the tab opens on it.");
            if (!await SignInOwnAsync(dir.Email) || !await Task.Run(() => dir.SignedIn))
            {
                say($"No tab opened: {dir.Email} isn't signed in as itself. {AccountsMessage}");
                return null;
            }
        }
        try { await Task.Run(() => accountDirs.Prepare(dir)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            say($"Couldn't prepare {email}'s login: {ex.Message}");
            return null;
        }
        return dir.Directory;
    }
}
