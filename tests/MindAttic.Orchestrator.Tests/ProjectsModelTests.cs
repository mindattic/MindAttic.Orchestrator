using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The project roster in Core (M.ORCH-T4053): the projects slice from a roster read, the empty reason, a failed read keeping
/// the last list, and where cmd.project.open opens (the General Prompt at the workspace root, a cloned roster repo's folder).</summary>
public sealed class ProjectsModelTests
{
    private const string Root = @"D:\Projects\MindAttic";

    private static ProjectsModel Model(Func<IReadOnlyList<RosterProject>> roster) =>
        new(_ => Task.FromResult(roster()), () => "No repo carries the topic.");

    [Test]
    public async Task A_read_publishes_each_project_and_whether_its_cloned()
    {
        var model = Model(() => [new("GTFO.EZ", Root + @"\GTFO.EZ", null), new("MindAttic.Tickets", Root + @"\MindAttic.Tickets", null) { NotCloned = true }]);
        Assert.That(model.Source.Value.Loaded, Is.False);
        await model.RefreshAsync();
        var slice = model.Source.Value;
        Assert.That(slice.Loaded, Is.True);
        Assert.That(slice.EmptyReason, Is.Null);
        Assert.That(slice.Projects.Select(p => (p.Name, p.NotCloned)), Is.EqualTo(new[] { ("GTFO.EZ", false), ("MindAttic.Tickets", true) }));
    }

    [Test]
    public async Task An_empty_roster_says_why_and_a_failed_read_keeps_the_last()
    {
        var fail = false;
        var model = Model(() => fail ? throw new InvalidOperationException("offline") : []);
        await model.RefreshAsync();
        Assert.That(model.Source.Value.EmptyReason, Is.EqualTo("No repo carries the topic."));
        fail = true;
        await model.RefreshAsync();
        Assert.That(model.Source.Value.Loaded, Is.True);
    }

    [Test]
    public async Task Open_targets_the_workspace_root_or_a_cloned_roster_repo()
    {
        var model = Model(() => [new("GTFO.EZ", Root + @"\GTFO.EZ", null), new("MindAttic.Tickets", Root + @"\MindAttic.Tickets", null) { NotCloned = true }]);
        await model.RefreshAsync();
        Assert.Multiple(() =>
        {
            Assert.That(model.Target(new OpenProjectCommand("a@example.com", null, "Claude"), Root), Is.EqualTo(Root));
            Assert.That(model.Target(new OpenProjectCommand("a@example.com", "gtfo.ez", "Claude"), Root), Is.EqualTo(Root + @"\GTFO.EZ"));
            Assert.That(model.Target(new OpenProjectCommand("a@example.com", "MindAttic.Tickets", "Claude"), Root), Is.Null);
            Assert.That(model.Target(new OpenProjectCommand("a@example.com", "Nope", "Claude"), Root), Is.Null);
        });
    }
}
