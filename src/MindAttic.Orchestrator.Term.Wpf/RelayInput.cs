using System.Runtime.InteropServices;
using System.Windows.Input;
using Microsoft.Terminal.Wpf;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Term.Wpf;

/// <summary>
/// What a viewer of a hosted CLI sends for the keys WPF would otherwise take, and for a paste (M.ORCH-T926, shared with the
/// standalone TermViewer, M.ORCH-T960). WPF's keyboard navigation swallows the arrow, Home, End and Page keys before the renderer
/// sees them, so they go through the connection as the win32-input-mode events the renderer itself produces (Phase 0 lesson 3).
/// A paste goes as typed input: newlines as CR, bracketed when the host says the CLI turned that mode on.
/// </summary>
public static partial class RelayInput
{
    /// <summary>Keys WPF would otherwise act on (scroll, move focus) before the CLI sees them.</summary>
    public static bool IsForwarded(Key key, ModifierKeys modifiers) =>
        (modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) == 0
        && key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown;

    /// <summary>A navigation key as the win32-input-mode events the renderer itself produces (ESC[Vk;Sc;Uc;Kd;Cs;Rc_), down then
    /// up, with ENHANCED_KEY (256: the arrows, Home, End and Page keys are the grey ones) and SHIFT_PRESSED (16) when held.</summary>
    public static string Win32Key(int vk, uint scanCode, bool shift)
    {
        var state = 256 | (shift ? 16 : 0);
        return $"\u001b[{vk};{scanCode};0;1;{state};1_\u001b[{vk};{scanCode};0;0;{state};1_";
    }

    /// <summary><paramref name="key"/> as <see cref="Win32Key"/> encodes it.</summary>
    public static string NavigationKey(Key key, bool shift)
    {
        var vk = KeyInterop.VirtualKeyFromKey(key);
        return Win32Key(vk, MapVirtualKey((uint)vk, 0), shift);
    }

    /// <summary><paramref name="key"/> as the win32-input-mode events the renderer produces for a typed key, down then up, carrying
    /// <paramref name="unicode"/> (0 for none), with SHIFT_PRESSED (16), LEFT_CTRL_PRESSED (8) and LEFT_ALT_PRESSED (2) when
    /// held and ENHANCED_KEY (256) for the grey keys: Enter, Esc, Tab, Ctrl+C or a character (M.ORCH-T3463), and any key or
    /// chord the headless text view takes (M.ORCH-T3460).</summary>
    public static string TypedKey(Key key, char unicode, ModifierKeys modifiers)
    {
        var vk = KeyInterop.VirtualKeyFromKey(key);
        var scanCode = MapVirtualKey((uint)vk, 0);
        var state = ((modifiers & ModifierKeys.Shift) != 0 ? 16 : 0) | ((modifiers & ModifierKeys.Control) != 0 ? 8 : 0)
            | ((modifiers & ModifierKeys.Alt) != 0 ? 2 : 0) | (IsEnhanced(key) ? 256 : 0);
        return $"\u001b[{vk};{scanCode};{(int)unicode};1;{state};1_\u001b[{vk};{scanCode};{(int)unicode};0;{state};1_";
    }

    /// <summary>Whether <paramref name="key"/> is one of the grey keys win32-input-mode marks ENHANCED_KEY.</summary>
    private static bool IsEnhanced(Key key) =>
        key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown
            or Key.Insert or Key.Delete or Key.Divide;

    /// <summary>Whether <paramref name="key"/> with <paramref name="modifiers"/> is a paste: Ctrl+V or Shift+Insert.</summary>
    public static bool IsPasteChord(Key key, ModifierKeys modifiers) =>
        (key == Key.V && modifiers == ModifierKeys.Control) || (key == Key.Insert && modifiers == ModifierKeys.Shift);

    /// <summary>Whether <paramref name="key"/> with <paramref name="modifiers"/> is Ctrl+J: show the next CLI waiting on you
    /// (M.ORCH-T3500).</summary>
    public static bool IsJumpChord(Key key, ModifierKeys modifiers) => key == Key.J && modifiers == ModifierKeys.Control;

