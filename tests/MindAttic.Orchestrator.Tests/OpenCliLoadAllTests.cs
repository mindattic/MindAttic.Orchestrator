using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Dashboard.Sessions;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Quick Load All in Core (M.ORCH-T4112): the newer of the save state and the host's autosave is restored over the
/// open-CLI seam, a tab not open is reopened through it, a CLI that outlived the last run gets only its modes back, and a second
/// run is refused while one runs. Every CLI here is a fake: nothing is started or typed into.</summary>
[TestFixture]
public sealed class OpenCliLoadAllTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(60), Tick = TimeSpan.FromMilliseconds(5);

    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private sealed class FakeCli(string name, string? term) : IOpenCli
    {
        public List<string> Typed { get; } = [];
        public string Name => name;
        public string Directory => @"D:\" + name;
        public string? SessionId => null;
        public string? TermId => term;
        public int? CliPid { get; init; }
        public bool Ended { get; init; }
        public bool Parked => false;
        public string? HandoffCode { get; set; }

        public Task<bool> TypeAsync(string text)
        {
            Typed.Add(text);
            return Task.FromResult(true);
        }
    }

    private sealed class FakeClis(params FakeCli[] open) : IOpenClis
    {
        public List<FakeCli> Reopened { get; } = [];
        public List<IOpenCli> ShownNow { get; } = [];
        public bool ReopenNothing { get; init; }
        public RestoreState? Previous { get; init; }
        public IReadOnlyList<IOpenCli> Open => open;
        public IOpenCli? Shown => null;
        public void Notify(string title, string text) { }
        public void Show(IOpenCli cli) => ShownNow.Add(cli);

        public (IOpenCli? Cli, string Line) Reopen(RestoreTab tab)
        {
            if (ReopenNothing) return (null, $"{tab.Request.Title}: not reopened");
            var cli = new FakeCli(tab.Request.Title, "new-" + tab.Request.Title) { CliPid = 1 };
            Reopened.Add(cli);
            return (cli, $"{tab.Request.Title}: reopened");
        }
    }

    private static RestoreTab Tab(string title, string? host, string? code = null, IReadOnlyList<string>? allocate = null) =>
        new() { Request = new(title, @"D:\" + title), HostId = host, HandoffCode = code, Allocate = allocate };

    private static RestoreState State(DateTime savedUtc, string reason, int? selected, params RestoreTab[] tabs) =>
        new() { SavedUtc = savedUtc, Clean = false, Reason = reason, Pid = 1, SelectedTab = selected, Tabs = tabs };

    [Test]
    public async Task An_open_cli_is_resumed_on_its_handoff_and_a_closed_tab_is_reopened_through_the_seam()
    {
        var a = new FakeCli("A", "t1");
        var clis = new FakeClis(a);
        var sessions = new SessionsModel();
        var store = new SaveStateStore(temps.New());
        store.Save(State(DateTime.UtcNow, SaveStateStore.SaveAllReason, 1, Tab("A", "t1", "code-a"), Tab("B", "gone")));

        var result = await OpenCliLoadAll.RunAsync(sessions, clis, store: store, ready: Short, poll: Tick);

        Assert.That(a.Typed, Is.EqualTo(new[] { SaveStateStore.ResumePrompt(Tab("A", "t1", "code-a")) }));
        Assert.That(clis.Reopened.Select(c => c.Name), Is.EqualTo(new[] { "B" }));
        Assert.That(clis.Reopened[0].Typed, Is.EqualTo(new[] { SaveStateStore.ResumePrompt(Tab("B", "gone")) }));
        Assert.That(clis.ShownNow, Is.EqualTo(new IOpenCli[] { clis.Reopened[0] }));
        Assert.That((result.Acted, result.Total, result.Resumed.Count), Is.EqualTo((2, 2, 2)));
        Assert.That(result.Note, Does.Contain("1 tab(s) reopened, 1 already open"));
        Assert.That(store.LastLoadedUtc(), Is.Not.Null);
        Assert.That(sessions.IsLoading, Is.False);
    }

    [Test]
    public async Task The_host_s_autosave_is_restored_when_it_is_newer_than_the_save_state()
    {
        var a = new FakeCli("A", "t1");
        var store = new SaveStateStore(temps.New());
        store.Save(State(DateTime.UtcNow.AddHours(-1), SaveStateStore.SaveAllReason, null, Tab("A", "t1", "old")));
        var clis = new FakeClis(a) { Previous = State(DateTime.UtcNow, "change", null, Tab("A", "t1", "new")) };

        var result = await OpenCliLoadAll.RunAsync(new SessionsModel(), clis, store: store, ready: Short, poll: Tick);

        Assert.That(a.Typed, Is.EqualTo(new[] { SaveStateStore.ResumePrompt(Tab("A", "t1", "new")) }));
        Assert.That(result.Note, Does.StartWith("From the autosave"));
    }

    [Test]
    public async Task A_cli_that_outlived_the_last_run_gets_only_its_modes_back_and_nothing_is_shown()
    {
        var a = new FakeCli("A", "t1");
        var b = new FakeCli("B", "t2");
        var clis = new FakeClis(a, b);
        var store = new SaveStateStore(temps.New());
        var allocating = Tab("A", "t1", "code-a", ["A"]);
        store.Save(State(DateTime.UtcNow, SaveStateStore.SaveAllReason, 0, allocating, Tab("B", "t2", "code-b")));

        var result = await OpenCliLoadAll.RunAsync(new SessionsModel(), clis, new HashSet<IOpenCli> { a, b }, store, Short, Tick);

        Assert.That(a.Typed, Is.EqualTo(QuickAll.ModeCommands(allocating)));
        Assert.That(a.Typed, Is.Not.Empty);
        Assert.That(b.Typed, Is.Empty);
        Assert.That(clis.ShownNow, Is.Empty);
        Assert.That((result.Acted, result.Total), Is.EqualTo((1, 2)));
    }

    [Test]
    public async Task A_tab_that_can_t_be_had_is_skipped_and_an_ended_cli_is_never_typed_into()
    {
        var ended = new FakeCli("A", "t1") { Ended = true };
        var clis = new FakeClis(ended) { ReopenNothing = true };
        var store = new SaveStateStore(temps.New());
        store.Save(State(DateTime.UtcNow, SaveStateStore.SaveAllReason, null, Tab("A", "t1", "code-a"), Tab("B", "gone")));

        var result = await OpenCliLoadAll.RunAsync(new SessionsModel(), clis, store: store, ready: Short, poll: Tick);

        Assert.That(ended.Typed, Is.Empty);
        Assert.That((result.Acted, result.Total), Is.EqualTo((0, 1)));
    }

    [Test]
    public async Task No_save_state_restores_nothing_and_a_second_run_is_refused_while_one_runs()
    {
        var sessions = new SessionsModel();
        var store = new SaveStateStore(temps.New());

        var none = await OpenCliLoadAll.RunAsync(sessions, new FakeClis(), store: store);
        Assert.That((none.Total, none.Note), Is.EqualTo((0, "There's no save state yet: Quick Save All makes one.")));
        Assert.That(store.LastLoadedUtc(), Is.Null);

        Assert.That(sessions.TryBeginLoad(), Is.True);
        Assert.That((await OpenCliLoadAll.RunAsync(sessions, new FakeClis(), store: store)).Note, Is.EqualTo(SessionsModel.LoadRunning));
    }
}
