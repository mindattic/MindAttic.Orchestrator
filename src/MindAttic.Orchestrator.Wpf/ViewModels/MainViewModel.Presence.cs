using System.Runtime.InteropServices;
using System.Windows.Threading;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

public sealed partial class MainViewModel
{
    // ── Which CLI this dashboard shows, published for the other nodes (M.ORCH-T2959) ──
    // The root writes its presence/{machine} row through the shared UI replica whenever the tab on screen or the set of open tabs
    // changes, renews it a few times within PresenceExpirySeconds, and clears it once it shows none, the person has been idle for
    // PresenceIdleMinutes, or the dashboard exits. Nothing outside a mesh; the row is never read back as this node's selection.

    private MeshPresence.Publisher? presence;
    private DispatcherTimer? presenceTimer;
    private static MainViewModel? presenceRoot;

    /// <summary>Starts publishing this dashboard's presence (once, on the root's UI thread).</summary>
    internal void StartPresence()
    {
        if (root is not null) { root.StartPresence(); return; }
        if (presenceTimer is not null) return;
        presenceRoot = this;
        AllTerminals.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(TerminalsViewModel.SelectedPane)) PublishPresence(); };
        AllTerminals.Panes.CollectionChanged += (_, _) => PublishPresence();
        presenceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        presenceTimer.Tick += (_, _) => PublishPresence();
        presenceTimer.Start();
        PublishPresence();
    }

    /// <summary>Writes this dashboard's presence row when it changed or is due for renewal, or clears it; never throws.</summary>
    private void PublishPresence()
    {
        try
        {
            if (MeshConfig.Load() is not { } config) return;
            var settings = Store.TryLoadSettings(out var s) ? s : new OrchestratorSettings();
            presence ??= new(MeshUi.Replica, config.Machine);
            var shown = AllTerminals.SelectedPane is { Ended: false } pane ? AllTerminals.SessionKeyOf(pane) : null;
            var open = AllTerminals.Panes.Where(p => !p.Ended).Select(AllTerminals.SessionKeyOf).OfType<string>();
            var idle = MeshPresence.Idle(LastInputUtc(), DateTime.UtcNow, settings.PresenceIdleMinutes);
            if (presence.Publish(shown, open, idle, DateTime.UtcNow, settings.PresenceExpirySeconds)) MeshUi.Tick();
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
        vm.presenceTimer?.Stop();
        try
        {
            if (!publisher.Clear()) return;
            if (vm.Store.TryLoadSettings(out var settings) && MeshUiState.For(settings) is { } state)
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
