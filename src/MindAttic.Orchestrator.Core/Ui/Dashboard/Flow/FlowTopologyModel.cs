using MindAttic.Orchestrator.Flow;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.Ui.Dashboard.Flow;

/// <summary>
/// The flow.topology slice (M.ORCH-T3948, docs/electron/flow.md section 5): the edges a process's <see cref="FlowRegistry"/>
/// counts and the nodes at their ends, with this machine always among them. It is worked out again when the registry says an
/// edge came or went (<see cref="FlowRegistry.Changed"/>) and raises <see cref="Changed"/> only when the edges differ, so
/// traffic alone never moves it.
/// </summary>
public sealed class FlowTopologyModel : IUiSliceSource, IDisposable
{
    private readonly FlowRegistry registry;
    private readonly string selfNodeId;
    private readonly object gate = new();
    private FlowTopologySlice current;

    public FlowTopologyModel(FlowRegistry registry, string selfNodeId)
    {
        this.registry = registry;
        this.selfNodeId = selfNodeId;
        current = Build(registry.Counters.Select(c => c.Id), selfNodeId);
        registry.Changed += Refresh;
    }

    /// <summary>The graph as it was last worked out.</summary>
    public FlowTopologySlice Current
    {
        get { lock (gate) return current; }
    }

    /// <summary>Raised after an edge came or went, on the thread that took or dropped its counter.</summary>
    public event Action? Changed;

    string IUiSliceSource.StatePath => OrchestratorStatePaths.FlowTopology;

    object IUiSliceSource.Slice() => Current;

    public void Dispose() => registry.Changed -= Refresh;

    private void Refresh()
    {
        var next = Build(registry.Counters.Select(c => c.Id), selfNodeId);
        lock (gate)
        {
            if (current.Edges.Select(e => e.Id).SequenceEqual(next.Edges.Select(e => e.Id), StringComparer.Ordinal)) return;
            current = next;
        }
        Changed?.Invoke();
    }

    /// <summary>The graph of <paramref name="edges"/>: each edge between the nodes its ends name, those nodes, the machine
    /// each process runs on and <paramref name="selfNodeId"/>'s machine, all in id order.</summary>
    public static FlowTopologySlice Build(IEnumerable<FlowEdgeId> edges, string selfNodeId)
    {
        var nodes = new SortedDictionary<string, FlowNode>(StringComparer.Ordinal);
        void Add(string id)
        {
            var node = NodeOf(id);
            nodes[node.Id] = node;
            if (node.Machine is { } machine) nodes[machine] = NodeOf(machine);
        }

        Add(Machine + selfNodeId);
        var rows = new List<FlowEdge>();
        foreach (var edge in edges)
        {
            string from = NodeId(edge.From), to = NodeId(edge.To);
            Add(from);
            Add(to);
            rows.Add(new(edge.Value, edge.Kind, from, to, edge.Sub,
                edge is { Kind: MeshFlow.LinkKind, Sub: MeshPaths.Tailscale } ? edge.Sub : null));
        }
        return new([.. nodes.Values], [.. rows.OrderBy(e => e.Id, StringComparer.Ordinal)]);
    }

    private const string Machine = "m:", Process = "p:", Outside = "x:";

    /// <summary>The node an edge's end names: itself when it is a node id, else the machine of that node id (a mesh edge's
    /// ends are bare node ids).</summary>
    public static string NodeId(string end) =>
        end.StartsWith(Process, StringComparison.Ordinal) || end.StartsWith(Outside, StringComparison.Ordinal) || end.StartsWith(Machine, StringComparison.Ordinal)
            ? end
            : Machine + end;

    /// <summary>What a node id says of its node (docs/electron/flow.md section 1): <c>m:&lt;nodeId&gt;</c> a machine,
    /// <c>x:&lt;name&gt;</c> a service outside the mesh, <c>p:&lt;nodeId&gt;:&lt;process&gt;[:&lt;sub&gt;]</c> a process, a
    /// <c>term</c> one a TermHost and its <c>:cli</c> the CLI it hosts.</summary>
    public static FlowNode NodeOf(string id)
    {
        if (id.StartsWith(Machine, StringComparison.Ordinal)) return new(id, "machine", null, id[Machine.Length..]);
        if (id.StartsWith(Outside, StringComparison.Ordinal)) return new(id, id[Outside.Length..], null, id[Outside.Length..]);

        var parts = id.Split(':', 4);
        if (parts.Length < 3) return new(id, "process", null, id);

        const string cli = ":cli";
        var sub = parts.Length > 3 ? parts[3] : "";
        var hosted = parts[2] == "term" && sub.EndsWith(cli, StringComparison.Ordinal);
        if (hosted) sub = sub[..^cli.Length];
        var kind = hosted ? "cli" : parts[2] == "term" ? "termhost" : parts[2];
        return new(id, kind, Machine + parts[1], sub.Length == 0 ? kind : $"{kind} {sub}");
    }
}
