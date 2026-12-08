using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The project roster in Core (M.ORCH-T4053): the projects slice from a roster read, the empty reason, a failed read keeping
/// the last list, and where cmd.project.open opens (the General Prompt at the workspace root, a cloned roster repo's folder); Discover
/// Projects (M.ORCH-T4054) listing the unregistered repos and adding only the picked ones it lists.</summary>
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

    [Test]
    public void Discover_lists_unregistered_repos_and_add_appends_only_picked_ones_it_lists()
    {
        var root = Directory.CreateTempSubdirectory("orch-discover-").FullName;
        try
        {
            foreach (var name in new[] { "Known", "NewOne", "NewTwo" }) Directory.CreateDirectory(Path.Combine(root, name, ".git"));
            Directory.CreateDirectory(Path.Combine(root, "NotGit"));
            IReadOnlyList<RosterProject> Roster() => [new("Known", Path.Combine(root, "Known"), null)];
            Assert.That(ProjectsModel.Discover(root, Roster).Select(r => r.Name), Is.EqualTo(new[] { "NewOne", "NewTwo" }));

            IReadOnlyList<DiscoveredRepo>? appended = null;
            var added = ProjectsModel.Add(root, [Path.Combine(root, "NewTwo") + @"", Path.Combine(root, "Known"), Path.Combine(root, "NotGit")], Roster,
                r => { appended = r; return r.Count; });
            Assert.That(added, Is.EqualTo(1));
            Assert.That(appended!.Select(r => r.Name), Is.EqualTo(new[] { "NewTwo" }));
            Assert.That(ProjectsModel.Add(root, [Path.Combine(root, "NotGit")], Roster, _ => throw new AssertionException("nothing to append")), Is.Zero);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
