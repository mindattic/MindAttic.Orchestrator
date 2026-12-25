using System.Runtime.InteropServices;
using System.Text;
using MindAttic.SideBar.Ui.Dashboard.Tabs;

namespace MindAttic.SideBar.Ui.Dashboard;

public static partial class CliWindows
{
    /// <summary>
    /// A CLI opened by hand (M.ORCH-T5266) has its own window already, which SideBar didn't open: the console or Windows Terminal
    /// window whose title carries the CLI's Claude session name (Claude sets it, after its status mark). None when no such
    /// window is open, or the name isn't known yet.
    /// </summary>
    internal static IntPtr AdoptedWindow(string tabId)
    {
        if (!OperatingSystem.IsWindows() || AdoptedClis.NameOf(tabId) is not { Length: > 0 } name) return IntPtr.Zero;
        var found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || !IsTerminalClass(ClassOf(hwnd))) return true;
            if (!TitleOf(hwnd).Contains(name, StringComparison.OrdinalIgnoreCase)) return true;
            found = hwnd;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>Whether a window of class <paramref name="className"/> is a terminal: Windows Terminal's, or the classic console's.</summary>
    internal static bool IsTerminalClass(string className) =>
        className is "CASCADIA_HOSTING_WINDOW_CLASS" or "ConsoleWindowClass";

    /// <summary>Brings adopted tab <paramref name="tabId"/>'s own window forward and shows where it went; whether it was found.</summary>
    private static bool FocusAdopted(DashboardModel model, string tabId)
    {
        var hwnd = AdoptedWindow(tabId);
        var raised = hwnd != IntPtr.Zero && Forward(hwnd);
        BesideSideBar(hwnd, justOpened: false);
        Advertise(model, tabId, hwnd);
        OrchestratorLog.For("Dashboard").Information("Focus CLI {Tab:l} (opened by hand): {What:l}", tabId,
            hwnd == IntPtr.Zero ? "no window carries its name" : raised ? "its window came forward" : "its window couldn't be brought forward");
        return hwnd != IntPtr.Zero;
    }

    private static string TitleOf(IntPtr hwnd)
    {
        var buffer = new StringBuilder(512);
        return GetWindowTextW(hwnd, buffer, buffer.Capacity) > 0 ? buffer.ToString() : "";
    }

    private static string ClassOf(IntPtr hwnd)
    {
        var buffer = new StringBuilder(256);
        return GetClassNameW(hwnd, buffer, buffer.Capacity) > 0 ? buffer.ToString() : "";
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder text, int max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hwnd, StringBuilder text, int max);
}
