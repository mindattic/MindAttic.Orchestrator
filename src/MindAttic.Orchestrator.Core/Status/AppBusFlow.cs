using MindAttic.Orchestrator.Flow;
using MindAttic.Orchestrator.Mesh.Transport;

namespace MindAttic.Orchestrator.Status;

/// <summary>
/// A process's edge on the app bus for Flow (M.ORCH-T4121, docs/electron/flow.md section 1): <c>bus:p:&lt;node&gt;:&lt;process&gt;&gt;p:&lt;node&gt;:daemon</c>.
/// The process takes its counter once at startup (<see cref="Use"/>); <see cref="StatusInbox.TrySend"/> and
/// <see cref="StatusStreamClient"/> then count on it, and the daemon hands its own to its <see cref="StatusStreamServer"/> and
/// <see cref="StatusInbox"/>. A process that never calls <see cref="Use"/> counts nothing.
/// </summary>
public static class AppBusFlow
{
    public const string Kind = "bus";
    public const string UiHost = "uihost";
    public const string Daemon = "daemon";
    public const string Gateway = "gateway";

    private static FlowCounter? counter;

    /// <summary>This process's bus counter; null until <see cref="Use"/>.</summary>
    public static FlowCounter? Counter => Volatile.Read(ref counter);

    /// <summary>The bus edge of <paramref name="process"/> on <paramref name="node"/>.</summary>
    public static FlowEdgeId EdgeOf(string node, string process) => FlowEdgeId.Of(Kind, $"p:{node}:{process}", $"p:{node}:{Daemon}");

    /// <summary>Takes this process's bus counter from <paramref name="registry"/> (<see cref="FlowRegistry.Process"/> when null)
    /// as <paramref name="process"/> on this node, and counts the bus on it from here on.</summary>
    public static FlowCounter Use(string process, FlowRegistry? registry = null)
    {
        var taken = (registry ?? FlowRegistry.Process).Counter(EdgeOf(LocalNode(), process));
        Volatile.Write(ref counter, taken);
        return taken;
    }

    /// <summary>This node in a Flow id: its mesh NodeId, the machine's name outside a mesh.</summary>
    internal static string LocalNode()
    {
        try
        {
            using var key = NodeKeys.Load(NodeKeys.NodeKeyFile);
            if (key is not null) return NodeKeys.NodeId(key);
        }
        catch (System.Security.Cryptography.CryptographicException) { }
        return Environment.MachineName;
    }
}
