using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MindAttic.SideBar.Ui.Dashboard;

public static partial class CliWindows
{
    /// <summary>The share of a screen's work area a free rectangle must reach for an arrangement to use it (M.ORCH-T5144);
    /// below it the screen counts as covered by the pinned windows.</summary>
    internal const double MinFreeShare = 0.1;

    /// <summary>The visible frames of <paramref name="pinned"/>' windows that are open and not minimised (M.ORCH-T5144), found
    /// without summoning any.</summary>
    private static List<Rect> PinnedFrames(IReadOnlyCollection<string> pinned)
    {
        var frames = new List<Rect>();
        foreach (var tabId in pinned)
        {
            if (OpenWindowIn(tabId) is var hwnd && (hwnd == IntPtr.Zero || IsIconic(hwnd))) continue;
            if (DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out var frame, Marshal.SizeOf<Rect>()) == 0) frames.Add(frame);
            else if (GetWindowRect(hwnd, out var outer)) frames.Add(outer);
        }
        return frames;
    }

    /// <summary>The rectangle an arrangement fills: <paramref name="monitor"/>'s work area, less what <paramref name="pinned"/>
    /// cover (<see cref="FreeArea"/>); that whole work area when every screen is covered; none when it can't be read.</summary>
    private static Rect? AreaFor(IntPtr monitor, IReadOnlyList<Rect> pinned)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(monitor, ref info)) return null;
        if (pinned.Count == 0) return info.Work;
        var works = new List<(int Left, int Top, int Right, int Bottom)> { Box(info.Work) };
        foreach (var other in Monitors())
        {
            var each = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (other != monitor && GetMonitorInfoW(other, ref each)) works.Add(Box(each.Work));
        }
        if (FreeArea(works, [.. pinned.Select(Box)]) is { } free) return new Rect(free.Left, free.Top, free.Right, free.Bottom);
        OrchestratorLog.For("Dashboard").Information("Tile CLIs: the pinned windows cover every screen, so the grid goes over them");
        return info.Work;
    }

    private static (int Left, int Top, int Right, int Bottom) Box(Rect r) => (r.Left, r.Top, r.Right, r.Bottom);
    private static Rect Unbox((int Left, int Top, int Right, int Bottom) b) => new(b.Left, b.Top, b.Right, b.Bottom);

    /// <summary>
    /// The part of <paramref name="area"/> beside the sidebar, on whichever edge it is docked (M.ORCH-T5301), and whether the
    /// arrangement runs right to left from it. At the right edge, slid in over the area, its left edge is the arrangement's last
    /// pixel; pinned there, Windows has already left its strip out and the area is kept, but the order still starts at the right.
    /// At the left edge the area is kept, left to right (M.ORCH-T5390): unpinned, the sidebar slides over the screen and the
    /// arrangement still starts at the work area's left (the screen's 0); pinned, Windows has left its strip out, so that left is its right edge.
    /// </summary>
    internal static ((int Left, int Top, int Right, int Bottom) Area, bool FromRight) BesideTheSideBar(
        (int Left, int Top, int Right, int Bottom) area, (int Left, int Top, int Right, int Bottom)? sidebar)
    {
        if (sidebar is { } s && s.Bottom > area.Top && s.Top < area.Bottom)
        {
            if (Math.Abs(s.Left - area.Right) <= 16) return (area, true);
            if (s.Right >= area.Right - 16 && s.Left > area.Left && s.Left < area.Right) return ((area.Left, area.Top, s.Left, area.Bottom), true);
        }
        return (area, false);
    }

    /// <summary>The cell <paramref name="cell"/> mirrored left to right within <paramref name="area"/> (M.ORCH-T5301): the first
    /// cell of an arrangement running from a right-docked sidebar is the rightmost.</summary>
    internal static (int Left, int Top, int Right, int Bottom) Mirrored((int Left, int Top, int Right, int Bottom) area,
        (int Left, int Top, int Right, int Bottom) cell) =>
        (area.Left + area.Right - cell.Right, cell.Top, area.Left + area.Right - cell.Left, cell.Bottom);

    /// <summary>The sidebar's visible frame (M.ORCH-T5294): the tallest shown window of SideBar's Electron process, at least half
    /// its screen's height, so the Arrange picker and menus never count; none when the sidebar isn't on screen.</summary>
    private static Rect? SideBarFrame()
    {
        var pids = new HashSet<uint>();
        foreach (var name in MindAttic.SideBar.Platform.SideBarNames.Both(MindAttic.SideBar.Platform.SideBarNames.Electron))
            foreach (var process in Process.GetProcessesByName(name))
                using (process) pids.Add((uint)process.Id);
        if (pids.Count == 0) return null;
        Rect? best = null;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (!pids.Contains(pid) || VisibleFrame(hwnd) is not { } frame) return true;
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfoW(MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */), ref info)) return true;
            var height = frame.Bottom - frame.Top;
            if (height * 2 < info.Monitor.Bottom - info.Monitor.Top) return true;
            if (best is not { } b || height > b.Bottom - b.Top) best = frame;
            return true;
        }, IntPtr.Zero);
        return best;
    }

    /// <summary>Moves <paramref name="hwnd"/>, a CLI's window just brought forward, out from under a pinned sidebar into the screen
    /// beside it (M.ORCH-T5111, M.ORCH-T5246); any other window, and every one while the sidebar isn't pinned, keeps its place.
    /// One <paramref name="justOpened"/> is held there while Windows Terminal still sizes itself.</summary>
    private static void BesideSideBar(IntPtr hwnd, bool justOpened)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero || IsIconic(hwnd) || IsZoomed(hwnd)) return;
        if (SideBarFrame() is not { } sidebar || VisibleFrame(hwnd) is not { } frame) return;
        var middle = new Point((sidebar.Left + sidebar.Right) / 2, (sidebar.Top + sidebar.Bottom) / 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(MonitorFromPoint(middle, 2 /* MONITOR_DEFAULTTONEAREST */), ref info)) return;
        if (OutFromUnder(Box(frame), Box(info.Work), Box(sidebar)) is not { } place) return;
        Place(hwnd, Unbox(place));
        if (justOpened) Settle([hwnd], [Unbox(place)]);
    }

    /// <summary>Where a window at <paramref name="window"/> goes when the pinned <paramref name="sidebar"/> covers part of it: into
    /// <paramref name="work"/>, the sidebar's screen's work area, which Windows leaves its strip out of, moved no further than
    /// needed and made smaller only when it doesn't fit. None when they don't overlap, or the sidebar isn't pinned (it lies over
    /// the work area and slides away again).</summary>
    internal static (int Left, int Top, int Right, int Bottom)? OutFromUnder((int Left, int Top, int Right, int Bottom) window,
        (int Left, int Top, int Right, int Bottom) work, (int Left, int Top, int Right, int Bottom) sidebar)
    {
        if (sidebar.Right > work.Left + 16 && sidebar.Left < work.Right - 16) return null;
        if (window.Left >= sidebar.Right || window.Right <= sidebar.Left || window.Top >= sidebar.Bottom || window.Bottom <= sidebar.Top) return null;
        var width = Math.Min(window.Right - window.Left, work.Right - work.Left);
        var height = Math.Min(window.Bottom - window.Top, work.Bottom - work.Top);
        var left = Math.Clamp(window.Left, work.Left, work.Right - width);
        var top = Math.Clamp(window.Top, work.Top, work.Bottom - height);
        return (left, top, left + width, top + height);
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    /// <summary>
    /// Where an arrangement goes with pinned windows on screen (M.ORCH-T5144): the largest rectangle of the first work area in
    /// <paramref name="works"/> (the screen in use) that no rectangle of <paramref name="pinned"/> overlaps; when that is under
    /// <see cref="MinFreeShare"/> of its screen, the largest such rectangle of the other screens, by share of its own screen;
    /// none when every screen is covered.
    /// </summary>
    internal static (int Left, int Top, int Right, int Bottom)? FreeArea(IReadOnlyList<(int Left, int Top, int Right, int Bottom)> works,
        IReadOnlyList<(int Left, int Top, int Right, int Bottom)> pinned)
    {
        (int Left, int Top, int Right, int Bottom)? best = null;
        var bestShare = 0.0;
        for (var i = 0; i < works.Count; i++)
        {
            var work = works[i];
            var whole = (double)Size(work);
            if (whole <= 0 || LargestFree(work, pinned) is not { } free) continue;
            var share = Size(free) / whole;
            if (share < MinFreeShare) continue;
            if (i == 0) return free;
            if (share > bestShare) (best, bestShare) = (free, share);
        }
        return best;
    }

    /// <summary>The largest rectangle inside <paramref name="area"/> that no rectangle of <paramref name="obstacles"/> overlaps,
    /// the top-left one of equals; none when nothing of it is free. Every such rectangle's edges lie on the area's or an
    /// obstacle's edges, so those are all that are tried.</summary>
    internal static (int Left, int Top, int Right, int Bottom)? LargestFree((int Left, int Top, int Right, int Bottom) area,
        IReadOnlyList<(int Left, int Top, int Right, int Bottom)> obstacles)
    {
        var inside = obstacles
            .Select(o => (Left: Math.Max(o.Left, area.Left), Top: Math.Max(o.Top, area.Top), Right: Math.Min(o.Right, area.Right),
                Bottom: Math.Min(o.Bottom, area.Bottom)))
            .Where(o => o.Left < o.Right && o.Top < o.Bottom)
            .ToList();
        if (inside.Count == 0) return Size(area) > 0 ? area : null;
        var xs = inside.SelectMany(o => new[] { o.Left, o.Right }).Append(area.Left).Append(area.Right).Distinct().Order().ToArray();
        var ys = inside.SelectMany(o => new[] { o.Top, o.Bottom }).Append(area.Top).Append(area.Bottom).Distinct().Order().ToArray();
        (int Left, int Top, int Right, int Bottom)? best = null;
        long bestSize = 0;
        for (var t = 0; t < ys.Length; t++)
            for (var l = 0; l < xs.Length; l++)
                for (var b = t + 1; b < ys.Length; b++)
                    for (var r = l + 1; r < xs.Length; r++)
                    {
                        var box = (Left: xs[l], Top: ys[t], Right: xs[r], Bottom: ys[b]);
                        if (Size(box) <= bestSize) continue;
                        if (inside.Any(o => o.Left < box.Right && box.Left < o.Right && o.Top < box.Bottom && box.Top < o.Bottom)) continue;
                        (best, bestSize) = (box, Size(box));
                    }
        return best;
    }

    private static long Size((int Left, int Top, int Right, int Bottom) box) =>
        Math.Max(0L, box.Right - box.Left) * Math.Max(0L, box.Bottom - box.Top);

    /// <summary>A slot of the last arrangement: its cell, the CLI in it, and when it was last given to one (0: by the arrangement).</summary>
    private sealed record Slot(string Tab, Rect Cell, long Given);

    private static readonly object ArrangementGate = new();
    private static List<Slot> arrangement = [];
    private static long slotClock;

    /// <summary>Keeps the arrangement just laid out (M.ORCH-T5143): which CLI sits in which cell.</summary>
    private static void Remember(IReadOnlyList<(string Tab, Rect Cell)> placed)
    {
        lock (ArrangementGate) arrangement = [.. placed.Select(p => new Slot(p.Tab, p.Cell, 0))];
    }

    /// <summary>Whether tab <paramref name="tabId"/>'s window is open and not minimised.</summary>
    private static bool OnScreen(string tabId)
    {
        var (shown, window) = CliVisibility.WindowOf(tabId);
        return shown && OpenWindowOf(tabId, window) is var hwnd && hwnd != IntPtr.Zero && !IsIconic(hwnd);
    }

    /// <summary>
    /// "If the CLI isn't on the screen it takes an unpinned slot" (M.ORCH-T5143): when tab <paramref name="tabId"/> isn't pinned,
    /// isn't on screen and has no slot of the last arrangement, its window opens (or comes back) in the slot <see cref="PickSlot"/>
    /// picks, and the window that held it is minimised. Whether it did, and its window (<paramref name="hwnd"/>); false leaves <see cref="Focus"/> to bring it forward
    /// where it is, as when no arrangement is known.
    /// </summary>
    private static bool TakeSlot(DashboardModel model, string tabId, IReadOnlyCollection<string> pinned, out IntPtr hwnd)
    {
        hwnd = IntPtr.Zero;
        if (!OperatingSystem.IsWindows()) return false;
        var pins = new HashSet<string>(pinned, StringComparer.OrdinalIgnoreCase);
        if (pins.Contains(tabId) || OnScreen(tabId)) return false;
        Slot slot;
        lock (ArrangementGate)
        {
            if (arrangement.Count == 0 || arrangement.Any(s => string.Equals(s.Tab, tabId, StringComparison.OrdinalIgnoreCase))) return false;
            var index = PickSlot([.. arrangement.Select(s => (s.Tab, s.Given))], pins, OnScreen);
            if (index < 0) return false;
            slot = arrangement[index];
        }
        var opened = false;
        if (!CliVisibility.WindowOf(tabId).Shown)
        {
            if (!CliVisibility.Set(model, tabId, true)) return false;
            opened = true;
        }
        hwnd = WindowFor(tabId, CliVisibility.WindowOf(tabId).Window, opened);
        if (hwnd == IntPtr.Zero) return false;
        if (OpenWindowIn(slot.Tab) is var held && held != IntPtr.Zero && !IsIconic(held))
            ShowWindow(held, 6 /* SW_MINIMIZE */);
        Place(hwnd, slot.Cell);
        HoldAlso(hwnd, slot.Cell, held);
        Forward(hwnd);
        lock (ArrangementGate)
        {
            var at = arrangement.IndexOf(slot);
            if (at >= 0) arrangement[at] = slot with { Tab = tabId, Given = ++slotClock };
        }
        Publish(model, slot.Tab);
        OrchestratorLog.For("Dashboard").Information("Focus CLI {Tab:l}: took {Held:l}'s slot of the arrangement", tabId, slot.Tab);
        return true;
    }

    /// <summary>
    /// The slot of <paramref name="slots"/> (each its CLI and when it was last given) a CLI coming on screen takes (M.ORCH-T5143):
    /// never one whose CLI is <paramref name="pinned"/>; first one whose CLI's window is no longer <paramref name="onScreen"/>, else
    /// the one given longest ago, the last of equals (so a fresh arrangement gives up its last cell first); -1 when every slot is
    /// pinned.
    /// </summary>
    internal static int PickSlot(IReadOnlyList<(string Tab, long Given)> slots, IReadOnlySet<string> pinned, Func<string, bool> onScreen)
    {
        var best = -1;
        (bool Shown, long Given) bestKey = default;
        for (var i = 0; i < slots.Count; i++)
        {
            if (pinned.Contains(slots[i].Tab)) continue;
            var key = (Shown: onScreen(slots[i].Tab), slots[i].Given);
            if (best >= 0 && (key.Shown && !bestKey.Shown || key.Shown == bestKey.Shown && key.Given > bestKey.Given)) continue;
            (best, bestKey) = (i, key);
        }
        return best;
    }

    /// <summary>Every display monitor's handle.</summary>
    private static unsafe List<IntPtr> Monitors()
    {
        var found = new List<IntPtr>();
        var handle = GCHandle.Alloc(found);
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, &OnMonitor, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
        return found;
    }

    [UnmanagedCallersOnly]
    private static unsafe int OnMonitor(IntPtr monitor, IntPtr dc, Rect* bounds, IntPtr data)
    {
        if (GCHandle.FromIntPtr(data).Target is List<IntPtr> found) found.Add(monitor);
        return 1;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, delegate* unmanaged<IntPtr, IntPtr, Rect*, IntPtr, int> callback,
        IntPtr data);
}
