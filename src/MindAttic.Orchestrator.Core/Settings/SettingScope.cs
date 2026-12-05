using System.Reflection;

namespace MindAttic.Orchestrator.Settings;

/// <summary>An <see cref="OrchestratorSettings"/> property that is a fact of this machine (a path or folder, its hardware and
/// resource thresholds, this node's keys and identity): it never leaves the machine as a <c>setting/{Name}</c> shared UI key
/// (docs/MESH_ARCHITECTURE.md j.5, M.ORCH-T2950).</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class MachineLocalAttribute : Attribute;

/// <summary>An <see cref="OrchestratorSettings"/> property every mesh machine shares: changed on one PC, it changes on all of
/// them (M.ORCH-T2950). Shared is the default; the mark says the setting's author decided so.</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class MeshSharedAttribute : Attribute;

/// <summary>Which settings stay on this machine (M.ORCH-T2950).</summary>
public static class SettingScope
{
    private static readonly HashSet<string> machineLocal = typeof(OrchestratorSettings)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.IsDefined(typeof(MachineLocalAttribute), false))
        .Select(p => p.Name)
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>The settings marked <see cref="MachineLocalAttribute"/>.</summary>
    public static IReadOnlyCollection<string> MachineLocal => machineLocal;

    /// <summary>Whether the setting named <paramref name="name"/> is <see cref="MachineLocalAttribute">machine-local</see>.</summary>
    public static bool IsMachineLocal(string name) => machineLocal.Contains(name);
}
