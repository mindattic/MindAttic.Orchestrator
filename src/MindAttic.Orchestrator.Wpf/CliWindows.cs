using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Wpf.ViewModels;

namespace MindAttic.Orchestrator.Wpf;

/// <summary>
/// Window mode's navigator (the CLI hosting decision, task 4, M.ORCH-T3332): choosing a CLI in the tree brings up its own window.
/// This machine's CLI is focused through the bus (<see cref="TermSessionEvents.Focus"/>) when a viewer already holds its slot
/// (<see cref="TermViewerSlot.IsHeld"/>), else opened as a TermViewer <c>--own</c> window (<see cref="FallbackViewers.OpenOwn"/>);
/// a CLI on another machine opens in the remote viewer through its gateway (TermViewer <c>--remote</c>), brought up again when
/// the one already open still runs. The dashboard lets the window take the foreground first. Never throws.
/// </summary>
internal static partial class CliWindows
{
    /// <summary>The remote viewers opened here, by the session's Team Wall key: their pid, so a second click focuses the same one.</summary>
    private static readonly Dictionary<string, int> remoteViewers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="pane"/> shows in its own window rather than the dashboard's terminal area: window mode on
    /// (<see cref="TerminalPaneViewModel.CliWindows"/>, off in the phone layout) and the pane either tapped or a remote CLI on a
    /// host serving several viewers.</summary>
    internal static bool ShowsOwnWindow(TerminalPaneViewModel? pane) =>
        pane is not null && TerminalPaneViewModel.CliWindows && !pane.Ended
        && (pane.Tap is not null || pane.Remote is { Streamable: true });

    /// <summary>Brings <paramref name="pane"/>'s own window up, or opens it, when it <see cref="ShowsOwnWindow"/>; nothing
    /// otherwise. The work runs off the UI thread.</summary>
    internal static void Show(TerminalPaneViewModel? pane)
    {
        if (!ShowsOwnWindow(pane)) return;
        // The dashboard holds the foreground (the click): it lets whichever viewer comes up take it.
        try { AllowSetForegroundWindow(AsfwAny); } catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        if (pane!.Remote is { } remote) { _ = Task.Run(() => ShowRemote(remote)); return; }
        if (pane.Session is not { } session) return;
        _ = Task.Run(() => ShowLocal(session));
    }

    private static void ShowLocal(TermSessionRecord session)
    {
        try
        {
            if (TermViewerSlot.IsHeld(session.Id))
            {
                if (!TermBus.TrySend(new TermSessionEvent(session, TermSessionEvents.Focus)))
                    OrchestratorLog.For("CliWindows").Warning("Asking {Id:l}'s window to come up failed", session.Id);
                return;
            }
            if (FallbackViewers.OpenOwn(session) is { } started) started.Dispose();
            else OrchestratorLog.For("CliWindows").Warning("No own window could be opened for {Id:l}", session.Id);
        }
        catch (Exception ex) { OrchestratorLog.For("CliWindows").Error(ex, "Showing {Id:l}'s own window failed; contained", session.Id); }
    }

    private static void ShowRemote(WallSession remote)
    {
        try
        {
            int known;
            lock (remoteViewers) remoteViewers.TryGetValue(remote.Key, out known);
            if (known != 0 && BringUp(known)) return;
            if (FallbackViewers.DefaultExe() is not { } exe)
            {
                OrchestratorLog.For("CliWindows").Warning("No TermViewer to open {Key:l} in", remote.Key);
                return;
            }
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" };
            foreach (var arg in TeamWall.PopOutArguments(remote, interact: true)) psi.ArgumentList.Add(arg);
            // Outside the dashboard's job (M.ORCH-T1691), as every viewer window.
            var started = Breakaway.Start(psi);
            lock (remoteViewers) remoteViewers[remote.Key] = started.Pid;
        }
        catch (Exception ex) { OrchestratorLog.For("CliWindows").Error(ex, "Showing {Key:l}'s remote window failed; contained", remote.Key); }
    }

    /// <summary>Restores and activates the main window of the TermViewer running as <paramref name="pid"/>; false when it no
    /// longer runs (or the pid now belongs to something else), or has no window yet.</summary>
    private static bool BringUp(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited || !process.ProcessName.Contains("TermViewer", StringComparison.OrdinalIgnoreCase)) return false;
            var hwnd = process.MainWindowHandle;
            if (hwnd == IntPtr.Zero) return false;
            if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
            SetForegroundWindow(hwnd);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    private const int AsfwAny = -1;
    private const int SwRestore = 9;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(IntPtr hwnd, int command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(IntPtr hwnd);
}
