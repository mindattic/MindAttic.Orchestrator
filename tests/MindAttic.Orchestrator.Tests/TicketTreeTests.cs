using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Tickets;
using MindAttic.Tickets.Data;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The ticketTree slice (M.ORCH-T3872): roll-up from the leaves, the blocked flag from a requires link, expanding loads
/// children, and a working mark on its leaf.</summary>
[TestFixture]
public sealed class TicketTreeTests
{
    private static TicketRow Row(string id, string status = "open", string? parent = null, string? level = null, long priority = 0) =>
        new(id, "A", status, $"Summary {id}", null, level, parent, priority, "approved", null, null, null, "");

    // A-T1 epic > A-T2 story > A-T3 (closed), A-T4 tasks; A-T5 a lone task that requires A-T4.
    private static TicketTreeData Data(IReadOnlyDictionary<string, TicketWork>? work = null) => new(
        [Row("A-T1", level: "epic"), Row("A-T2", parent: "A-T1", level: "story"), Row("A-T3", "closed", "A-T2", "task"),
         Row("A-T4", parent: "A-T2", level: "task"), Row("A-T5", level: "task", priority: 5)],
        [("A-T5", "A-T4")],
        new Dictionary<string, long> { ["A-T4"] = 80_000 },
        work ?? new Dictionary<string, TicketWork>());

    private static TicketTreeModel Model(TicketTreeData data)
    {
        var model = new TicketTreeModel(Path.GetTempPath(), session => session == "s1" ? "NODE-B" : null);
        model.Load(data);
        return model;
    }

    [Test]
    public void Leaves_roll_up_to_the_repo_and_each_container()
    {
        var model = Model(Data());
        model.Expand(null, "A");
        model.Expand(null, "A-T1");
        model.Expand(null, "A-T2");
        var slice = model.Current;
        var repo = slice.Repos.Single();
        var epic = slice.Nodes.Single(n => n.Id == "A-T1");

        Assert.Multiple(() =>
        {
            Assert.That((repo.Repo, repo.Open, repo.Leaves, repo.LeavesDone, repo.Roots), Is.EqualTo(("A", 4, 3, 1, 2)));
            Assert.That((epic.Leaves, epic.LeavesDone, epic.Progress, epic.ChildCount), Is.EqualTo((2, 1, 0.5, 1)));
            Assert.That(slice.Nodes.Single(n => n.Id == "A-T3").Progress, Is.EqualTo(1));
            Assert.That(slice.Nodes.Select(n => n.Id), Is.EqualTo(new[] { "A-T5", "A-T1", "A-T2", "A-T4", "A-T3" }));
            Assert.That(slice.Nodes.Single(n => n.Id == "A-T4").Estimate, Is.EqualTo(80_000));
        });
    }

    [Test]
    public void A_requires_link_to_an_open_ticket_blocks()
    {
        var model = Model(Data());
        model.Expand(null, "A");
        var lone = model.Current.Nodes.Single(n => n.Id == "A-T5");
        Assert.That(lone.Blocked, Is.True);
        Assert.That(lone.BlockedBy, Is.EqualTo(new[] { "A-T4" }));

        var done = Data() with { Rows = [.. Data().Rows.Select(r => r.Id == "A-T4" ? r with { Status = "closed" } : r)] };
        model.Load(done);
        Assert.That(model.Current.Nodes.Single(n => n.Id == "A-T5").Blocked, Is.False);
    }

    [Test]
    public void Expanding_loads_children_and_collapsing_drops_them()
    {
        var model = Model(Data());
        Assert.That(model.Current.Nodes, Is.Empty);

        Assert.That(model.Expand("Ryan@Example.com", "A"), Is.True);
        Assert.That(model.Expand("ryan@example.com", "A"), Is.False);
        Assert.That(model.Current.Nodes.Select(n => (n.Id, n.ParentId)), Is.EqualTo(new[] { ("A-T5", (string?)null), ("A-T1", null) }));
        Assert.That(model.Current.Expanded["ryan@example.com"], Is.EqualTo(new[] { "A" }));

        model.Expand("ryan@example.com", "A-T1");
        Assert.That(model.Current.Nodes.Single(n => n.Id == "A-T2").ParentId, Is.EqualTo("A-T1"));

        Assert.That(model.Collapse("ryan@example.com", "A"), Is.True);
        Assert.That(model.Current.Nodes, Is.Empty);
    }

    [Test]
    public void A_working_mark_shows_on_its_leaf()
    {
        var model = Model(Data(new Dictionary<string, TicketWork> { ["A-T4"] = new(null, 0, "ryan@example.com", "s1", null) }));
        foreach (var id in new[] { "A", "A-T1", "A-T2" }) model.Expand(null, id);

        Assert.Multiple(() =>
        {
            Assert.That(model.Current.Nodes.Single(n => n.Id == "A-T4").Working, Is.EqualTo(new TicketWorker("ryan@example.com", "s1", "NODE-B")));
            Assert.That(model.Current.Nodes.Where(n => n.Id != "A-T4").Select(n => n.Working), Is.All.Null);
        });
    }

    [Test]
    public async Task Expand_and_collapse_run_as_commands()
    {
        var dir = Directory.CreateTempSubdirectory("tree-cmd").FullName;
        try
        {
            var dashboard = new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir });
            dashboard.TicketTree.Load(Data());
            var expanded = await dashboard.Commands.InvokeAsync(ExpandTicketCommand.Name, new ExpandTicketCommand("A"));
            var blank = await dashboard.Commands.InvokeAsync(CollapseTicketCommand.Name, new CollapseTicketCommand(" "));

            Assert.Multiple(() =>
            {
                Assert.That(expanded.ResultAs<bool>(), Is.True);
                Assert.That(dashboard.TicketTree.Current.Nodes, Has.Count.EqualTo(2));
                Assert.That(blank.Ok, Is.False);
            });
            dashboard.Stop();
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public void Reveal_expands_a_tickets_repo_and_ancestors_so_the_slice_loads_it()
    {
        var model = Model(Data());
        Assert.That(model.Current.Nodes.Any(n => n.Id == "A-T4"), Is.False);
        var reveal = model.Reveal("Someone@Example.com", "a-t4");
        Assert.Multiple(() =>
        {
            Assert.That(reveal?.Repo, Is.EqualTo("A"));
            Assert.That(reveal?.Ancestors, Is.EqualTo(new[] { "A-T1", "A-T2" }));
            Assert.That(model.Current.Nodes.Single(n => n.Id == "A-T4").ParentId, Is.EqualTo("A-T2"));
            Assert.That(model.Current.Expanded["someone@example.com"], Is.EquivalentTo(new[] { "A", "A-T1", "A-T2" }));
            Assert.That(model.Reveal(null, "A-T99"), Is.Null);
        });
    }
}
