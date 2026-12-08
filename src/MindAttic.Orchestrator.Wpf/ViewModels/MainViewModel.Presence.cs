using System.Runtime.InteropServices;
using System.Windows.Threading;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Ui.Dashboard;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>Another mesh node that has a CLI on screen (M.ORCH-T2961): a mark in its presence colour, its name on hover.</summary>
public sealed record PresenceMark(string Machine, string Name, string? Colour)
{
    public System.Windows.Media.Brush? Swatch => MeshSidebar.Swatch(Colour) ?? System.Windows.Media.Brushes.Gray;
    public string Tip => $"{Name} is looking at this CLI";
}

public sealed partial class MainViewModel
{
    // ── Which CLI this dashboard shows, published for the other nodes (M.ORCH-T2959) ──
    // The root writes its presence/{machine} row through the shared UI replica whenever the tab on screen or the set of open tabs
    // changes, renews it a few times within PresenceExpirySeconds, and clears it once it shows none, the person has been idle for
    // PresenceIdleMinutes, or the dashboard exits. Nothing outside a mesh; the row is never read back as this node's selection.

    private DispatcherTimer? presenceTimer;
    private static MainViewModel? presenceRoot;

    /// <summary>Starts publishing this dashboard's presence (once, on the root's UI thread).</summary>
    internal void StartPresence()
    {
        if (root is not null) { root.StartPresence(); return; }
        if (presenceTimer is not null) return;
        presenceRoot = this;
        var show = new CoalescedRun(OnUiThread, ShowPresence);
        AllTerminals.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(TerminalsViewModel.SelectedPane)) PublishPresence(); };
        AllTerminals.Panes.CollectionChanged += (_, _) => PublishPresence();
        MeshUi.Replica.Changed += (_, change) =>
        {
            if (change.Key.StartsWith(MeshUiKeys.Presence, StringComparison.Ordinal)) show.Request();
        };
        presenceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        presenceTimer.Tick += async (_, _) => { await dashboard.Presence.ReadAsync(); PublishPresence(); ShowPresence(); };
        presenceTimer.Start();
        _ = StartPresenceAsync();
    }

    private async Task StartPresenceAsync()
    {
        await dashboard.Presence.ReadAsync();
        PublishPresence();
    }

    /// <summary>The marks for each CLI, by session key: every other live node that has it on screen, in its colour and name,
    /// from the replica's presence rows and the last mesh read's members, names and colours; empty outside a mesh. Reads only
    /// memory, so it's safe on any thread.</summary>
    internal IReadOnlyDictionary<string, IReadOnlyList<PresenceMark>> PresenceMarks()
    {
        if (root is not null) return root.PresenceMarks();
        if (meshSidebarRead is not { } read || meshMachineRead is not { } self) return new Dictionary<string, IReadOnlyList<PresenceMark>>();
        var slice = dashboard.Presence.Snapshot(new(self, read.Members, [.. read.Rows.Select(r => r.Machine)], read.NodeColours), DateTime.UtcNow,
            m => MeshSidebar.Name(m, self, hereName.Value, read.DisplayNames.TryGetValue(m, out var display) ? display : null));
        return slice.Viewers.ToDictionary(v => v.Key, v => (IReadOnlyList<PresenceMark>)[.. v.Value.Select(m => new PresenceMark(m.Machine, m.Name, m.Colour))],
            StringComparer.Ordinal);
    }

    /// <summary>Puts each tab's marks on it (M.ORCH-T2961), worked out on the thread pool and put on here. Never throws.</summary>
    private async void ShowPresence()
    {
        try
        {
            var marks = await Task.Run(PresenceMarks);
            foreach (var pane in AllTerminals.Panes)
                pane.Viewers = AllTerminals.SessionKeyOf(pane) is { } key && marks.TryGetValue(key, out var m) ? m : [];
            ShowSidebarPresence();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Error(ex, "Showing the other nodes' presence failed; contained");
        }
    }

    /// <summary>Publishes what's on screen through the dashboard's presence model, which writes the row on the thread pool. Never throws.</summary>
    private void PublishPresence()
    {
        try
        {
            var shown = AllTerminals.SelectedPane is { Ended: false } pane ? AllTerminals.SessionKeyOf(pane) : null;
            string[] open = [.. AllTerminals.Panes.Where(p => !p.Ended).Select(AllTerminals.SessionKeyOf).OfType<string>()];
            dashboard.Presence.Publish(shown, open, LastInputUtc(), DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Error(ex, "Publishing this dashboard's presence failed; contained");
        }
    }

    /// <summary>The dashboard is exiting: its presence row is cleared from the shared store straight away. Never throws.</summary>
    internal static void EndPresence()
    {
        if (presenceRoot is not { } vm || !vm.dashboard.Presence.Publishing) return;
        vm.StopTimers();
        vm.dashboard.Presence.End();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    /// <summary>When the person last used the keyboard or mouse anywhere on this machine (now when Windows can't say).</summary>
    private static DateTime LastInputUtc()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info)) return DateTime.UtcNow;
        var idleMs = unchecked((uint)Environment.TickCount - info.Time);
        return DateTime.UtcNow - TimeSpan.FromMilliseconds(idleMs);
    }
}
