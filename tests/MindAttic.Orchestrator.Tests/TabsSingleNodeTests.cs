using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Tabs;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T4227: a dashboard model outside a mesh keeps a tab's place and colour in its session's pane file, so the
/// next tabs pass, and a new model over the same files (a restarted host), lists and paints the tabs as they were left.</summary>
[TestFixture]
public sealed class TabsSingleNodeTests
{
    private const string Bob = "bob@example.com";
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    /// <summary>A model in no mesh whose tabs pass reads <paramref name="tabs"/> under Bob's login, in the order they started,
    /// and whose pane files are <paramref name="panes"/>.</summary>
    private DashboardModel Model(Dictionary<string, PaneRequest> panes, params TabEntry[] tabs)
    {
        var dir = temps.New();
        var model = new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
        {
            ReadMesh = _ => null, ReadLoginCards = _ => null,
            ReadTabs = (_, _) => [new LoginTabs(Bob, tabs)],
        };
        model.TabsFeed.ReadPane = id => panes.GetValueOrDefault(id);
        model.TabsFeed.SavePane = (id, change) =>
        {
            panes[id] = change(panes.GetValueOrDefault(id) ?? new PaneRequest(id, dir));
            return true;
        };
        return model;
    }

    private static TabEntry Own(string id) => new(id, TabKind.Terminal, id, TabState.Idle, null, "");

    private static string[] Ids(DashboardModel model) => [.. model.Tabs.TabsFor(Bob).Select(t => t.Id)];

    [Test]
    public async Task A_tab_reordered_outside_a_mesh_keeps_its_place_over_the_next_pass_and_a_restart()
    {
        var now = DateTime.UtcNow;
        var cards = UiHostLoginCardsTests.Fixture(now);
        var panes = new Dictionary<string, PaneRequest>();
        var model = Model(panes, Own("t1"), Own("t2"), Own("t3"));
        model.TabsFeed.Pass(cards, now);
        Assert.That(model.MeshFeed.Last, Is.Null, "no mesh");
        Assert.That(Ids(model), Is.EqualTo(new[] { "t1", "t2", "t3" }));

        Assert.That((await model.Commands.InvokeAsync(ReorderTabCommand.Name, new ReorderTabCommand("t3", Before: "t1"))).Ok, Is.True);
        Assert.That(Ids(model), Is.EqualTo(new[] { "t3", "t1", "t2" }));
        Assert.That(panes.Keys, Is.EquivalentTo(new[] { "t1", "t2", "t3" }), "each of the login's tabs is stamped");
        Assert.That(panes["t3"].Order, Is.LessThan(panes["t1"].Order!.Value));
        Assert.That(panes["t1"].Order, Is.LessThan(panes["t2"].Order!.Value));

        model.TabsFeed.Pass(cards, now);
        Assert.That(Ids(model), Is.EqualTo(new[] { "t3", "t1", "t2" }), "the next pass keeps it over the order they started in");

        var restarted = Model(panes, Own("t1"), Own("t2"), Own("t3"), Own("t4"));
        restarted.TabsFeed.Pass(cards, now);
        Assert.That(Ids(restarted), Is.EqualTo(new[] { "t3", "t1", "t2", "t4" }), "a tab with no place yet follows those that have one");
    }

    [Test]
    public void A_tab_recoloured_outside_a_mesh_keeps_its_colour_over_the_next_pass_and_a_restart()
    {
        var now = DateTime.UtcNow;
        var cards = UiHostLoginCardsTests.Fixture(now);
        var panes = new Dictionary<string, PaneRequest>();
        var model = Model(panes, Own("t1"), Own("t2"));
        model.TabsFeed.Pass(cards, now);

        Assert.That(TabActions.Recolor(model, "t2", "#c62828"), Is.True);
        Assert.That(panes["t2"].CustomColor, Is.EqualTo("#C62828"));
        model.TabsFeed.Pass(cards, now);
        Assert.That(model.Tabs.Get("t2")?.Color, Is.EqualTo("#C62828"), "the next pass keeps it");
        Assert.That(model.Tabs.Get("t1")?.Color, Is.Null, "a tab with no colour of its own keeps its login's");

        var restarted = Model(panes, Own("t1"), Own("t2"));
        restarted.TabsFeed.Pass(cards, now);
        Assert.That(restarted.Tabs.Get("t2")?.Color, Is.EqualTo("#C62828"));

        Assert.That(TabActions.Recolor(restarted, "t2", null), Is.True);
        Assert.That(panes["t2"].CustomColor, Is.Null);
        restarted.TabsFeed.Pass(cards, now);
        Assert.That(restarted.Tabs.Get("t2")?.Color, Is.Null, "its login's again");
    }

    [Test]
    public void SavePaneFile_changes_the_sessions_pane_file_and_keeps_the_rest_of_it()
    {
        var dir = temps.New();
        Assert.That(TermPaneFile.Write("t1", new PaneRequest("RD: Repo [Claude]", dir) { Repo = "Repo", CustomName = "mine" }, dir), Is.True);

        Assert.That(TabsFeed.SavePaneFile("t1", pane => pane with { Order = 5, CustomColor = "#C62828" }, dir), Is.True);
        var saved = TermPaneFile.Read("t1", dir);
        Assert.That(saved?.Order, Is.EqualTo(5));
        Assert.That(saved?.CustomColor, Is.EqualTo("#C62828"));
        Assert.That(saved?.CustomName, Is.EqualTo("mine"));
        Assert.That(saved?.Repo, Is.EqualTo("Repo"));

        Assert.That(TabsFeed.SavePaneFile("gone", pane => pane with { Order = 6 }, dir), Is.False, "no pane file and no session");
        Assert.That(TermPaneFile.Read("gone", dir), Is.Null);
    }
}