    /// <summary>The chords the dashboard keeps even while a terminal holds focus (M.ORCH-T846): Ctrl+Tab and Ctrl+Shift+Tab
    /// (login tabs), Ctrl+Left/Right (CLI tabs), Ctrl+J (the next CLI waiting on you, M.ORCH-T3500), Ctrl+V and Shift+Insert
    /// (paste) and F5 (refresh). Shared by the window's binding gate and the headless view's key input (M.ORCH-T3474).</summary>
    public static bool IsKeptChord(Key key, ModifierKeys modifiers) =>
        (key == Key.F5 && modifiers == ModifierKeys.None)
        || (key == Key.Tab && modifiers is ModifierKeys.Control or (ModifierKeys.Control | ModifierKeys.Shift))
        || (key is Key.Left or Key.Right && modifiers == ModifierKeys.Control)
        || IsJumpChord(key, modifiers)
        || IsPasteChord(key, modifiers);

    /// <summary>What to send the CLI for pasted <paramref name="text"/>: CRLF and LF as CR, bracketed when asked. The logic
    /// itself now lives in the dependency-free <see cref="TermProtocol.PastePayload"/> (M.ORCH-T2262), so a non-WPF viewer can
    /// share it too; kept here under its old name for <c>TerminalPaste.Payload</c> and <c>RemoteViewerWindow.Paste</c>, which
    /// already call it.</summary>
    public static string PastePayload(string text, bool bracketed) => TermProtocol.PastePayload(text, bracketed);

    /// <summary>Whether typed <paramref name="data"/> is a plain Enter (M.ORCH-T1413): a bare CR, or a win32-input-mode Enter
    /// key-down (Vk 13, Kd 1) with no Shift, Ctrl or Alt held. Never a paste, whose CRs are line breaks, not a submit.</summary>
    public static bool IsSubmit(string data)
    {
        if (data == "\r") return true;
        if (data.StartsWith("\u001b[200~", StringComparison.Ordinal)) return false;
        foreach (System.Text.RegularExpressions.Match m in Win32Record().Matches(data))
            if (m.Groups[1].Value == "13" && m.Groups[2].Value == "1" && (int.Parse(m.Groups[3].Value) & (16 | 8 | 4 | 2 | 1)) == 0)
                return true;
        return false;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\u001b\[(\d+);\d+;\d+;(\d+);(\d+);\d+_")]
    private static partial System.Text.RegularExpressions.Regex Win32Record();

    // user32 exports only MapVirtualKeyA/W, and LibraryImport never adds the suffix (M.ORCH-T1315).
    [LibraryImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
    internal static partial uint MapVirtualKey(uint code, uint mapType);
}

/// <summary>The renderer's colour schemes.</summary>
public static class TerminalThemes
{
    /// <summary>Windows Terminal's default Campbell scheme, as the renderer's COLORREFs (0x00BBGGRR).</summary>
    public static readonly TerminalTheme Campbell = new()
    {
        DefaultBackground = Ref(0x0C0C0C),
        DefaultForeground = Ref(0xCCCCCC),
        DefaultSelectionBackground = Ref(0xFFFFFF),
        CursorStyle = CursorStyle.BlinkingBar,
        ColorTable =
        [
            Ref(0x0C0C0C), Ref(0xC50F1F), Ref(0x13A10E), Ref(0xC19C00), Ref(0x0037DA), Ref(0x881798), Ref(0x3A96DD), Ref(0xCCCCCC),
            Ref(0x767676), Ref(0xE74856), Ref(0x16C60C), Ref(0xF9F1A5), Ref(0x3B78FF), Ref(0xB4009E), Ref(0x61D6D6), Ref(0xF2F2F2),
        ],
    };

    /// <summary>An 0xRRGGBB colour as a Win32 COLORREF (0x00BBGGRR).</summary>
    public static uint Ref(int rgb) => (uint)(((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF));
}
