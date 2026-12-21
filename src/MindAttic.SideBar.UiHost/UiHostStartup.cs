using MindAttic.Components.Electron.Host;
using MindAttic.SideBar.Flow;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Ui;
using MindAttic.SideBar.Ui.Contract;
using MindAttic.SideBar.Ui.Dashboard;
using MindAttic.SideBar.Ui.Dashboard.Flow;
using Serilog;

namespace MindAttic.SideBar.UiHost;

/// <summary>UiHost's wiring on the kit host, kept out of Program so the startup test builds the same app.</summary>
public static class UiHostStartup
{
    /// <summary>
    /// The kit host as Orchestrator's: app name Orchestrator, path <c>/ui</c>, one per Windows user (the kit's
    /// <see cref="ElectronHostOptions.SingleInstance"/>; <see cref="IElectronHostInfo.IsPrimary"/> is false in a second one), the
    /// kit's idle exit after <see cref="UiHostOptions.IdleExit"/>, its <c>ILogger</c> output into OrchestratorLog (the static
    /// Serilog logger <see cref="OrchestratorLog.Start"/> set, tagged with <see cref="UiHostOptions.Component"/>) instead of the
    /// kit's own log database, whose rows would go under the app name Orchestrator rather than MindAttic.Orchestrator,
    /// the generated <see cref="IOrchestratorMethods"/> contract run on the hosted <see cref="DashboardModel"/>, the
    /// <c>host.info</c> state path and the model's slices published through <see cref="SliceAdapter"/> (M.ORCH-T3646).
    /// Register more with <c>AddSingleton&lt;IUiSliceSource&gt;</c> before <c>Build</c>.
    /// </summary>
    public static WebApplicationBuilder Configure(WebApplicationBuilder builder, UiHostOptions options)
    {
        builder.AddElectronHost(host => ConfigureHost(host, options));
        return AddServices(builder, options);
    }

    /// <summary>The kit host's options as <see cref="Configure"/> sets them, for a test host that adds the kit host itself.</summary>
    public static void ConfigureHost(ElectronHostOptions host, UiHostOptions options)
    {
        host.AppName = UiHostOptions.AppName;
        host.Path = UiHostOptions.SocketPath;
        host.SingleInstance = true;
        host.IdleExitAfter = options.IdleExit;
        host.UseMindAtticLog = false;
    }

