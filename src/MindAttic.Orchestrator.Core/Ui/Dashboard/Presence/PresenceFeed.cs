using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;

namespace MindAttic.Orchestrator.Ui.Dashboard.Presence;

/// <summary>
/// The presence slice worked out in Core (M.ORCH-T4074), so UiHost publishes the other nodes' marks on each CLI with no WPF: once
/// started, a pass after each read of <see cref="DashboardModel.MeshFeed"/> and whenever a <c>presence/</c> row of the shared UI
/// replica changes, coalesced and run on the thread pool, as WPF's ShowPresence follows them. Each pass puts what the reader gives
/// into <see cref="PresenceModel.Source"/>. UiHost runs one over its model.
/// </summary>
public sealed class PresenceFeed(DashboardModel model, Func<DateTime, PresenceSlice?> read) : IDisposable
{
    private CoalescedRun? passes;
    private int started;

    /// <summary>Works the slice out now, then after every mesh read and presence row change.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) == 1) return;
        passes = new(static pass => ThreadPool.QueueUserWorkItem(_ => pass()), () => Pass(DateTime.UtcNow));
        model.MeshFeed.Passed += OnMeshRead;
        model.MeshUi.Replica.Changed += OnRowChanged;
        passes.Request();
    }

    private void OnMeshRead(MeshDashboardRead read) => passes?.Request();

    private void OnRowChanged(object? sender, MeshUiReplica.Change change)
    {
        if (change.Key.StartsWith(MeshUiKeys.Presence, StringComparison.Ordinal)) passes?.Request();
    }

    /// <summary>One pass. Never throws; a read that fails or gives null keeps the last slice.</summary>
    public void Pass(DateTime nowUtc)
    {
        try
        {
            if (read(nowUtc) is { } slice) model.Presence.Source.Set(slice);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The other nodes' presence couldn't be worked out");
        }
    }

    /// <summary>Stops following the mesh reads and the presence rows.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref started, 2) != 1) return;
        model.MeshFeed.Passed -= OnMeshRead;
        model.MeshUi.Replica.Changed -= OnRowChanged;
    }

    /// <summary>The marks as WPF's PresenceMarks works them out: <see cref="PresenceModel.Snapshot(PresenceMesh?, DateTime, string, IReadOnlyDictionary{string, string?})"/>
    /// over the replica's presence rows and the last mesh read's machine, members, machines, colours and names, with this machine
    /// named as the sidebar names it; the settings read afresh first. Empty outside a mesh or before the first mesh read.</summary>
    public static Func<DateTime, PresenceSlice?> Reader(DashboardModel model)
    {
        var here = new Lazy<string>(MeshMembers.HereDisplayName);
        return nowUtc =>
        {
            if (model.MeshFeed.Last is not { } mesh) return model.Presence.Snapshot(null, nowUtc, here.Value, new Dictionary<string, string?>());
            model.Presence.ReadAsync().GetAwaiter().GetResult();
            return model.Presence.Snapshot(new(mesh.Machine, mesh.Members, [.. mesh.Rows.Select(r => r.Machine)], mesh.NodeColours), nowUtc,
                here.Value, mesh.DisplayNames);
        };
    }
}
