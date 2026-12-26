using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Status;

namespace MindAttic.SideBar.Ui.Dashboard;

/// <summary>
/// The dashboard's root UI-neutral model (M.ORCH-T3679): the settings store, the dispatch lease, the status aggregator and session
/// control every login's tab shares, the apps heard on the bus, and the shared UI state's follower, with every change it reports
/// posted through its <see cref="IUiScheduler"/>. The WPF MainViewModel holds one on its global login's tab; UiHost hosts one on
/// a <see cref="ThreadPoolUiScheduler"/>. It knows no transport: what it holds is published by whoever hosts it.
/// </summary>
public sealed class DashboardModel : IUiSliceSource
{
    private MeshUiFollower? meshUi;
    private Presence.PresenceModel? presence;
    private Presence.ExpansionModel? expansion;
    private Presence.LockSyncModel? locks;
    private DashboardCommands? commands;
    private Notices.NoticesModel? notices;
    private Prompts.PromptsModel? prompts;
    private bool meshUiOffline;
    private Plans.RoadmapWatch? roadmap;
    private readonly CancellationTokenSource stopping = new();
    private int state;
    private Action? sliceChanged;

    /// <summary>A model posting to <paramref name="scheduler"/>, over <paramref name="store"/> (the default store when null) and
    /// <paramref name="options"/> (loaded when null).</summary>
    public DashboardModel(IUiScheduler scheduler, JsonStore? store = null, OrchestratorOptions? options = null)
    {
        Scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        Store = store ?? new JsonStore();
        Lease = new DispatchLease(Store.Directory, db: Store.Db);
        // The daemon alone writes the pace and holds the lease (M.ORCH-T5046); the model only shows what it publishes.
        Aggregator = new StatusAggregator(options ?? OrchestratorOptions.Load(), Store, new RateLimitStatusWriter { Db = Store.Db }, Lease) { Follower = true };
        Control = new SessionControl(Aggregator.Options);
        Logins = new(scheduler);
        Orgs = new(Store);
        TicketTree = new(Aggregator.Options.WorkspaceRoot, session => Tabs.Get(session)?.Node);
    }

    /// <summary>Where the model's reported changes run.</summary>
    public IUiScheduler Scheduler { get; }

    /// <summary>The settings store every login's tab shares.</summary>
    public JsonStore Store { get; }

    /// <summary>The dispatch lease, shared with the headless daemon, which alone holds it, dispatches allocate and writes
    /// rl-status.json (M.ORCH-T112, M.ORCH-T5046); the model never takes it (<see cref="StatusAggregator.Follower"/>).</summary>
    public DispatchLease Lease { get; }

    /// <summary>The one status aggregator the refresh reads through.</summary>
    public StatusAggregator Aggregator { get; }

    /// <summary>Starts, stops and opens sessions.</summary>
    public SessionControl Control { get; }

    /// <summary>The apps heard listening on the bus (M.ORCH-T879).</summary>
    public AppPresences Presences { get; } = new();

    /// <summary>Every login's CLI tabs, their order and status, and the moves in flight (M.ORCH-T3680, fed by the WPF tab strip,
    /// M.ORCH-T3778). A host sharing its moves with code outside the model hands its own <see cref="Tabs.PendingMoveSet"/> in.</summary>
    public Tabs.TabsModel Tabs { get; init; } = new();

    private Tabs.TabsFeed? tabsFeed;

    /// <summary>The tabs <see cref="TabsFeed"/> reads beside each login cards pass (M.ORCH-T4046): this machine's hosted CLIs by
    /// default; a test hands in its fixture, and null from it keeps the last strip.</summary>
    public Func<Logins.LoginCardsRead, DateTime, IReadOnlyList<Tabs.LoginTabs>?>? ReadTabs { get; init; }