    /// <summary>Everything <see cref="Configure"/> registers beside the kit host itself.</summary>
    public static WebApplicationBuilder AddServices(WebApplicationBuilder builder, UiHostOptions options)
    {
        builder.Logging.ClearProviders();
        builder.Logging.AddSerilog(dispose: false);
        builder.Services.AddSingleton(options);
        builder.Services.AddHostedService<HostInfoService>();
        builder.Services.AddSingleton(_ => new JsonStore());
        builder.Services.AddSingleton(services => OrchestratorOptions.Load(services.GetRequiredService<JsonStore>()));
        builder.Services.AddSingleton(services => new DashboardModel(new ThreadPoolUiScheduler(),
            services.GetRequiredService<JsonStore>(), services.GetRequiredService<OrchestratorOptions>()));
        builder.Services.AddHostedService<DashboardModelService>();
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>());
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().Tabs);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().HostStats);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().Sessions);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().Plans);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().Notices.NoticesSource);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().Notices.NotificationsSource);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().Notices.InboxSource);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().Notices.WaitingSource);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().Prompts);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().Plans.PhasesSource);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().LiveActivity);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().Billing);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().Logins.LoginsSource);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().Logins.ChartsSource);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().Presence.Source);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().Sidebar);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().Work.AssignedSource);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().Work.AgentsSource);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().Work.ReposSource);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().Users.Source);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().Orgs.Source);
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().TicketTree);
        builder.Services.AddSingleton<IUiSliceSource>(services => MindAttic.SideBar.Ui.Dashboard.Unattended.UnattendedModel.For(services.GetRequiredService<DashboardModel>()));
        builder.Services.AddSingleton<IUiSliceSource>(services => MindAttic.SideBar.Ui.Dashboard.Guard.GuardModel.For(services.GetRequiredService<DashboardModel>()));
        builder.Services.AddSingleton<IUiSliceSource>(services => MindAttic.SideBar.Ui.Dashboard.Joins.MeshJoinsModel.For(services.GetRequiredService<DashboardModel>()));
        builder.Services.AddSingleton<IUiSliceSource>(services => MindAttic.SideBar.Ui.Dashboard.Presence.BroadcastPause.For(services.GetRequiredService<DashboardModel>()).Source);
        builder.Services.AddSingleton<IUiSliceSource>(services => ProjectsModel.For(services.GetRequiredService<DashboardModel>()).Source);
        builder.Services.AddSingleton<IUiSliceSource>(services => LayoutModel.For(services.GetRequiredService<DashboardModel>()).Source);
        builder.Services.AddSingleton<IUiSliceSource>(services =>
        {
            var wall = WallModel.For(services.GetRequiredService<DashboardModel>());
            wall.Chats = new WallChats(services.GetRequiredService<MindAttic.SideBar.Ui.Dashboard.Chats.ChatsModel>(),
                services.GetRequiredService<Chats.ChatHostLink>().HistoryAsync);
            return wall.Source;
        });
        builder.Services.AddSingleton<IUiSliceSource>(services => AuditRunModel.For(services.GetRequiredService<DashboardModel>()).Source);
        builder.Services.AddSingleton<IUiSliceSource>(services => PreferencesModel.For(services.GetRequiredService<DashboardModel>()).Source);
        builder.Services.AddSingleton<IUiSliceSource>(services => WelcomeCommands.For(services.GetRequiredService<DashboardModel>()).Source);
        builder.Services.AddSingleton(services =>
        {
            var chats = new MindAttic.SideBar.Ui.Dashboard.Chats.ChatsModel();
            var dashboard = services.GetRequiredService<DashboardModel>();
            MindAttic.SideBar.Mesh.MeshChats.Follow(chats.Source, () => dashboard.MeshUi);
            return chats;
        });
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<MindAttic.SideBar.Ui.Dashboard.Chats.ChatsModel>().Source);
        builder.Services.AddSingleton<MindAttic.SideBar.Chats.IChatHostConnector>(_ => new MindAttic.SideBar.Chats.ChatHostSocket());
        builder.Services.AddSingleton(services =>
        {
            var store = services.GetRequiredService<JsonStore>();
            var link = new Chats.ChatHostLink(services.GetRequiredService<MindAttic.SideBar.Chats.IChatHostConnector>(),
                services.GetRequiredService<MindAttic.SideBar.Ui.Dashboard.Chats.ChatsModel>(),
                () => Chats.ChatHostLinkOptions.From(store.TryLoadSettings(out var settings) ? settings : new OrchestratorSettings()),
                services.GetRequiredService<ILogger<Chats.ChatHostLink>>(),
                services.GetRequiredService<Chats.ChatHostStarter>().EnsureRunning);
            // A chat New CLI's prompt is its first message (M.ORCH-T4853), as a terminal's is its first input.
            NewCli.OpenChatsWith(services.GetRequiredService<DashboardModel>(), async (request, ct) =>
            {
                var chatId = await link.CreateAsync(request, ct).ConfigureAwait(false);
                if (request.Prompt is not null) await link.SendAsync(chatId, request.Prompt, ct).ConfigureAwait(false);
                return chatId;
            });
            NewCli.SendChatsWith(services.GetRequiredService<DashboardModel>(), (chatId, text, ct) => link.SendAsync(chatId, text, ct));
            var chatsModel = services.GetRequiredService<MindAttic.SideBar.Ui.Dashboard.Chats.ChatsModel>();
            NewCli.ListChatsWith(services.GetRequiredService<DashboardModel>(), () => chatsModel.Source.Value.Chats);
            // No CLI stays a terminal on a page (M.ORCH-T4881): each local terminal tab turns into a chat once ChatHost is linked.
            var dashboardModel = services.GetRequiredService<DashboardModel>();
            CliToChat.ReuseChatsWith(dashboardModel, new(link.ListOpenAsync, link.CloseAsync, link.ReopenAsync));
            CliToChat.KeepAsChats(dashboardModel, () => link.IsLinked);
            link.Linked += () => CliToChat.Relinked(dashboardModel);
            return link;
        });
        builder.Services.AddSingleton(services =>
        {
            var store = services.GetRequiredService<JsonStore>();
            return new Chats.ChatHostStarter(services.GetRequiredService<ILogger<Chats.ChatHostStarter>>(), () =>
            {
                var settings = store.TryLoadSettings(out var loaded) ? loaded : new OrchestratorSettings();
                return (TimeSpan.FromSeconds(settings.ChatHostRestartSeconds), TimeSpan.FromSeconds(settings.ChatHostRestartMaxSeconds));
            });
        });
        builder.Services.AddHostedService(services => services.GetRequiredService<Chats.ChatHostStarter>());
        builder.Services.AddHostedService(services => services.GetRequiredService<Chats.ChatHostLink>());
        // M.ORCH-T5529: ClaudeCliLite (its own program, repo ClaudeCliLite) serves ChatHost's protocol from claudeclilite.json, so its
        // windows' sessions are listed under their login and repo beside ChatHost's chats, with their state, and focus and Arrange
        // find their windows by the [chat:<id>] title marker. Added as its own IHostedService: AddHostedService keeps one per type.
        builder.Services.AddSingleton<Microsoft.Extensions.Hosting.IHostedService>(services =>
        {
            var store = services.GetRequiredService<JsonStore>();
            return new Chats.ChatHostLink(new MindAttic.SideBar.Chats.ChatHostSocket(MindAttic.SideBar.Chats.ClaudeCliLiteLaunch.DiscoveryFolder, "claudeclilite"),
                services.GetRequiredService<MindAttic.SideBar.Ui.Dashboard.Chats.ChatsModel>(),
                () => Chats.ChatHostLinkOptions.From(store.TryLoadSettings(out var settings) ? settings : new OrchestratorSettings()),
                services.GetRequiredService<ILogger<Chats.ChatHostLink>>(), host: "ClaudeCliLite");
        });
        builder.Services.AddSingleton(services =>
        {
            var sessions = new MindAttic.SideBar.Sessions.ChatSessions();
            sessions.Follow(services.GetRequiredService<MindAttic.SideBar.Ui.Dashboard.Chats.ChatsModel>().Source);
            return sessions;
        });
        builder.Services.AddSingleton(services => new MindAttic.SideBar.Scheduling.ChatDispatch(services.GetRequiredService<JsonStore>(),
            services.GetRequiredService<Chats.ChatHostLink>().SendAsync));
        builder.Services.AddSingleton(services => new MindAttic.SideBar.Scheduling.ChatAllocate(services.GetRequiredService<JsonStore>(),
            services.GetRequiredService<MindAttic.SideBar.Sessions.ChatSessions>(), services.GetRequiredService<MindAttic.SideBar.Scheduling.ChatDispatch>()));
        builder.Services.AddHostedService<Chats.ChatAllocator>();
        builder.Services.AddSingleton(services => new FlowTopologyModel(Registry(services), FlowNodeId(), peers: FlowBook.Default.Peers));
        builder.Services.AddSingleton(services =>
        {
            var sessions = services.GetRequiredService<HostSessions>();
            var watch = services.GetRequiredService<FlowPeerWatch>();
            return new FlowMetricsModel(Registry(services), () => FlowMetricsSampler.Watched(sessions) || watch.Asked, peers: FlowBook.Default.Peers);
        });
        builder.Services.AddSingleton(_ => new FlowPeerWatch(FlowBook.Default));
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<FlowTopologyModel>());
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<FlowMetricsModel>());
        builder.Services.AddHostedService(services => new FlowMetricsSampler(services.GetRequiredService<FlowMetricsModel>(), Registry(services),
            services.GetRequiredService<HostSessions>(), FlowBook.Default));
        builder.Services.AddHostedService(services => new FlowSummaryWriter(services.GetRequiredService<FlowTopologyModel>(),
            services.GetRequiredService<FlowMetricsModel>(), Registry(services), FlowNodeId(), FlowBook.Default,
            services.GetRequiredService<FlowPeerWatch>()));
        builder.Services.AddSingleton(services =>
        {
            var store = services.GetRequiredService<JsonStore>();
            var health = new FlowHealthModel(() => FlowHealthInputsOf(services),
                () => FlowHealthLimits.Of(store.TryLoadSettings(out var settings) ? settings : new OrchestratorSettings()));
            health.Follow(services.GetRequiredService<FlowTopologyModel>(), services.GetRequiredService<FlowMetricsModel>(),
                Registry(services).Options.RateWindow);
            services.GetRequiredService<FlowNotices>().Follow(health, Registry(services).Options.RateWindow);
            return health;
        });
        builder.Services.AddSingleton(services =>
        {
            var store = services.GetRequiredService<JsonStore>();
            var notices = services.GetRequiredService<DashboardModel>().Notices;
            return new FlowNotices(
                () => TimeSpan.FromSeconds((store.TryLoadSettings(out var settings) ? settings : new OrchestratorSettings()).FlowNoticeAfterSeconds),
                notices.Publish, notices.MarkRead);
        });
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<FlowHealthModel>());
        builder.Services.AddHostedService<SliceAdapter>();
        builder.Services.AddSingleton(services => new ChatHostFlow(Registry(services), HostInfoService.LocalNodeId() is { Length: > 0 } id ? id : Environment.MachineName));
        builder.AddContract<IOrchestratorMethods, OrchestratorMethods>();
        return builder;
    }

    /// <summary>This node's id as the Flow slices name it: the mesh's, else the machine name.</summary>
    private static string FlowNodeId() => HostInfoService.LocalNodeId() is { Length: > 0 } id ? id : Environment.MachineName;

    private static readonly DateTimeOffset UiHostStarted = new(System.Diagnostics.Process.GetCurrentProcess().StartTime);

    /// <summary>What flow.health grades (M.ORCH-T4715): the Flow slices, this machine's memory level, each login's use against
    /// its cutoffs, ChatHost's running turns, the stale peers, and this UiHost and its ChatHost as expected hosts.</summary>
    private static FlowHealthInputs FlowHealthInputsOf(IServiceProvider services)
    {
        var node = FlowNodeId();
        var now = DateTimeOffset.UtcNow;
        var cards = services.GetRequiredService<DashboardModel>().Logins;
        var charts = cards.Charts.GroupBy(c => c.Email, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var logins = cards.Logins
            .Where(c => charts.ContainsKey(c.Email))
            .Select(c => new FlowLoginUse(c.Email, c.FiveHour.Used ?? 0, charts[c.Email].FiveHourCutoffPercent,
                c.Weekly.Used ?? 0, charts[c.Email].WeeklyCutoffPercent))
            .ToList();
        var memory = new Dictionary<string, MindAttic.SideBar.Activity.MemoryLevel>(StringComparer.Ordinal);
        if (MindAttic.SideBar.Activity.MemoryGuard.Shared.Last is { } last) memory[$"m:{node}"] = last.Level;
        return new FlowHealthInputs(
            services.GetRequiredService<FlowTopologyModel>().Current,
            services.GetRequiredService<FlowMetricsModel>().Current,
            [new FlowExpectedHost($"p:{node}:uihost", UiHostStarted), new FlowExpectedHost($"p:{node}:chathost", Started(FlowProcesses.DiscoveryPid("chathost.json")))],
            memory,
            logins,
            services.GetRequiredService<ChatHostFlow>().Latest?.TurnsRunning,
            now,
            FlowPeers.Stale(FlowBook.Default.Peers(), now.UtcDateTime));
    }

    /// <summary>When process <paramref name="pid"/> started; null when there is no pid or it no longer runs.</summary>
    private static DateTimeOffset? Started(int? pid)
    {
        if (pid is not { } id) return null;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(id);
            return process.HasExited ? null : new DateTimeOffset(process.StartTime);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>The registry the Flow slices read: a registered one, else this process's, as <see cref="UiSessionFlow"/> takes it.</summary>
    private static FlowRegistry Registry(IServiceProvider services) => services.GetService<FlowRegistry>() ?? FlowRegistry.Process;
}
