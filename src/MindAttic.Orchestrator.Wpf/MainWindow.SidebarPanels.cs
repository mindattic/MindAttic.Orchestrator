using System.IO;
using System.Windows;
using System.Windows.Threading;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Wpf;

/// <summary>
/// The sidebar remembers its layout across restarts (M.ORCH-T2179): the order of its draggable panels
/// (<see cref="OrchestratorSettings.SidebarPanelOrder"/>) and which panels, nested ticket ones included, are collapsed
/// (<see cref="OrchestratorSettings.SidebarCollapsedPanels"/>), each by its MaPanelGroup.PanelKey. The dashboard keeps both in the
/// shared UI state (M.ORCH-T2938), the same on every mesh node and applied as they change; those settings are only imported once.
/// </summary>
public partial class MainWindow
{
    private void AttachSidebarPanels()
    {
        AttachSidebarPanels(TopRow, model.Store, model.MeshUi.Replica);
        KeepAfter(TopRow, MeshMachineGroups, MachinePanelKey);
    }

    /// <summary>The prefix of every sidebar panel key in the shared UI state.</summary>
    private const string SharedPanelPrefix = MeshUiKeys.Sidebar + "panel/";

    /// <summary>Like <see cref="AttachSidebarPanels(MaPanelGroup, JsonStore)"/>, but the layout is the shared UI state's
    /// (M.ORCH-T2938): <c>sidebar/panel/{key}/order</c> (a fractional index, JSON string) and <c>sidebar/panel/{key}/collapsed</c>
    /// (<c>true</c>/<c>false</c>), so dragging or collapsing a panel on one node does it on every node. The local settings' layout is
    /// imported once, while the shared state holds no panel row. A panel row pushed from another node is applied in place.</summary>
    internal static void AttachSidebarPanels(MaPanelGroup group, JsonStore store, MeshUiReplica replica)
    {
        var panels = KeyedPanels(group).ToList();
        if (!replica.Rows.Any(r => r.Key.StartsWith(SharedPanelPrefix, StringComparison.Ordinal) && !r.Value.Deleted))
        {
            var (savedOrder, savedCollapsed) = SavedSidebarLayout(store);
            foreach (var (key, json) in ImportSidebarLayout(savedOrder, savedCollapsed)) replica.Edit(key, json);
        }

        void Apply()
        {
            foreach (var panel in panels)
                if (panel.IsCollapsible && SharedCollapsed(replica, MaPanelGroup.GetPanelKey(panel)!) is { } collapsed && panel.IsExpanded == collapsed)
                    panel.SetCurrentValue(MaPanel.IsExpandedProperty, !collapsed);
            var order = SharedPanelOrder(replica, panels.Select(p => MaPanelGroup.GetPanelKey(p)!));
            if (order.Count > 0 && !CurrentOrder(group).Where(order.Contains).SequenceEqual(order)) group.ApplyOrder(order);
        }
        Apply();

        var queued = false;
        void Queue()
        {
            if (queued) return;
            queued = true;
            group.Dispatcher.BeginInvoke(() =>
            {
                queued = false;
                foreach (var panel in panels.Where(p => p.IsCollapsible))
                    Put(replica, MeshUiKeys.SidebarPanel(MaPanelGroup.GetPanelKey(panel)!, "collapsed"), panel.IsExpanded ? "false" : "true");
                foreach (var (key, order) in PanelOrderWrites(CurrentOrder(group), k => SharedOrder(replica, k)))
                    Put(replica, MeshUiKeys.SidebarPanel(key, "order"), System.Text.Json.JsonSerializer.Serialize(order));
            }, DispatcherPriority.Background);
        }
        group.OrderChanged += (_, _) => Queue();
        foreach (var panel in panels)
        {
            panel.Expanded += (_, _) => Queue();
            panel.Collapsed += (_, _) => Queue();
        }

        var applying = false;
        replica.Changed += (_, change) =>
        {
            if (!change.Key.StartsWith(SharedPanelPrefix, StringComparison.Ordinal)) return;
            group.Dispatcher.BeginInvoke(() =>
            {
                if (applying) return;
                applying = true;
                try { Apply(); }
                finally { applying = false; }
            }, DispatcherPriority.Background);
        };
    }

    /// <summary>The group's draggable keyed panels, as they stand.</summary>
    private static List<string> CurrentOrder(MaPanelGroup group) =>
        [.. group.Items.OfType<MaPanel>().Where(MaPanelGroup.GetIsDraggable).Select(MaPanelGroup.GetPanelKey).OfType<string>().Where(k => k.Length > 0)];

