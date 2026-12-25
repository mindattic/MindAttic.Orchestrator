using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;
using MindAttic.SideBar.Ui.Dashboard;
using MindAttic.SideBar.Ui.Dashboard.Sessions;
using MindAttic.SideBar.Ui.Dashboard.Tabs;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>Session restore at start for a host with no panes (M.ORCH-T4085): the last run's tabs whose host died come back
/// through the seam, a file another running dashboard owns is left alone, and the open CLIs are written and marked clean at exit.</summary>
[TestFixture]
public sealed class StartRestoreTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private sealed class FakeClis : IOpenClis
    {
        public List<RestoreTab> Reopened { get; } = [];
        public IReadOnlyList<IOpenCli> Open => [];
        public IOpenCli? Shown => null;
        public void Notify(string title, string text) { }

        public (IOpenCli? Cli, string Line) Reopen(RestoreTab tab)
        {
            Reopened.Add(tab);
            return (null, tab.Request.Title);
        }
    }

    private DashboardModel NewModel()
    {
        var dir = temps.New();
        return new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir });
    }

    private static RestoreTab Tab(string title, string? host) => new() { Request = new(title, @"D:\repo"), HostId = host };

    private static RestoreState State(bool clean, int pid, params RestoreTab[] tabs) =>
        new() { SavedUtc = DateTime.UtcNow, Clean = clean, Reason = "change", Pid = pid, Tabs = tabs };

    [Test]
    public void An_unclean_run_s_tabs_whose_host_died_come_back_and_the_file_is_rotated()
    {
        var model = NewModel();
        var clis = new FakeClis();
        OpenClis.Use(model, clis);
        var store = new SessionRestoreStore(temps.New());
        store.Save(State(false, 1, Tab("Alive", "live"), Tab("Dead", "dead"), Tab("Unhosted", null)));
        using var restore = new StartRestore(model, store, _ => false, id => id == "live");

        var lines = restore.Begin();

        Assert.That(clis.Reopened.Select(t => t.Request.Title), Is.EqualTo(new[] { "Dead", "Unhosted" }));
        Assert.That(lines, Is.EqualTo(new[] { "Dead", "Unhosted" }));
        Assert.That(restore.Previous!.Tabs, Has.Count.EqualTo(3));
        Assert.That(File.Exists(store.CurrentPath), Is.False);
        Assert.That(File.Exists(store.RotatedPath(1)), Is.True);
    }

    [Test]
    public void After_a_clean_exit_only_hosted_tabs_whose_host_died_come_back()
    {
        var model = NewModel();
        var clis = new FakeClis();
        OpenClis.Use(model, clis);
        var store = new SessionRestoreStore(temps.New());
        store.Save(State(true, 1, Tab("Dead", "dead"), Tab("Unhosted", null)));
        using var restore = new StartRestore(model, store, _ => false, _ => false);

        restore.Begin();

        Assert.That(clis.Reopened.Select(t => t.Request.Title), Is.EqualTo(new[] { "Dead" }));
    }

    [Test]
    public void A_file_another_running_dashboard_wrote_is_neither_read_nor_written()
    {
        var model = NewModel();
        var clis = new FakeClis();
        OpenClis.Use(model, clis);
        var store = new SessionRestoreStore(temps.New());
        store.Save(State(false, 4242, Tab("Theirs", null)));
        using var restore = new StartRestore(model, store, pid => pid == 4242, _ => false);

        Assert.That(restore.Begin(), Is.Empty);
        restore.Track();
        restore.Write();
        restore.Exit();

        Assert.That(clis.Reopened, Is.Empty);
        Assert.That(restore.Previous, Is.Null);
        Assert.That(store.Load()!.Pid, Is.EqualTo(4242));
        Assert.That(File.Exists(store.RotatedPath(1)), Is.False);
    }

    [Test]
    public void The_open_clis_are_written_unclean_and_marked_clean_at_exit()
    {
        var model = NewModel();
        model.Tabs.Put("a@x.com", new TabEntry("t1", TabKind.Terminal, "Alpha", TabState.Idle, null, ""));
        OpenClis.Use(model, new CliHostOpenClis(model, () => [new TermSessionRecord { Id = "t1", Cwd = @"D:\repo", CommandLine = "orchestrator host" }]));
        var store = new SessionRestoreStore(temps.New());
        using var restore = new StartRestore(model, store, _ => false, _ => false);
        restore.Begin();

        restore.Write();
        var written = store.Load()!;
        restore.Exit();
        restore.Write();
        var exited = store.Load()!;

        Assert.That(written.Clean, Is.False);
        Assert.That(written.Tabs.Select(t => (t.HostId, t.Request.CommandLine)), Is.EqualTo(new[] { ((string?)"t1", (string?)"orchestrator host") }));
        Assert.That(exited.Clean, Is.True);
        Assert.That(exited.Reason, Is.EqualTo("exit"));
        Assert.That(exited.Tabs, Has.Count.EqualTo(1));
    }

    [Test]
    public void A_host_with_no_panes_reopens_a_tab_through_its_starter_and_lists_it()
    {
        var model = NewModel();
        var started = new List<PaneRequest>();
        var clis = new CliHostOpenClis(model, () => [], start: request => { started.Add(request); return "new1"; });

        var (cli, line) = clis.Reopen(new RestoreTab { Request = new("Alpha", @"D:\repo") { CommandLine = "orchestrator host" }, HandoffCode = "code-a" });

        Assert.That(started, Has.Count.EqualTo(1));
        Assert.That(cli!.TermId, Is.EqualTo("new1"));
        Assert.That(cli.HandoffCode, Is.EqualTo("code-a"));
        Assert.That(line, Does.Contain("reopened"));
    }

    [Test]
    public void A_tab_that_cannot_start_is_reported_not_thrown()
    {
        var clis = new CliHostOpenClis(NewModel(), () => [], start: _ => throw new InvalidOperationException("no host exe"));

        var (cli, line) = clis.Reopen(new RestoreTab { Request = new("Alpha", @"D:\repo") });

        Assert.That(cli, Is.Null);
        Assert.That(line, Does.Contain("not reopened (no host exe)"));
    }

    [Test]
    public void A_crash_opens_a_recovery_and_no_new_one_is_written_until_it_is_signed_off()
    {
        var store = new SessionRestoreStore(temps.New());
        var recoveries = new RecoveryStore(store.Directory);
        void Crash(string title)
        {
            var model = NewModel();
            OpenClis.Use(model, new FakeClis());
            store.Save(State(false, 1, Tab(title, "dead")));
            using var restore = new StartRestore(model, store, _ => false, _ => false);
            restore.Begin();
        }

        Crash("First");
        Crash("Second");
        var open = recoveries.Open()!;

        Assert.That((open.Number, open.State.Tabs.Single().Request.Title), Is.EqualTo((1, "First")));
        Assert.That(File.Exists(recoveries.PathOf(2)), Is.False);

        recoveries.SignOff(open);
        Assert.That(recoveries.Open(), Is.Null);
        Crash("Third");
        Assert.That((recoveries.Open()!.Number, recoveries.Open()!.State.Tabs.Single().Request.Title), Is.EqualTo((2, "Third")));
        Assert.That(File.Exists(recoveries.PathOf(1)), Is.True);
    }
}
