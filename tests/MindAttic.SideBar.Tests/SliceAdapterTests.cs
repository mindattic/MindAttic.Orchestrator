using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MindAttic.Components.Electron.Host;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Ui;
using MindAttic.SideBar.Ui.Contract;
using MindAttic.SideBar.Ui.Dashboard;
using MindAttic.SideBar.UiHost;
using NUnit.Framework;
using AgentsSlice = MindAttic.SideBar.Ui.Contract.AgentsSlice;
using AssignedSlice = MindAttic.SideBar.Ui.Contract.AssignedSlice;
using ChartsSlice = MindAttic.SideBar.Ui.Contract.ChartsSlice;
using CoreLive = MindAttic.SideBar.Ui.Dashboard.Live;
using CoreLogins = MindAttic.SideBar.Ui.Dashboard.Logins;
using CoreTabs = MindAttic.SideBar.Ui.Dashboard.Tabs;
using CoreWork = MindAttic.SideBar.Ui.Dashboard.Work;
using BillingSlice = MindAttic.SideBar.Ui.Contract.BillingSlice;
using CoreNotices = MindAttic.SideBar.Ui.Dashboard.Notices;
using CorePeople = MindAttic.SideBar.Ui.Dashboard.People;
using CoreSidebar = MindAttic.SideBar.Ui.Dashboard.Sidebar;
using HostStatsSlice = MindAttic.SideBar.Ui.Contract.HostStatsSlice;
using InboxSlice = MindAttic.SideBar.Ui.Contract.InboxSlice;
using LiveActivitySlice = MindAttic.SideBar.Ui.Contract.LiveActivitySlice;
using LoginsSlice = MindAttic.SideBar.Ui.Contract.LoginsSlice;
using MemoryLevel = MindAttic.SideBar.Ui.Contract.MemoryLevel;
using NoticesSlice = MindAttic.SideBar.Ui.Contract.NoticesSlice;
using NotificationsSlice = MindAttic.SideBar.Ui.Contract.NotificationsSlice;
using OrgsSlice = MindAttic.SideBar.Ui.Contract.OrgsSlice;
using PhasesSlice = MindAttic.SideBar.Ui.Contract.PhasesSlice;
using PlansSlice = MindAttic.SideBar.Ui.Contract.PlansSlice;
using PersonRoom = MindAttic.SideBar.Ui.Contract.PersonRoom;
using PresenceSlice = MindAttic.SideBar.Ui.Contract.PresenceSlice;
using PromptsSlice = MindAttic.SideBar.Ui.Contract.PromptsSlice;
using ReposSlice = MindAttic.SideBar.Ui.Contract.ReposSlice;
using SessionsSlice = MindAttic.SideBar.Ui.Contract.SessionsSlice;
using SidebarSlice = MindAttic.SideBar.Ui.Contract.SidebarSlice;
using TabEntry = MindAttic.SideBar.Ui.Contract.TabEntry;
using TabKind = MindAttic.SideBar.Ui.Contract.TabKind;
using TabState = MindAttic.SideBar.Ui.Contract.TabState;
using TabsSlice = MindAttic.SideBar.Ui.Contract.TabsSlice;
using UsageBand = MindAttic.SideBar.Ui.Contract.UsageBand;
using UsersSlice = MindAttic.SideBar.Ui.Contract.UsersSlice;
using WaitingSlice = MindAttic.SideBar.Ui.Contract.WaitingSlice;

namespace MindAttic.SideBar.Tests;