    /// <summary>Edits <paramref name="key"/> to <paramref name="json"/> unless it already shows that; a key outside the shared
    /// families (a panel key no key can hold) is left alone.</summary>
    private static void Put(MeshUiReplica replica, string key, string json)
    {
        if (MeshUiKeys.IsShared(key) && replica.Value(key) != json) replica.Edit(key, json);
    }

    /// <summary>Whether the panel <paramref name="key"/> was last collapsed on any node; null when no node chose.</summary>
    internal static bool? SharedCollapsed(MeshUiReplica replica, string key) =>
        replica.Value(MeshUiKeys.SidebarPanel(key, "collapsed")) switch { "true" => true, "false" => false, _ => null };

    /// <summary>The panel <paramref name="key"/>'s shared order; null when it has none or not a valid one.</summary>
    internal static string? SharedOrder(MeshUiReplica replica, string key)
    {
        try
        {
            return replica.Value(MeshUiKeys.SidebarPanel(key, "order")) is { } json
                && System.Text.Json.JsonSerializer.Deserialize<string>(json) is { } order && FractionalIndex.IsValid(order) ? order : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Those of <paramref name="keys"/> that hold a shared order, in it (ties broken by key).</summary>
    internal static List<string> SharedPanelOrder(MeshUiReplica replica, IEnumerable<string> keys) =>
        [.. FractionalIndex.Sort(keys.Select(k => (Key: k, Order: SharedOrder(replica, k))).Where(p => p.Order is not null), p => p.Order!, p => p.Key)
            .Select(p => p.Key)];

    /// <summary>The rows a local layout imports into the shared state: its order as a fresh sequence, each collapsed panel <c>true</c>.</summary>
    internal static IReadOnlyList<(string Key, string Json)> ImportSidebarLayout(IReadOnlyList<string> order, IEnumerable<string> collapsed)
    {
        var fresh = FractionalIndex.Sequence(order.Count);
        return [.. order.Select((k, i) => (MeshUiKeys.SidebarPanel(k, "order"), System.Text.Json.JsonSerializer.Serialize(fresh[i])))
            .Concat(collapsed.Select(k => (MeshUiKeys.SidebarPanel(k, "collapsed"), "true")))
            .Where(r => MeshUiKeys.IsShared(r.Item1))];
    }

    /// <summary>The order keys to write so <paramref name="order"/> is the shared order: none when it already is; one between its new
    /// neighbours when a single panel moved; else a fresh sequence for every panel whose key changes.</summary>
    internal static IReadOnlyList<(string Key, string Order)> PanelOrderWrites(IReadOnlyList<string> order, Func<string, string?> orderOf)
    {
        var held = order.Select(orderOf).ToList();
        bool Increasing(IReadOnlyList<string?> list) =>
            list.All(o => o is not null) && list.Zip(list.Skip(1)).All(p => string.CompareOrdinal(p.First, p.Second) < 0);
        if (Increasing(held)) return [];
        for (var i = 0; i < order.Count; i++)
        {
            if (!Increasing([.. held.Take(i), .. held.Skip(i + 1)])) continue;
            var before = i > 0 ? held[i - 1] : null;
            var after = i < order.Count - 1 ? held[i + 1] : null;
            return [(order[i], FractionalIndex.Between(before, after))];
        }
        var fresh = FractionalIndex.Sequence(order.Count);
        return [.. order.Select((k, i) => (k, fresh[i])).Where((w, i) => held[i] != w.Item2)];
    }

    /// <summary>This machine's one sidebar pane (M.ORCH-T2674), its Users and Resources together.</summary>
    internal const string MachinePanelKey = "machine";

    /// <summary>The keys of the two panels this machine's pane replaced (M.ORCH-T2674): its Users and its Resources.</summary>
    private static readonly string[] RetiredMachineKeys = ["users", "host"];

    /// <summary>Keeps <paramref name="follower"/>, a fixed item of <paramref name="group"/>, right after the panel keyed
    /// <paramref name="leaderKey"/> (M.ORCH-T2627): the other mesh machines' panes go wherever this machine's pane is dragged,
    /// at start (the saved order) and after every move.</summary>
    internal static void KeepAfter(MaPanelGroup group, object follower, string leaderKey)
    {
        void Place()
        {
            var leader = group.Items.OfType<MaPanel>().FirstOrDefault(p => MaPanelGroup.GetPanelKey(p) == leaderKey);
            if (leader is null || !group.Items.Contains(follower)) return;
            var at = group.Items.IndexOf(leader) + 1;
            if (at < group.Items.Count && ReferenceEquals(group.Items[at], follower)) return;
            group.Items.Remove(follower);
            group.Items.Insert(group.Items.IndexOf(leader) + 1, follower);
        }
        Place();
        group.OrderChanged += (_, _) => Place();
    }

    /// <summary>Applies the saved order and collapsed panels to <paramref name="group"/>, then saves each change the user
    /// makes, one write per action however many panels it touched.</summary>
    internal static void AttachSidebarPanels(MaPanelGroup group, JsonStore store)
    {
        var panels = KeyedPanels(group).ToList();
        var (order, collapsed) = SavedSidebarLayout(store);
        foreach (var panel in panels)
            if (panel.IsCollapsible && collapsed.Contains(MaPanelGroup.GetPanelKey(panel)!))
                panel.SetCurrentValue(MaPanel.IsExpandedProperty, false);
        if (order.Count > 0) group.ApplyOrder(order);

        var queued = false;
        void Queue()
        {
            if (queued) return;
            queued = true;
            group.Dispatcher.BeginInvoke(() =>
            {
                queued = false;
                SaveSidebarLayout(store, group.Order,
                    panels.Where(p => !p.IsExpanded).Select(p => MaPanelGroup.GetPanelKey(p)!).ToList());
            }, DispatcherPriority.Background);
        }
        group.OrderChanged += (_, _) => Queue();
        foreach (var panel in panels)
        {
            panel.Expanded += (_, _) => Queue();
            panel.Collapsed += (_, _) => Queue();
        }
    }

    /// <summary>Every MaPanel under <paramref name="root"/> (declared, so in the logical tree) that has a PanelKey.</summary>
    private static IEnumerable<MaPanel> KeyedPanels(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is MaPanel panel && !string.IsNullOrEmpty(MaPanelGroup.GetPanelKey(panel))) yield return panel;
            foreach (var nested in KeyedPanels(child)) yield return nested;
        }
    }

