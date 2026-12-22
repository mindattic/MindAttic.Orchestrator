using System.Runtime.InteropServices;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Ui.Dashboard;

/// <summary>
/// Holds an arrangement's windows in their cells (M.ORCH-T5534). Windows itself reports each move of a held window to one
/// background thread (an out-of-context WinEvent hook for the held windows' processes only), so nothing polls: when something
/// other than the user moves or resizes one, as Windows Terminal does to itself just after it shows, it is put straight back.
/// The user always wins: dragging one, Win+arrow, minimising or maximising it lets that window go, as dragging one away always
/// detached it. One that keeps being moved back more than <see cref="ActivityTunables.ArrangeHoldMaxSnaps"/> times a second is
/// let go too, so two programs never fight over it. A new arrangement lets the old one go before it moves anything, so no window
/// is put back in a cell of the last one (M.ORCH-T5538).
/// </summary>
public static partial class CliWindows
{
    private static readonly object HoldGate = new();
    private static readonly Dictionary<IntPtr, Rect> held = [];
    private static readonly HashSet<IntPtr> dragging = [];
    private static readonly Dictionary<IntPtr, (long Second, int Snaps)> snaps = [];
    private static readonly List<IntPtr> hooks = [];
    private static uint holdThreadId;
    private static Thread? holdThread;
    // Kept alive for as long as any hook may call it.
    private static readonly WinEventProc HoldCallback = OnWinEvent;

    private const uint EventMoveSizeStart = 0x000A, EventMoveSizeEnd = 0x000B, EventMinimizeStart = 0x0016;
    private const uint EventObjectDestroy = 0x8001, EventLocationChange = 0x800B;
    private const uint WmApp = 0x8000, WmRehook = WmApp + 1;

    /// <summary>Holds each of <paramref name="placed"/> to its cell from now on, in place of whatever was held before.</summary>
    private static void Hold(IReadOnlyList<(IntPtr Hwnd, Rect Cell)> placed)
    {
        if (!OperatingSystem.IsWindows()) return;
        lock (HoldGate)
        {
            held.Clear();
            dragging.Clear();
            snaps.Clear();
            foreach (var (hwnd, cell) in placed) if (hwnd != IntPtr.Zero) held[hwnd] = cell;
        }
        Rehook();
    }

    /// <summary>Lets every held window go (M.ORCH-T5538): the start of a new arrangement. A window is only ever put back under
    /// <see cref="HoldGate"/>, so once this returns none is still on its way to an old cell.</summary>
    private static void LetGo()
    {
        lock (HoldGate)
        {
            held.Clear();
            dragging.Clear();
            snaps.Clear();
        }
    }

