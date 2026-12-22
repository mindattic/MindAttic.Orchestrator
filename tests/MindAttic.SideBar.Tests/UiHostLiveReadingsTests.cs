using Microsoft.Extensions.DependencyInjection;
using MindAttic.Components.Electron.Host;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Status;
using MindAttic.SideBar.Ui.Contract;
using MindAttic.SideBar.Ui.Dashboard;
using NUnit.Framework;
using CoreLogins = MindAttic.SideBar.Ui.Dashboard.Logins;
using LoginsSlice = MindAttic.SideBar.Ui.Contract.LoginsSlice;
using MeshFeed = MindAttic.SideBar.Ui.Dashboard.Sidebar.MeshFeed;

namespace MindAttic.SideBar.Tests;

/// <summary>
/// The status stream's pushed meter readings lie over UiHost's login cards (M.ORCH-T4051), and the cards are what UiHost tells the
/// other mesh nodes of this machine's logins while WPF isn't running.
/// </summary>
public sealed class UiHostLiveReadingsTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    [Test]
    public async Task A_pushed_reading_newer_than_the_snapshot_shows_on_its_login_card_from_the_next_pass()
    {
        var dir = temps.New();
        var now = DateTime.UtcNow;
        var read = UiHostLoginCardsTests.Fixture(now);
        var message = new StatusMessage
        {
            Kind = StatusMessage.Usage, AtUtc = now, Pid = 1,
            Readings = [new MeterReading { Email = "bob@example.com", WeekPercent = 82, WeekResetUtc = now.AddDays(2), ReadUtc = now.AddSeconds(5) }],
        };
        // A push draws nothing itself (M.ORCH-T5539), so the first pass waits for it here rather than a whole poll interval.
        using var pushed = new ManualResetEventSlim();
        await using var host = await UiHostTestHost.StartAsync(builder => builder.Services.AddSingleton(
            new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
            {
                ReadMesh = static _ => null, ReadTabs = static (_, _) => null, ReadHostStatus = static (_, _) => null, ReadNotices = static (_, _) => null, ReadInbox = static (_, _) => null, ReadConsents = static _ => [], ReadPresence = static _ => null, ReadLoginCards = _ => { pushed.Wait(TimeSpan.FromSeconds(5)); return read; },
                FollowStatus = (on, _) => { on(message); pushed.Set(); return Task.CompletedTask; },
            }));
        var state = host.Service<IElectronState>();

        var logins = await UiHostLoginCardsTests.Published<LoginsSlice>(state, OrchestratorStatePaths.Logins,
            s => s.Logins.Any(c => c.Email == "bob@example.com" && c.Weekly.Used == 82));

        Assert.That(logins.Logins.Single(c => c.Email == "ann@example.com").Weekly.Used, Is.EqualTo(40));
    }

    [Test]
    public void A_reading_older_than_the_snapshot_is_left_out()
    {
        var now = DateTime.UtcNow;
        var snapshot = UiHostLoginCardsTests.Fixture(now).Snapshot with { TakenUtc = now };
        var old = new MeterReading { Email = "bob@example.com", WeekPercent = 82, ReadUtc = now.AddMinutes(-1) };

        Assert.That(CoreLogins.LoginCardsFeed.LiveOf(key => key == old.Key ? old : null, "bob@example.com", snapshot), Is.Null);
    }

    [Test]
    public void The_cards_become_this_machines_mesh_usage()
    {
        var now = DateTime.UtcNow;
        CoreLogins.LoginCard[] cards =
        [
            new("ann@example.com", "Ann", null, true, false, false, new(12, now.AddHours(2)), new(40, now.AddDays(3)), "Max", null),
            new("bob@example.com", "Bob", null, false, false, true, new(5, null), new(75, null), "Pro", null),
            new("", "Nobody", null, true, false, false, new(null, null), new(null, null), null, null),
        ];

        var usage = MeshFeed.UsageOf(cards);

        Assert.That(usage, Is.EqualTo(new[]
        {
            new MeshLogins.LocalUsage("ann@example.com", "Ann", 40, 12, now.AddDays(3), now.AddHours(2), MeshLogins.StatusUsable) { Plan = "Max" },
            new MeshLogins.LocalUsage("bob@example.com", "Bob", null, null, null, null, MeshLogins.StatusSignedOut) { Plan = "Pro" },
        }));
    }
}
