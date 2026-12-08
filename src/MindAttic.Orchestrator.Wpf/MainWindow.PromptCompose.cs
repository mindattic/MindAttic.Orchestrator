using System.Windows.Controls;
using System.Windows.Input;
using MindAttic.Orchestrator.Term.Wpf;

namespace MindAttic.Orchestrator.Wpf;

/// <summary>The compose box under the prompt queue (M.ORCH-T3335, PromptComposeText): Enter queues the draft, Shift+Enter (the
/// box's own AcceptsReturn) is a newline, Alt+V attaches the clipboard's images at the caret, and so does Ctrl+V when the clipboard
/// holds an image and no text (otherwise Ctrl+V pastes text as usual). The draft itself is the selected pane's <see cref="PromptComposeBox"/>.
/// With an empty draft the keys a CLI's prompt needs go straight into the selected CLI (M.ORCH-T3463, <see cref="ComposeKeys"/>),
/// so a permission prompt or a question is answerable from the box.</summary>
public partial class MainWindow
{
    private void PromptComposeText_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || box.DataContext is not PromptComposeBox compose) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        if (box.Text.Length == 0 && !compose.HasImages && ComposeKeys.Passthrough(key, modifiers) is { } sequence
            && Shown.Terminals.SelectedPane is { } pane)
        {
            if (pane.WriteInput(sequence)) e.Handled = true;
        }
        else if (key == Key.Enter && modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            compose.Text = box.Text;
            compose.Submit();
        }
        else if (key == Key.V && (modifiers == ModifierKeys.Alt || (modifiers == ModifierKeys.Control && ClipboardImages.HasImageOnly())))
        {
            e.Handled = true;
            AttachClipboardImages(box, compose);
        }
    }

    /// <summary>Reads the clipboard's images into <paramref name="compose"/> and puts their <c>[Image #k]</c> placeholders where the
    /// caret is (over any selection).</summary>
    private static void AttachClipboardImages(TextBox box, PromptComposeBox compose)
    {
        var maxBytes = PromptComposeBox.MaxBytes();
        var (images, problems) = ClipboardImages.Read(maxBytes);
        var tags = compose.Attach(images, problems, maxBytes);
        if (tags.Length == 0) return;
        var at = box.SelectionStart;
        var before = at > 0 && !char.IsWhiteSpace(box.Text[at - 1]) ? " " : "";
        var insert = before + tags + " ";
        box.SelectedText = insert;
        box.SelectionLength = 0;
        box.CaretIndex = at + insert.Length;
    }
}

/// <summary>The compose box's passthrough keys (M.ORCH-T3463) for WPF's key names: the rule and the win32-input-mode sequences
/// are Core's <see cref="MindAttic.Orchestrator.Sessions.ComposeKeys"/> (M.ORCH-T4188).</summary>
internal static class ComposeKeys
{
    /// <summary>What to send the CLI for <paramref name="key"/> with <paramref name="modifiers"/>; null when the box keeps the key.</summary>
    public static string? Passthrough(Key key, ModifierKeys modifiers) =>
        modifiers is ModifierKeys.None or ModifierKeys.Shift or ModifierKeys.Control
            ? MindAttic.Orchestrator.Sessions.ComposeKeys.Passthrough(key.ToString(), modifiers == ModifierKeys.Shift, modifiers == ModifierKeys.Control)
            : null;
}
