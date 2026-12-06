using NUnit.Framework;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Mesh-scoped settings live (M.ORCH-T2951): a mesh setting saved on one node is written as its shared key and applied
/// on every other; a machine-local one never moves.</summary>
[TestFixture]
public class MeshSettingsTests
{
    [Test]
    public void Only_the_mesh_settings_a_save_changed_are_shared_and_a_machine_setting_never_is()
    {
        var before = new OrchestratorSettings();
        var after = before with { MaxSessionsPerRepo = before.MaxSessionsPerRepo + 3, Theme = "Dark", TempRoot = @"X:\elsewhere" };
        var changes = MeshSettings.Changes(before, after);
        Assert.Multiple(() =>
        {
            Assert.That(changes.Select(c => c.Key), Is.EquivalentTo(new[] { "setting/MaxSessionsPerRepo", "setting/Theme" }));
            Assert.That(changes.Single(c => c.Key == "setting/Theme").Value, Is.EqualTo("\"Dark\""));
            Assert.That(MeshSettings.Shared, Does.Not.Contain(nameof(OrchestratorSettings.TempRoot)));
            Assert.That(changes.All(c => MeshUiKeys.IsShared(c.Key)), Is.True);
        });
    }

    [Test]
    public void A_shared_row_changes_the_setting_on_the_other_node_and_a_machine_or_unreadable_one_does_not()
    {
        var other = new OrchestratorSettings();
        var applied = MeshSettings.Apply(other, "setting/MaxSessionsPerRepo", "9", out var changed);
        Assert.Multiple(() =>
        {
            Assert.That(changed, Is.True);
            Assert.That(applied.MaxSessionsPerRepo, Is.EqualTo(9));
            Assert.That(other.MaxSessionsPerRepo, Is.Not.EqualTo(9), "the settings passed in are left as they were");

            MeshSettings.Apply(applied, "setting/MaxSessionsPerRepo", "9", out var again);
            Assert.That(again, Is.False, "a value held already is no change");
            MeshSettings.Apply(other, "setting/TempRoot", "\"X:\\\\elsewhere\"", out var local);
            Assert.That(local, Is.False);
            MeshSettings.Apply(other, "setting/MaxSessionsPerRepo", "\"nine\"", out var bad);
            Assert.That(bad, Is.False);
        });
    }

    [Test]
    public void What_one_node_shares_the_other_applies_to_the_same_settings()
    {
        var before = new OrchestratorSettings();
        var after = before with { Theme = "Light", MaxSessionsPerRepo = 7 };
        var other = new OrchestratorSettings();
        foreach (var (key, value) in MeshSettings.Changes(before, after)) other = MeshSettings.Apply(other, key, value, out _);
        Assert.That(MeshSettings.Changes(after, other), Is.Empty);
    }

    [Test]
    [NonParallelizable] // sets this process's mesh connection variable
    public void A_scratch_store_never_shares_its_settings_into_this_machines_mesh()
    {
        // M.ORCH-T3209: a test run's temp store (ThemeChoice.Save, settings --provider codex) shared Theme "Light" and
        // DefaultProvider "Codex" through MeshConfig.Load(), this machine's real mesh, and every node's daemon followed it.
        var dir = Path.Combine(Path.GetTempPath(), "orch-meshsettings-" + Guid.NewGuid().ToString("N"));
        var previous = Environment.GetEnvironmentVariable(MeshConfig.EnvVar);
        Environment.SetEnvironmentVariable(MeshConfig.EnvVar, "Server=127.0.0.1,1;Database=scratch;Integrated Security=true;Connect Timeout=1");
        try
        {
            Assert.That(MeshConfig.Load(), Is.Not.Null, "this process sees a mesh, as a mesh node running the suite does");
            var store = new JsonStore(dir);
            var before = store.LoadSettingsToChange();
            var after = MeshSettings.Save(store, s => s with { Theme = "Light", DefaultProvider = "Codex" });
            Assert.Multiple(() =>
            {
                Assert.That(store.LoadSettings().Theme, Is.EqualTo("Light"), "the scratch store keeps its own change");
                Assert.That(MeshSettings.Share(store, before, after), Is.Zero);
                Assert.That(new MeshUiReplica(store).Outbox, Is.Empty, "nothing waits to be sent to the mesh either");
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(MeshConfig.EnvVar, previous);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public void A_scratch_store_does_not_lock_or_share_a_login_into_the_machines_mesh()
    {
        // M.ORCH-T3211: LoginLocks fell back to MeshConfig.Load() for a scratch store, as MeshSettings.Share did.
        var dir = Path.Combine(Path.GetTempPath(), "orch-meshlock-" + Guid.NewGuid().ToString("N"));
        var previous = Environment.GetEnvironmentVariable(MeshConfig.EnvVar);
        Environment.SetEnvironmentVariable(MeshConfig.EnvVar, "Server=127.0.0.1,1;Database=scratch;Integrated Security=true;Connect Timeout=1");
        try
        {
            var store = new JsonStore(dir);
            var now = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
            Assert.That(LoginLocks.Lock(store, "scratch@example.com", "Scratch", LoginLocks.ReasonManual, "you", null, now), Is.Not.Null);
            Assert.That(LoginLocks.Share(store, new MeshUiReplica(store), store.LoadSettings()), Is.Zero, "nothing is sent to a mesh a scratch store isn't in");
        }
        finally
        {
            Environment.SetEnvironmentVariable(MeshConfig.EnvVar, previous);
            LoginLocks.InvalidateLiveCache();
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
