using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using Microsoft.Terminal.Wpf;
using MindAttic.Components.Wpf.Controls;

namespace MindAttic.Orchestrator.WpfShell.Terminal;

/// <summary>
/// A terminal's copy, cut and paste (M.ORCH-T4477), as Electron's termRules.ts and TerminalPage.tsx: plain Ctrl+C copies and
/// Ctrl+X cuts a selection (reading the renderer's selection clears it), and with none both go to the CLI, Ctrl+C as its
/// interrupt; the held chord's repeats after a copy are dropped so they don't interrupt it. Ctrl+V and Shift+Insert paste the
/// clipboard's text with CR line breaks, bracketed when the CLI turned bracketed paste on (<see cref="TermStreamConnection.Modes"/>),
/// and a paste of several lines into a CLI that didn't asks first, since each line break would be an Enter.
/// </summary>
public static class TermClipboard
{
    private const string PasteStart = "\u001b[200~", PasteEnd = "\u001b[201~";

    /// <summary>
    /// What to send the CLI for pasted <paramref name="text"/>: CRLF and LF as CR, bracketed when the CLI turned bracketed paste
    /// on. Paste markers inside the text are dropped, so a pasted end marker can't end the bracket early and run the rest as keys.
    /// </summary>
    public static string PastePayload(string text, bool bracketed)
    {
        if (text.Length == 0) return "";
        var body = text.Replace(PasteStart, "", StringComparison.Ordinal).Replace(PasteEnd, "", StringComparison.Ordinal)
            .Replace("\r\n", "\r", StringComparison.Ordinal).Replace('\n', '\r');
        return bracketed ? PasteStart + body + PasteEnd : body;
    }

    /// <summary>The lines <paramref name="text"/> would be sent as.</summary>
    public static int PastedLineCount(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd('\n').Split('\n').Length;

    /// <summary>Whether a paste asks first: several lines while the CLI hasn't turned bracketed paste on.</summary>
    public static bool PasteNeedsConfirm(string text, bool bracketed) => !bracketed && PastedLineCount(text) > 1;

    /// <summary>Plain Ctrl+C copies and Ctrl+X cuts.</summary>
    public enum Chord
    {
        None,
        Copy,
        Cut,
    }

    public static Chord ChordOf(Key key, ModifierKeys modifiers) =>
        modifiers != ModifierKeys.Control ? Chord.None : key switch { Key.C => Chord.Copy, Key.X => Chord.Cut, _ => Chord.None };

    /// <summary>Ctrl+V or Shift+Insert.</summary>
    public static bool IsPasteChord(Key key, ModifierKeys modifiers) =>
        (key == Key.V && modifiers == ModifierKeys.Control) || (key == Key.Insert && modifiers == ModifierKeys.Shift);

    /// <summary>Has <paramref name="view"/> copy, cut and paste by these rules; <paramref name="renderer"/> holds its selection.</summary>
    public static void Attach(TerminalView view, TerminalControl renderer)
    {
        var swallowRepeats = false;
        view.PreviewKeyDown += (_, e) =>
        {
            if (e.Handled) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var modifiers = Keyboard.Modifiers;
            if (IsPasteChord(key, modifiers))
            {
                e.Handled = true;
                swallowRepeats = false;
                if (!e.IsRepeat) Paste(view);
                return;
            }
            if (ChordOf(key, modifiers) == Chord.None)
            {
                swallowRepeats = false;
                return;
            }
            if (e.IsRepeat && swallowRepeats)
            {
                e.Handled = true;
                return;
            }
            swallowRepeats = Take(view, renderer);
            e.Handled = swallowRepeats;
        };
    }

    /// <summary>Puts the selection on the clipboard (copy and cut alike: reading it clears it). False when there is none.</summary>
    private static bool Take(TerminalView view, TerminalControl renderer)
    {
        string? text;
        try { text = view.IsLive() ? renderer.GetSelectedText() : null; }
        catch (Exception) { return false; }
        if (string.IsNullOrEmpty(text)) return false;
        try { Clipboard.SetDataObject(text, copy: true); }
        catch (ExternalException ex) { Trace.TraceWarning("The clipboard was busy; nothing copied: {0}", ex.Message); }
        return true;
    }

    /// <summary>Sends the clipboard's text to <paramref name="view"/>'s CLI, asking first when its lines would each be an Enter.</summary>
    private static void Paste(TerminalView view)
    {
        string text;
        try { text = Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
        catch (ExternalException) { return; }
        if (text.Length == 0) return;
        var bracketed = view.Connection.Modes.BracketedPaste;
        if (PasteNeedsConfirm(text, bracketed))
        {
            var owner = Window.GetWindow(view) ?? Application.Current.MainWindow;
            var ok = MaMessageBox.Show(owner,
                $"This CLI hasn't turned on bracketed paste, so each of the {PastedLineCount(text)} lines is sent with its own Enter.",
                "Paste several lines?", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (ok != MessageBoxResult.OK) return;
        }
        view.Connection.WriteInput(PastePayload(text, bracketed));
        view.FocusTerminal();
    }
}