    /// <summary>The saved order and collapsed panels; none of either when what's saved can't be read.</summary>
    internal static (List<string> Order, HashSet<string> Collapsed) SavedSidebarLayout(JsonStore store)
    {
        try
        {
            var settings = store.LoadSettings();
            return MigrateSidebarLayout(settings.SidebarPanelOrder, settings.SidebarCollapsedPanels);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return ([], []); }
    }

    /// <summary>A layout saved before this machine's Users ("users") and Resources ("host") became its one pane
    /// (<see cref="MachinePanelKey"/>, M.ORCH-T2674), in the new keys: the pane takes the place of whichever of the two came first
    /// in the order and the other's place is dropped; it starts collapsed only when both were, so nothing shown before is hidden.
    /// The other machines' panes had no keys of their own (they follow this one), so nothing else moves. A layout already in the
    /// new keys comes back as it was; the next change saves it in them.</summary>
    internal static (List<string> Order, HashSet<string> Collapsed) MigrateSidebarLayout(IEnumerable<string> order, IEnumerable<string> collapsed)
    {
        var newOrder = new List<string>();
        foreach (var key in order)
        {
            var mapped = RetiredMachineKeys.Contains(key) ? MachinePanelKey : key;
            if (!newOrder.Contains(mapped)) newOrder.Add(mapped);
        }
        var newCollapsed = collapsed.ToHashSet();
        if (RetiredMachineKeys.All(newCollapsed.Contains)) newCollapsed.Add(MachinePanelKey);
        newCollapsed.ExceptWith(RetiredMachineKeys);
        return (newOrder, newCollapsed);
    }

    /// <summary>Saves the sidebar's <paramref name="order"/> (kept as saved when null: no panel has moved) and its
    /// <paramref name="collapsed"/> panels; false (nothing changed) when the settings can't be written, the layout itself
    /// staying as it is for this run.</summary>
    internal static bool SaveSidebarLayout(JsonStore store, IEnumerable<string>? order, IReadOnlyCollection<string> collapsed)
    {
        try
        {
            // LoadSettingsToChange: a settings row that can't be read is never saved over with defaults for the sake of a layout.
            var settings = store.LoadSettingsToChange();
            var newOrder = order?.ToList() ?? settings.SidebarPanelOrder;
            if (newOrder.SequenceEqual(settings.SidebarPanelOrder) && collapsed.SequenceEqual(settings.SidebarCollapsedPanels)) return true;
            store.UpdateSettings(s => s with { SidebarPanelOrder = newOrder, SidebarCollapsedPanels = [.. collapsed] });
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "Couldn't save the sidebar's panel layout");
            return false;
        }
    }
}
