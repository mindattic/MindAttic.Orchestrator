using System.Reflection;
using System.Text.Json.Serialization;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2950: every OrchestratorSettings property is marked shared across the mesh or local to this machine, exactly
/// one of the two, and a machine-local setting is never a shared UI key.</summary>
public sealed class SettingScopeTests
{
    private static IEnumerable<PropertyInfo> Settings() => typeof(OrchestratorSettings)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.SetMethod is { IsPublic: true } && !p.IsDefined(typeof(JsonIgnoreAttribute), false));

    private static bool Machine(PropertyInfo p) => p.IsDefined(typeof(MachineLocalAttribute), false);
    private static bool Mesh(PropertyInfo p) => p.IsDefined(typeof(MeshSharedAttribute), false);

    [Test]
    public void Every_setting_is_marked_mesh_or_machine()
    {
        var unmarked = Settings().Where(p => !Machine(p) && !Mesh(p)).Select(p => p.Name).ToList();
        Assert.That(unmarked, Is.Empty,
            "Mark each with [MeshShared] (every mesh machine shares it) or [MachineLocal] (a path, folder, hardware threshold, "
            + "this node's key or identity): " + string.Join(", ", unmarked));
    }

    [Test]
    public void No_setting_is_marked_both()
    {
        var both = Settings().Where(p => Machine(p) && Mesh(p)).Select(p => p.Name).ToList();
        Assert.That(both, Is.Empty, string.Join(", ", both));
    }

    [TestCase(nameof(OrchestratorSettings.WorkspaceRoot))]
    [TestCase(nameof(OrchestratorSettings.TempRoot))]
    [TestCase(nameof(OrchestratorSettings.Gateway))]
    [TestCase(nameof(OrchestratorSettings.DiskWarnGb))]
    [TestCase(nameof(OrchestratorSettings.MemoryTightGb))]
    public void Machine_facts_are_machine_local(string name) => Assert.That(SettingScope.IsMachineLocal(name), Is.True);

    [TestCase(nameof(OrchestratorSettings.Theme))]
    [TestCase(nameof(OrchestratorSettings.MeshUiOpsSeenDays))]
    [TestCase(nameof(OrchestratorSettings.MaxSubagents))]
    public void Preferences_are_shared(string name) => Assert.That(SettingScope.IsMachineLocal(name), Is.False);

    [Test]
    public void A_machine_local_setting_is_not_a_shared_key()
    {
        Assert.That(SettingScope.MachineLocal, Is.Not.Empty);
        foreach (var name in SettingScope.MachineLocal)
        {
            Assert.That(MeshUiKeys.IsShared(MeshUiKeys.SettingKey(name)), Is.False, name);
            Assert.Throws<ArgumentException>(() => MeshUiKeys.Require(MeshUiKeys.SettingKey(name)));
        }
    }

    [Test]
    public void A_shared_setting_is_a_shared_key()
    {
        foreach (var p in Settings().Where(Mesh))
            Assert.That(MeshUiKeys.IsShared(MeshUiKeys.SettingKey(p.Name)), Is.True, p.Name);
    }
}
