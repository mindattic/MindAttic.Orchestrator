using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Term.Wpf.Screen;

/// <summary>
/// Makes a <see cref="TerminalTextView"/> a keyboard target (M.ORCH-T3460, part of M.ORCH-T3454): a click focuses it; typed text
/// goes as text; Enter, Backspace, Tab, Shift+Tab, Esc, the arrows, Home/End, PgUp/PgDn, Insert/Delete, F1-F12 and Ctrl and
/// Alt chords go as the win32-input-mode events the native renderer sent (<see cref="RelayInput.TypedKey"/>); Ctrl+V and
/// Shift+Insert paste through <see cref="RelayInput.PastePayload"/>, bracketed when the CLI asked; focus in and out are reported
/// when the CLI turned <see cref="TermModes.FocusEvents"/> on; and the screen's query replies (cursor position, device
/// attributes) go back as input, as the native renderer's did. Everything goes to the injected send, so the view stays
/// connection-agnostic.
/// </summary>
public sealed class TerminalKeyInput : IDisposable
{
    private readonly UIElement view;
    private readonly TermScreen? screen;
    private readonly Action<string> send;
    private readonly Action<string> reply;
    private readonly Func<TermModes> modes;

    /// <param name="reply">Where the screen's query replies go (M.ORCH-T3476); <paramref name="send"/> when null.</param>
    public TerminalKeyInput(UIElement view, TermScreen? screen, Action<string> send, Func<TermModes> modes, Action<string>? reply = null)
    {
        this.view = view;
        this.screen = screen;
        this.send = send;
        this.reply = reply ?? send;
        this.modes = modes;
        view.Focusable = true;
        KeyboardNavigation.SetTabNavigation(view, KeyboardNavigationMode.None);
        KeyboardNavigation.SetDirectionalNavigation(view, KeyboardNavigationMode.None);
        view.PreviewKeyDown += OnPreviewKeyDown;
        view.TextInput += OnTextInput;
        view.MouseDown += OnMouseDown;
        view.GotKeyboardFocus += OnGotKeyboardFocus;
        view.LostKeyboardFocus += OnLostKeyboardFocus;
        if (screen is not null) screen.Reply += OnReply;
    }

    public void Dispose()
    {
        view.PreviewKeyDown -= OnPreviewKeyDown;
        view.TextInput -= OnTextInput;
        view.MouseDown -= OnMouseDown;
        view.GotKeyboardFocus -= OnGotKeyboardFocus;
        view.LostKeyboardFocus -= OnLostKeyboardFocus;
        if (screen is not null) screen.Reply -= OnReply;
    }

    /// <summary>What to send for <paramref name="key"/> with <paramref name="modifiers"/>, or null when the key is left to
    /// <see cref="UIElement.TextInput"/> (plain and AltGr characters) or isn't the CLI's (a lone modifier).</summary>
    public static string? Encode(Key key, ModifierKeys modifiers)
    {
        var ctrl = (modifiers & ModifierKeys.Control) != 0;
        var alt = (modifiers & ModifierKeys.Alt) != 0;
        var shift = (modifiers & ModifierKeys.Shift) != 0;
        switch (key)
        {
            case Key.Enter: return RelayInput.TypedKey(key, '\r', modifiers);
            case Key.Escape: return RelayInput.TypedKey(key, '\u001b', modifiers);
            case Key.Tab: return RelayInput.TypedKey(key, '\t', modifiers);
            case Key.Back: return RelayInput.TypedKey(key, ctrl ? '\u007f' : '\b', modifiers);
            case Key.Space when ctrl && !alt: return RelayInput.TypedKey(key, '\0', modifiers);
            case Key.Space when alt && !ctrl: return RelayInput.TypedKey(key, ' ', modifiers);
            case Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown
                or Key.Insert or Key.Delete:
                return RelayInput.TypedKey(key, '\0', modifiers);
            case >= Key.F1 and <= Key.F24: return RelayInput.TypedKey(key, '\0', modifiers);
            case Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
                or Key.LWin or Key.RWin or Key.System or Key.None:
                return null;
        }
        // Ctrl+Alt is AltGr: its character arrives as text.
        if (ctrl && alt) return null;
        if (key is >= Key.A and <= Key.Z)
        {
            var letter = (char)('a' + (key - Key.A));
            if (ctrl) return RelayInput.TypedKey(key, (char)(letter - 'a' + 1), modifiers);
            if (alt) return RelayInput.TypedKey(key, shift ? char.ToUpperInvariant(letter) : letter, modifiers);
            return null;
        }
        if (key is >= Key.D0 and <= Key.D9 && alt && !shift) return RelayInput.TypedKey(key, (char)('0' + (key - Key.D0)), modifiers);
        return ctrl || alt ? RelayInput.TypedKey(key, '\0', modifiers) : null;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        if (RelayInput.IsPasteChord(key, modifiers))
        {
            Paste();
            e.Handled = true;
            return;
        }
        // The window's kept chords (M.ORCH-T846) stay unhandled so its KeyBindings fire (M.ORCH-T3474).
        if (RelayInput.IsKeptChord(key, modifiers)) return;
        // Alt+F4 closes the dashboard and Alt+Space opens its system menu, as in any window (M.ORCH-T3475).
        if (modifiers == ModifierKeys.Alt && key is Key.F4 or Key.Space) return;
        if (Encode(key, modifiers) is not { } data) return;
        send(data);
        e.Handled = true;
    }

    private void OnTextInput(object sender, TextCompositionEventArgs e)
    {
        var text = e.Text;
        if (string.IsNullOrEmpty(text) || text.All(char.IsControl)) return;
        send(text);
        e.Handled = true;
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!view.IsKeyboardFocusWithin) view.Focus();
    }

    private void OnGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if ((modes() & TermModes.FocusEvents) != 0) send("\u001b[I");
    }

    private void OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if ((modes() & TermModes.FocusEvents) != 0) send("\u001b[O");
    }

    private void Paste()
    {
        string text;
        try
        {
            if (!Clipboard.ContainsText()) return;
            text = Clipboard.GetText();
        }
        catch (ExternalException)
        {
            // Another app holds the clipboard open; the paste is skipped, as a failed Ctrl+V would be.
            return;
        }
        if (text.Length > 0) send(RelayInput.PastePayload(text, (modes() & TermModes.BracketedPaste) != 0));
    }

    // Raised on the feeding (reader) thread; the send is thread-safe.
    private void OnReply(byte[] data) => reply(Encoding.UTF8.GetString(data));
}
