using System.Diagnostics;
using System.Runtime.InteropServices;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;
using MindAttic.SideBar.Ui.Dashboard.Tabs;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Ui.Dashboard;

/// <summary>Brings CLI tab <paramref name="TabId"/>'s own window forward, opening it when none is (M.ORCH-T4983), into a slot of
/// the last arrangement held by a window not in <paramref name="Pinned"/> when it isn't on screen (M.ORCH-T5143); whether it is
/// shown now.</summary>
public sealed record CliFocusCommand(string TabId, IReadOnlyList<string>? Pinned = null)
{
    public const string Name = "cmd.cli.focus";
}

/// <summary>Tiles CLI tabs <paramref name="TabIds"/>' own windows in a <paramref name="Cols"/> x <paramref name="Rows"/> grid (none:
/// picked from the count) on the screen being worked on (M.ORCH-T5115, M.ORCH-T5118), leaving <paramref name="Pinned"/>' windows
/// where they are and filling the part of the screen they leave free (M.ORCH-T5144); how many were placed.</summary>
public sealed record CliTileCommand(IReadOnlyList<string> TabIds, double? Cols = null, double? Rows = null, IReadOnlyList<string>? Pinned = null)
{
    public const string Name = "cmd.cli.tile";
}

/// <summary>Asks for the largest grid an arrangement may use now, with the sidebar's <paramref name="Pinned"/> CLIs left where
/// they are (M.ORCH-T5538).</summary>
public sealed record CliRoomCommand(IReadOnlyList<string>? Pinned = null)
{
    public const string Name = "cmd.cli.room";
}

/// <summary>Focus mode (M.ORCH-T5125): brings CLI tab <paramref name="TabId"/>'s window forward and minimises
/// <paramref name="Others"/>' windows; whether its window is shown now.</summary>
public sealed record CliSoloCommand(string TabId, IReadOnlyList<string> Others)
{
    public const string Name = "cmd.cli.solo";
}

/// <summary>The hover preview (M.ORCH-T5127): CLI tab <paramref name="TabId"/>'s last non-blank screen lines, read once from its
/// CliHost; none when it has no host here or doesn't answer.</summary>
public sealed record CliPeekCommand(string TabId)
{
    public const string Name = "cmd.cli.peek";
}

