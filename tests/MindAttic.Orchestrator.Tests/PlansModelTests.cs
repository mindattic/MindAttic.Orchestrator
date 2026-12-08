using MindAttic.Orchestrator.Status;
using MindAttic.Orchestrator.Ui.Dashboard.Plans;
using MindAttic.Tickets.Data;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The saved plans, the Roadmap's percent and its phases live in Core's PlansModel (M.ORCH-T3686), with no WPF.</summary>
[TestFixture]
public sealed class PlansModelTests
{
    private static readonly DateTime T0 = new(2026, 12, 7, 18, 0, 0, DateTimeKind.Utc);

    private static PlanEntry Plan(string name, int hoursAgo, string? status = null) =>
        new(name, "Alpha", $"{name} summary", status, $@"C:\w\Alpha\docs\plans\{name}.md", T0.AddHours(-hoursAgo));

    private static RoadmapNode Node(string id, string repo, double done, int total, string status = "open", string? working = null) =>
        new(id, repo, id + " name", "", null, "epic", status, "a@x.com", working, 0, [], done, total);

    [Test]
    public void A_new_read_changes_the_rows_and_says_so()
    {
        var model = new PlansModel();
        var changed = 0;
        model.Changed += (_, _) => changed++;
        Assert.That(model.Apply([Plan("one", 1), Plan("two", 3)], T0), Is.EqualTo(PlansApplied.Changed));
        Assert.That(model.Rows.Select(r => r.Title), Is.EqualTo(new[] { "one", "two" }));
        Assert.That(model.Slice.ToolTip, Is.EqualTo("Plans: 2 saved plans"));
        Assert.That(model.Slice.Title, Is.EqualTo("Plans (2)"));
        Assert.That(changed, Is.EqualTo(1));
    }

    [Test]
    public void The_same_plans_refresh_their_age_when_shut_and_are_left_alone_when_open()
    {
        var model = new PlansModel();
        model.Apply([Plan("one", 1)], T0);
        Assert.That(model.Apply([Plan("one", 1)], T0.AddHours(1)), Is.EqualTo(PlansApplied.Refreshed));
        Assert.That(model.Rows[0].Where, Is.EqualTo("Alpha · " + Formatting.Ago(T0.AddHours(-1), T0.AddHours(1))));
        model.Toggle();
        var kept = model.Rows;
        Assert.That(model.Apply([Plan("one", 1)], T0.AddHours(2)), Is.EqualTo(PlansApplied.Kept));
        Assert.That(model.Rows, Is.SameAs(kept));
    }

    [Test]
    public void Toggle_and_close_open_and_shut_the_list()
    {
        var model = new PlansModel();
        model.Toggle();
        Assert.That(model.IsOpen && model.Slice.IsOpen);
        model.Close();
        Assert.That(model.IsOpen, Is.False);
    }

    [Test]
    public void A_row_says_its_status_repo_and_age()
    {
        var row = PlanRow.From(Plan("one", 2, "Draft"), T0);
        Assert.That(row.Status, Is.EqualTo("Draft"));
        Assert.That(row.AccessibleName, Does.StartWith("Plan: one. Alpha. Status: Draft. last changed "));
        Assert.That(PlanRow.From(Plan("bare", 2), T0).Status, Is.Empty);
    }

    [Test]
    public void Texts_with_no_plans()
    {
        Assert.That(PlansModel.PlansLine(0), Is.EqualTo("Plans"));
        Assert.That(PlansModel.PlansLine(1), Is.EqualTo("Plans: 1 saved plan"));
        Assert.That(PlansModel.TitleOf(0), Is.EqualTo("Plans"));
        Assert.That(new PlansModel().Slice.EmptyText, Is.EqualTo(PlansModel.EmptyLine));
    }

    [Test]
    public void The_roadmap_percent_is_its_done_leaves_over_all_leaves()
    {
        var model = new PlansModel();
        Assert.That(model.RoadmapFraction, Is.Null);
        Assert.That(model.RoadmapLabel, Is.EqualTo("Roadmap"));
        model.SetRoadmap(new RoadmapTree([
            new RoadmapRepo("Alpha", null, null, 0, 0, 0, [Node("A-1", "Alpha", 3, 4)]),
            new RoadmapRepo("Beta", null, null, 0, 0, 0, [Node("B-1", "Beta", 0.5, 4)]),
        ]));
        Assert.That(model.RoadmapFraction, Is.EqualTo(3.5 / 8).Within(1e-9));
        Assert.That(model.RoadmapLabel, Is.EqualTo($"Roadmap ({3.5 / 8 * 100:0}%)"));
        Assert.That(PlansModel.RoadmapLabelOf(0), Is.EqualTo($"Roadmap ({0:0}%)"));
        Assert.That(PlansModel.RoadmapLabelOf(1), Is.EqualTo($"Roadmap ({100:0}%)"));
    }

    [Test]
    public void Phases_group_each_repo_with_its_milestone_and_top_level_tickets_in_portfolio_order()
    {
        var tree = new RoadmapTree([
            new RoadmapRepo("Alpha", "MS-1", "Ship it", 1, 2, 3, [Node("A-1", "Alpha", 1, 2), Node("A-2", "Alpha", 2, 2, "closed")]),
            new RoadmapRepo("Beta", null, null, 0, 0, 0, [Node("B-1", "Beta", 0, 2, working: "b@x.com")]),
        ]);
        var phases = PlansModel.PhasesOf(tree);
        Assert.That(phases.Phases.Select(p => p.Repo), Is.EqualTo(new[] { "Alpha", "Beta" }));
        var alpha = phases.Phases[0];
        Assert.That((alpha.MilestoneId, alpha.Milestone, alpha.ChecksPassed, alpha.ChecksTotal), Is.EqualTo(("MS-1", "Ship it", 2, 3)));
        Assert.That(alpha.Fraction, Is.EqualTo(0.75).Within(1e-9));
        Assert.That(alpha.Epics.Select(e => (e.Id, e.Fraction)), Is.EqualTo(new[] { ("A-1", 0.5), ("A-2", 1.0) }));
        Assert.That(phases.Phases[1].Milestone, Is.Null);
        Assert.That(phases.Phases[1].Epics[0].Who, Is.EqualTo("b@x.com"));
        Assert.That(phases.Fraction, Is.EqualTo(3.0 / 6).Within(1e-9));
    }

    [Test]
    public void Phases_are_empty_before_the_roadmap_is_read()
    {
        Assert.That(new PlansModel().Phases.Phases, Is.Empty);
        Assert.That(PlansModel.PhasesOf(RoadmapTree.Empty).Phases, Is.Empty);
    }
}
