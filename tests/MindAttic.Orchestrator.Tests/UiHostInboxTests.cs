using Microsoft.Extensions.DependencyInjection;
using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Status;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;
using CoreNotices = MindAttic.Orchestrator.Ui.Dashboard.Notices;
using InboxSlice = MindAttic.Orchestrator.Ui.Contract.InboxSlice;
using NotificationsSlice = MindAttic.Orchestrator.Ui.Contract.NotificationsSlice;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// Core works out the notifications and inbox slices itself (M.ORCH-T4056): UiHost, with no WPF, publishes the owner inbox from the
/// login cards' read and the shared toasts alive on its replica.
/// </summary>
public sealed class UiHostInboxTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    [Test]
    public void The_next_read_is_when_the_first_live_toast_expires()
    {
        var now = DateTime.UtcNow;
        (string, CoreNotices.ToastRow)[] live =
        [
            ("a", new CoreNotices.ToastRow("A", "", "tickets", now.AddSeconds(-30))),
            ("b", new CoreNotices.ToastRow("B", "", "tickets", now.AddSeconds(-5), LifetimeSeconds: 20)),
            ("c", new CoreNotices.ToastRow("C", "", "tickets", now.AddSeconds(-60), LifetimeSeconds: 60)),
        ];

        Assert.Multiple(() =>
        {
            Assert.That(CoreNotices.InboxFeed.NextExpiry(live.Take(2), now), Is.EqualTo(TimeSpan.FromSeconds(15)));
            Assert.That(CoreNotices.InboxFeed.NextExpiry(live, now), Is.EqualTo(TimeSpan.FromSeconds(1)));
        });
    }

    [Test]
    public async Task UiHost_lists_the_hosts_consent_requests_in_the_inbox()
    {
        var dir = temps.New();
        var now = DateTime.UtcNow;
        var cards = UiHostLoginCardsTests.Fixture(now);
        IReadOnlyList<RemoteConsent> consents =
        [
            new() { Id = "c-1", Session = "s-1", Viewer = "amy@x", Owner = "ryan@x", AskedUtc = now.AddSeconds(-10), DeadlineUtc = now.AddMinutes(2) },
            new() { Id = "c-gone", Session = "s-2", Viewer = "amy@x", Owner = "ryan@x", AskedUtc = now.AddMinutes(-5), DeadlineUtc = now.AddMinutes(-1) },
        ];
        var model = new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
        {
            ReadMesh = static _ => null, FollowStatus = static (_, _) => Task.CompletedTask, ReadLoginCards = _ => cards, ReadTabs = static (_, _) => null,
            ReadHostStatus = static (_, _) => null, ReadNotices = static (_, _) => null, ReadConsents = _ => consents, ReadPresence = static _ => null,
        };
        await using var app = await UiHostTestHost.StartAsync(builder => builder.Services.AddSingleton(model));

        var inbox = await UiHostLoginCardsTests.Published<InboxSlice>(app.Service<IElectronState>(), OrchestratorStatePaths.Inbox,
            s => s.Rows.Any(r => r.RawKind == OwnerInbox.Consent));

        Assert.That(inbox.Rows.Where(r => r.RawKind == OwnerInbox.Consent).Select(r => r.Id), Is.EqualTo(new[] { "c-1" }));
    }

    [Test]
    public async Task UiHost_publishes_the_inbox_and_the_shared_toasts_from_Core()
    {
        var dir = temps.New();
        var now = DateTime.UtcNow;
        var cards = UiHostLoginCardsTests.Fixture(now);
        IReadOnlyList<CoreNotices.InboxRow> rows =
            [CoreNotices.InboxRow.Of(new OwnerInboxItem(OwnerInbox.Approval, "M.ORCH-T1", "Do it", "Repo.A", now.AddHours(-2), "tickets ticket approve M.ORCH-T1") { TicketId = "M.ORCH-T1" }, now)];
        var model = new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
        {
            ReadMesh = static _ => null, FollowStatus = static (_, _) => Task.CompletedTask, ReadLoginCards = _ => cards, ReadTabs = static (_, _) => null,
            ReadHostStatus = static (_, _) => null, ReadNotices = static (_, _) => null, ReadInbox = (_, _) => rows, ReadConsents = static _ => [], ReadPresence = static _ => null,
        };
        await using var app = await UiHostTestHost.StartAsync(builder => builder.Services.AddSingleton(model));
        var state = app.Service<IElectronState>();

        model.Notices.Publish("t-1", new CoreNotices.ToastRow("Closed M.ORCH-T1", "Landed", "tickets", now));
        model.InboxFeed.Toasts(now);

        var inbox = await UiHostLoginCardsTests.Published<InboxSlice>(state, OrchestratorStatePaths.Inbox, s => s.Rows.Count == 1);
        var notifications = await UiHostLoginCardsTests.Published<NotificationsSlice>(state, OrchestratorStatePaths.Notifications, s => s.Toasts.Count == 1);

        Assert.Multiple(() =>
        {
            Assert.That((inbox.Rows.Single().Id, inbox.Rows.Single().CanApprove, inbox.Badge), Is.EqualTo(("M.ORCH-T1", true, "1")));
            Assert.That((notifications.Toasts.Single().Id, notifications.Toasts.Single().Row.Title), Is.EqualTo(("t-1", "Closed M.ORCH-T1")));
        });
    }
}