/// <summary>
/// A CLI's own window as the sidebar and tabs see it (M.ORCH-T4983): <c>cmd.cli.focus</c> brings it forward, opening it
/// (<see cref="CliVisibility.Set"/>) when none is, and every terminal tab of this machine carries whether its window is shown
/// and that window's process id (<see cref="TabEntry.WindowShown"/>, <see cref="TabEntry.WindowPid"/>), laid over each tabs
/// pass (<see cref="Laid"/>) and set at once when focus opens one. A TermViewer window is raised itself; a tab in its login's
/// Windows Terminal window (M.ORCH-T4981) raises that window, by the tab's title when it is the one in front, else by sending
/// the login's window a command, which summons it.
/// </summary>
public static partial class CliWindows
{
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        commands.Declare<CliFocusCommand, bool>(CliFocusCommand.Name, "a sidebar CLI's click: its own window comes forward (M.ORCH-T4983)",
            p => string.IsNullOrWhiteSpace(p.TabId) ? ["A tab is needed."] : []);
        commands.Handle<CliFocusCommand, bool>(CliFocusCommand.Name, (p, ct) =>
            ParkedClis.Get(p.TabId) is null ? Task.FromResult(Focus(model, p.TabId, p.Pinned ?? [])) : Task.Run(() => Unpark(model, p.TabId), ct));
        commands.Declare<CliSoloCommand, bool>(CliSoloCommand.Name, "Focus mode: one CLI forward, the others minimised (M.ORCH-T5125)",
            p => string.IsNullOrWhiteSpace(p.TabId) ? ["A tab is needed."] : []);
        commands.Handle<CliSoloCommand, bool>(CliSoloCommand.Name, p => Solo(model, p.TabId, p.Others ?? []));
        commands.Declare<CliPeekCommand, IReadOnlyList<string>>(CliPeekCommand.Name, "A sidebar CLI's hover preview: its last screen lines (M.ORCH-T5127)",
            p => string.IsNullOrWhiteSpace(p.TabId) ? ["A tab is needed."] : []);
        commands.Handle<CliPeekCommand, IReadOnlyList<string>>(CliPeekCommand.Name, async (p, ct) =>
        {
            if (PeerSession.OfTab(p.TabId) is { } peer) return await PeerPeekAsync(peer, ct).ConfigureAwait(false);
            try
            {
                var screen = await WallModel.ReadHostAsync(p.TabId, ct).ConfigureAwait(false);
                return screen is null ? [] : PeekLines(screen.Lines, PeekLineCount);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException or UnauthorizedAccessException)
            {
                return [];
            }
        });
        AddInput(commands, model);
        commands.Declare<CliTileCommand, double>(CliTileCommand.Name,
            "Arrange CLIs: their own windows in a grid over the screen in use (M.ORCH-T5115, M.ORCH-T5118)",
            p => p.TabIds is not { Count: > 0 } ? ["At least one tab is needed."] : []);
        commands.Handle<CliTileCommand, double>(CliTileCommand.Name, p =>
        {
            var (cols, rows) = GridAsked(p.Cols, p.Rows);
            return Tile(model, p.TabIds, cols, rows, p.Pinned);
        });
        commands.Declare<CliRoomCommand, Contract.CliRoom>(CliRoomCommand.Name,
            "Arrange CLIs: the largest grid whose windows are no smaller than they can go (M.ORCH-T5538)", _ => []);
        commands.Handle<CliRoomCommand, Contract.CliRoom>(CliRoomCommand.Name, p =>
        {
            var (cols, rows) = Room(p.Pinned);
            return new Contract.CliRoom(cols, rows);
        });
    }

    /// <summary>A click on a parked CLI's row (M.ORCH-T5558): its conversation is resumed and its new window comes forward; false,
    /// with why logged, when it couldn't start, and then its row stays.</summary>
    private static bool Unpark(DashboardModel model, string tabId)
    {
        var log = OrchestratorLog.For("Dashboard");
        try
        {
            var id = ParkedClis.Resume(tabId, request => NewCli.StartPaneThroughEngine(model.Store, request));
            log.Information("Parked CLI {Tab:l} resumed as {Id:l}", tabId, id);
            model.TabsFeed.PassNow();
            return NewCli.OpenOwnWindow(model, id);
        }
        catch (InvalidOperationException ex)
        {
            log.Warning("Parked CLI {Tab:l} not resumed: {Why:l}", tabId, ex.Message);
            return false;
        }
    }

    /// <summary><paramref name="login"/>'s tabs with each terminal CLI's window state on this machine as of now.</summary>
    public static LoginTabs Laid(LoginTabs login) =>
        login with { Tabs = [.. login.Tabs.Select(Laid)] };

    private static TabEntry Laid(TabEntry tab)
    {
        if (tab.Kind != TabKind.Terminal) return tab;
        // A CLI opened by hand (M.ORCH-T5266): shown while its own window is open.
        if (AdoptedClis.PidOf(tab.Id) is { } cli) return AdoptedWindow(tab.Id) != IntPtr.Zero ? tab with { WindowShown = true, WindowPid = cli } : tab with { WindowShown = false, WindowPid = null };
        var (shown, pid) = StateOf(tab.Id);
        return tab with { WindowShown = shown, WindowPid = pid };
    }

    /// <summary>Whether tab <paramref name="tabId"/>'s own window is shown, and its process id when it was opened here.</summary>
    public static (bool Shown, int? Pid) StateOf(string tabId)
    {
        var (shown, window) = CliVisibility.WindowOf(tabId);
        int? pid = null;
        try { pid = window?.Id; }
        catch (InvalidOperationException) { }
        return (shown, shown ? pid : null);
    }

    /// <summary>Brings tab <paramref name="tabId"/>'s window forward, opening it first when none is shown; whether it is shown
    /// now. Another machine's CLI ("gateway/session") is a window here too, attached over its mesh link (M.ORCH-T5480). False, with
    /// why logged, for a tab that has none here (a chat, no running session). Given the
    /// sidebar's <paramref name="pinned"/> CLIs, a window that isn't on screen takes a slot of the last arrangement from an
    /// unpinned window (<see cref="TakeSlot"/>, M.ORCH-T5143).</summary>
    public static bool Focus(DashboardModel model, string tabId, IReadOnlyCollection<string>? pinned = null)
    {
        if (AdoptedClis.IsAdopted(tabId)) return FocusAdopted(model, tabId);
        CliVisibility.KnowPeer(model, tabId);
        if (pinned is not null && TakeSlot(model, tabId, pinned, out var slotted))
        {
            Advertise(model, tabId, slotted);
            return Publish(model, tabId);
        }
        var log = OrchestratorLog.For("Dashboard");
        var opened = false;
        if (!CliVisibility.WindowOf(tabId).Shown)
        {
            if (!CliVisibility.Set(model, tabId, true)) return Publish(model, tabId);
            opened = true;
        }
        var (_, window) = CliVisibility.WindowOf(tabId);
        var hwnd = WindowFor(tabId, window, opened);
        var raised = hwnd != IntPtr.Zero && Forward(hwnd);
        // Then show where focus went (M.ORCH-T5235): a ring around it, the pointer on it.
        Advertise(model, tabId, hwnd);
        log.Information("Focus CLI {Tab:l}: {What:l}", tabId,
            opened ? "its own window opened" : raised ? "its own window came forward" : "its window is shown but couldn't be brought forward");
        return Publish(model, tabId);
    }

    /// <summary>Focus mode (M.ORCH-T5125): every window of <paramref name="others"/> that's open is minimised (found without
    /// summoning, so none flashes up first), then tab <paramref name="tabId"/>'s comes forward as <see cref="Focus"/> brings it;
    /// whether it is shown now.</summary>
    public static bool Solo(DashboardModel model, string tabId, IReadOnlyList<string> others)
    {
        var minimised = 0;
        if (OperatingSystem.IsWindows())
            foreach (var other in others.Where(o => !string.Equals(o, tabId, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (OpenWindowIn(other) is var hwnd && hwnd != IntPtr.Zero && !IsIconic(hwnd))
                {
                    ShowWindow(hwnd, 6 /* SW_MINIMIZE */);
                    minimised++;
                }
            }
        OrchestratorLog.For("Dashboard").Information("Focus mode on {Tab:l}: {Count} other CLI window(s) minimised", tabId, minimised);
        return Focus(model, tabId);
    }

    /// <summary>Tab <paramref name="tabId"/>'s window when it is shown, never summoned; none when it isn't open.</summary>
    private static IntPtr OpenWindowIn(string tabId)
    {
        var (shown, window) = CliVisibility.WindowOf(tabId);
        return shown ? OpenWindowOf(tabId, window) : IntPtr.Zero;
    }

    /// <summary>Tab <paramref name="tabId"/>'s window as it is now (a TermViewer's own, else its Windows Terminal window by
    /// title), never summoned; none when it isn't open.</summary>
    private static IntPtr OpenWindowOf(string tabId, Process? window)
    {
        try
        {
            if (window is not null)
            {
                window.Refresh();
                if (!window.HasExited && window.MainWindowHandle != IntPtr.Zero) return window.MainWindowHandle;
            }
            return TerminalTitleOf(tabId) is { } title ? TerminalWindowTitled(title) : IntPtr.Zero;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            return IntPtr.Zero;
        }
    }

    /// <summary>The title of tab <paramref name="tabId"/>'s Windows Terminal window; null when its session isn't running here, or a
    /// peer's window was never known here.</summary>
    private static string? TerminalTitleOf(string tabId)
    {
        if (PeerSession.OfTab(tabId) is not null) return CliVisibility.PeerTitle(tabId);
        if (TermSessions.Get(tabId) is not { } session) return null;
        return FallbackViewers.TabTitle(LoginLook.ForConfigDir(string.IsNullOrWhiteSpace(session.ConfigDir) ? null : session.ConfigDir), session);
    }

    /// <summary>Sets tab <paramref name="tabId"/>'s window state in the tabs slice now, not at the next pass; whether it's shown.</summary>
    private static bool Publish(DashboardModel model, string tabId)
    {
        var (shown, pid) = StateOf(tabId);
        model.Tabs.SetWindow(tabId, shown, pid);
        return shown;
    }

    /// <summary>Tab <paramref name="tabId"/>'s top-level window: a TermViewer's own, else its Windows Terminal window found by
    /// title, waited for when <paramref name="justOpened"/>, else summoned through its window name; none when it can't be found.</summary>
    private static IntPtr WindowFor(string tabId, Process? window, bool justOpened)
    {
        if (!OperatingSystem.IsWindows()) return IntPtr.Zero;
        try
        {
            if (window is not null)
            {
                window.Refresh();
                if (!window.HasExited && window.MainWindowHandle != IntPtr.Zero) return window.MainWindowHandle;
            }
            // No window of its own: the CLI's attach runs in its own Windows Terminal window (FallbackViewers.WindowName).
            if (TerminalTitleOf(tabId) is not { } title) return IntPtr.Zero;
            if (TerminalWindowTitled(title) is var front && front != IntPtr.Zero) return front;
            // A window opened a moment ago is still drawing: wait for it, since summoning a name wt doesn't know yet would open a
            // second, empty window.
            if (justOpened) return WaitForTitle(title, 20);
            if (FallbackViewers.WindowsTerminalExe() is not { } wt || !PeerSession.IsSafeTarget(PeerSession.SlotOf(tabId))) return IntPtr.Zero;
            // A command sent to the CLI's named window summons it; focus-pane on its only pane changes nothing else.
            var psi = new ProcessStartInfo(wt) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "-w", FallbackViewers.WindowName(PeerSession.SlotOf(tabId)), "focus-pane", "--target", "0" }) psi.ArgumentList.Add(a);
            using (Process.Start(psi)) { }
            return WaitForTitle(title, 10);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "CLI {Tab:l}: its window couldn't be found", tabId);
            return IntPtr.Zero;
        }
    }

    private static IntPtr WaitForTitle(string title, int tries)
    {
        for (var i = 0; i < tries; i++)
        {
            Thread.Sleep(150);
            if (TerminalWindowTitled(title) is var found && found != IntPtr.Zero) return found;
        }
        return IntPtr.Zero;
    }

    /// <summary>The area an arrangement fills now, on the screen the pointer is on: its work area (a pinned sidebar's strip is
    /// already out of it) less what <paramref name="pins"/>' windows and a right-docked sidebar cover, and whether it runs right to
    /// left; none when the screen can't be read.</summary>
    private static (Rect Area, bool FromRight)? ArrangeArea(IReadOnlyCollection<string> pins)
    {
        // Read before any window opens (M.ORCH-T5294): an unpinned sidebar slides away once a CLI's window takes the focus.
        var sidebar = SideBarFrame();
        var monitor = GetCursorPos(out var pointer)
            ? MonitorFromPoint(pointer, 2 /* MONITOR_DEFAULTTONEAREST */)
            : MonitorFromWindow(IntPtr.Zero, 1 /* MONITOR_DEFAULTTOPRIMARY */);
        if (AreaFor(monitor, PinnedFrames(pins)) is not { } work) return null;
        // A right-docked sidebar's inner edge ends the grid (M.ORCH-T5301); a left one never moves its start (M.ORCH-T5390):
        // 6x1 is six equal full-height columns beside it, the first next to it.
        var (beside, fromRight) = BesideTheSideBar(Box(work), sidebar is { } frame ? Box(frame) : null);
        return (Unbox(beside), fromRight);
    }

    /// <summary>The largest grid an arrangement may use now (M.ORCH-T5538), for the sidebar's picker: as many columns and rows as
    /// leave every window its smallest size in the area it would fill, up to 12 x 6.</summary>
    public static (int Cols, int Rows) Room(IReadOnlyCollection<string>? pinned = null) =>
        OperatingSystem.IsWindows() && ArrangeArea(new HashSet<string>(pinned ?? [], StringComparer.OrdinalIgnoreCase)) is var (area, _)
            ? RoomIn(area.Right - area.Left, area.Bottom - area.Top, ActivityTunables.ArrangeMinWidth, ActivityTunables.ArrangeMinHeight)
            : (MaxCols, MaxRows);

    private const int MaxCols = 12, MaxRows = 6;

    /// <summary>How many columns and rows of at least <paramref name="minWidth"/> x <paramref name="minHeight"/> fit in an area,
    /// from 1 x 1 up to 12 x 6 (M.ORCH-T5538).</summary>
    internal static (int Cols, int Rows) RoomIn(int width, int height, int minWidth, int minHeight) =>
        (Math.Clamp(width / Math.Max(1, minWidth), 1, MaxCols), Math.Clamp(height / Math.Max(1, minHeight), 1, MaxRows));

    /// <summary>The grid <paramref name="asked"/> held to <paramref name="room"/> (M.ORCH-T5538): too many columns become more
    /// rows, and too many rows more columns, so it still holds <paramref name="n"/> windows (or as many as it did) when they fit.</summary>
    internal static (int Cols, int Rows) WithinRoom(int n, (int Cols, int Rows) asked, (int Cols, int Rows) room)
    {
        var holds = Math.Min(n, asked.Cols * asked.Rows);
        var cols = Math.Min(asked.Cols, room.Cols);
        var rows = Math.Min(asked.Rows, room.Rows);
        while (cols * rows < holds && rows < room.Rows) rows++;
        while (cols * rows < holds && cols < room.Cols) cols++;
        return (cols, rows);
    }

    /// <summary>
    /// Tiles <paramref name="tabIds"/>' own windows (M.ORCH-T5115, M.ORCH-T5118) in a <paramref name="cols"/> x <paramref name="rows"/>
    /// grid (none given: one row for up to three, two for up to eight, three beyond): only as many as the grid holds, in the order
    /// given, each opened when none is, then placed left to right and top to bottom. The grid is worked out from the work area of
    /// the screen the pointer is on (the one the sidebar was used on), each cell's edges at <c>left + i * width / cols</c> so the
    /// cells differ by a pixel at most, and each window is grown by its invisible resize border so the visible edges meet. Each
    /// stays its own process and window; dragging one away detaches it. <paramref name="pinned"/> CLIs (M.ORCH-T5144) are never
    /// moved: the grid fills the largest rectangle of that screen their open windows leave free, or another screen's when they
    /// cover it (<see cref="FreeArea"/>). The grid starts at that screen's work area's left: its 0 unpinned, the sidebar's right edge pinned
    /// (<see cref="BesideTheSideBar"/>). No cell is ever smaller than a window can go (<see cref="WithinRoom"/>, M.ORCH-T5538), and
    /// cells the windows don't fill are left open at the end of the last row. How many were placed.
    /// </summary>
    public static int Tile(DashboardModel model, IReadOnlyList<string> tabIds, int? cols = null, int? rows = null,
        IReadOnlyCollection<string>? pinned = null)
    {
        if (!OperatingSystem.IsWindows()) return 0;
        var pins = new HashSet<string>(pinned ?? [], StringComparer.OrdinalIgnoreCase);
        var wanted = tabIds.Where(t => !string.IsNullOrWhiteSpace(t) && !pins.Contains(t)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (wanted.Count == 0 || ArrangeArea(pins) is not var (area, fromRight)) return 0;
        var room = RoomIn(area.Right - area.Left, area.Bottom - area.Top, ActivityTunables.ArrangeMinWidth, ActivityTunables.ArrangeMinHeight);
        var grid = WithinRoom(wanted.Count, cols is > 0 && rows is > 0 ? (cols.Value, rows.Value) : AutoGrid(wanted.Count), room);
        // More CLIs than cells (M.ORCH-T5305): the grid takes the first ones, and the rest go out of sight once it is laid out.
        var overflow = wanted.Skip(grid.Cols * grid.Rows).ToList();
        wanted = [.. wanted.Take(grid.Cols * grid.Rows)];
        // The last arrangement lets go first, or it would put windows back in its own cells while this one moves them (M.ORCH-T5538).
        LetGo();
        var windows = new List<(string Tab, IntPtr Hwnd)>();
        foreach (var tabId in wanted)
        {
            // A CLI opened by hand takes its place in the grid with the window it already has (M.ORCH-T5266).
            if (AdoptedClis.IsAdopted(tabId))
            {
                if (AdoptedWindow(tabId) is var own && own != IntPtr.Zero) windows.Add((tabId, own));
                continue;
            }
            var opened = false;
            if (!CliVisibility.WindowOf(tabId).Shown)
            {
                if (!CliVisibility.Set(model, tabId, true)) continue;
                opened = true;
            }
            if (WindowFor(tabId, CliVisibility.WindowOf(tabId).Window, opened) is var hwnd && hwnd != IntPtr.Zero) windows.Add((tabId, hwnd));
        }
        if (windows.Count == 0) return 0;
        var n = windows.Count;
        // Fewer CLIs than cells (M.ORCH-T5305): the grid shrinks to them (4 in 6x1 is 4x1); a last row they don't fill keeps its
        // even cells and leaves the open space at the end (M.ORCH-T5538).
        var (c, r) = FitGrid(n, grid.Cols, grid.Rows);
        // M.ORCH-T5262: every cell is worked out before any window moves, then each window is put in its own; none is placed
        // from where another one ended up.
        var cells = Enumerable.Range(0, n).Select(i => GridCell(area.Left, area.Top, area.Right, area.Bottom, c, r, i))
            .Select(cell => Unbox(fromRight ? Mirrored(Box(area), cell) : cell)).ToArray();
        // Held before they're placed (M.ORCH-T5534, M.ORCH-T5538): a window that moves itself after it shows is put back the
        // moment it does, so the arrangement shows at once and stays.
        Hold([.. windows.Select((w, i) => (w.Hwnd, cells[i]))]);
        for (var i = 0; i < n; i++) Place(windows[i].Hwnd, cells[i]);
        Remember([.. windows.Select((w, i) => (w.Tab, cells[i]))]);
        // Every arranged window comes in front of every other app (M.ORCH-T5397), the first last so the keyboard lands on it.
        RaiseAll([.. windows.Select(w => w.Hwnd)]);
        Forward(windows[0].Hwnd);
        foreach (var (tab, _) in windows) Publish(model, tab);
        var hidden = HideOverflow(model, overflow);
        OrchestratorLog.For("Dashboard").Information("Tile CLIs: {Count} window(s) in {Cols}x{Rows} over {Width}x{Height}, {Hidden} more hidden",
            n, c, r, area.Right - area.Left, area.Bottom - area.Top, hidden);
        return n;
    }

    /// <summary>The CLIs an arrangement had no cell for (M.ORCH-T5305): each one's window is closed (the CLI keeps running, its
    /// row's window mark goes hollow), a hand-opened one's minimised; how many went out of sight.</summary>
    private static int HideOverflow(DashboardModel model, IReadOnlyList<string> overflow)
    {
        var hidden = 0;
        foreach (var tabId in overflow)
        {
            if (AdoptedClis.IsAdopted(tabId))
            {
                if (AdoptedWindow(tabId) is var own && own != IntPtr.Zero && !IsIconic(own))
                {
                    ShowWindow(own, 6 /* SW_MINIMIZE */);
                    hidden++;
                }
                continue;
            }
            if (!CliVisibility.WindowOf(tabId).Shown) continue;
            if (CliVisibility.Set(model, tabId, false)) hidden++;
            Publish(model, tabId);
        }
        return hidden;
    }

    /// <summary>The grid <paramref name="n"/> windows take when <paramref name="cols"/> x <paramref name="rows"/> is picked
    /// (M.ORCH-T5305): no more rows than they fill, then no more columns than those rows need; the picked grid when they fill it.</summary>
    internal static (int Cols, int Rows) FitGrid(int n, int cols, int rows)
    {
        if (n <= 0) return (cols, rows);
        var r = Math.Min(rows, (n + cols - 1) / cols);
        var c = Math.Min(cols, (n + r - 1) / r);
        return (c, r);
    }

    /// <summary>Puts <paramref name="hwnd"/> in <paramref name="cell"/>, restored first, grown by its invisible resize border so
    /// its visible edges meet the cell's.</summary>
    private static void Place(IntPtr hwnd, Rect cell)
    {
        if (IsIconic(hwnd) || IsZoomed(hwnd)) ShowWindow(hwnd, 9 /* SW_RESTORE */);
        var (left, top, right, bottom) = Border(hwnd);
        SetWindowPos(hwnd, IntPtr.Zero, cell.Left - left, cell.Top - top, cell.Right - cell.Left + left + right,
            cell.Bottom - cell.Top + top + bottom, 0x0040 /* SWP_SHOWWINDOW */);
    }

    /// <summary>
    /// Holds each window to its cell (M.ORCH-T5262): a Windows Terminal window opened a moment ago still sizes itself to its own
    /// launch size after it shows, and its invisible border may not be known yet when it is first placed, so it ended up
    /// overlapping its neighbour. After a short wait, each window whose visible frame isn't exactly its cell is placed again,
    /// a few times at most.
    /// </summary>
    private static void Settle(IReadOnlyList<IntPtr> windows, IReadOnlyList<Rect> cells)
    {
        for (var pass = 0; pass < SettlePasses; pass++)
        {
            Thread.Sleep(SettleMs);
            var off = 0;
            for (var i = 0; i < windows.Count; i++)
            {
                if (VisibleFrame(windows[i]) is { } seen && seen == cells[i]) continue;
                off++;
                Place(windows[i], cells[i]);
            }
            if (off == 0) return;
            OrchestratorLog.For("Dashboard").Information("Tile CLIs: {Off} window(s) moved off their cells; placed again", off);
        }
    }

    private const int SettlePasses = 4, SettleMs = 200;

    /// <summary>Lifts <paramref name="windows"/> above every other app's window (M.ORCH-T5397), last first so the first ends on
    /// top: each is made topmost for an instant and put straight back, which sets it at the top of the normal windows even when
    /// Windows' foreground lock would refuse a plain raise. None is activated, moved or left always-on-top; the sidebar, itself
    /// always-on-top, stays over them, and the other apps' windows stay where they are, only behind.</summary>
    private static void RaiseAll(IReadOnlyList<IntPtr> windows)
    {
        const int flags = 0x0001 | 0x0002 | 0x0010 /* NOSIZE | NOMOVE | NOACTIVATE */;
        for (var i = windows.Count - 1; i >= 0; i--)
        {
            SetWindowPos(windows[i], new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, flags);
            SetWindowPos(windows[i], new IntPtr(-2) /* HWND_NOTOPMOST */, 0, 0, 0, 0, flags);
        }
    }

    /// <summary>How many lines the hover preview shows.</summary>
    public const int PeekLineCount = 8;

    /// <summary>The hover preview's lines: the last <paramref name="count"/> of <paramref name="lines"/> that aren't blank, each with
    /// its trailing spaces cut, in screen order (M.ORCH-T5127).</summary>
    public static IReadOnlyList<string> PeekLines(IReadOnlyList<string> lines, int count) =>
        [.. lines.Select(l => l.TrimEnd()).Where(l => l.Length > 0).TakeLast(Math.Max(0, count))];

    /// <summary>The grid a cmd.cli.tile call asks for: 1-12 columns and 1-6 rows; anything else (or none) leaves that side to
    /// <see cref="AutoGrid"/>, and a fraction is cut to its whole number.</summary>
    internal static (int? Cols, int? Rows) GridAsked(double? cols, double? rows) =>
        (cols is >= 1 and <= MaxCols ? (int)cols : null, rows is >= 1 and <= MaxRows ? (int)rows : null);

    /// <summary>The grid picked for <paramref name="n"/> windows when none is asked for: one row up to three, two up to eight, three beyond.</summary>
    internal static (int Cols, int Rows) AutoGrid(int n)
    {
        var rows = n <= 3 ? 1 : n <= 8 ? 2 : 3;
        return ((n + rows - 1) / rows, rows);
    }


    /// <summary>Cell <paramref name="index"/> (left to right, then top to bottom) of a <paramref name="cols"/> x <paramref name="rows"/>
    /// grid, each edge at <c>start + k * size / count</c> so the cells fill the area exactly and differ by a pixel at most, over the area from (<paramref name="areaLeft"/>, <paramref name="areaTop"/>) to
    /// (<paramref name="areaRight"/>, <paramref name="areaBottom"/>), right and bottom exclusive.</summary>
    internal static (int Left, int Top, int Right, int Bottom) GridCell(int areaLeft, int areaTop, int areaRight, int areaBottom,
        int cols, int rows, int index)
    {
        static int Edge(int start, int size, int count, int k) => start + (int)((long)k * size / count);
        var col = index % cols;
        var row = index / cols % rows;
        var width = areaRight - areaLeft;
        var height = areaBottom - areaTop;
        return (Edge(areaLeft, width, cols, col), Edge(areaTop, height, rows, row), Edge(areaLeft, width, cols, col + 1),
            Edge(areaTop, height, rows, row + 1));
    }

    /// <summary>How far <paramref name="hwnd"/>'s window rectangle reaches past its visible frame on each side (Windows 10/11's
    /// invisible resize borders), from DWM's extended frame bounds; nothing when DWM doesn't say.</summary>
    private static (int Left, int Top, int Right, int Bottom) Border(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var outer)) return (0, 0, 0, 0);
        if (DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out var frame, Marshal.SizeOf<Rect>()) != 0) return (0, 0, 0, 0);
        return (Math.Max(0, frame.Left - outer.Left), Math.Max(0, frame.Top - outer.Top), Math.Max(0, outer.Right - frame.Right),
            Math.Max(0, outer.Bottom - frame.Bottom));
    }

    /// <summary>The Windows Terminal window whose title (its tab in front) is <paramref name="title"/>, else none.</summary>
    private static IntPtr TerminalWindowTitled(string title)
    {
        var hwnd = FindWindowExW(IntPtr.Zero, IntPtr.Zero, "CASCADIA_HOSTING_WINDOW_CLASS", title);
        return hwnd != IntPtr.Zero && IsWindowVisible(hwnd) ? hwnd : IntPtr.Zero;
    }

    /// <summary>Brings <paramref name="hwnd"/> to the front where it is (M.ORCH-T5111, M.ORCH-T5117): restored when minimised, else
    /// left on its own screen at its own place and size (a maximised one stays so), since SideBar is now a sidebar that slides in
    /// over the screens and away. UiHost runs in the background, so when Windows' foreground lock refuses
    /// <c>SetForegroundWindow</c>, <c>SwitchToThisWindow</c> (Alt+Tab's way) does it.</summary>
    private static bool Forward(IntPtr hwnd)
    {
        if (IsIconic(hwnd)) ShowWindow(hwnd, 9 /* SW_RESTORE */);
        if (SetForegroundWindow(hwnd) && GetForegroundWindow() == hwnd) return true;
        // The click was made in the sidebar's process, not this one, so Windows' foreground lock can refuse the call above
        // (M.ORCH-T5383): join the input queue of the window in front, which lets this thread hand the foreground over, and
        // lift the window above everything for an instant (topmost, then straight back to normal; never left always-on-top).
        var front = GetForegroundWindow();
        var frontThread = front == IntPtr.Zero ? 0 : GetWindowThreadProcessId(front, out _);
        var thisThread = GetCurrentThreadId();
        var attached = frontThread != 0 && frontThread != thisThread && AttachThreadInput(thisThread, frontThread, true);
        try
        {
            AllowSetForegroundWindow(-1 /* ASFW_ANY */);
            SetWindowPos(hwnd, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0040 /* NOSIZE | NOMOVE | SHOWWINDOW */);
            SetWindowPos(hwnd, new IntPtr(-2) /* HWND_NOTOPMOST */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0040);
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) AttachThreadInput(thisThread, frontThread, false);
        }
        if (GetForegroundWindow() == hwnd) return true;
        SwitchToThisWindow(hwnd, true);
        Thread.Sleep(100);
        return GetForegroundWindow() == hwnd;
    }

    /// <summary>The part of SideBar's monitor's work area right of SideBar's window, when SideBar sits at that work area's left edge (docked
    /// or placed there) and leaves at least half of it; null otherwise, and the CLI's window keeps its own place and size.</summary>
    private static Rect? BesideSideBar()
    {
        foreach (var sidebar in Process.GetProcessesByName("MindAttic.SideBar.Electron"))
        {
            using (sidebar)
            {
                var hwnd = sidebar.MainWindowHandle;
                if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || IsIconic(hwnd) || VisibleFrame(hwnd) is not { } bounds) continue;
                var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                if (!GetMonitorInfoW(MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */), ref info)) continue;
                var work = info.Work;
                // The visible frame's own edges (M.ORCH-T5262), not the window rectangle's guessed 8px of invisible border.
                var atLeft = Math.Abs(bounds.Left - work.Left) <= 16;
                // Docked at the right edge (M.ORCH-T5301): the part left of it.
                var atRight = Math.Abs(bounds.Right - work.Right) <= 16;
                if (atRight && !atLeft)
                {
                    var left = Math.Min(bounds.Left, work.Right);
                    if (left - work.Left < (work.Right - work.Left) / 2) continue;
                    return new Rect(work.Left, work.Top, left, work.Bottom);
                }
                var right = Math.Max(bounds.Right, work.Left);
                if (!atLeft || work.Right - right < (work.Right - work.Left) / 2) continue;
                return new Rect(right, work.Top, work.Right, work.Bottom);
            }
        }
        return null;
    }

    /// <summary>Whether <paramref name="window"/> lies within <paramref name="area"/>, allowing for the frame's few invisible pixels.</summary>
    private static bool Inside(Rect window, Rect area) =>
        window.Left >= area.Left - 16 && window.Top >= area.Top - 16 && window.Right <= area.Right + 16 && window.Bottom <= area.Bottom + 16;

    [StructLayout(LayoutKind.Sequential)]
    private record struct Rect(int Left, int Top, int Right, int Bottom);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public int Flags;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [StructLayout(LayoutKind.Sequential)]
    private record struct Point(int X, int Y);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out Point point);

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromPoint(Point point, int flags);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Rect value, int size);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, int flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsZoomed(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial void SwitchToThisWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool altTab);

    [LibraryImport("user32.dll", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr FindWindowExW(IntPtr parent, IntPtr after, string className, string title);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(IntPtr hwnd, int command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BringWindowToTop(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachThreadInput(uint thread, uint attachTo, [MarshalAs(UnmanagedType.Bool)] bool attach);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();
}