/// <summary>
/// Core slices on the kit state store (M.ORCH-T3646): a burst of changes to a <see cref="IUiSliceSource"/> reaches a subscriber
/// over <c>/ui</c> as one state.patch, the tabs slice reads back as the contract's generated <see cref="TabsSlice"/>, and
/// <c>host.info</c> still publishes beside it; every registered area publishes at its own path and reads back as its contract
/// type (M.ORCH-T3772).
/// </summary>
public sealed class SliceAdapterTests
{
    private const string Token = "FIXTURE_TOKEN_not_a_secret_0123456789abcdef";
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    [Test]
    public async Task A_burst_of_tab_changes_reaches_a_subscriber_as_one_patch()
    {
        await using var app = await StartAsync();
        var state = app.Services.GetRequiredService<IElectronState>();
        var tabs = app.Services.GetRequiredService<DashboardModel>().Tabs;
        using var socket = await ConnectAsync(app);

        await SendAsync(socket, $$$"""{"jsonrpc":"2.0","id":2,"method":"state.subscribe","params":{"paths":["{{{OrchestratorStatePaths.Tabs}}}","{{{OrchestratorStatePaths.HostInfo}}}"]}}""");
        await ReceiveAsync(socket, frame => IsFor(frame, "state.snapshot", OrchestratorStatePaths.Tabs));
        await ReceiveAsync(socket, frame => IsFor(frame, "state.snapshot", OrchestratorStatePaths.HostInfo));
        var before = state.Seq(OrchestratorStatePaths.Tabs);

        tabs.Put("a@example.com", Tab("t1", "One"));
        tabs.Put("a@example.com", Tab("t2", "Two"));
        tabs.Put("b@example.com", Tab("t3", "Three") with { Color = "#112233" });

        var patch = await ReceiveAsync(socket, frame => IsFor(frame, "state.patch", OrchestratorStatePaths.Tabs));
        await Task.Delay(300);
        var slice = state.Get<TabsSlice>(OrchestratorStatePaths.Tabs);

        Assert.Multiple(() =>
        {
            Assert.That((long?)patch["params"]!["seq"], Is.EqualTo(before + 1), patch.ToJsonString());
            Assert.That(state.Seq(OrchestratorStatePaths.Tabs), Is.EqualTo(before + 1));
            Assert.That(slice!.Logins.Select(l => l.Login), Is.EqualTo(new[] { "a@example.com", "b@example.com" }));
            Assert.That(slice.Logins[0].Tabs.Select(t => t.Id), Is.EqualTo(new[] { "t1", "t2" }));
            Assert.That(slice.Logins[1].Tabs[0], Is.EqualTo(new TabEntry("t3", TabKind.Terminal, "Three", TabState.Busy, "#112233",
                slice.Logins[1].Tabs[0].Order, null, null, null, WindowShown: false)));
            Assert.That(slice.PendingMoves, Is.Empty);
        });

        await app.StopAsync();
    }

