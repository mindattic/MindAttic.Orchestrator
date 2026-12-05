using NUnit.Framework;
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
        var after = before with { MaxConcurrentSessions = before.MaxConcurrentSessions + 3, Theme = "Dark", TempRoot = @"X:\elsewhere" };
        var changes = MeshSettings.Changes(before, after);
        Assert.Multiple(() =>
        {
            Assert.That(changes.Select(c => c.Key), Is.EquivalentTo(new[] { "setting/MaxConcurrentSessions", "setting/Theme" }));
            Assert.That(changes.Single(c => c.Key == "setting/Theme").Value, Is.EqualTo("\"Dark\""));
            Assert.That(MeshSettings.Shared, Does.Not.Contain(nameof(OrchestratorSettings.TempRoot)));
            Assert.That(changes.All(c => MeshUiKeys.IsShared(c.Key)), Is.True);
        });
    }

    [Test]
    public void A_shared_row_changes_the_setting_on_the_other_node_and_a_machine_or_unreadable_one_does_not()
    {
        var other = new OrchestratorSettings();
        var applied = MeshSettings.Apply(other, "setting/MaxConcurrentSessions", "9", out var changed);
        Assert.Multiple(() =>
        {
            Assert.That(changed, Is.True);
            Assert.That(applied.MaxConcurrentSessions, Is.EqualTo(9));
            Assert.That(other.MaxConcurrentSessions, Is.Not.EqualTo(9), "the settings passed in are left as they were");

            MeshSettings.Apply(applied, "setting/MaxConcurrentSessions", "9", out var again);
            Assert.That(again, Is.False, "a value held already is no change");
            MeshSettings.Apply(other, "setting/TempRoot", "\"X:\\\\elsewhere\"", out var local);
            Assert.That(local, Is.False);
            MeshSettings.Apply(other, "setting/MaxConcurrentSessions", "\"nine\"", out var bad);
            Assert.That(bad, Is.False);
        });
    }

    [Test]
    public void What_one_node_shares_the_other_applies_to_the_same_settings()
    {
        var before = new OrchestratorSettings();
        var after = before with { Theme = "Light", MaxConcurrentSessions = 7 };
        var other = new OrchestratorSettings();
        foreach (var (key, value) in MeshSettings.Changes(before, after)) other = MeshSettings.Apply(other, key, value, out _);
        Assert.That(MeshSettings.Changes(after, other), Is.Empty);
    }
}
