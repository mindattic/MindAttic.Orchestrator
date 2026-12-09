using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MindAttic.Components.Wpf.Controls;

namespace MindAttic.Orchestrator.WpfShell.Terminal;

/// <summary>Where the keyboard is, as Electron's focus.ts FocusedKind.</summary>
public enum FocusedKind
{
    None,
    Terminal,
    Text,
    Popup,
    Other,
}

/// <summary>
/// When the shown CLI's terminal takes the keyboard back (M.ORCH-T4476), as Electron's focus.ts and TerminalPage: after a tab
/// pick, an attach, a dialog's close and the window's activation, and whenever focus went nowhere (a toast's or a dialog's
/// button that had it went away). It stays put while the window isn't active, a dialog is open, the terminal isn't on screen,
/// or focus is somewhere the person chose: a text box, an open menu or popup. Also, the mouse wheel scrolls the terminal under
/// the cursor without a click first.
/// </summary>
public static class TermFocus
{
    private const int WmMouseWheel = 0x020A;

    /// <summary>focus.ts's shouldPinFocus: with <paramref name="onlyIfLost"/> it only takes back focus that went nowhere.</summary>
    public static bool ShouldPin(bool windowFocused, bool dialogOpen, bool terminalVisible, FocusedKind focused, bool onlyIfLost) =>
        windowFocused && !dialogOpen && terminalVisible
        && focused switch
        {
            FocusedKind.None => true,
            FocusedKind.Other => !onlyIfLost,
            _ => false,
        };

    /// <summary>Gives <paramref name="view"/>'s terminal the keyboard when <see cref="ShouldPin"/> says so. UI thread.</summary>
    public static void Pin(TerminalView? view, bool onlyIfLost = false)
    {
        if (view is null || Window.GetWindow(view) is not { } window) return;
        var visible = view.IsVisible && view.ActualHeight > 0;
        if (ShouldPin(window.IsActive, DialogOpen(window), visible, KindOf(view), onlyIfLost)) view.FocusTerminal();
    }

    /// <summary><see cref="Pin"/> once the layout has settled.</summary>
    public static void PinSoon(TerminalView? view, bool onlyIfLost = false) =>
        view?.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => Pin(view, onlyIfLost));

    /// <summary>
    /// Pins <paramref name="shown"/>'s terminal when <paramref name="window"/> comes forward or one of its in-window dialogs
    /// closes, and takes back focus that went nowhere. Ends with the window.
    /// </summary>
    public static void Follow(Window window, Func<TerminalView?> shown)
    {
        var pending = false;
        void Lost(object? sender, EventArgs e)
        {
            if (pending) return;
            pending = true;
            window.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                pending = false;
                Pin(shown(), onlyIfLost: true);
            });
        }
        void Activated(object? sender, EventArgs e) => PinSoon(shown());
        void ModalClosed(object sender, RoutedEventArgs e) => PinSoon(shown());
        window.Activated += Activated;
        window.AddHandler(MaModal.ClosedEvent, (RoutedEventHandler)ModalClosed, handledEventsToo: true);
        FocusLost += Lost;
        window.Closed += (_, _) =>
        {
            window.Activated -= Activated;
            window.RemoveHandler(MaModal.ClosedEvent, (RoutedEventHandler)ModalClosed);
            FocusLost -= Lost;
        };
    }

    /// <summary>Has the wheel over <paramref name="view"/>'s renderer scroll it while its window doesn't have the keyboard.</summary>
    public static void ScrollUnderCursor(TerminalView view)
    {
        HwndSource? source = null;
        view.Loaded += (_, _) =>
        {
            source?.RemoveHook(Hook);
            source = PresentationSource.FromVisual(view) as HwndSource;
            source?.AddHook(Hook);
        };
        view.Unloaded += (_, _) =>
        {
            source?.RemoveHook(Hook);
            source = null;
        };

        // The wheel goes to the window with the keyboard; one over the renderer's own window is handed to it.
        IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WmMouseWheel || !view.IsVisible) return IntPtr.Zero;
            var point = new NativePoint { X = unchecked((short)(long)lParam), Y = unchecked((short)((long)lParam >> 16)) };
            var under = WindowFromPoint(point);
            if (under == IntPtr.Zero) return IntPtr.Zero;
            foreach (var host in view.RendererHosts())
            {
                var target = host.Handle;
                if (target == IntPtr.Zero || (target != under && !IsChild(target, under))) continue;
                SendMessage(target, WmMouseWheel, wParam, lParam);
                handled = true;
                break;
            }
            return IntPtr.Zero;
        }
    }

    /// <summary>What has the keyboard now, against <paramref name="view"/>'s terminal.</summary>
    public static FocusedKind KindOf(TerminalView view)
    {
        if (HasWin32Focus(view)) return FocusedKind.Terminal;
        if (Keyboard.FocusedElement is not DependencyObject focused || focused is Window) return FocusedKind.None;
        if (focused is UIElement { IsVisible: false }) return FocusedKind.None;
        if (TermKeys.IsWithin(focused, view)) return FocusedKind.Terminal;
        // A menu's, context menu's or popup's content is the root of its own popup window.
        if (focused is MenuItem or ContextMenu
            || (focused is Visual visual && PresentationSource.FromVisual(visual)?.RootVisual is { } root and not Window)) return FocusedKind.Popup;
        if (focused is TextBoxBase or PasswordBox or ComboBox { IsEditable: true }) return FocusedKind.Text;
        return FocusedKind.Other;
    }

    /// <summary>Whether a dialog is open over <paramref name="window"/>: a window it owns, or an in-window MaModal.</summary>
    public static bool DialogOpen(Window window) =>
        window.OwnedWindows.Cast<Window>().Any(owned => owned.IsVisible) || OpenModal(window);

    private static bool OpenModal(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is UIElement { Visibility: not Visibility.Visible }) continue;
            if (child is MaModal { IsOpen: true }) return true;
            if (OpenModal(child)) return true;
        }
        return false;
    }

    private static bool HasWin32Focus(TerminalView view)
    {
        var focus = GetFocus();
        if (focus == IntPtr.Zero) return false;
        foreach (var host in view.RendererHosts())
            if (host.Handle is var handle && handle != IntPtr.Zero && (handle == focus || IsChild(handle, focus))) return true;
        return false;
    }

    /// <summary>Raised whenever any element loses the keyboard, a removed one too.</summary>
    private static event EventHandler? FocusLost;

    static TermFocus() =>
        EventManager.RegisterClassHandler(typeof(UIElement), Keyboard.LostKeyboardFocusEvent,
            new KeyboardFocusChangedEventHandler((sender, _) => FocusLost?.Invoke(sender, EventArgs.Empty)), handledEventsToo: true);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetFocus();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(IntPtr parent, IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativePoint point);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
}
