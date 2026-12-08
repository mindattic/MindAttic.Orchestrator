namespace MindAttic.Orchestrator.Sessions;

/// <summary>The keys the compose box hands straight to its CLI while the draft is empty (M.ORCH-T3463): Enter, Esc, the arrows,
/// Tab, Shift+Tab and Ctrl+C (never letters or digits, so a prompt can start with "yes" or "3"), as the win32-input-mode events
/// a terminal's renderer itself produces (ESC[Vk;Sc;Uc;Kd;Cs;Rc_, down then up), so a TUI's permission prompt or question takes
/// them as if typed in the terminal. Moved here from WPF's window (M.ORCH-T4188) so a page without a terminal stream sends the
/// same keys; the scan codes are the keyboard's own for these keys.</summary>
public static class ComposeKeys
{
    private const int Shift = 16, Ctrl = 8, Enhanced = 256;

    /// <summary>What to send the CLI for <paramref name="key"/> (a browser's or WPF's name for it: Enter or Return, Escape,
    /// ArrowUp or Up and the other arrows, Tab, c) with the modifiers held; null when the box keeps the key.</summary>
    public static string? Passthrough(string? key, bool shift, bool ctrl) => (key?.Trim().ToLowerInvariant(), shift, ctrl) switch
    {
        ("enter" or "return", false, false) => Key(13, 28, '\r', 0),
        ("escape" or "esc", false, false) => Key(27, 1, '\u001b', 0),
        ("arrowup" or "up", false, false) => Key(38, 72, '\0', Enhanced),
        ("arrowdown" or "down", false, false) => Key(40, 80, '\0', Enhanced),
        ("arrowleft" or "left", false, false) => Key(37, 75, '\0', Enhanced),
        ("arrowright" or "right", false, false) => Key(39, 77, '\0', Enhanced),
        ("tab", _, false) => Key(9, 15, '\t', shift ? Shift : 0),
        ("c", false, true) => Key(67, 46, '\u0003', Ctrl),
        _ => null,
    };

    private static string Key(int vk, int scanCode, char unicode, int state) =>
        $"\u001b[{vk};{scanCode};{(int)unicode};1;{state};1_\u001b[{vk};{scanCode};{(int)unicode};0;{state};1_";
}
