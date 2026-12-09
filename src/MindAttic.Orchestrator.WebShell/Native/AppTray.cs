using System.Runtime.InteropServices;

namespace MindAttic.Orchestrator.WebShell.Native;

/// <summary>
/// The WebView2 hosts' tray (M.ORCH-T4531, M.ORCH-T4244), as Electron's tray.ts, Tauri's tray.rs and WPF's Tray: the Daemon
/// line once the page has read it, Show, New CLI, Restart Daemon (enabled only while the daemon is down) and Exit. A left
/// click is Show. It runs on its own thread with a message-only window (Shell_NotifyIcon), so the WPF shell and the MAUI app
/// share it; <c>clicked</c> is called on that thread with one of the ids below, and the host marshals it to its UI thread.
/// Pass <see cref="SetDaemon"/> as <see cref="OrchestratorWebShellOptions.TrayDaemon"/>.
/// </summary>
public sealed class AppTray : IDisposable
{
    public const string Show = "orchestrator.tray.show";
    public const string NewCli = "orchestrator.newCli";
    public const string RestartDaemon = "orchestrator.daemon.restart";
    public const string Exit = "orchestrator.tray.exit";
    private const string Tooltip = "MindAttic Orchestrator";

    private const uint WmApp = 0x8000, WmCallback = WmApp + 1, WmRefresh = WmApp + 2, WmClose = 0x0010, WmDestroy = 0x0002, WmNull = 0;
    private const uint WmLButtonUp = 0x0202, WmRButtonUp = 0x0205, WmContextMenu = 0x007B;
    private const uint NimAdd = 0, NimModify = 1, NimDelete = 2, NifMessage = 1, NifIcon = 2, NifTip = 4;
    private const uint MfString = 0, MfGrayed = 1, MfSeparator = 0x800, TpmReturnCmd = 0x100, TpmRightButton = 2, TpmNoNotify = 0x80;

    private readonly Action<string> _clicked;
    private readonly WndProc _proc;
    private readonly ManualResetEventSlim _ready = new();
    private readonly Thread _thread;
    private readonly uint _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    private IntPtr _window, _icon;
    private bool? _daemon;
    private int _disposed;

    public AppTray(Action<string> clicked)
    {
        _clicked = clicked;
        _proc = Proc;
        _thread = new Thread(Run) { IsBackground = true, Name = "Orchestrator tray" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
    }

    /// <summary>hostStats.daemonRunning, null while unread: the tooltip and the menu follow it.</summary>
    public void SetDaemon(bool? daemonRunning)
    {
        _daemon = daemonRunning;
        if (_window != IntPtr.Zero) PostMessageW(_window, WmRefresh, IntPtr.Zero, IntPtr.Zero);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_window != IntPtr.Zero) PostMessageW(_window, WmClose, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(TimeSpan.FromSeconds(2));
    }

    private string TipText() => _daemon is { } running ? $"{Tooltip} - daemon {(running ? "running" : "down")}" : Tooltip;

    private void Run()
    {
        try
        {
            var instance = GetModuleHandleW(null);
            var name = "MindAttic.Orchestrator.Tray." + Environment.ProcessId;
            var cls = new WndClassEx { Size = (uint)Marshal.SizeOf<WndClassEx>(), Proc = Marshal.GetFunctionPointerForDelegate(_proc), Instance = instance, ClassName = name };
            RegisterClassExW(ref cls);
            _window = CreateWindowExW(0, name, "", 0, 0, 0, 0, 0, new IntPtr(-3), IntPtr.Zero, instance, IntPtr.Zero);
            var small = new IntPtr[1];
            _icon = Environment.ProcessPath is { } exe && ExtractIconExW(exe, 0, null, small, 1) > 0 && small[0] != IntPtr.Zero
                ? small[0] : LoadIconW(IntPtr.Zero, new IntPtr(32512));
            Notify(NimAdd);
        }
        finally { _ready.Set(); }
        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    private void Notify(uint message)
    {
        var data = new NotifyIconData
        {
            Size = (uint)Marshal.SizeOf<NotifyIconData>(), Window = _window, Id = 1, Flags = NifMessage | NifIcon | NifTip,
            CallbackMessage = WmCallback, Icon = _icon, Tip = TipText(), Info = "", InfoTitle = "",
        };
        Shell_NotifyIconW(message, ref data);
    }

    private IntPtr Proc(IntPtr window, uint message, IntPtr w, IntPtr l)
    {
        if (message == WmCallback)
        {
            var mouse = (uint)(l.ToInt64() & 0xFFFF);
            if (mouse == WmLButtonUp) Raise(Show);
            else if (mouse is WmRButtonUp or WmContextMenu) Menu(window);
            return IntPtr.Zero;
        }
        if (message == WmRefresh) { Notify(NimModify); return IntPtr.Zero; }
        if (message == _taskbarCreated && message != 0) { Notify(NimAdd); return IntPtr.Zero; }
        if (message == WmDestroy)
        {
            Notify(NimDelete);
            PostQuitMessage(0);
            return IntPtr.Zero;
        }
        return DefWindowProcW(window, message, w, l);
    }

    private void Menu(IntPtr window)
    {
        string[] ids = [Show, NewCli, RestartDaemon, Exit];
        var menu = CreatePopupMenu();
        if (_daemon is { } running)
        {
            AppendMenuW(menu, MfString | MfGrayed, UIntPtr.Zero, running ? "Daemon: running" : "Daemon: down");
            AppendMenuW(menu, MfSeparator, UIntPtr.Zero, null);
        }
        AppendMenuW(menu, MfString, 1, "Show");
        AppendMenuW(menu, MfString, 2, "New CLI…");
        AppendMenuW(menu, _daemon == false ? MfString : MfString | MfGrayed, 3, "Restart Daemon");
        AppendMenuW(menu, MfSeparator, UIntPtr.Zero, null);
        AppendMenuW(menu, MfString, 4, "Exit");
        GetCursorPos(out var at);
        SetForegroundWindow(window);
        var chosen = TrackPopupMenu(menu, TpmReturnCmd | TpmRightButton | TpmNoNotify, at.X, at.Y, 0, window, IntPtr.Zero);
        PostMessageW(window, WmNull, IntPtr.Zero, IntPtr.Zero);
        DestroyMenu(menu);
        if (chosen is >= 1 and <= 4) Raise(ids[chosen - 1]);
    }

    private void Raise(string id)
    {
        try { _clicked(id); } catch { /* the host's handler failing leaves the tray running */ }
    }

    private delegate IntPtr WndProc(IntPtr window, uint message, IntPtr w, IntPtr l);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint Size, Style;
        public IntPtr Proc;
        public int ClassExtra, WindowExtra;
        public IntPtr Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
        public IntPtr SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public IntPtr Window;
        public uint Id, Flags, CallbackMessage;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint TimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Item;
        public IntPtr BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg { public IntPtr Window; public uint Message; public IntPtr W, L; public uint Time; public Point At; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WndClassEx cls);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint exStyle, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr window, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Msg msg, IntPtr window, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Msg msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref Msg msg);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr window, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(IntPtr menu, uint flags, UIntPtr id, string? text);
    [DllImport("user32.dll")] private static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr window, IntPtr rect);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point at);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr LoadIconW(IntPtr instance, IntPtr name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint ExtractIconExW(string file, int index, IntPtr[]? large, IntPtr[] small, uint count);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint message, ref NotifyIconData data);
}
