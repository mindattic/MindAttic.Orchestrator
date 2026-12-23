using System.Text.RegularExpressions;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Sessions;

/// <summary>
/// Whether the prompt a CLI's screen shows is the one its state file says it asks (M.ORCH-T5573), as far as the screen text tells:
/// an AskUserQuestion's screen must show one of its questions, and a permission prompt's must not be another known tool's dialog.
/// A dialog is what lies between the last rule above its highlighted choice and that choice.
/// </summary>
internal static partial class ShownPrompt
{
    private static readonly string[] Files = ["Edit file", "Create file", "Overwrite file"];

    /// <summary>The first line of each tool's permission dialog; a tool not here can't be compared.</summary>
    private static readonly Dictionary<string, string[]> Dialogs = new(StringComparer.Ordinal)
    {
        ["Bash"] = ["Bash command"],
        ["PowerShell"] = ["PowerShell command"],
        ["Edit"] = Files,
        ["MultiEdit"] = Files,
        ["Write"] = Files,
        ["Read"] = ["Read file"],
        ["NotebookEdit"] = ["Edit notebook"],
        ["WebFetch"] = ["Fetch"],
    };

    /// <summary>Why <paramref name="screen"/> doesn't show <paramref name="read"/>'s question; null when it does, or can't be compared.</summary>
    public static string? Refusal(SessionTurn read, TermScreenText screen)
    {
        const string other = "its screen shows a question other than the one you were shown; answer it in its own window";
        var (rule, choice) = Dialog(screen);
        if (choice < 0) return "it shows no choice that Yes or No can answer";
        if (read.Questions is { } questions) return Submits(questions, screen, choice) || Shown(questions, screen, rule, choice) is not null ? null : other;
        if (rule < 0 || read.AskingText is not { } text || Permission().Match(text) is not { Success: true } m ||
            !Dialogs.TryGetValue(m.Groups[1].Value, out var expected)) return null;
        var title = screen.Lines.Skip(rule + 1).Take(choice - rule - 1).Select(l => l.Trim(' ', '│', '|')).FirstOrDefault(l => l.Length > 0);
        if (title is null) return null;
        bool Titled(string[] titles) => titles.Any(t => title.StartsWith(t, StringComparison.Ordinal));
        return !Titled(expected) && Dialogs.Values.Any(Titled) ? other : null;
    }

    /// <summary>Which part of <paramref name="read"/>'s prompt an answer on <paramref name="screen"/> goes to (M.ORCH-T5574): nothing
    /// for a prompt that asks once, else the question shown or the submit that follows them. Only after <see cref="Refusal"/> passed.</summary>
    public static string Part(SessionTurn read, TermScreenText screen)
    {
        if (read.Questions is not { Count: > 1 } questions) return "";
        var (rule, choice) = Dialog(screen);
        return Submits(questions, screen, choice) ? "#submit" : "#" + Shown(questions, screen, rule, choice);
    }

    /// <summary>Whether the screen is the review that sends several answers together, which lists their questions.</summary>
    private static bool Submits(IReadOnlyList<string> questions, TermScreenText screen, int choice) =>
        questions.Count > 1 && choice >= 0 && screen.Lines[choice].Contains("Submit answers", StringComparison.Ordinal);

    /// <summary>The lines of the rule above the dialog (-1: none) and of its highlighted choice (-1: none).</summary>
    private static (int Rule, int Choice) Dialog(TermScreenText screen)
    {
        var choice = CliAnswer.HighlightedLine(screen);
        for (var i = choice - 1; i >= 0; i--)
        {
            var line = screen.Lines[i].TrimStart();
            if (line.StartsWith("───", StringComparison.Ordinal) || line.StartsWith('╭')) return (i, choice);
        }
        return (-1, choice);
    }

    /// <summary>Which of <paramref name="questions"/> the dialog shows, the longest where several match; null for none. Compared without
    /// spaces, since the screen wraps them, and only up to where the context gate cut or masked one.</summary>
    private static int? Shown(IReadOnlyList<string> questions, TermScreenText screen, int rule, int choice)
    {
        var dialog = Compact(string.Concat(screen.Lines.Skip(rule + 1).Take(choice - rule)));
        int? found = null;
        var longest = 0;
        for (var i = 0; i < questions.Count; i++)
        {
            var cut = questions[i].IndexOf(SecretShapes.ActivityMask, StringComparison.Ordinal) is var mask and >= 0 ? questions[i][..mask] : questions[i].TrimEnd('…');
            var needle = Compact(cut);
            // What's left of a cut one must be long enough to tell it by.
            if (needle.Length <= longest || (cut.Length < questions[i].Length && needle.Length < 12) || !dialog.Contains(needle, StringComparison.Ordinal)) continue;
            (found, longest) = (i, needle.Length);
        }
        return found;
    }

    private static string Compact(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c) && c is not ('│' or '|')));

    [GeneratedRegex(@"permission to use (\S+?)\.?$")]
    private static partial Regex Permission();
}