    [Test]
    public async Task Every_registered_area_publishes_at_its_path()
    {
        await using var app = await StartAsync();
        var state = app.Services.GetRequiredService<IElectronState>();
        var paths = app.Services.GetServices<IUiSliceSource>().Select(s => s.StatePath).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(paths, Is.EquivalentTo(new[]
            {
                OrchestratorStatePaths.Dashboard, OrchestratorStatePaths.Tabs, OrchestratorStatePaths.HostStats,
                OrchestratorStatePaths.Sessions, OrchestratorStatePaths.Plans, OrchestratorStatePaths.Notices,
                OrchestratorStatePaths.Notifications, OrchestratorStatePaths.Inbox, OrchestratorStatePaths.Waiting,
                OrchestratorStatePaths.Prompts, OrchestratorStatePaths.Phases, OrchestratorStatePaths.Activity,
                OrchestratorStatePaths.Billing, OrchestratorStatePaths.Logins, OrchestratorStatePaths.Charts,
                OrchestratorStatePaths.Presence, OrchestratorStatePaths.Sidebar, OrchestratorStatePaths.Assigned,
                OrchestratorStatePaths.Agents, OrchestratorStatePaths.Repos, OrchestratorStatePaths.Users, OrchestratorStatePaths.Orgs, OrchestratorStatePaths.TicketTree, OrchestratorStatePaths.Unattended, OrchestratorStatePaths.Guard, OrchestratorStatePaths.Broadcast,
                OrchestratorStatePaths.Projects, OrchestratorStatePaths.Layout, OrchestratorStatePaths.Audit,
                OrchestratorStatePaths.Chats, OrchestratorStatePaths.MeshJoins, OrchestratorStatePaths.MemberUpdates, OrchestratorStatePaths.Foreman, OrchestratorStatePaths.Stories, OrchestratorStatePaths.ProviderUsage, OrchestratorStatePaths.Preferences,
                OrchestratorStatePaths.Wall, OrchestratorStatePaths.Welcome,
                OrchestratorStatePaths.FlowHealth, OrchestratorStatePaths.FlowMetrics, OrchestratorStatePaths.FlowTopology,
            }));
            foreach (var path in paths) Assert.That(state.Seq(path), Is.GreaterThanOrEqualTo(1), path);
            Assert.That(state.Get<HostStatsSlice>(OrchestratorStatePaths.HostStats)!.Drives, Is.Empty);
            Assert.That(state.Get<SessionsSlice>(OrchestratorStatePaths.Sessions), Is.EqualTo(new SessionsSlice(false, false, null, new Dictionary<string, string>())).Using<SessionsSlice>(SameSessions));
            Assert.That(state.Get<PlansSlice>(OrchestratorStatePaths.Plans)!.IsOpen, Is.False);
            Assert.That(state.Get<NoticesSlice>(OrchestratorStatePaths.Notices)!.Level, Is.EqualTo("none"));
            Assert.That(state.Get<NotificationsSlice>(OrchestratorStatePaths.Notifications)!.Toasts, Is.Empty);
            Assert.That(state.Get<InboxSlice>(OrchestratorStatePaths.Inbox)!.Rows, Is.Empty);
            Assert.That(state.Get<WaitingSlice>(OrchestratorStatePaths.Waiting)!.Keys, Is.Empty);
            Assert.That(state.Get<PromptsSlice>(OrchestratorStatePaths.Prompts)!.Queues, Is.Empty);
            Assert.That(state.Get<PhasesSlice>(OrchestratorStatePaths.Phases)!.Phases, Is.Empty);
            Assert.That(state.Get<LiveActivitySlice>(OrchestratorStatePaths.Activity)!.Rows, Is.Empty);
            Assert.That(state.Get<BillingSlice>(OrchestratorStatePaths.Billing)!.Mode, Is.Null);
            Assert.That(state.Get<LoginsSlice>(OrchestratorStatePaths.Logins)!.Logins, Is.Empty);
            Assert.That(state.Get<ChartsSlice>(OrchestratorStatePaths.Charts)!.Charts, Is.Empty);
            Assert.That(state.Get<PresenceSlice>(OrchestratorStatePaths.Presence)!.Viewers, Is.Empty);
            Assert.That(state.Get<SidebarSlice>(OrchestratorStatePaths.Sidebar)!.Machines.Select(m => (m.IsThis, m.Logins.Count)),
                Is.EqualTo(new[] { (true, 0) }));
            Assert.That(state.Get<AssignedSlice>(OrchestratorStatePaths.Assigned)!.Logins, Is.Empty);
            Assert.That(state.Get<AgentsSlice>(OrchestratorStatePaths.Agents)!.Logins, Is.Empty);
            Assert.That(state.Get<ReposSlice>(OrchestratorStatePaths.Repos)!.Repos, Is.Empty);
            Assert.That(state.Get<UsersSlice>(OrchestratorStatePaths.Users)!.Users, Is.Empty);
            Assert.That(state.Get<OrgsSlice>(OrchestratorStatePaths.Orgs)!.HasOrgs, Is.False);
            Assert.That(state.Get<TicketTreeSlice>(OrchestratorStatePaths.TicketTree)!.Repos, Is.Empty);
        });

        await app.StopAsync();
    }

    [Test]
    public async Task Area_changes_publish_as_their_contract_types()
    {
        await using var app = await StartAsync();
        var state = app.Services.GetRequiredService<IElectronState>();
        var model = app.Services.GetRequiredService<DashboardModel>();
        var memory = new Activity.MemoryState(Activity.MemoryLevel.Tight, new Activity.MemoryReading(3.5, 80, true), "low");

        model.HostStats.Apply([new CoreLive.DriveStat("C:\\", 120.5, 40)], (75, 8), memory, true, null, ["b@example.com"]);
        model.Sessions.TryBeginSave();
        model.Plans.Toggle();
        model.Notices.Shown([new CoreNotices.StatusNotice(true, "Disk low", "C: 2 GB", "disk-hold")], 5);
        model.Notices.Waiting.Update(["s1"], DateTime.UtcNow);
        Mesh.PromptQueue.Add(model.MeshUi.Replica, "s1", "hello", "me");
        model.Billing.Say("Switched", DateTime.UtcNow);
        model.Logins.Update([CoreLogins.LoginCardsModel.Card("a@example.com", "A", "#123456", null, DateTime.UtcNow, true, false, false, "Team")],
            [new CoreLogins.LoginChart("a@example.com", null, null, 98, 90)]);
        // The sidebar feed rebuilds this machine's section from the logins change on the scheduler; the fixture's goes in after it.
        await Task.Delay(300);
        model.Sidebar.Update(new CoreSidebar.SidebarMachine("Here", "n1", true, true,
            [new("a@example.com", "A", true, true, true, false, false, false, true,
                [new("t1", "Repo", CoreTabs.TabState.Busy, CoreTabs.TabKind.Terminal)])]), []);
        model.Work.AssignedSource.Set(new CoreWork.AssignedSlice([CoreWork.PersonEntry.Of("a@example.com", "A", "week 40% left", "week at 97%", true)], []));
        model.Work.SetAgents([], ["a@example.com"], DateTime.UtcNow);
        model.Work.ReposSource.Set(new CoreWork.ReposSlice(
            [new CoreWork.RepoTileEntry("Repo", "", RepoState.Working, 2, 0, "", "Working", "2 open tickets", "An agent is working right now.")], []));
        model.Users.SetUsers([new CorePeople.UserRow("a@example.com", "A", true, false, ["Repo"])]);
        var credential = new CorePeople.UserCredential("a@example.com", "A", new Budget.RosterCredentialStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))))
        {
            Password = "hunter2",
        };
        model.Users.SetCredentials([credential]);
        model.Orgs.Publish(o => ("A, B", 2));
        await Task.Delay(300);

        var host = state.Get<HostStatsSlice>(OrchestratorStatePaths.HostStats)!;
        Assert.Multiple(() =>
        {
            Assert.That(host.Drives.Single().FreeGb, Is.EqualTo(120.5));
            Assert.That(host.RamUsedPercent, Is.EqualTo(75));
            Assert.That(host.Memory!.Level, Is.EqualTo(MemoryLevel.Tight));
            Assert.That(host.Memory.Key, Is.EqualTo("tight"));
            Assert.That(host.Memory.Reading.FreeGb, Is.EqualTo(3.5));
            Assert.That(host.AllocatePaused, Is.True);
            Assert.That(host.ConnectedMembers, Is.EqualTo(new[] { "b@example.com" }));
            Assert.That(state.Get<SessionsSlice>(OrchestratorStatePaths.Sessions), Is.EqualTo(new SessionsSlice(true, false, null, new Dictionary<string, string>())).Using<SessionsSlice>(SameSessions));
            Assert.That(state.Get<PlansSlice>(OrchestratorStatePaths.Plans)!.IsOpen, Is.True);
            Assert.That(state.Get<NoticesSlice>(OrchestratorStatePaths.Notices)!.Notices.Single().Id, Is.EqualTo("disk-hold"));
            Assert.That(state.Get<WaitingSlice>(OrchestratorStatePaths.Waiting)!.Keys, Is.EqualTo(new[] { "s1" }));
            Assert.That(state.Get<PromptsSlice>(OrchestratorStatePaths.Prompts)!.Queues.Single().Items.Single().Text, Is.EqualTo("hello"));
            Assert.That(state.Get<BillingSlice>(OrchestratorStatePaths.Billing)!.Detail, Is.EqualTo("Switched"));
            Assert.That(state.Get<LoginsSlice>(OrchestratorStatePaths.Logins)!.Logins.Single().FiveHour.Band, Is.EqualTo(UsageBand.Low));
            Assert.That(state.Get<ChartsSlice>(OrchestratorStatePaths.Charts)!.Charts.Single().WeeklyCutoffPercent, Is.EqualTo(90));
            Assert.That(state.Get<SidebarSlice>(OrchestratorStatePaths.Sidebar)!.Machines.Single().Logins.Single().Clis.Single().Status,
                Is.EqualTo(MindAttic.SideBar.Ui.Contract.TabState2.Busy));
            var person = state.Get<AssignedSlice>(OrchestratorStatePaths.Assigned)!.People.Single();
            Assert.That(person.Room, Is.EqualTo(PersonRoom.OutOfRoom));
            Assert.That(person.RoomLabel, Is.EqualTo(CoreWork.AssignedWork.RoomLabel(CoreWork.PersonRoom.OutOfRoom)));
            Assert.That(state.Get<AgentsSlice>(OrchestratorStatePaths.Agents)!.Logins.Single().Login, Is.EqualTo("a@example.com"));
            Assert.That(state.Get<ReposSlice>(OrchestratorStatePaths.Repos)!.Repos.Single().State, Is.EqualTo(Ui.Contract.RepoState.Working));
            var users = state.Get<UsersSlice>(OrchestratorStatePaths.Users)!;
            Assert.That(users.Users.Single().RunningClis, Is.EqualTo(new[] { "Repo" }));
            Assert.That(users.Credentials.Single().Email, Is.EqualTo("a@example.com"));
            Assert.That(state.Get<JsonNode>(OrchestratorStatePaths.Users)!.ToJsonString(), Does.Not.Contain("hunter2"));
            var org = state.Get<OrgsSlice>(OrchestratorStatePaths.Orgs)!.Orgs.Single();
            Assert.That((org.Badge, org.Tip), Is.EqualTo(("2", org.Name + ": A, B. 2 need you.")));
        });

        await app.StopAsync();
    }

    [Test]
    public async Task Changes_are_gathered_for_the_setting_then_published_once()
    {
        var state = new StateStore();
        var source = new FakeSource();
        var adapter = new SliceAdapter(state, [source], new UiHostOptions(TimeSpan.FromMinutes(10), 100), NullLogger<SliceAdapter>.Instance);
        await adapter.StartAsync(CancellationToken.None);
        var started = state.Seq(FakeSource.Path);

        for (var i = 1; i <= 5; i++) source.Set(i);
        var during = state.Seq(FakeSource.Path);
        await Task.Delay(400);

        Assert.Multiple(() =>
        {
            Assert.That(started, Is.EqualTo(1));
            Assert.That(during, Is.EqualTo(1));
            Assert.That(state.Seq(FakeSource.Path), Is.EqualTo(2));
            Assert.That(state.Get<int>(FakeSource.Path), Is.EqualTo(5));
        });

        await adapter.StopAsync(CancellationToken.None);
        source.Set(6);
        await Task.Delay(300);
        Assert.That(state.Seq(FakeSource.Path), Is.EqualTo(2));
    }

    [Test]
    public void The_coalescing_comes_from_its_setting_within_range()
    {
        Assert.Multiple(() =>
        {
            Assert.That(UiHostOptions.From(new OrchestratorSettings()).SliceCoalesceMs, Is.EqualTo(33));
            Assert.That(UiHostOptions.From(new OrchestratorSettings { UiHostSliceCoalesceMs = 50 }).SliceCoalesceMs, Is.EqualTo(50));
            Assert.That(UiHostOptions.From(new OrchestratorSettings { UiHostSliceCoalesceMs = 5000 }).SliceCoalesceMs, Is.EqualTo(1000));
        });
    }

    private sealed class FakeSource : IUiSliceSource
    {
        public const string Path = "test.slice";
        private int value;

        public string StatePath => Path;

        public object Slice() => Volatile.Read(ref value);

        public event Action? Changed;

        public void Set(int next)
        {
            Volatile.Write(ref value, next);
            Changed?.Invoke();
        }
    }

    private static bool SameSessions(SessionsSlice a, SessionsSlice b) =>
        a.Saving == b.Saving && a.Loading == b.Loading && a.Shown == b.Shown && a.Chosen.OrderBy(kv => kv.Key).SequenceEqual(b.Chosen.OrderBy(kv => kv.Key));

    private static CoreTabs.TabEntry Tab(string id, string title) =>
        new(id, CoreTabs.TabKind.Terminal, title, CoreTabs.TabState.Busy, null, "");

    private static bool IsFor(JsonObject frame, string method, string path) =>
        (string?)frame["method"] == method && (string?)frame["params"]?["path"] == path;

    private async Task<WebApplication> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        UiHostStartup.Configure(builder, new UiHostOptions(TimeSpan.FromMinutes(10)));
        builder.Services.AddSingleton(LaunchToken.FromValue(Token));
        var dir = temps.New();
        builder.Services.AddSingleton(new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
        {
            // The feeds UiHost starts would otherwise read this machine's real logins, mesh, notices and status over the ones a test
            // puts in: on a machine in a mesh the sidebar gained its peers' sections.
            ReadLoginCards = _ => null, ReadMesh = static _ => null, ReadTabs = static (_, _) => null, ReadHostStatus = static (_, _) => null,
            ReadNotices = static (_, _) => null, ReadInbox = static (_, _) => null, ReadConsents = static _ => [], ReadPresence = static _ => null,
            FollowStatus = static (_, _) => Task.CompletedTask,
        });
        var app = builder.Build();
        app.MapElectronHost();
        await app.StartAsync();
        return app;
    }

    private static async Task<WebSocket> ConnectAsync(WebApplication app)
    {
        var socket = await app.GetTestServer().CreateWebSocketClient().ConnectAsync(new Uri("ws://localhost/ui"), CancellationToken.None);
        await SendAsync(socket, $$$"""{"jsonrpc":"2.0","id":1,"method":"session.hello","params":{"token":"{{{Token}}}","protocolVersion":1,"client":"electron-bridge","clientVersion":"1.0.0","capabilities":["state","state.patch"]}}""");
        var hello = await ReceiveAsync(socket, frame => (int?)frame["id"] == 1);
        Assert.That(hello["result"], Is.Not.Null, hello.ToJsonString());
        return socket;
    }

    private static Task SendAsync(WebSocket socket, string json) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);

    /// <summary>The first frame <paramref name="match"/> accepts, skipping the others.</summary>
    private static async Task<JsonObject> ReceiveAsync(WebSocket socket, Func<JsonObject, bool> match)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[64 * 1024];
        while (true)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult received;
            do
            {
                received = await socket.ReceiveAsync(buffer, timeout.Token);
                message.Write(buffer, 0, received.Count);
            }
            while (!received.EndOfMessage);
            if (JsonNode.Parse(message.ToArray()) is JsonObject frame && match(frame)) return frame;
        }
    }
}
