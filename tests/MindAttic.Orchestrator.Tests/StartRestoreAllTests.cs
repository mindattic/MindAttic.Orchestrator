using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Sessions;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Restore all at start for a host with no panes (M.ORCH-T4290): after the dead tabs are reopened, the newer state is
/// resumed once; a CLI that outlived the last run gets only its modes, a reopened one its handoff and is never opened twice.
/// The TermHost sessions, the typing and the starter are fakes: nothing is started or typed into.</summary>
[TestFixture]
public sealed class StartRestoreAllTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(60), Tick = TimeSpan.FromMilliseconds(5);

    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private DashboardModel NewModel()
    {
        var dir = temps.New();
        return new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir });
    }

    private static RestoreTab Tab(string title, string? host, string? code = null, IReadOnlyList<string>? allocate = null) =>
        new() { Request = new(title, @"D:\" + title) { CommandLine = "orchestrator host" }, HostId = host, HandoffCode = code, Allocate = allocate };

    private static RestoreState State(int pid, params RestoreTab[] tabs) =>
        new() { SavedUtc = DateTime.UtcNow, Clean = false, Reason = "change", Pid = pid, Tabs = tabs };

    [Test]
    public async Task The_newer_state_is_resumed_once_a_live_cli_keeps_its_place_and_a_reopened_one_is_not_opened_twice()
    {
        var model = NewModel();
        var running = new List<TermSessionRecord> { new() { Id = "live", Cwd = @"D:\Alive" } };
        var typed = new List<(string Id, string Text)>();
        var started = new List<PaneRequest>();
        OpenClis.Use(model, new TermHostOpenClis(model, () => [.. running],
            (id, text) => { lock (typed) typed.Add((id, text)); return Task.FromResult(true); },
            request =>
            {
                started.Add(request);
                running.Add(new() { Id = "new1", Cwd = request.Directory });
                return "new1";
            }));
        var alive = Tab("Alive", "live", "code-a", ["Alive"]);
        var dead = Tab("Dead", "dead", "code-d");
        var store = new SessionRestoreStore(temps.New());
        store.Save(State(1, alive, dead));
        var saves = new SaveStateStore(temps.New());
        using var restore = new StartRestore(model, store, _ => false, id => id == "live");

        restore.Begin();
        var result = await restore.RestoreAllAsync(saves, Short, Tick);
        var again = await restore.RestoreAllAsync(saves, Short, Tick);

        Assert.That(started.Select(r => r.Title), Is.EqualTo(new[] { "Dead" }));
        Assert.That(typed.Where(t => t.Id == "live").Select(t => t.Text), Is.EqualTo(QuickAll.ModeCommands(alive)));
        Assert.That(typed.Where(t => t.Id == "new1").Select(t => t.Text), Is.EqualTo(new[] { SaveStateStore.ResumePrompt(dead) }));
        Assert.That((result!.Acted, result.Total), Is.EqualTo((2, 2)));
        Assert.That(again, Is.Null);
        Assert.That(model.Sessions.IsLoading, Is.False);
    }

    [Test]
    public async Task Nothing_is_resumed_while_another_running_dashboard_owns_the_file()
    {
        var model = NewModel();
        var started = new List<PaneRequest>();
        OpenClis.Use(model, new TermHostOpenClis(model, () => [], (_, _) => Task.FromResult(true), request => { started.Add(request); return "new1"; }));
        var store = new SessionRestoreStore(temps.New());
        store.Save(State(4242, Tab("Theirs", "dead", "code")));
        var saves = new SaveStateStore(temps.New());
        saves.Save(State(4242, Tab("Theirs", "dead", "code")) with { Reason = SaveStateStore.SaveAllReason });
        using var restore = new StartRestore(model, store, pid => pid == 4242, _ => false);

        restore.Begin();

        Assert.That(await restore.RestoreAllAsync(saves, Short, Tick), Is.Null);
        Assert.That(started, Is.Empty);
        Assert.That(saves.LastLoadedUtc(), Is.Null);
    }
}
