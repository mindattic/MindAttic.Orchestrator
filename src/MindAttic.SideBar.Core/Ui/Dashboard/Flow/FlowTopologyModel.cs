using MindAttic.SideBar.Flow;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Ui.Contract;

namespace MindAttic.SideBar.Ui.Dashboard.Flow;

/// <summary>
/// The flow.topology slice (M.ORCH-T3948, docs/electron/flow.md section 5): the edges a process's <see cref="FlowRegistry"/>
/// counts and the nodes at their ends, with this machine always among them, joined with the processes this machine runs that
/// it counts no edge to (<see cref="FlowProcesses"/>, M.ORCH-T4428), so a CLI just started is there before any terminal page
/// attaches, with the edges the Gateway counts (<see cref="GatewayFlow"/>, M.ORCH-T4430), a mesh link with its path, and with
/// the daemon's (<see cref="DaemonFlow"/>, M.ORCH-T4487), and with the peers' summaries (<see cref="FlowPeers.Topology"/>,
/// M.ORCH-T4705), this node's own rows winning, so the tab shows the whole mesh. It
/// is worked out again when the registry says an edge came or went (<see cref="FlowRegistry.Changed"/>), once per
/// <see cref="FlowOptions.RateWindow"/>, when the processes are read again, and after each read of the Gateway or the daemon, and raises
/// <see cref="Changed"/> only when the nodes, the edges or a path differ, so traffic alone never moves it.
/// </summary>
public sealed class FlowTopologyModel : IUiSliceSource, IDisposable
{
    private readonly FlowRegistry registry;
    private readonly string selfNodeId;
    private readonly Func<FlowProcesses> processes;
    private readonly GatewayFlow gateway;
    private readonly DaemonFlow daemon;
    private readonly Func<IReadOnlyList<FlowPeer>> peers;
    private readonly object gate = new(), reading = new();
    private readonly BackgroundPoll poll;
    private FlowProcesses running;
    private FlowTopologySlice local, current;

    /// <summary><paramref name="processes"/> reads what this machine runs; <see cref="FlowProcesses.Local"/> when null.
    /// <paramref name="gateway"/> and <paramref name="daemon"/> are this machine's own (<see cref="GatewayFlow.Process"/>,
    /// <see cref="DaemonFlow.Process"/>) when null. <paramref name="peers"/> reads the peers' summaries; none when null.</summary>
    public FlowTopologyModel(FlowRegistry registry, string selfNodeId, Func<FlowProcesses>? processes = null, GatewayFlow? gateway = null,
        DaemonFlow? daemon = null, Func<IReadOnlyList<FlowPeer>>? peers = null)
    {
        this.peers = peers ?? (() => []);
        this.gateway = gateway ?? GatewayFlow.Process;
        this.daemon = daemon ?? DaemonFlow.Process;
        this.registry = registry;
        this.selfNodeId = selfNodeId;
        this.processes = processes ?? (() => FlowProcesses.Local(selfNodeId));
        running = this.processes();
        local = Build(registry.Counters.Select(c => c.Id), selfNodeId, running, [.. this.gateway.Rows, .. this.daemon.Rows]);
        current = FlowPeers.Topology(local, this.peers());
        registry.Changed += Refresh;
        this.gateway.Changed += Refresh;
        this.daemon.Changed += Refresh;
        poll = new(ReadProcesses, () => registry.Options.RateWindow, now: false);
    }

    /// <summary>The graph as it was last worked out.</summary>
    public FlowTopologySlice Current
    {
        get { lock (gate) return current; }
    }

    /// <summary>This node's own graph, without its peers' rows: what it publishes of itself (<see cref="FlowPeers.Own"/>).</summary>
    public FlowTopologySlice Local
    {
        get { lock (gate) return local; }
    }

    /// <summary>Raised after a node or an edge came or went, on the thread that took or dropped its counter or the poll's.</summary>
    public event Action? Changed;

    string IUiSliceSource.StatePath => OrchestratorStatePaths.FlowTopology;

    object IUiSliceSource.Slice() => Current;

    public void Dispose()
    {
        registry.Changed -= Refresh;
        gateway.Changed -= Refresh;
        daemon.Changed -= Refresh;
        poll.Dispose();
    }

    /// <summary>Reads the machine's processes again and republishes when they differ; a tick that finds the last one still
    /// reading does nothing.</summary>
    public void ReadProcesses()
    {
        if (!Monitor.TryEnter(reading)) return;
        try
        {
            var read = processes();
            lock (gate) running = read;
            Refresh();
        }
        finally { Monitor.Exit(reading); }
    }

    private void Refresh()
    {
        lock (gate)
        {
            local = Build(registry.Counters.Select(c => c.Id), selfNodeId, running, [.. gateway.Rows, .. daemon.Rows]);
            var next = FlowPeers.Topology(local, peers());
            if (current.Nodes.Select(n => n.Id).SequenceEqual(next.Nodes.Select(n => n.Id), StringComparer.Ordinal)
                && current.Edges.Select(e => (e.Id, e.Path)).SequenceEqual(next.Edges.Select(e => (e.Id, e.Path)))) return;
            current = next;
        }
        Changed?.Invoke();
    }

    /// <summary>The graph of <paramref name="edges"/>, <paramref name="running"/>'s and <paramref name="gateway"/>'s: each
    /// edge once, between the nodes its ends name, a mesh link with the path the Gateway reports for it, those nodes,
    /// <paramref name="running"/>'s nodes, the machine each process runs on and <paramref name="selfNodeId"/>'s machine, all in
    /// id order.</summary>
    public static FlowTopologySlice Build(IEnumerable<FlowEdgeId> edges, string selfNodeId, FlowProcesses? running = null,
        IReadOnlyList<GatewayFlow.Row>? gateway = null)
    {
        running ??= FlowProcesses.None;
        gateway ??= [];
        var paths = gateway.Where(r => r.Path is not null).ToDictionary(r => r.Id, r => r.Path);
        var nodes = new SortedDictionary<string, FlowNode>(StringComparer.Ordinal);
        void Add(string id)
        {
            var node = NodeOf(id);
            nodes[node.Id] = node;
            if (node.Machine is { } machine) nodes[machine] = NodeOf(machine);
        }

        Add(Machine + selfNodeId);
        foreach (var node in running.Nodes) Add(node);
        var rows = new List<FlowEdge>();
        foreach (var edge in edges.Concat(running.Edges).Concat(gateway.Select(r => r.Id)).Distinct())
        {
            string from = NodeId(edge.From), to = NodeId(edge.To);
            Add(from);
            Add(to);
            rows.Add(new(edge.Value, edge.Kind, from, to, edge.Sub,
                edge is { Kind: MeshFlow.LinkKind, Sub: MeshPaths.Tailscale } ? edge.Sub : paths.GetValueOrDefault(edge)));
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
    /// <c>term</c> one a CliHost and its <c>:cli</c> the CLI it hosts.</summary>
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
        var kind = hosted ? "cli" : parts[2] == "term" ? "termhost" : parts[2]; // legacy runtime name, kept so live CLIs and v163 peers keep working
        return new(id, kind, Machine + parts[1], sub.Length == 0 ? kind : $"{kind} {sub}");
    }
}
