using MindAttic.SideBar.Mesh;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5176: a spoke's remote database entries are findings, and the app logins handed to it are taken back.</summary>
public sealed class SpokeLoginsTests
{
    private string dir = "";
    private VaultDatabasesFile registry = null!;

    [SetUp]
    public void SetUp()
    {
        Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "spoke-logins-" + Guid.NewGuid().ToString("N")));
        registry = new VaultDatabasesFile(Path.Combine(dir, "Databases"));
        registry.Set("Prose", "100.78.183.37", "Prose", "app_prose", Sealed("prose"));
        registry.Set("Mine", "localhost", "Mine", "app_mine", Sealed("mine"));
    }

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    private string Sealed(string app)
    {
        var file = Path.Combine(dir, $"db-app-{app}.json");
        File.WriteAllText(file, "{}");
        return file;
    }

    [Test]
    public void Every_entry_on_another_machine_is_a_finding()
    {
        registry.Set("Admin", "tcp:SnowCrash,1433", "master", "someone", Path.Combine(dir, "other.json"));
        var findings = SpokeLogins.Findings(registry, "omni", []);

        Assert.That(findings, Has.Count.EqualTo(2));
        Assert.That(findings, Has.One.StartsWith("Prose: ").And.One.StartsWith("Admin: "));
    }

    [TestCase("localhost", true)]
    [TestCase(@"(localdb)\MSSQLLocalDB", true)]
    [TestCase("127.0.0.2,1433", true)]
    [TestCase(@"OMNI\SQLEXPRESS", true)]
    [TestCase("100.64.0.9,1433", true)]
    [TestCase("100.64.0.10", false)]
    [TestCase("snowcrash", false)]
    public void An_entry_is_here_only_when_its_host_is_this_machine(string host, bool here) =>
        Assert.That(SpokeLogins.IsHere(host, "omni", ["100.64.0.9"]), Is.EqualTo(here));

    [Test]
    public void The_spoke_drops_handed_entries_and_files_and_keeps_its_own()
    {
        var orphan = Sealed("think-tank");
        AppLogins.WritePrefix(Path.Combine(dir, "db-app-prose.json"), "Prose_");
        var handed = SpokeLogins.Handed(registry, dir, "omni", []);
        Assert.That(handed.Select(l => l.Name), Is.EqualTo(new[] { "app_prose", "app_think_tank" }));

        SpokeLogins.Remove(registry, handed, dir);

        Assert.That(registry.Get("Prose"), Is.Null);
        Assert.That(registry.Get("Mine"), Is.Not.Null);
        Assert.That(File.Exists(orphan), Is.False);
        Assert.That(Directory.GetFiles(dir).Select(Path.GetFileName), Is.EqualTo(new[] { "db-app-mine.json" }));
    }

    [Test]
    public void A_sealed_file_outside_the_mesh_folder_is_left()
    {
        var outside = Path.Combine(Directory.CreateDirectory(Path.Combine(dir, "elsewhere")).FullName, "db-app-prose.json");
        File.WriteAllText(outside, "{}");
        registry.Set("Prose", "100.78.183.37", "Prose", "app_prose", outside);

        SpokeLogins.Remove(registry, SpokeLogins.Handed(registry, dir, "omni", []), dir);

        Assert.That(registry.Get("Prose"), Is.Null);
        Assert.That(File.Exists(outside), Is.True);
    }

    [Test]
    public void The_hub_prints_the_drop_and_the_provision_that_replaces_it()
    {
        var prose = SpokeLogins.Known(registry).Where(l => l.Name == "app_prose").ToList();
        var text = string.Join("\n", SpokeLogins.HubSteps("omni", prose, _ => ["Prose", "ProseExtra"]));

        Assert.That(text, Does.Contain("@login SYSNAME = N'app_prose'").And.Contain("DROP LOGIN"));
        Assert.That(text, Does.Contain("orchestrator db provision prose --database \"Prose\" --database \"ProseExtra\" --entry \"Prose=Prose\""));
        Assert.That(registry.Get("Prose"), Is.Not.Null);
    }
}
