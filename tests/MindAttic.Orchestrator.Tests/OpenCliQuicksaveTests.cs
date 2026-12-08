using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Sessions;
using MindAttic.Orchestrator.Ui.Dashboard.Tabs;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The open-CLI seam (M.ORCH-T4110): a forced quicksave runs over whatever CLIs the host gives, Core handles
/// <c>cmd.sessions.quicksaveShown</c> on them, and a host with no panes lists the TermHost sessions behind its tabs.</summary>
[TestFixture]
public sealed class OpenCliQuicksaveTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(60), Tick = TimeSpan.FromMilliseconds(10);

    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private sealed class FakeCli(string directory) : IOpenCli
    {
        public List<string> Typed { get; } = [];
        public bool Types { get; init; } = true;
        public string Name { get; init; } = "repo";
        public string Directory => directory;
        public string? SessionId { get; init; }
        public string? TermId { get; init; }
        public int? CliPid => null;
        public bool Ended { get; init; }
        public bool Parked => false;
        public string? HandoffCode { get; set; }

        public Task<bool> TypeAsync(string text)
        {
            Typed.Add(text);
            return Task.FromResult(Types);
        }
    }

    private sealed class FakeClis(params IOpenCli[] open) : IOpenClis
    {
        public List<string> Told { get; } = [];
        public IReadOnlyList<IOpenCli> Open => open;
        public IOpenCli? Shown { get; init; }
        public void Notify(string title, string text) => Told.Add($"{title}: {text}");
    }

    private DashboardModel NewModel()
    {
        var dir = temps.New();
        return new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir });
    }

    [Test]
    public async Task A_cli_that_cannot_be_typed_into_saves_nothing()
    {
        var cli = new FakeCli(temps.New()) { Types = false };

        Assert.That(await OpenCliQuicksave.QuicksaveOneAsync(cli, Short, Tick), Is.Null);
        Assert.That(cli.Typed, Is.EqualTo(new[] { "/quicksave" }));
        Assert.That(cli.HandoffCode, Is.Null);
    }

    [Test]
    public async Task A_cli_that_never_writes_its_handoff_is_given_up_on_and_said_so()
    {
        var cli = new FakeCli(temps.New()) { Name = "Alpha", TermId = "term-1" };
        var clis = new FakeClis(cli);

        Assert.That(await OpenCliQuicksave.QuicksaveShownAsync(clis, "TERM-1", Short, Tick), Is.True);
        Assert.That(cli.Typed, Is.EqualTo(new[] { "/quicksave" }));
        Assert.That(clis.Told, Has.Count.EqualTo(1));
        Assert.That(clis.Told[0], Does.StartWith("Quicksave: Alpha didn't quicksave in time"));
    }

    [Test]
    public async Task The_shown_cli_is_saved_when_no_session_is_named_and_a_claude_session_names_one_too()
    {
        var shown = new FakeCli(temps.New());
        var other = new FakeCli(temps.New()) { SessionId = "abc" };
        var clis = new FakeClis(shown, other) { Shown = shown };

        await OpenCliQuicksave.QuicksaveShownAsync(clis, null, Short, Tick);
        await OpenCliQuicksave.QuicksaveShownAsync(clis, "abc", Short, Tick);

        Assert.That(shown.Typed, Has.Count.EqualTo(1));
        Assert.That(other.Typed, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task No_such_cli_an_ended_one_and_no_shown_one_are_refused_untyped()
    {
        var ended = new FakeCli(temps.New()) { SessionId = "gone", Ended = true };
        var clis = new FakeClis(ended) { Shown = ended };

        Assert.That(await OpenCliQuicksave.QuicksaveShownAsync(clis, "nobody", Short, Tick), Is.False);
        Assert.That(await OpenCliQuicksave.QuicksaveShownAsync(clis, null, Short, Tick), Is.False);
        Assert.That(await OpenCliQuicksave.QuicksaveShownAsync(new FakeClis(), null, Short, Tick), Is.False);
        Assert.That(ended.Typed, Is.Empty);
        Assert.That(clis.Told, Is.Empty);
    }

    [Test]
    public async Task Core_runs_quicksaveShown_on_the_open_clis_its_host_gave()
    {
        var model = NewModel();
        var clis = new FakeClis();
        OpenClis.Use(model, clis);

        Assert.That(model.Commands.Find(SessionsQuicksaveShownCommand.Name)?.Handled, Is.True);
        Assert.That(OpenClis.For(model), Is.SameAs(clis));
        var outcome = await model.Commands.InvokeAsync(SessionsQuicksaveShownCommand.Name, new SessionsQuicksaveShownCommand("nobody"));
        Assert.That(outcome.Ok, Is.True);
        Assert.That(outcome.ResultAs<bool>(), Is.False);
    }

    [Test]
    public async Task A_host_with_no_panes_lists_the_running_sessions_behind_its_own_terminal_tabs()
    {
        var model = NewModel();
        model.Tabs.Put("a@x.com", new TabEntry("t1", TabKind.Terminal, "Alpha", TabState.Idle, null, ""));
        model.Tabs.Put("a@x.com", new TabEntry("t2", TabKind.Terminal, "Menu", TabState.Idle, null, ""));
        model.Tabs.Put("a@x.com", new TabEntry("t3", TabKind.Terminal, "Exited", TabState.Idle, null, ""));
        model.Tabs.Put("a@x.com", new TabEntry("t4", TabKind.Terminal, "Peer", TabState.Idle, null, "", Node: "other-pc"));
        model.Tabs.Put("a@x.com", new TabEntry("t5", TabKind.Chat, "Chat", TabState.Idle, null, ""));
        var typed = new List<string>();
        var clis = new TermHostOpenClis(model, () =>
        [
            new TermSessionRecord { Id = "t1", Cwd = @"D:\repo" },
            new TermSessionRecord { Id = "t2", IsMenu = true },
            new TermSessionRecord { Id = "t3", State = TermSessionStates.Exited },
            new TermSessionRecord { Id = "t4" },
            new TermSessionRecord { Id = "t5" },
            new TermSessionRecord { Id = "untabbed" },
        ], (id, text) => { typed.Add($"{id} {text}"); return Task.FromResult(true); });

        var open = clis.Open;

        Assert.That(open.Select(c => c.TermId), Is.EqualTo(new[] { "t1" }));
        Assert.That((open[0].Name, open[0].Directory, open[0].Ended), Is.EqualTo(("Alpha", @"D:\repo", false)));
        Assert.That(clis.Shown, Is.Null);
        open[0].HandoffCode = "code-1";
        Assert.That(clis.Open[0].HandoffCode, Is.EqualTo("code-1"));
        Assert.That(await open[0].TypeAsync("/quicksave"), Is.True);
        Assert.That(typed, Is.EqualTo(new[] { "t1 /quicksave" }));
    }
}
