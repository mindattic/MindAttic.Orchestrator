using MindAttic.Orchestrator.Sessions;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T1585: the Launcher's Open Project Tab roster, read in-process for the tab right-click's project tree.</summary>
public sealed class ProjectRosterTests
{
    private static RosterProject P(string name, string? url = null) => new(name, $@"D:\Projects\{name}", url);

    [Test]
    public void Dot_named_projects_sharing_a_segment_nest_and_a_lone_one_stays_a_leaf_with_its_full_name()
    {
        var tree = ProjectRoster.Tree([P("Prose"), P("Unity.GridGame"), P("Unity.Rea.Core"), P("Unity.Rea.Editor"), P("Mods.MechWarrior5.SaveEditor")]);

        Assert.That(tree.Select(n => n.Label), Is.EqualTo(new[] { "Mods.MechWarrior5.SaveEditor", "Prose", "Unity" }));
        var unity = (ProjectBranch)tree[2];
        Assert.That(unity.Children.Select(n => n.Label), Is.EqualTo(new[] { "GridGame", "Rea" }));
        var rea = (ProjectBranch)unity.Children[1];
        Assert.That(rea.Children.Select(n => ((ProjectLeaf)n).Project.Name), Is.EqualTo(new[] { "Unity.Rea.Core", "Unity.Rea.Editor" }));
        Assert.That(rea.Children.Select(n => n.Label), Is.EqualTo(new[] { "Core", "Editor" }));
    }

    [Test]
    public void A_project_named_exactly_a_branch_sits_beside_its_children()
    {
        var tree = ProjectRoster.Tree([P("GTFO.EZ"), P("GTFO.EZ.Shared"), P("GTFO.Other")]);

        var ez = (ProjectBranch)((ProjectBranch)tree.Single()).Children.Single(n => n.Label == "EZ");
        Assert.That(ez.Children.Select(n => ((ProjectLeaf)n).Project.Name), Is.EquivalentTo(new[] { "GTFO.EZ", "GTFO.EZ.Shared" }));
    }

    [Test]
    public void Tagged_repos_of_the_owner_become_the_roster_not_cloned_when_their_folder_is_absent()
    {
        // M.ORCH-T3341: from GitHub's list, at {workspace}\{name}.
        var tagged = new[] { "mindattic/A", "mindattic/MindAttic.New", "mindattic/OnDisk", "someone-else/Theirs" };

        var all = ProjectRoster.FromTagged(tagged, "MindAttic", @"D:\W", path => path == @"D:\W\OnDisk" || path == @"D:\W\A");

        Assert.That(all.Select(p => p.Name), Is.EqualTo(new[] { "A", "MindAttic.New", "OnDisk" }), "another owner's repo isn't offered");
        Assert.That(all.Select(p => p.NotCloned), Is.EqualTo(new[] { false, true, false }));
        var added = all[1];
        Assert.That((added.Path, added.RepoUrl), Is.EqualTo((@"D:\W\MindAttic.New", "https://github.com/mindattic/MindAttic.New")));
        Assert.That(added.Label, Is.EqualTo($"MindAttic.New ({ProjectRoster.NotClonedNote})"));
        Assert.That(all[0].Label, Is.EqualTo("A"));

        var onDisk = ProjectRoster.OnThisMachine(ProjectRoster.Tree(all));
        Assert.That(onDisk.Select(n => n.Label), Is.EqualTo(new[] { "A", "OnDisk" }), "nothing to commit or read in a repo that isn't here");
    }

    [Test]
    public void The_roster_cache_round_trips_and_a_missing_or_bad_one_is_empty()
    {
        var file = Path.Combine(Path.GetTempPath(), $"roster-cache-{Guid.NewGuid():N}", "c.json");
        try
        {
            Assert.That(ProjectRoster.ReadCache(file), Is.Empty);
            ProjectRoster.WriteCache(file, ["mindattic/B", "mindattic/A"]);
            Assert.That(ProjectRoster.ReadCache(file), Is.EqualTo(new[] { "mindattic/A", "mindattic/B" }));
            File.WriteAllText(file, "not json");
            Assert.That(ProjectRoster.ReadCache(file), Is.Empty);
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch (IOException) { } }
    }

    [Test]
    public void The_setup_names_the_owner_and_workspace_else_the_defaults()
    {
        var file = Path.Combine(Path.GetTempPath(), $"setup-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(file, """{ "GitHubOwner": "acme", "Topic": "wip", "Workspace": "E:\\Work\\" }""");
            Assert.That(ProjectRoster.ReadSetup(file, _ => null), Is.EqualTo(("acme", @"E:\Work")));
            File.WriteAllText(file, "not json");
            Assert.That(ProjectRoster.ReadSetup(file).Owner, Is.EqualTo("mindattic"));
            Assert.That(ProjectRoster.ReadSetup(file + ".missing").Workspace, Is.EqualTo(MindAttic.Tickets.Workspace.DefaultRoot.TrimEnd('\\', '/')));
        }
        finally { File.Delete(file); }
    }

    [Test]
    public void The_launchers_settings_are_read_deduplicated_and_sorted()
    {
        var file = Path.Combine(Path.GetTempPath(), $"roster-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, """
            { "projects": [
                { "name": "Zeta", "path": "D:\\Z", "repoUrl": "https://github.com/x/zeta" },
                { "name": "alpha", "path": "D:\\A" },
                { "name": "Alpha", "path": "d:\\a" },
                { "name": "", "path": "D:\\nameless" } ] }
            """);
        try
        {
            var roster = ProjectRoster.Load(file);
            Assert.That(roster.Select(p => p.Name), Is.EqualTo(new[] { "alpha", "Zeta" }));
            Assert.That(roster[1].RepoUrl, Is.EqualTo("https://github.com/x/zeta"));
            Assert.That(ProjectRoster.Load(file + ".missing"), Is.Empty);
        }
        finally { File.Delete(file); }
    }
}