    /// <summary>Mirrors this machine's hosted CLIs into <see cref="Tabs"/> after each pass of <see cref="LoginsFeed"/> once started
    /// (M.ORCH-T4046), so a host with no WPF publishes the tabs slice live; UiHost starts it, made on first use.</summary>
    public Tabs.TabsFeed TabsFeed => LazyInitializer.EnsureInitialized(ref tabsFeed,
        () => new(this, ReadTabs ?? Dashboard.Tabs.TabsFeed.Reader()));

    /// <summary>Quick save and load and the session-restore marks (M.ORCH-T3690).</summary>
    public Sessions.SessionsModel Sessions { get; } = new();

    /// <summary>The saved plans and the Roadmap's done share (M.ORCH-T3686), the whole dashboard's; WPF's root tab shows this one.</summary>
    public Plans.PlansModel Plans { get; } = new();

    /// <summary>Reads the Roadmap into <see cref="Plans"/> while the model runs (M.ORCH-T4022), so the phases slice is live with
    /// no WPF; poke it when a ticket changes.</summary>
    public Plans.RoadmapWatch Roadmap => roadmap ??= new(Plans, Scheduler, Aggregator.Options.WorkspaceRoot);

    /// <summary>The host readout (M.ORCH-T3688): this machine's drives and RAM and every mesh node's RAM and CPU (M.ORCH-T3775).</summary>
    public Live.HostStatsModel HostStats { get; } = new();

    private Live.HostStatusFeed? hostStatusFeed;

    /// <summary>What <see cref="HostStatusFeed"/> reads of this machine beside each login cards pass (M.ORCH-T4046): its drives,
    /// RAM and guards by default; a test hands in its fixture, and null from it keeps the last readings.</summary>
    public Func<Logins.LoginCardsRead, DateTime, Live.HostStatusRead?>? ReadHostStatus { get; init; }

    /// <summary>Works out <see cref="HostStats"/> and <see cref="Billing"/> in Core after each pass of <see cref="LoginsFeed"/> once
    /// started (M.ORCH-T4046), so a host with no WPF publishes the hostStats and billing slices live; UiHost starts it.</summary>
    public Live.HostStatusFeed HostStatusFeed => LazyInitializer.EnsureInitialized(ref hostStatusFeed,
        () => new(this, ReadHostStatus ?? Live.HostStatusFeed.Reader(Store.Db)));

    /// <summary>The login cards and their usage charts (M.ORCH-T3681), changed on the scheduler.</summary>
    public Logins.LoginCardsModel Logins { get; }

    private Logins.LoginCardsFeed? loginsFeed;

    /// <summary>What each pass of <see cref="LoginsFeed"/> reads (M.ORCH-T4020): this model's stores by default; a test hands in
    /// its fixture, and null from it skips the pass.</summary>
    public Func<DateTime, Logins.LoginCardsRead?>? ReadLoginCards { get; init; }

    /// <summary>Works out <see cref="Logins"/> in Core every poll interval once started (M.ORCH-T4020), so a host with no WPF
    /// publishes the logins and charts slices live; UiHost starts it, made on first use.</summary>
    public Logins.LoginCardsFeed LoginsFeed => LazyInitializer.EnsureInitialized(ref loginsFeed,
        () => new(this, ReadLoginCards ?? (now => Dashboard.Logins.LoginCardsFeed.Read(this, now))));

    /// <summary>How <see cref="FollowStatusAsync"/> follows the daemon's status stream (M.ORCH-T4051): the status pipe by default, every
    /// kind going to <see cref="Bus"/>; a test hands in its own, which gets the meter readings only, and one that returns at once
    /// follows nothing.</summary>
    public Func<Action<StatusMessage>, CancellationToken, Task>? FollowStatus { get; init; }

    /// <summary>The bus topics the feeds' <see cref="PushedRead"/>s follow (M.ORCH-T5727): signalled by <see cref="Bus"/>, and by what this
    /// process publishes itself while the model runs.</summary>
    public PushedTopics Topics { get; } = new();

    private StatusBus? bus;

