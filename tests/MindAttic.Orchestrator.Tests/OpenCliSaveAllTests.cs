using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Dashboard.Sessions;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Quick Save All in Core (M.ORCH-T4111): every open CLI the host gives is quicksaved and written to a save state, a
/// second run is refused while one runs, and nothing open saves nothing.</summary>
[TestFixture]
public sealed class OpenCliSaveAllTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(60), Tick = TimeSpan.FromMilliseconds(10);

    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private sealed class FakeCli(string directory, string term) : IOpenCli
    {
        public List<string> Typed { get; } = [];
        public string Name => term;
        public string Directory => directory;
        public string? SessionId => null;
        public string? TermId => term;
        public int? CliPid => null;
        public bool Ended => false;
        public bool Parked => false;
        public string? HandoffCode { get; set; }

        public Task<bool> TypeAsync(string text)
        {
            Typed.Add(text);
            return Task.FromResult(true);
        }
    }

    private sealed class FakeClis(params IOpenCli[] open) : IOpenClis
    {
        public IReadOnlyList<IOpenCli> Open => open;
        public IOpenCli? Shown => open.Length > 1 ? open[1] : null;
        public void Notify(string title, string text) { }
    }

    [Test]
    public async Task Every_open_cli_is_quicksaved_and_kept_in_one_save_state()
    {
        var a = new FakeCli(temps.New(), "t1") { HandoffCode = "code-a" };
        var b = new FakeCli(temps.New(), "t2");
        var sessions = new SessionsModel();
        var store = new SaveStateStore(temps.New());

        var result = await OpenCliSaveAll.RunAsync(sessions, new FakeClis(a, b), new ContextCycler(temps.New()), store, Short, Tick);

        Assert.That((a.Typed, b.Typed), Is.EqualTo((new[] { "/quicksave" }, new[] { "/quicksave" })));
        Assert.That((result.Acted, result.Total), Is.EqualTo((0, 2)));
        Assert.That(sessions.IsSaving, Is.False);
        var state = store.Latest();
        Assert.That(state?.Reason, Is.EqualTo(SaveStateStore.SaveAllReason));
        Assert.That(state!.Tabs.Select(t => (t.HostId, t.HandoffCode, t.Request.Directory)),
            Is.EqualTo(new[] { ("t1", "code-a", a.Directory), ("t2", (string?)null, b.Directory) }));
        Assert.That(state.SelectedTab, Is.EqualTo(1));
    }

    [Test]
    public async Task A_run_while_one_runs_is_refused_and_no_open_cli_saves_nothing()
    {
        var sessions = new SessionsModel();
        var store = new SaveStateStore(temps.New());

        Assert.That((await OpenCliSaveAll.RunAsync(sessions, new FakeClis(), store: store)).Total, Is.Zero);
        Assert.That(store.Latest(), Is.Null);
        Assert.That(sessions.TryBeginSave(), Is.True);
        Assert.That((await OpenCliSaveAll.RunAsync(sessions, new FakeClis(), store: store)).Note, Is.EqualTo(SessionsModel.SaveRunning));
    }
}
