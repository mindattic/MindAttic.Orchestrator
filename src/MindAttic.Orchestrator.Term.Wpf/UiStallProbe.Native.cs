using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace MindAttic.Orchestrator.Term.Wpf;

/// <summary>
/// Names the Win32 message a stall with no dispatcher operation waited behind (M.ORCH-T2932), the biggest bucket of typing
/// stalls: its WM_ id and the class of the window it went to. A message sent to this thread (by another thread or process, as a
/// UI Automation client's WM_GETOBJECT is) runs inside the sender's SendMessage and never reaches the message loop, so a
/// thread-local WH_CALLWNDPROC/WH_CALLWNDPROCRET pair tracks the one being processed, nesting included. A posted message is seen
/// by <see cref="ComponentDispatcher.ThreadPreprocessMessage"/> just before it is dispatched, and is the one in progress until
/// the next is taken.
/// </summary>
public sealed partial class UiStallProbe
{
    private const int MaxNesting = 32;
    // Written on the UI thread only; the hooks run there.
    private static readonly (nint Hwnd, int Msg)[] sentStack = new (nint, int)[MaxNesting];
    private static int sentDepth;
    // Read by the probe's timer: the innermost sent message, or 0, and the last posted message taken.
    private static nint sentHwnd, postedHwnd;
    private static volatile int sentMsg = -1, postedMsg = -1;
    private nint callHook, returnHook;

    private unsafe void WatchNativeMessages()
    {
        var thread = GetCurrentThreadId();
        callHook = SetWindowsHookExW(WhCallWndProc, (nint)(delegate* unmanaged<int, nint, nint, nint>)&OnCall, 0, thread);
        returnHook = SetWindowsHookExW(WhCallWndProcRet, (nint)(delegate* unmanaged<int, nint, nint, nint>)&OnReturn, 0, thread);
        ComponentDispatcher.ThreadPreprocessMessage += OnPosted;
    }

    private void UnwatchNativeMessages()
    {
        ComponentDispatcher.ThreadPreprocessMessage -= OnPosted;
        if (callHook != 0) UnhookWindowsHookEx(callHook);
        if (returnHook != 0) UnhookWindowsHookEx(returnHook);
        (callHook, returnHook) = (0, 0);
    }

    private static void OnPosted(ref MSG msg, ref bool handled)
    {
        Volatile.Write(ref postedHwnd, msg.hwnd);
        postedMsg = msg.message;
    }

