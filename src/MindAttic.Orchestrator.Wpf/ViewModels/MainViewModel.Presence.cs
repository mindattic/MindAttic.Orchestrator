using System.Runtime.InteropServices;
using System.Windows.Threading;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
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

    private MeshPresence.Publisher? presence;
    private DispatcherTimer? presenceTimer;
    private static MainViewModel? presenceRoot;

    /// <summary>The mesh config and settings presence works from, read on the thread pool (M.ORCH-T3557) so the UI thread's
    /// presence work touches only memory; null until the first read lands.</summary>
    private sealed record PresenceRead(MeshConfig? Config, OrchestratorSettings Settings);

    private static readonly OrchestratorSettings presenceDefaults = new();
    private volatile PresenceRead? presenceRead;
    private bool presenceReading;
    private Task presenceWrite = Task.CompletedTask;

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
        presenceTimer.Tick += async (_, _) => { await ReadPresenceAsync(); PublishPresence(); ShowPresence(); };
        presenceTimer.Start();
        _ = StartPresenceAsync();
    }

    private async Task StartPresenceAsync()
    {
        await ReadPresenceAsync();
        PublishPresence();
    }

    /// <summary>Reads the mesh config and settings on the thread pool into <see cref="presenceRead"/>; one read at a time, the
    /// last one kept when a read fails. Never throws.</summary>
    private async Task ReadPresenceAsync()
    {
        if (presenceReading) return;
        presenceReading = true;
        try
        {
            var store = Store;
            presenceRead = await Task.Run(() => new PresenceRead(MeshConfig.Load(), store.TryLoadSettings(out var s) ? s : new OrchestratorSettings()));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Error(ex, "Reading the settings for this dashboard's presence failed; contained");
        }
        finally
        {
            presenceReading = false;
        }
    }

    /// <summary>The marks for each CLI, by session key: every other live node that has it on screen, in its colour and name,
    /// from the replica's presence rows and the last mesh read's members, names and colours; empty outside a mesh. Reads only
    /// memory, so it's safe on any thread.</summary>
    internal IReadOnlyDictionary<string, IReadOnlyList<PresenceMark>> PresenceMarks()
    {
        if (root is not null) return root.PresenceMarks();
        if (meshSidebarRead is not { } read || meshMachineRead is not { } self) return new Dictionary<string, IReadOnlyList<PresenceMark>>();
        var settings = presenceRead?.Settings ?? presenceDefaults;
        var others = MeshPresence.Others(MeshUi.Replica.Rows, self, DateTime.UtcNow, settings.PresenceExpirySeconds, read.Members);
        var colours = MeshNodeColours.Assign(read.Members.Append(self).Concat(read.Rows.Select(r => r.Machine)), read.NodeColours);
        return MeshPresence.Viewers(others).ToDictionary(v => v.Key, v => (IReadOnlyList<PresenceMark>)[.. v.Value.Select(m =>
            new PresenceMark(m, MeshSidebar.Name(m, self, hereName.Value, read.DisplayNames.TryGetValue(m, out var display) ? display : null),
                colours.GetValueOrDefault(m)))], StringComparer.Ordinal);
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

    /// <summary>Writes this dashboard's presence row when it changed or is due for renewal, or clears it, from the last
    /// <see cref="presenceRead"/>; what's on screen is taken here and the write (the replica keeps it in the database) runs on the
    /// thread pool, one after another in order. Never throws.</summary>
    private void PublishPresence()
    {
        try
        {
            if (presenceRead is not { Config: { } config, Settings: var settings }) return;
            var publisher = presence ??= new(MeshUi.Replica, config.Machine);
            var ui = MeshUi;
            var shown = AllTerminals.SelectedPane is { Ended: false } pane ? AllTerminals.SessionKeyOf(pane) : null;
            string[] open = [.. AllTerminals.Panes.Where(p => !p.Ended).Select(AllTerminals.SessionKeyOf).OfType<string>()];
            var now = DateTime.UtcNow;
            var idle = MeshPresence.Idle(LastInputUtc(), now, settings.PresenceIdleMinutes);
            presenceWrite = presenceWrite.ContinueWith(_ =>
            {
                try
                {
                    if (publisher.Publish(shown, open, idle, now, settings.PresenceExpirySeconds)) ui.Tick();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    OrchestratorLog.For("Dashboard").Error(ex, "Publishing this dashboard's presence failed; contained");
                }
            }, TaskScheduler.Default);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Error(ex, "Publishing this dashboard's presence failed; contained");
        }
    }

    /// <summary>The dashboard is exiting: its presence row is deleted from the shared store straight away (the replica's outbox
    /// would only send it on the next start), within the mesh connect timeout. Never throws.</summary>
    internal static void EndPresence()
    {
        if (presenceRoot is not { presence: { } publisher } vm) return;
        vm.StopTimers();
        try
        {
            vm.presenceWrite.Wait(TimeSpan.FromSeconds(Math.Max(1, (vm.presenceRead?.Settings ?? presenceDefaults).MeshConnectTimeoutSeconds)));
            if (!publisher.Clear()) return;
            if (vm.Store.TryLoadSettings(out var settings) && vm.Store.Db.MeshShare is { } mesh && MeshUiState.For(settings, mesh) is { } state)
                state.Delete(publisher.Key, vm.MeshUi.Replica.Pending(publisher.Key)?.OpId ?? Guid.NewGuid());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Information("Couldn't clear this dashboard's presence on exit: {Message:l}", ex.Message);
        }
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