    /// <summary>What the model does with each kind of the daemon's stream: a status message's meter readings are laid over the login
    /// cards (<see cref="Dashboard.Logins.LoginCardsFeed.ApplyStatus"/>, M.ORCH-T4051), and a peer's <c>mesh-ui</c> hint catches
    /// <see cref="MeshUi"/>'s replica up at once rather than at <see cref="MeshFeed"/>'s next read (M.ORCH-T4097), as WPF's window does,
    /// and the daemon's Flow counters go to <see cref="Flow.DaemonFlow.Process"/> (M.ORCH-T4487). Each <c>changed</c> notice, and each kind
    /// none is sent for, signals its topic on <see cref="Topics"/> (M.ORCH-T5727).</summary>
    public StatusBus Bus => LazyInitializer.EnsureInitialized(ref bus, () =>
    {
        var made = new StatusBus();
        foreach (var kind in (string[])[StatusMessage.State, StatusMessage.Usage, StatusMessage.Snapshot, StatusMessage.Heartbeat])
            made.On<StatusMessage>(kind, (e, m) => LoginsFeed.ApplyStatus(StatusMessage.From(e, m)), StatusMessage.Version);
        made.On<Flow.DaemonFlow.Report>(Flow.DaemonFlow.ReportKind, (_, report) => Flow.DaemonFlow.Process.Take(report), Flow.DaemonFlow.Version);
        made.On<ChangeNotice>(AppBus.Changed, (_, notice) => Topics.Take(notice), ChangeBus.Version);
        // Only that one came matters, whatever its payload's version.
        foreach (var kind in PushedTopics.Unnumbered) made.On<object>(kind, (e, _) => Topics.Signal(e.Kind), int.MaxValue);
        return made.On<Term.MeshPokeEvent>(Term.MeshPokeBus.UiKind, (_, hint) => MeshUi.Hinted(hint.Rev, hint.Epoch), Term.MeshPokeBus.Version);
    });

    /// <summary>Follows the daemon's status stream until <paramref name="ct"/> is cancelled, handing each message to <see cref="Bus"/>;
    /// UiHost runs it while it hosts the model.</summary>
    public Task FollowStatusAsync(CancellationToken ct) =>
        FollowStatus is { } follow ? follow(LoginsFeed.ApplyStatus, ct) : StatusStreamClient.RunAsync(Bus.Dispatch, Topics.Connected, ct);

    /// <summary>The sidebar's machines > logins > CLIs tree (M.ORCH-T3683).</summary>
    public Sidebar.SidebarModel Sidebar { get; } = new();

    private Sidebar.MeshFeed? meshFeed;

    /// <summary>What each read of <see cref="MeshFeed"/> reads (M.ORCH-T4030): the mesh this machine is configured for by default; a
    /// test hands in its fixture, and null from it reads nothing.</summary>
    public Func<DateTime, Sidebar.MeshDashboardRead?>? ReadMesh { get; init; }

    /// <summary>Reads the mesh in Core every mesh read interval once started (M.ORCH-T4030), for the sidebar's other machines and
    /// the login cards' other nodes' readings; UiHost starts it, made on first use.</summary>
    public Sidebar.MeshFeed MeshFeed => LazyInitializer.EnsureInitialized(ref meshFeed,
        () => new(this, ReadMesh ?? Dashboard.Sidebar.MeshFeed.Reader(this)));

    /// <summary>The sidebar's shared expansion while the mesh is read from this machine's config; none for a host handed a fixture
    /// read or outside a mesh, so it makes no shared UI replica.</summary>
    public Mesh.MeshNodeExpansion? MeshExpansion => (ReadMesh is null || SyncMeshUi is not null) && MeshFeed.Last is not null ? Expansion.Nodes : null;

    /// <summary>The ticket-less running sessions (M.ORCH-T3688) as WPF's global tab syncs them.</summary>
    public Live.LiveActivityModel LiveActivity { get; } = new();

    private Live.PlansActivityFeed? plansActivityFeed;

