using System.Text.Json;
using MindAttic.Orchestrator.Chats;
using MindAttic.Orchestrator.Flow;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Setup;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Ui.Dashboard.Flow;

/// <summary>
/// The processes of this machine the Flow graph draws whether or not this process counts an edge to them (M.ORCH-T4428,
/// docs/electron/flow.md section 1): UiHost and ChatHost from their discovery files, the Gateway from its status file, the
/// daemon from its mutex, Electron main from the process tree (it writes no file), and a TermHost with its CLI and the pipe
/// between them for each hosted session in <see cref="TermSessions"/>. A discovery file whose pid no longer runs names nothing.
/// </summary>
public sealed record FlowProcesses(IReadOnlyList<string> Nodes, IReadOnlyList<FlowEdgeId> Edges)
{
    public static FlowProcesses None { get; } = new([], []);

    /// <summary><c>%LOCALAPPDATA%\MindAttic\Orchestrator</c>, where UiHost writes its discovery file (docs/electron/architecture.md
    /// section 3); ChatHost's is in <see cref="ChatHostLaunches.DiscoveryFolder"/>, the same folder on Windows.</summary>
    public static string DiscoveryDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MindAttic", "Orchestrator");

    /// <summary>What runs on this machine now, under <paramref name="selfNodeId"/>.</summary>
    public static FlowProcesses Local(string selfNodeId) =>
        Of(selfNodeId, ProcessTree.Snapshot(), DiscoveryPid("uihost.json"), DiscoveryPid("chathost.json"),
            TermGateway.ReadStatus()?.Pid, Installer.DaemonRunning(), TermSessions.Enumerate().Select(s => s.Id));

    /// <summary><see cref="Local"/> from what was read: a host counts when its pid is among <paramref name="running"/>, and
    /// Electron main is the Electron process no other Electron process started.</summary>
    public static FlowProcesses Of(string selfNodeId, IReadOnlyDictionary<int, (int Parent, string Exe)> running, int? uiHostPid,
        int? chatHostPid, int? gatewayPid, bool daemon, IEnumerable<string> sessionIds)
    {
        var nodes = new List<string>();
        void Add(string process, bool there)
        {
            if (there) nodes.Add($"p:{selfNodeId}:{process}");
        }

        const string electron = AppExes.Electron + ".exe";
        bool Electron(string exe) => exe.Equals(electron, StringComparison.OrdinalIgnoreCase);
        Add("electron", running.Values.Any(p => Electron(p.Exe) && !(running.TryGetValue(p.Parent, out var parent) && Electron(parent.Exe))));
        Add("uihost", uiHostPid is { } ui && running.ContainsKey(ui));
        Add("chathost", chatHostPid is { } chat && running.ContainsKey(chat));
        Add("gateway", gatewayPid is { } gateway && running.ContainsKey(gateway));
        Add("daemon", daemon);

        var edges = new List<FlowEdgeId>();
        foreach (var id in sessionIds)
        {
            var host = $"p:{selfNodeId}:term:{id}";
            nodes.Add(host);
            edges.Add(FlowEdgeId.Of(TermFlow.CliKind, host, host + ":cli"));
        }
        return new(nodes, edges);
    }

    /// <summary>The pid in discovery file <paramref name="name"/>; null when there is no such file or it can't be read.</summary>
    public static int? DiscoveryPid(string name)
    {
        try
        {
            var folder = name == ChatHostLaunches.DiscoveryFileName ? ChatHostLaunches.DiscoveryFolder : DiscoveryDirectory;
            var path = Path.Combine(folder, name);
            if (!File.Exists(path)) return null;
            using var file = JsonDocument.Parse(File.ReadAllText(path));
            return file.RootElement.ValueKind == JsonValueKind.Object && file.RootElement.TryGetProperty("pid", out var pid) && pid.TryGetInt32(out var value)
                ? value
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
