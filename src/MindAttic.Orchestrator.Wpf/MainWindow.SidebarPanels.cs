using System.IO;
using System.Windows;
using System.Windows.Threading;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Wpf;

/// <summary>
/// The sidebar remembers its layout across restarts (M.ORCH-T2179): the order of its draggable panels
/// (<see cref="OrchestratorSettings.SidebarPanelOrder"/>) and which panels, nested ticket ones included, are collapsed
/// (<see cref="OrchestratorSettings.SidebarCollapsedPanels"/>), each by its MaPanelGroup.PanelKey. Applied once at start; a
/// change made elsewhere applies at the next start.
/// </summary>
public partial class MainWindow
{
    private void AttachSidebarPanels()
    {
        AttachSidebarPanels(TopRow, model.Store);
        KeepAfter(TopRow, MeshMachineGroups, MachinePanelKey);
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