    /// <summary>The plans <see cref="PlansActivityFeed"/> reads beside each login cards pass (M.ORCH-T4026): this model's workspace
    /// by default; a test hands in its fixture, and null from it keeps the last list.</summary>
    public Func<Logins.LoginCardsRead, DateTime, IReadOnlyList<Status.PlanEntry>?>? ReadPlans { get; init; }

    /// <summary>Works out <see cref="Plans"/>' rows and <see cref="LiveActivity"/> in Core after each pass of <see cref="LoginsFeed"/>
    /// once started (M.ORCH-T4026), so a host with no WPF publishes the plans and activity slices live; UiHost starts it.</summary>
    public Live.PlansActivityFeed PlansActivityFeed => LazyInitializer.EnsureInitialized(ref plansActivityFeed,
        () => new(this, ReadPlans ?? Live.PlansActivityFeed.Reader(this)));

    /// <summary>Who every CLI bills (M.ORCH-T3689) as WPF's global tab applies it.</summary>
    public People.BillingModel Billing { get; } = new();

    /// <summary>The assigned work, agents, and repo cards and queue (M.ORCH-T3687) as WPF's global tab works them out.</summary>
    public Work.WorkModel Work { get; } = new();

    private Work.WorkFeed? workFeed;

    /// <summary>What <see cref="WorkFeed"/> reads beside each login cards pass (M.ORCH-T4024): this model's stores by default; a test
    /// hands in its fixture, and null from it skips the pass.</summary>
    public Func<Logins.LoginCardsRead, DateTime, Work.WorkRead?>? ReadWork { get; init; }

    /// <summary>Works out <see cref="Work"/> in Core after each pass of <see cref="LoginsFeed"/> once started (M.ORCH-T4024), so a
    /// host with no WPF publishes the assigned, agents and repos slices live; UiHost starts it, made on first use.</summary>
    public Work.WorkFeed WorkFeed => LazyInitializer.EnsureInitialized(ref workFeed,
        () => new(this, ReadWork ?? Dashboard.Work.WorkFeed.Reader(this)));

    /// <summary>The orgs and the one shown (M.ORCH-T3689), WPF's root tab's.</summary>
    public People.OrgsModel Orgs { get; }

    /// <summary>Every login's Users row and each roster member's credential state (M.ORCH-T3689) as WPF's root tab sets them.</summary>
    public People.UsersModel Users { get; } = new();

    private People.PeopleFeed? peopleFeed;

    /// <summary>What <see cref="PeopleFeed"/> reads beside each login cards pass (M.ORCH-T4025): this model's stores by default; a
    /// test hands in its fixture, and null from it skips the pass.</summary>
    public Func<Logins.LoginCardsRead, DateTime, People.PeopleRead?>? ReadPeople { get; init; }

    /// <summary>Works out <see cref="Users"/> and <see cref="Orgs"/> in Core after each pass of <see cref="LoginsFeed"/> once started
    /// (M.ORCH-T4025), so a host with no WPF publishes the users and orgs slices live; UiHost starts it, made on first use.</summary>
    public People.PeopleFeed PeopleFeed => LazyInitializer.EnsureInitialized(ref peopleFeed,
        () => new(this, ReadPeople ?? Dashboard.People.PeopleFeed.Reader(this)));

    /// <summary>Each repo's ticket hierarchy as each login has it expanded (M.ORCH-T3872), read from the ticket database.</summary>
    public Tickets.TicketTreeModel TicketTree { get; }

    /// <summary>Whether <see cref="Start"/> has run and <see cref="Stop"/> hasn't.</summary>
    public bool IsRunning => Volatile.Read(ref state) == 1;

    /// <summary>Whether the shared UI state's store can't be reached (M.ORCH-T3024); set on the scheduler.</summary>
    public bool MeshUiOffline => meshUiOffline;

    /// <summary>Raised on the scheduler when <see cref="MeshUiOffline"/> changes.</summary>
    public event EventHandler? MeshUiOfflineChanged;