    /// <summary>Holds one more window in <paramref name="cell"/> (a CLI that took a slot of the arrangement), and lets
    /// <paramref name="gone"/>, the window it replaced, go.</summary>
    private static void HoldAlso(IntPtr hwnd, Rect cell, IntPtr gone)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero) return;
        lock (HoldGate)
        {
            if (held.Count == 0) return;
            held.Remove(gone);
            held[hwnd] = cell;
        }
        Rehook();
    }

    /// <summary>Asks the hold thread (started the first time) to hook the processes of the windows held now.</summary>
    private static void Rehook()
    {
        lock (HoldGate)
        {
            if (holdThread is null)
            {
                using var ready = new ManualResetEventSlim();
                holdThread = new Thread(() => HoldLoop(ready)) { IsBackground = true, Name = "CLI arrangement hold" };
                holdThread.Start();
                ready.Wait(TimeSpan.FromSeconds(2));
            }
        }
        if (holdThreadId != 0) PostThreadMessageW(holdThreadId, WmRehook, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>The hold thread: a message loop, which out-of-context hooks need, that rehooks when asked.</summary>
    private static void HoldLoop(ManualResetEventSlim ready)
    {
        holdThreadId = GetCurrentThreadId();
        // Makes the thread's message queue before anyone posts to it.
        PeekMessageW(out _, IntPtr.Zero, 0, 0, 0 /* PM_NOREMOVE */);
        ready.Set();
        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.Message == (int)WmRehook) HookHeldProcesses();
            else DispatchMessageW(ref msg);
        }
    }

    /// <summary>On the hold thread: one hook per process that owns a held window, none when nothing is held.</summary>
    private static void HookHeldProcesses()
    {
        foreach (var hook in hooks) UnhookWinEvent(hook);
        hooks.Clear();
        HashSet<uint> pids;
        lock (HoldGate)
        {
            pids = [.. held.Keys.Select(h => GetWindowThreadProcessId(h, out var pid) == 0 ? 0u : pid).Where(p => p != 0)];
        }
        foreach (var pid in pids)
        {
            // OUTOFCONTEXT | SKIPOWNPROCESS: called on this thread, never injected into the terminal.
            var moves = SetWinEventHook(EventMoveSizeStart, EventMoveSizeEnd, IntPtr.Zero, HoldCallback, pid, 0, 0x0000 | 0x0002);
            var minimise = SetWinEventHook(EventMinimizeStart, EventMinimizeStart, IntPtr.Zero, HoldCallback, pid, 0, 0x0002);
            var objects = SetWinEventHook(EventObjectDestroy, EventLocationChange, IntPtr.Zero, HoldCallback, pid, 0, 0x0002);
            foreach (var h in new[] { moves, minimise, objects }) if (h != IntPtr.Zero) hooks.Add(h);
        }
        // Nothing was heard while the hooks were changed over: a window that moved meanwhile is put in its cell now (M.ORCH-T5538).
        lock (HoldGate)
        {
            foreach (var (hwnd, cell) in held)
                if (!dragging.Contains(hwnd) && !IsIconic(hwnd) && !IsZoomed(hwnd) && VisibleFrame(hwnd) is { } seen && seen != cell) Place(hwnd, cell);
        }
    }

    /// <summary>One event of a hooked process: only a held window's own frame (OBJID_WINDOW, no child) is looked at.</summary>
    private static void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero) return;
        Rect cell;
        lock (HoldGate)
        {
            if (!held.TryGetValue(hwnd, out cell)) return;
            switch (ev)
            {
                case EventMoveSizeStart:
                    dragging.Add(hwnd);
                    return;
                case EventMoveSizeEnd:
                case EventMinimizeStart:
                case EventObjectDestroy:
                    // Dragged, minimised or closed by the user: that window is theirs again.
                    Release(hwnd);
                    return;
                case EventLocationChange:
                    if (dragging.Contains(hwnd)) return;
                    break;
                default:
                    return;
            }
        }
        // Win+arrow, a maximise or a minimise are the user's own: let it go rather than fight them.
        if (IsIconic(hwnd) || IsZoomed(hwnd) || (GetAsyncKeyState(0x5B /* VK_LWIN */) & 0x8000) != 0 || (GetAsyncKeyState(0x5C /* VK_RWIN */) & 0x8000) != 0)
        {
            lock (HoldGate) Release(hwnd);
            return;
        }
        if (VisibleFrame(hwnd) is { } seen && seen == cell) return;
        lock (HoldGate)
        {
            var second = Environment.TickCount64 / 1000;
            var (at, count) = snaps.TryGetValue(hwnd, out var s) ? s : (second, 0);
            if (at != second) (at, count) = (second, 0);
            if (++count > ActivityTunables.ArrangeHoldMaxSnaps)
            {
                OrchestratorLog.For("Dashboard").Information("Arrangement hold: let window {Hwnd} go, something keeps moving it", hwnd);
                Release(hwnd);
                return;
            }
            snaps[hwnd] = (at, count);
            // Under the gate, and only to the cell it has now: a new arrangement may have given it another since (M.ORCH-T5538).
            if (held.TryGetValue(hwnd, out var now)) Place(hwnd, now);
        }
    }

    /// <summary>Stops holding <paramref name="hwnd"/>; under <see cref="HoldGate"/>.</summary>
    private static void Release(IntPtr hwnd)
    {
        held.Remove(hwnd);
        dragging.Remove(hwnd);
        snaps.Remove(hwnd);
    }

    private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc callback, uint pid, uint thread, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Msg msg, IntPtr hwnd, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessageW(uint thread, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}
