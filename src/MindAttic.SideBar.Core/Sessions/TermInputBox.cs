using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Sessions;

/// <summary>
/// Claude Code's input box as a session's screen text shows it (M.ORCH-T5551): <c>❯</c> and what's in it, between two rules. A
/// permission prompt, a question, a folder-trust or sign-in screen has no such box. <paramref name="Text"/> includes the box's grey
/// hint (<c>Try "..."</c>), which the text alone can't tell from typing; <paramref name="Working"/>: the screen says a turn runs.
/// </summary>
public sealed record TermInputBox(string Text, bool Working)
{
    /// <summary>The box nearest the bottom of <paramref name="screen"/>; null when it shows none.</summary>
    public static TermInputBox? Read(TermScreenText screen)
    {
        var lines = screen.Lines;
        for (var i = lines.Count - 2; i > 0; i--)
        {
            if (!lines[i].StartsWith('❯') && !lines[i].StartsWith('>')) continue;
            if (!IsRule(lines[i - 1])) continue;
            var end = i + 1;
            while (end < lines.Count && !IsRule(lines[end])) end++;
            if (end == lines.Count) continue;
            var text = string.Join('\n', lines.Skip(i).Take(end - i))[1..].Trim();
            return new(text, text.StartsWith("Press up to edit queued", StringComparison.Ordinal) || lines.Any(l => l.Contains("esc to interrupt", StringComparison.OrdinalIgnoreCase)));
        }
        return null;
    }

    private static bool IsRule(string line) => line.StartsWith("───", StringComparison.Ordinal);
}