    /// <summary>Raised on the scheduler for each replayed edit the shared store refused.</summary>
    public event EventHandler<MeshUiReplica.Refusal>? MeshUiNotApplied;

    /// <summary>Raised on the scheduler when another machine's later write overwrote an edit made here moments before (M.ORCH-T3026).</summary>
    public event EventHandler<MeshUiReplica.LostEdit>? MeshUiOverwritten;

    /// <summary>What <see cref="MeshUi"/> sends its replica's edits and reads the other nodes' rows through (M.ORCH-T4092): the shared
    /// store by default; a test hands in its fixture, and the sidebar then reads the shared expansion from a fixture mesh read too.</summary>
    public Func<MeshUiReplica, Mesh.Transport.IReplicaSync?>? SyncMeshUi { get; init; }

    /// <summary>The shared UI state as this dashboard holds it, made on first use.</summary>
    public MeshUiFollower MeshUi => LazyInitializer.EnsureInitialized(ref meshUi, NewMeshUi);

    /// <summary>This dashboard's mesh presence and the other nodes' marks (M.ORCH-T3682), made on first use.</summary>
    public Presence.PresenceModel Presence => LazyInitializer.EnsureInitialized(ref presence, () => new(MeshUi, Store));

    private Presence.PresenceFeed? presenceFeed;

    /// <summary>What each pass of <see cref="PresenceFeed"/> reads (M.ORCH-T4074): the other nodes' marks from the shared UI replica
    /// and the last mesh read by default; a test hands in its fixture, and null from it keeps the last slice.</summary>
    public Func<DateTime, Presence.PresenceSlice?>? ReadPresence { get; init; }

    /// <summary>Works out the presence slice in Core after each mesh read and presence row change once started (M.ORCH-T4074), so a
    /// host with no WPF publishes the other nodes' marks live; UiHost starts it, made on first use.</summary>
    public Presence.PresenceFeed PresenceFeed => LazyInitializer.EnsureInitialized(ref presenceFeed,
        () => new(this, ReadPresence ?? Dashboard.Presence.PresenceFeed.Reader(this)));

    /// <summary>The sidebar's shared expanded nodes (M.ORCH-T3682), made on first use.</summary>
    public Presence.ExpansionModel Expansion => LazyInitializer.EnsureInitialized(ref expansion, () => new(MeshUi.Replica, Scheduler));

    /// <summary>The shared lock rows' follower (M.ORCH-T3682), made on first use.</summary>
    public Presence.LockSyncModel Locks => LazyInitializer.EnsureInitialized(ref locks, () => new(MeshUi.Replica, Scheduler));

    /// <summary>The notices, shared toasts, waiting CLIs and inbox rows (M.ORCH-T3684), made on first use; WPF delegates to this one.</summary>
    public Notices.NoticesModel Notices => LazyInitializer.EnsureInitialized(ref notices, () => new(MeshUi.Replica, MeshUi.Tick, Scheduler));

    private Notices.NoticesFeed? noticesFeed;

    /// <summary>What <see cref="NoticesFeed"/> reads beside each login cards pass (M.ORCH-T4055): this machine's notices and the CLIs
    /// asking the person by default; a test hands in its fixture, and null from it keeps the last slices.</summary>
    public Func<Logins.LoginCardsRead, DateTime, Notices.NoticesRead?>? ReadNotices { get; init; }

    /// <summary>Works out the waiting CLIs and the shown notices in <see cref="Notices"/> after each pass of <see cref="LoginsFeed"/>
    /// once started (M.ORCH-T4055), so a host with no WPF publishes the waiting and notices slices live; UiHost starts it.</summary>
    public Notices.NoticesFeed NoticesFeed => LazyInitializer.EnsureInitialized(ref noticesFeed,
        () => new(this, ReadNotices ?? Dashboard.Notices.NoticesFeed.Reader(this)));

    private Notices.InboxFeed? inboxFeed;

