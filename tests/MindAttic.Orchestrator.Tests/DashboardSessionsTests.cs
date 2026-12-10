using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Dashboard.Sessions;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3690: save, restore and report run in Core with no WPF: <see cref="QuickLoadPlan{TPane}"/> orders what Quick
/// Load All resumes, <see cref="QuickAll"/> works one repo at a time and says what it did, and <see cref="SessionsModel"/> keeps one
/// run at a time and the modes Quick Save All wound down.</summary>
public sealed class DashboardSessionsTests
{
    private sealed record Pane(string Name);

    private static RestoreTab Tab(string title, string dir = @"C:\W\A", string? host = null, bool menu = false,
        IReadOnlyList<string>? allocate = null, IReadOnlyList<string>? crossrepo = null, string? code = null) =>
        new() { Request = new PaneRequest(title, dir) { IsMenu = menu }, HostId = host, Allocate = allocate, Crossrepo = crossrepo, HandoffCode = code };

    [Test]
    public void Quick_load_takes_each_tab_open_else_parked_else_reopened_in_the_saved_order()
    {
        var open = new Pane("open");
        var parked = new Pane("parked");
        var reopened = new Pane("reopened");
        var state = new RestoreState
        {
            SelectedTab = 2,
            Tabs = [Tab("open"), Tab("parked"), Tab("reopened"), Tab("gone"), Tab("menu", menu: true)],
        };
        var calls = new List<string>();
        var plan = QuickLoadPlan<Pane>.Build(state, null,
            t => { calls.Add("open:" + t.Request.Title); return t.Request.Title == "open" ? open : null; },
            t => { calls.Add("parked:" + t.Request.Title); return t.Request.Title == "parked" ? parked : null; },
            t =>
            {
                calls.Add("reopen:" + t.Request.Title);
                return t.Request.Title switch { "reopened" => reopened, "menu" => new Pane("menu"), _ => null };
            });

        Assert.That(plan.Targets.Select(t => t.Pane), Is.EqualTo(new[] { open, parked, reopened }), "the saved order; a tab not had and a menu are skipped");
        Assert.That(plan.Targets.Select(t => t.Reopened), Is.EqualTo(new[] { false, true, true }));
        Assert.That(plan.Targets.Any(t => t.Alive), Is.False);
        Assert.That(plan.Shown, Is.SameAs(reopened));
        Assert.That((plan.Reopened, plan.AlreadyOpen), Is.EqualTo((3, 1)), "the menu came back but isn't a target");
        Assert.That(calls.Take(4), Is.EqualTo(new[] { "open:open", "open:parked", "parked:parked", "open:reopened" }),
            "a tab that's open is never resumed or reopened, and a parked one is never reopened beside itself");
    }

    [Test]
    public void On_start_a_cli_that_outlived_the_last_run_only_gets_its_modes_back()
    {
        var alive = new Pane("alive");
        var other = new Pane("other");
        var state = new RestoreState { SelectedTab = 0, Tabs = [Tab("alive"), Tab("other")] };
        var plan = QuickLoadPlan<Pane>.Build(state, new HashSet<Pane> { alive },
            t => t.Request.Title == "alive" ? alive : other, _ => null, _ => null);

        Assert.That(plan.Targets.Select(t => (t.Alive, t.Reopened)), Is.EqualTo(new[] { (true, false), (false, true) }));
        Assert.That(plan.AlreadyOpen, Is.EqualTo(2));
        Assert.That(plan.Shown, Is.SameAs(alive));
    }

