using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2737: the core apps' <c>.publish.json</c> reader and the keeper that reports them to <c>mesh_builds</c>.</summary>
public sealed class MeshBuildReportTests
{
    private string root = "";

    [SetUp]
    public void SetUp() => Directory.CreateDirectory(root = Path.Combine(Path.GetTempPath(), "mesh-build-report-" + Guid.NewGuid().ToString("N")));

    [TearDown]
    public void TearDown() { try { Directory.Delete(root, true); } catch (IOException) { } }

    private string App(string app, string? sidecar)
    {
        var dir = Path.Combine(root, app);
        Directory.CreateDirectory(dir);
        if (sidecar is not null) File.WriteAllText(Path.Combine(dir, MeshBuildReport.SidecarName), sidecar);
        return dir;
    }

    private const string Good = """
        { "repo": "MindAttic.Vault", "mode": "release", "commit": "370ce9c05f0abfec69b6a7bcd3dcda95fbb21f97", "dirty": false, "publishedAt": "2026-12-04T09:00:51" }
        """;

    [Test]
    public void Reads_a_good_sidecar()
    {
        var s = MeshBuildReport.ReadSidecar(App("MindAttic.Vault", Good));
        Assert.That(s, Is.Not.Null);
        Assert.That(s!.Commit, Is.EqualTo("370ce9c05f0abfec69b6a7bcd3dcda95fbb21f97"));
        Assert.That(s.Dirty, Is.False);
        Assert.That(s.PublishedUtc, Is.EqualTo(new DateTime(2026, 12, 4, 9, 0, 51, DateTimeKind.Local).ToUniversalTime()));
        Assert.That(s.PublishedUtc!.Value.Kind, Is.EqualTo(DateTimeKind.Utc));
    }

    [Test]
    public void Reads_a_dirty_sidecar() =>
        Assert.That(MeshBuildReport.ReadSidecar(App("MindAttic.Vault", """{ "commit": "abc", "dirty": true }"""))?.Dirty, Is.True);

    [Test]
    public void A_missing_sidecar_is_null() => Assert.That(MeshBuildReport.ReadSidecar(App("MindAttic.Vault", null)), Is.Null);

    [Test]
    public void A_missing_folder_is_null() => Assert.That(MeshBuildReport.ReadSidecar(Path.Combine(root, "nowhere")), Is.Null);

    [TestCase("{ not json")]
    [TestCase("[]")]
    [TestCase("""{ "dirty": false }""")]
    [TestCase("""{ "commit": "" }""")]
    [TestCase("""{ "commit": 42 }""")]
    public void A_malformed_sidecar_is_null(string text) => Assert.That(MeshBuildReport.ReadSidecar(App("MindAttic.Vault", text)), Is.Null);

    [Test]
    public void A_bad_publish_time_keeps_the_commit()
    {
        var s = MeshBuildReport.ReadSidecar(App("MindAttic.Vault", """{ "commit": "abc", "publishedAt": "soon" }"""));
        Assert.That(s?.Commit, Is.EqualTo("abc"));
        Assert.That(s?.PublishedUtc, Is.Null);
    }

    [Test]
    public void Keeper_reports_each_app_once_until_its_sidecar_changes()
    {
        App("MindAttic.Vault", Good);
        App("MindAttic.Tickets", """{ "commit": "def", "dirty": true }""");
        App("MindAttic.Launcher", "{ broken");
        var calls = new List<(string App, string Commit, bool Dirty)>();
        var keeper = new MeshBuildReport.Keeper();
        MeshBuildReport.Reporter reporter = (app, commit, _, dirty, _) => { calls.Add((app, commit, dirty)); return true; };

        keeper.Pass(reporter, root);
        keeper.Pass(reporter, root);
        Assert.That(calls, Is.EqualTo(new[] { ("MindAttic.Vault", "370ce9c05f0abfec69b6a7bcd3dcda95fbb21f97", false), ("MindAttic.Tickets", "def", true) }));

        App("MindAttic.Tickets", """{ "commit": "def", "dirty": false }""");
        keeper.Pass(reporter, root);
        Assert.That(calls.Last(), Is.EqualTo(("MindAttic.Tickets", "def", false)));
        Assert.That(calls, Has.Count.EqualTo(3));
    }

    [Test]
    public void Keeper_reports_the_install_folders_sidecar_over_a_checkout_head()
    {
        // M.ORCH-T2909: a node whose checkout is ahead of the commit it deployed reports the deployed one, and its dirty flag.
        var dir = App("MindAttic.Orchestrator", """{ "commit": "126b6e61dad43d1a62ad6e12fee0ac7f255af4ad", "dirty": true }""");
        Directory.CreateDirectory(Path.Combine(dir, ".git"));
        File.WriteAllText(Path.Combine(dir, ".git", "HEAD"), "6549d09c0000000000000000000000000000000\n");
        var calls = new List<(string App, string Commit, bool Dirty)>();
        new MeshBuildReport.Keeper().Pass((app, commit, _, dirty, _) => { calls.Add((app, commit, dirty)); return true; }, root);
        Assert.That(calls, Is.EqualTo(new[] { ("MindAttic.Orchestrator", "126b6e61dad43d1a62ad6e12fee0ac7f255af4ad", true) }));
    }

    [Test]
    public void Keeper_labels_the_orchestrator_with_the_sidecars_version_over_a_stale_exe()
    {
        // M.ORCH-T3035: the install folder's exe (here none at all) can still be the previous build; the sidecar's vN is the built commit's.
        App("MindAttic.Orchestrator", """{ "repo": "MindAttic.Orchestrator", "commit": "224b0ba34e1f19da0b6d09c5b47845431a46fc06", "dirty": false, "version": "v538" }""");
        App("MindAttic.Vault", """{ "commit": "abc", "version": "1.2.3" }""");
        var labels = new List<(string App, string? Label)>();
        new MeshBuildReport.Keeper().Pass((app, _, label, _, _) => { labels.Add((app, label)); return true; }, root);
        Assert.That(labels, Is.EquivalentTo(new (string, string?)[] { ("MindAttic.Vault", null), ("MindAttic.Orchestrator", "v538") }));
    }

    [Test]
    public void Keeper_tries_again_while_the_schema_is_older()
    {
        App("MindAttic.Vault", Good);
        var v6 = false;
        var calls = 0;
        var keeper = new MeshBuildReport.Keeper();
        MeshBuildReport.Reporter reporter = (_, _, _, _, _) => { calls++; return v6; };

        keeper.Pass(reporter, root);
        v6 = true;
        keeper.Pass(reporter, root);
        keeper.Pass(reporter, root);
        Assert.That(calls, Is.EqualTo(2));
    }
}
