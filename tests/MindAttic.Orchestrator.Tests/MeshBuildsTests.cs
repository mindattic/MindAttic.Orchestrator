using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2736: the mesh_builds table, its owner trigger and schema gate, and the shared target/behind rule.</summary>
public sealed class MeshBuildsTests
{
    private static readonly DateTime T0 = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    private static MeshBuilds.Row Row(string machine, string commit, int minutes, bool dirty = false, string app = "MindAttic.Orchestrator") =>
        new(machine, app, commit, null, dirty, T0.AddMinutes(minutes), T0.AddMinutes(minutes));

    [Test]
    public void Schema_version_gates_the_table()
    {
        Assert.That(MeshSchema.Version, Is.GreaterThanOrEqualTo(MeshBuilds.SchemaVersion));
        Assert.That(MeshBuilds.SchemaVersion, Is.GreaterThan(MeshAgents.SchemaVersion));
        Assert.That(MeshSchema.Required, Is.LessThan(MeshBuilds.SchemaVersion));
        Assert.That(MeshSchema.Script, Does.Contain("dbo.mesh_builds").And.Contain("PK_mesh_builds PRIMARY KEY (machine, app)"));
        Assert.That(MeshOwners.Schema, Does.Contain("dbo.mesh_builds_owner ON dbo.mesh_builds AFTER INSERT, UPDATE, DELETE"));
    }

    [Test]
    public void Newest_published_clean_build_is_the_target()
    {
        var targets = MeshBuilds.Targets([Row("A", "aaa", 0), Row("B", "bbb", 10), Row("C", "aaa", 5)]);
        Assert.That(targets["MindAttic.Orchestrator"].Commit, Is.EqualTo("bbb"));
    }

    [Test]
    public void Dirty_build_is_never_the_target()
    {
        var rows = new[] { Row("A", "aaa", 0), Row("B", "bbb", 10, dirty: true) };
        Assert.That(MeshBuilds.Targets(rows)["MindAttic.Orchestrator"].Commit, Is.EqualTo("aaa"));
        Assert.That(MeshBuilds.Behind(rows).Select(r => r.Machine), Is.EqualTo(new[] { "B" }));
    }

    [Test]
    public void All_dirty_app_has_no_target_and_nobody_behind()
    {
        var rows = new[] { Row("A", "aaa", 0, dirty: true), Row("B", "bbb", 10, dirty: true) };
        Assert.That(MeshBuilds.Targets(rows), Is.Empty);
        Assert.That(MeshBuilds.Behind(rows), Is.Empty);
    }

    [Test]
    public void Behind_names_nodes_whose_commit_differs_per_app()
    {
        var rows = new[]
        {
            Row("A", "new", 10), Row("B", "old", 0), Row("C", "NEW", 1),
            Row("A", "t1", 0, app: "MindAttic.Tickets"), Row("B", "t2", 3, app: "MindAttic.Tickets"),
        };
        Assert.That(MeshBuilds.Behind(rows).Select(r => (r.Machine, r.App)),
            Is.EquivalentTo(new[] { ("B", "MindAttic.Orchestrator"), ("A", "MindAttic.Tickets") }));
    }

    [Test]
    public void Node_with_no_row_for_an_app_is_not_behind_it()
    {
        var rows = new[] { Row("A", "new", 10), Row("B", "new", 5), Row("C", "v1", 0, app: "MindAttic.Vault") };
        Assert.That(MeshBuilds.Behind(rows), Is.Empty);
    }
}