    [Test]
    public async Task Per_repo_runs_in_order_within_a_repo_and_lands_each_result_at_its_index()
    {
        var items = new[] { @"C:\W\A|1", @"C:\W\B|1", @"c:\w\a|2", @"C:\W\A|3" };
        var seen = new List<string>();
        var gate = new object();
        var results = await QuickAll.PerRepoAsync(items, i => i.Split('|')[0], async i =>
        {
            await Task.Yield();
            lock (gate) seen.Add(i);
            return i.ToUpperInvariant();
        });

        Assert.That(results, Is.EqualTo(items.Select(i => i.ToUpperInvariant())));
        var repoA = seen.Where(s => s.StartsWith(@"C:\W\A", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.That(repoA, Is.EqualTo(new[] { @"C:\W\A|1", @"c:\w\a|2", @"C:\W\A|3" }), "one repo's handoff is one slot: its CLIs go one at a time");
    }

    [Test]
    public void A_resumed_cli_gets_crossrepo_then_allocate_and_the_run_says_what_it_did()
    {
        Assert.That(QuickAll.ModeCommands(Tab("a", allocate: ["A"], crossrepo: ["all"])), Is.EqualTo(new[] { "/crossrepo all", "/allocate" }));
        Assert.That(QuickAll.ModeCommands(Tab("a")), Is.Empty);

        var a = new Pane("Ann");
        var b = new Pane("Bob");
        var state = new RestoreState
        {
            Reason = SaveStateStore.SaveAllReason,
            SavedUtc = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc),
            Tabs = [Tab("a", @"C:\W\Alpha\", allocate: ["Alpha"], code: "XY12"), Tab("b", @"C:\W\Beta")],
        };
        var plan = QuickLoadPlan<Pane>.Build(state, null, t => t.Request.Title == "a" ? a : null, _ => null, _ => b);
        Assert.That(QuickAll.LoadNote(state, plan), Does.StartWith("From the save state of ")
            .And.EndWith(": 1 tab(s) reopened, 1 already open, /allocate turned back on in 1."));
        Assert.That(QuickAll.ResumedLines(plan, [true, true], p => p.Name),
            Is.EqualTo(new[] { "Ann in Alpha: /quickload XY12", "Bob in Beta: carry on (no handoff code), reopened" }));
        Assert.That(QuickAll.ResumedLines(plan, [false, true], p => p.Name), Has.Count.EqualTo(1));

        Assert.That(QuickAll.SaveNote(true, 3, 0), Is.EqualTo("Saved 3 tab(s) as one save state."));
        Assert.That(QuickAll.SaveNote(false, 3, 2), Does.StartWith("The save state couldn't be written (see the log). /allocate is off in 2 CLI(s)"));
    }

    [Test]
    public void One_quick_save_and_one_quick_load_run_at_a_time()
    {
        var model = new SessionsModel();
        Assert.That(model.TryBeginSave(), Is.True);
        Assert.That(model.TryBeginSave(), Is.False);
        Assert.That(model.TryBeginLoad(), Is.True, "a save doesn't hold a load up");
        Assert.That(model.Slice(), Is.EqualTo(SessionsSlice.Empty with { Saving = true, Loading = true }));
        model.EndSave();
        model.EndLoad();
        Assert.That(model.Slice(), Is.EqualTo(SessionsSlice.Empty));
        Assert.That(model.TryBeginSave(), Is.True);
    }

    [Test]
    public void The_main_windows_page_is_kept_once_and_a_blank_one_is_ignored()
    {
        var model = new SessionsModel();
        var changes = 0;
        model.PageChanged += () => changes++;

        model.KeepPage(new SessionPage("/code/cli/abc", " "));
        model.KeepPage(new SessionPage("/code/cli/abc"));
        model.KeepPage(new SessionPage(" ", "ann@x"));
        model.KeepPage(null);

        Assert.Multiple(() =>
        {
            Assert.That(model.Page, Is.EqualTo(new SessionPage("/code/cli/abc")), "a blank login is none");
            Assert.That(model.Slice().Page, Is.EqualTo(model.Page));
            Assert.That(changes, Is.EqualTo(1), "the same page again, or a blank one, changes nothing");
        });
    }

    [Test]
    public void The_modes_quick_save_wound_down_are_kept_until_allocate_is_on_again()
    {
        var model = new SessionsModel();
        var pane = new Pane("a");
        var idle = new Pane("b");
        model.Wind(pane, ["A"], ["B"]);
        model.Wind(idle, null, ["C"]);

        var held = model.MarksOf(pane, null, null);
        Assert.That((held.Allocate, held.Crossrepo), Is.EqualTo((new[] { "A" }, new[] { "B" })));
        Assert.That(model.MarksOf(idle, null, null), Is.EqualTo(((IReadOnlyList<string>?)null, (IReadOnlyList<string>?)null)), "a CLI not allocating isn't held");

        var (allocate, crossrepo) = model.MarksOf(pane, ["Z"], null);
        Assert.That(allocate, Is.EqualTo(new[] { "Z" }));
        Assert.That(crossrepo, Is.Null, "allocate on again lets go of what was held");
        Assert.That(model.MarksOf(pane, null, null).Allocate, Is.Null);
    }

    [Test]
    public void The_remembered_tabs_come_from_the_last_run_s_restore_file()
    {
        var previous = new RestoreState
        {
            SelectedTab = 1,
            Tabs = [Tab("a", host: "a1") with { Chosen = true }, Tab("b", host: "b1"), Tab("c") with { Chosen = true }],
        };
        Assert.That(SessionsModel.RememberedTerms(previous), Is.EqualTo(new[] { "a1" }));
        Assert.That(SessionsModel.RememberedShown(previous), Is.EqualTo("b1"));
        Assert.That(SessionsModel.RememberedShown(previous with { SelectedTab = 2 }), Is.Null);
        Assert.That(SessionsModel.RememberedTerms(null), Is.Empty);
    }

    [Test]
    public void The_command_records_name_their_commands()
    {
        Assert.That(new[] { SessionsQuicksaveShownCommand.Name, SessionsQuickSaveAllCommand.Name, SessionsQuickLoadAllCommand.Name, WriteUsageReportCommand.Name },
            Is.EqualTo(new[] { "cmd.sessions.quicksaveShown", "cmd.sessions.quickSaveAll", "cmd.sessions.quickLoadAll", "cmd.report.usage" }));
    }
}