    [UnmanagedCallersOnly]
    private static unsafe nint OnCall(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            var message = (CallWndProcStruct*)lParam;
            if (sentDepth < MaxNesting) sentStack[sentDepth] = (message->Hwnd, (int)message->Message);
            sentDepth++;
            PublishSent();
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    [UnmanagedCallersOnly]
    private static nint OnReturn(int code, nint wParam, nint lParam)
    {
        if (code >= 0 && sentDepth > 0)
        {
            sentDepth--;
            PublishSent();
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    private static void PublishSent()
    {
        var top = sentDepth == 0 ? (Hwnd: (nint)0, Msg: -1) : sentStack[Math.Min(sentDepth, MaxNesting) - 1];
        Volatile.Write(ref sentHwnd, top.Hwnd);
        sentMsg = top.Msg;
    }

    /// <summary>The native message the UI thread is in right now, for a stall's log line; read off the UI thread.</summary>
    private static string NativeMessage()
    {
        var (msg, hwnd, how) = sentMsg is var sent and >= 0 ? (sent, Volatile.Read(ref sentHwnd), "sent")
            : (postedMsg, Volatile.Read(ref postedHwnd), "posted");
        if (msg < 0) return "no dispatcher operation and no window message seen (the thread held: GC, paging)";
        return $"no dispatcher operation: {MessageName(msg)} {how} to a '{ClassOf(hwnd)}' window";
    }

    private static unsafe string MessageName(int msg)
    {
        if (Names.TryGetValue(msg, out var name)) return name;
        if (msg is >= 0x400 and < 0x8000) return $"WM_USER+0x{msg - 0x400:X}";
        if (msg is >= 0x8000 and < 0xC000) return $"WM_APP+0x{msg - 0x8000:X}";
        // RegisterWindowMessage names share the clipboard-format atom table.
        if (msg is >= 0xC000 and <= 0xFFFF)
        {
            var buffer = stackalloc char[128];
            var length = GetClipboardFormatNameW((uint)msg, buffer, 128);
            if (length > 0) return $"registered message '{new string(buffer, 0, length)}'";
        }
        return $"WM_0x{msg:X4}";
    }

    private static unsafe string ClassOf(nint hwnd)
    {
        if (hwnd == 0) return "thread (no window)";
        var buffer = stackalloc char[256];
        var length = GetClassNameW(hwnd, buffer, 256);
        return length > 0 ? new string(buffer, 0, length) : $"gone 0x{hwnd:X}";
    }

    private static readonly Dictionary<int, string> Names = new()
    {
        [0x0005] = "WM_SIZE", [0x0006] = "WM_ACTIVATE", [0x0007] = "WM_SETFOCUS", [0x0008] = "WM_KILLFOCUS", [0x000F] = "WM_PAINT",
        [0x0014] = "WM_ERASEBKGND", [0x001A] = "WM_SETTINGCHANGE", [0x001C] = "WM_ACTIVATEAPP", [0x0020] = "WM_SETCURSOR",
        [0x0024] = "WM_GETMINMAXINFO", [0x003D] = "WM_GETOBJECT", [0x0046] = "WM_WINDOWPOSCHANGING", [0x0047] = "WM_WINDOWPOSCHANGED",
        [0x004A] = "WM_COPYDATA", [0x007E] = "WM_DISPLAYCHANGE", [0x0081] = "WM_NCCREATE", [0x0083] = "WM_NCCALCSIZE",
        [0x0084] = "WM_NCHITTEST", [0x0085] = "WM_NCPAINT", [0x0086] = "WM_NCACTIVATE", [0x00A0] = "WM_NCMOUSEMOVE",
        [0x00FF] = "WM_INPUT", [0x0100] = "WM_KEYDOWN", [0x0101] = "WM_KEYUP", [0x0102] = "WM_CHAR", [0x0104] = "WM_SYSKEYDOWN",
        [0x0113] = "WM_TIMER", [0x0200] = "WM_MOUSEMOVE", [0x0201] = "WM_LBUTTONDOWN", [0x0202] = "WM_LBUTTONUP",
        [0x020A] = "WM_MOUSEWHEEL", [0x0210] = "WM_PARENTNOTIFY", [0x0215] = "WM_CAPTURECHANGED", [0x0231] = "WM_ENTERSIZEMOVE",
        [0x0232] = "WM_EXITSIZEMOVE", [0x0281] = "WM_IME_SETCONTEXT", [0x0282] = "WM_IME_NOTIFY", [0x02A3] = "WM_MOUSELEAVE",
        [0x02E0] = "WM_DPICHANGED", [0x031A] = "WM_THEMECHANGED", [0x031E] = "WM_DWMCOMPOSITIONCHANGED",
    };

    private const int WhCallWndProc = 4, WhCallWndProcRet = 12;

    [StructLayout(LayoutKind.Sequential)]
    private struct CallWndProcStruct
    {
        public nint LParam, WParam;
        public uint Message;
        public nint Hwnd;
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll")]
    private static partial nint SetWindowsHookExW(int idHook, nint proc, nint module, uint threadId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWindowsHookEx(nint hook);

    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static unsafe partial int GetClassNameW(nint hwnd, char* name, int maxCount);

    [LibraryImport("user32.dll")]
    private static unsafe partial int GetClipboardFormatNameW(uint format, char* name, int maxCount);
}
