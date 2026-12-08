using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Sessions;
using MindAttic.Orchestrator.Ui.Dashboard.Tabs;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The Claude session id on the open-CLI seam for a host with no panes (M.ORCH-T4292): a TermHost CLI's is its badge's,
/// a save state keeps it, a saved tab is found by it when its TermHost session changed, and the badge file carries it. The
/// sessions and badges are fakes.</summary>
[TestFixture]
public sealed class TermHostOpenClisSessionTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private DashboardModel NewModel()
    {
        var dir = temps.New();
        return new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir });
    }

    private static Dictionary<string, TermActivityEntry> Badges(params (string Term, string? Session, int? Pid)[] rows) =>
        rows.ToDictionary(r => r.Term, r => new TermActivityEntry(TermActivity.Idle, 0) { SessionId = r.Session, CliPid = r.Pid }, StringComparer.OrdinalIgnoreCase);

    [Test]
    public void A_cli_s_session_and_pid_are_its_badge_s_and_a_save_state_keeps_the_session()
    {
        var model = NewModel();
        model.Tabs.Put("a@x.com", new TabEntry("t1", TabKind.Terminal, "Alpha", TabState.Idle, null, ""));
        model.Tabs.Put("a@x.com", new TabEntry("t2", TabKind.Terminal, "Beta", TabState.Idle, null, ""));
        var clis = new TermHostOpenClis(model,
            () => [new TermSessionRecord { Id = "t1", Cwd = @"D:\a", CommandLine = "orchestrator host" }, new TermSessionRecord { Id = "t2", Cwd = @"D:\b", CommandLine = "orchestrator host" }],
            badges: () => Badges(("t1", "claude-1", 41)));

        var open = clis.Open;
        var state = OpenCliSaveAll.Capture(clis, "change", clean: false);

        Assert.That(open.Select(c => (c.TermId, c.SessionId, c.CliPid)), Is.EqualTo(new[] { ((string?)"t1", (string?)"claude-1", (int?)41), ("t2", null, null) }));
        Assert.That(state.Tabs.Select(t => (t.HostId, t.SessionId)), Is.EqualTo(new[] { ((string?)"t1", (string?)"claude-1"), ("t2", null) }));
    }

    [Test]
    public void A_saved_tab_is_the_running_session_its_claude_session_is_in_now()
    {
        var clis = new TermHostOpenClis(NewModel(), () => [new TermSessionRecord { Id = "t9", Cwd = @"D:\a" }], badges: () => Badges(("t9", "claude-1", 41)));

        var found = clis.OpenOf(new RestoreTab { Request = new("Alpha", @"D:\a"), HostId = "gone", SessionId = "claude-1" });
        var other = clis.OpenOf(new RestoreTab { Request = new("Beta", @"D:\b"), HostId = "gone", SessionId = "claude-2" });

        Assert.That(found?.TermId, Is.EqualTo("t9"));
        Assert.That(other, Is.Null);
    }

    [Test]
    public void The_badge_file_carries_the_session_and_a_new_one_is_a_change()
    {
        var path = Path.Combine(temps.New(), "term-activity.json");
        var entry = new TermActivityEntry(TermActivity.Idle, 0) { SessionId = "claude-1" };

        Assert.That(TermActivity.Write(new Dictionary<string, TermActivityEntry> { ["t1"] = entry }, path), Is.True);

        Assert.That(TermActivity.Read(DateTime.UtcNow, path)["t1"].SessionId, Is.EqualTo("claude-1"));
        Assert.That((entry with { SessionId = "claude-2" }).ChangeKey, Is.Not.EqualTo(entry.ChangeKey));
    }
}
