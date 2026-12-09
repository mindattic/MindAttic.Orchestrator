using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace MindAttic.Orchestrator.WpfShell.Terminal;

/// <summary>
/// Which keys a focused terminal gives the CLI and which stay the window's (M.ORCH-T4476), as Electron's termRules.ts
/// isKeptChord. WPF routes a key bound for the renderer's window through the visual tree first, where the page's scrolling and
/// keyboard navigation take the arrows, Home, End, the Page keys and Tab, and the window's bindings Esc; those are sent to the
/// CLI here, encoded as the renderer encodes every other key (win32-input-mode). The kept chords never reach the CLI: the
/// window's bindings run them, and one nothing binds is dropped.
/// </summary>
public static class TermKeys
{
    /// <summary>
    /// The dashboard's chords even while a terminal has the keyboard: Ctrl+Tab and Ctrl+Shift+Tab (logins), Ctrl+Left and
    /// Ctrl+Right (CLI tabs), Ctrl+J (the next CLI waiting on you), Ctrl+1, 2 and 3 (the areas), F5 (refresh), F2 (rename the
    /// CLI's tab), Ctrl+Shift+B (pause or resume its broadcast) and Ctrl+=, Ctrl+- and Ctrl+0 (the window's zoom). Every other
    /// key belongs to the CLI.
    /// </summary>
    public static bool IsKeptChord(Key key, ModifierKeys modifiers) =>
        (key is Key.F5 or Key.F2 && modifiers == ModifierKeys.None)
        || (key == Key.B && modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        || (key == Key.Tab && modifiers is ModifierKeys.Control or (ModifierKeys.Control | ModifierKeys.Shift))
        || (modifiers == ModifierKeys.Control && key is Key.Left or Key.Right or Key.J or Key.D1 or Key.D2 or Key.D3
            or Key.NumPad1 or Key.NumPad2 or Key.NumPad3 or Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract or Key.D0 or Key.NumPad0);

    /// <summary>The keys WPF acts on (scroll, move focus, close) before the renderer sees them; the CLI gets them instead.</summary>
    public static bool IsForwarded(Key key, ModifierKeys modifiers) =>
        (modifiers & ModifierKeys.Windows) == 0 && !IsKeptChord(key, modifiers)
        && key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Tab or Key.Escape;

    /// <summary>
    /// <paramref name="key"/> as the win32-input-mode events the renderer produces for it (ESC[Vk;Sc;Uc;Kd;Cs;Rc_), down then
    /// up, carrying Tab's and Esc's character, with SHIFT_PRESSED (16), LEFT_CTRL_PRESSED (8) and LEFT_ALT_PRESSED (2) when held
    /// and ENHANCED_KEY (256) for the grey keys.
    /// </summary>
    public static string Encode(Key key, ModifierKeys modifiers)
    {
        var vk = KeyInterop.VirtualKeyFromKey(key);
        var scanCode = MapVirtualKey((uint)vk, 0);
        var unicode = key switch { Key.Tab => 9, Key.Escape => 27, _ => 0 };
        var state = ((modifiers & ModifierKeys.Shift) != 0 ? 16 : 0) | ((modifiers & ModifierKeys.Control) != 0 ? 8 : 0)
            | ((modifiers & ModifierKeys.Alt) != 0 ? 2 : 0) | (key is Key.Tab or Key.Escape ? 0 : 256);
        return $"\u001b[{vk};{scanCode};{unicode};1;{state};1_\u001b[{vk};{scanCode};{unicode};0;{state};1_";
    }

    /// <summary>
    /// Has <paramref name="view"/>'s keys follow these rules: a forwarded key goes to its CLI before WPF acts on it, and a kept
    /// chord is the window's, even when no binding of the window takes it.
    /// </summary>
    public static void Attach(TerminalView view)
    {
        view.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (e.Handled || !IsForwarded(key, Keyboard.Modifiers)) return;
            view.Connection.WriteInput(Encode(key, Keyboard.Modifiers));
            e.Handled = true;
        };
        Window? window = null;
        view.Loaded += (_, _) =>
        {
            window?.RemoveHandler(UIElement.KeyDownEvent, KeepChord);
            window = Window.GetWindow(view);
            window?.AddHandler(UIElement.KeyDownEvent, KeepChord, handledEventsToo: true);
        };
        view.Unloaded += (_, _) =>
        {
            window?.RemoveHandler(UIElement.KeyDownEvent, KeepChord);
            window = null;
        };

        // After the window's own bindings had their turn: a kept chord from this terminal is never the CLI's.
        void KeepChord(object sender, KeyEventArgs e)
        {
            if (e.Handled || e.OriginalSource is not DependencyObject source || !IsWithin(source, view)) return;
            if (IsKeptChord(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers)) e.Handled = true;
        }
    }

    internal static bool IsWithin(DependencyObject element, DependencyObject ancestor)
    {
        for (var at = element; at is not null; at = (at is Visual ? VisualTreeHelper.GetParent(at) : null) ?? LogicalTreeHelper.GetParent(at))
            if (ReferenceEquals(at, ancestor)) return true;
        return false;
    }

    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
    private static extern uint MapVirtualKey(uint code, uint mapType);
}