    /// <summary>The inbox rows <see cref="InboxFeed"/> reads beside each login cards pass (M.ORCH-T4056): the owner inbox of the pass's
    /// snapshot and plan by default; a test hands in its fixture, and null from it keeps the last rows.</summary>
    public Func<Logins.LoginCardsRead, DateTime, IReadOnlyList<Notices.InboxRow>?>? ReadInbox { get; init; }

    /// <summary>Works out the inbox rows after each pass of <see cref="LoginsFeed"/> and reads the shared toasts as they change and
    /// expire, in <see cref="Notices"/>, once started (M.ORCH-T4056), so a host with no WPF publishes the notifications and inbox
    /// slices live; UiHost starts it.</summary>
    public Notices.InboxFeed InboxFeed => LazyInitializer.EnsureInitialized(ref inboxFeed,
        () => new(this, ReadInbox ?? Dashboard.Notices.InboxFeed.Reader(this)));

    private Notices.ConsentPoll? consents;

    /// <summary>The host's consent requests on this member's CLIs that the default <see cref="ReadInbox"/> lists (M.ORCH-T4063):
    /// <see cref="Consents"/>' poll by default; a test hands in its fixture.</summary>
    public Func<OrchestratorSettings, IReadOnlyList<RemoteConsent>>? ReadConsents { get; init; }

    /// <summary>On a member's PC, the poll of the host's consent requests (M.ORCH-T4063), made on first use; UiHost disposes it
    /// when it stops.</summary>
    public Notices.ConsentPoll Consents => LazyInitializer.EnsureInitialized(ref consents, () => new());

    /// <summary>Every CLI's prompt queue (M.ORCH-T3685), published at the prompts slice, made on first use.</summary>
    public Prompts.PromptsModel Prompts => LazyInitializer.EnsureInitialized(ref prompts, () => new(MeshUi.Replica, Scheduler));

    /// <summary>Every dashboard action as a named, typed command (M.ORCH-T3691), made on first use; the host handles the ones
    /// Core doesn't run.</summary>
    public DashboardCommands Commands => LazyInitializer.EnsureInitialized(ref commands, () => DashboardCommands.For(this));

    string IUiSliceSource.StatePath => Contract.OrchestratorStatePaths.Dashboard;

    object IUiSliceSource.Slice() => new Contract.DashboardSlice(meshUiOffline);

    /// <summary>The model's own state changed (<see cref="MeshUiOffline"/>).</summary>
    event Action? IUiSliceSource.Changed
    {
        add => sliceChanged += value;
        remove => sliceChanged -= value;
    }

    /// <summary>Starts the model; a second call does nothing, and a stopped model can't start again.</summary>
    public void Start()
    {
        var was = Interlocked.CompareExchange(ref state, 1, 0);
        if (was == 2) throw new InvalidOperationException("A stopped dashboard model can't start again.");
        if (was != 0) return;
        StatusInbox.Sending += Topics.Sending;
        _ = Roadmap.WatchAsync(stopping.Token);
    }

    /// <summary>Stops the model and gives up the dispatch lease if it holds it. Safe to call more than once.</summary>
    public void Stop()
    {
        if (Interlocked.Exchange(ref state, 2) == 2) return;
        StatusInbox.Sending -= Topics.Sending;
        stopping.Cancel();
        Lease.Dispose();
    }

    private MeshUiFollower NewMeshUi()
    {
        var replica = new MeshUiReplica(Store);
        replica.OfflineChanged += (_, offline) => Scheduler.Post(() =>
        {
            if (meshUiOffline == offline) return;
            meshUiOffline = offline;
            MeshUiOfflineChanged?.Invoke(this, EventArgs.Empty);
            sliceChanged?.Invoke();
        });
        replica.NotApplied += (_, refusal) => Scheduler.Post(() => MeshUiNotApplied?.Invoke(this, refusal));
        replica.Overwritten += (_, loss) => Scheduler.Post(() => MeshUiOverwritten?.Invoke(this, loss));
        return new(replica, Store.LoadSettings, new MeshUiLatency(Store), sync: SyncMeshUi);
    }
}
