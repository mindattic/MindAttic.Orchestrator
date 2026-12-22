using System.Text;

namespace MindAttic.SideBar.CliHost;

/// <summary>
/// Whether a person's keys have left text in the CLI's input line (M.ORCH-T5550), read from the Input frames alone: text, a paste
/// or a recalled prompt is unsent until Enter, two Escapes in a row, Ctrl+C, a Ctrl+U on one line, or a Backspace for every character.
/// One Escape leaves the text where it is, and so do two further apart than <see cref="EscapePair"/> or with another key between
/// them (M.ORCH-T5566). Keys come as plain bytes, win32-input-mode (<c>ESC[Vk;Sc;Uc;Kd;Cs;Rc_</c>) or the kitty protocol
/// (<c>ESC[code;mods u</c>). When in doubt it says unsent.
/// </summary>
internal sealed class TypedDraft
{
    private const int Enter = 13, Escape = 27, Backspace = 8, Delete = 127;

    /// <summary>What a control key does to the line, beyond the ones handled by name: Ctrl+G (the editor), Tab, Ctrl+J, Ctrl+N and
    /// Ctrl+P (history), Ctrl+R (search), Ctrl+V, Ctrl+Y (yank) and Ctrl+_ (undo) can put text in it; the rest only move or cut.</summary>
    private const string AddingControls = "\u0007\t\n\u000e\u0010\u0012\u0016\u0019\u001f";

    /// <summary>How soon the second Escape must follow the first to count as Claude Code's double press. Shorter than its own wait is
    /// believed to be (about 800 ms), since a slower pair may be two single presses to it, which clear nothing.</summary>
    internal static readonly TimeSpan EscapePair = TimeSpan.FromMilliseconds(500);

    private int length;
    // Whether length is what's really there, with the cursor at its end: only then does a Backspace or Ctrl+U count as clearing.
    private bool exact = true;
    private bool backslash, pasting;
    // When the key just before was an Escape, and the time of the frame being read.
    private DateTime? escaped;
    private DateTime at;
    // Two Escapes on a line with nothing typed open Claude's list of earlier prompts: Enter there puts one back in the line.
    private bool rewinding;

    /// <summary>Whether something typed is still in the line.</summary>
    public bool Unsent => length > 0;

    /// <summary>The line is empty: sent or cleared.</summary>
    public void Clear() => (length, exact, backslash, escaped, rewinding) = (0, true, false, null, false);

    /// <summary>One Input frame's bytes, its automatic replies already stripped. True when a key or paste was in it (mouse reports
    /// and key releases aren't typing). <paramref name="now"/> is when it arrived.</summary>
    public bool Feed(ReadOnlySpan<byte> input, DateTime now)
    {
        at = now;
        var text = Encoding.UTF8.GetString(input);
        var keyed = false;
        for (var i = 0; i < text.Length;)
        {
            if (pasting)
            {
                var end = text.IndexOf("\u001b[201~", i, StringComparison.Ordinal);
                if ((end < 0 ? text.Length : end) > i) { (escaped, rewinding) = (null, false); Add(exactly: false); }
                keyed = true;
                if (end < 0) break;
                pasting = false;
                i = end + 6;
                continue;
            }
            if (text[i] != Escape) { Key(text[i], alt: false, plain: true); keyed = true; i++; continue; }
            if (i + 1 >= text.Length || text[i + 1] == Escape) { Escaped(); keyed = true; i++; continue; }
            if (text[i + 1] == '[' && i + 2 < text.Length) { keyed |= Csi(text, ref i); continue; }
            if (text[i + 1] == 'O' && i + 2 < text.Length) { Move(text[i + 2]); keyed = true; i += 3; continue; }
            Key(text[i + 1], alt: true, plain: false);
            keyed = true;
            i += 2;
        }
        return keyed;
    }

    /// <summary>One <c>ESC[</c> sequence starting at <paramref name="i"/>, which moves past it; true when it was a key or a paste.</summary>
    private bool Csi(string text, ref int i)
    {
        var from = i + 2;
        var end = from;
        while (end < text.Length && text[end] is >= ' ' and <= '?') end++;
        if (end >= text.Length) { i = end; Add(exactly: false); return true; }
        var parameters = text[from..end];
        var final = text[end];
        i = end + 1;
        if (final == 'M' && parameters.Length == 0) { i = Math.Min(text.Length, i + 3); return false; }
        if (final is 'M' or 'm') return false;
        var numbers = parameters.Split(';').Select(p => int.TryParse(p.Split(':')[0], out var n) ? n : 0).ToArray();
        int At(int n) => n < numbers.Length ? numbers[n] : 0;
        switch (final)
        {
            case '~' when parameters == "200": pasting = true; return true;
            case '_':
                if (At(3) == 0) return false;
                bool alt = (At(4) & 0x3) != 0, ctrl = (At(4) & 0xc) != 0, shift = (At(4) & 0x10) != 0;
                if (At(2) == 0) { if (At(0) is < 16 or > 18 and not (20 or 91 or 92 or 144 or 145)) Move(At(0) switch { 38 => 'A', 40 => 'B', _ => 'C' }); }
                // AltGr is Ctrl+Alt with the character it types.
                else Key((char)At(2), alt: alt && !ctrl, plain: !shift && !ctrl && !alt);
                return true;
            case 'u':
                var mods = Math.Max(0, At(1) - 1);
                var code = At(0);
                if ((mods & 4) != 0 && code is >= 'a' and <= 'z') code &= 0x1f;
                Key(code < char.MaxValue ? (char)code : 'x', alt: (mods & 2) != 0, plain: (mods & 7) == 0);
                return true;
            default:
                Move(final);
                return true;
        }
    }

    /// <summary>One key that sends <paramref name="c"/>; <paramref name="plain"/> with no modifier held (Enter with one, or after a
    /// backslash, is a new line in the text rather than a submit).</summary>
    private void Key(char c, bool alt, bool plain)
    {
        var continued = backslash;
        backslash = false;
        if (c == Escape) { Escaped(); return; }
        escaped = null;
        switch ((int)c)
        {
            case Enter when plain && !continued && !rewinding: Clear(); break;
            case Enter: Add(exactly: false); break;
            case 3: Clear(); break;
            case 0x15 when exact: Clear(); break;
            case Backspace or Delete when exact && !alt: length = Math.Max(0, length - 1); break;
            case Backspace or Delete: Moved(); break;
            case < ' ': if (AddingControls.Contains(c)) Add(exactly: false); else Moved(); break;
            // Alt+V pastes an image and Alt+Y yanks; Claude's other Alt keys move, cut or switch something.
            default:
                if (!alt) { Add(exactly: true); rewinding &= c is 'j' or 'k' or (>= '0' and <= '9'); backslash = c == '\\'; }
                else if (c is 'v' or 'V' or 'y' or 'Y') Add(exactly: false);
                else Moved();
                break;
        }
    }

    /// <summary>An Escape: the second of a pair clears the line; with nothing typed it opens the list of earlier prompts, so what the
    /// line holds after that isn't known until something is typed and sent, or Ctrl+C.</summary>
    private void Escaped()
    {
        backslash = false;
        if (escaped is not { } first || at - first > EscapePair) { escaped = at; return; }
        if (length > 0 && !rewinding) { Clear(); return; }
        (escaped, rewinding) = (null, true);
        Add(exactly: false);
    }

    /// <summary>A key with no character: Up and Down recall a prompt; the others at most move the cursor.</summary>
    private void Move(char final)
    {
        (backslash, escaped) = (false, null);
        if (final is 'A' or 'B') Add(exactly: false);
        else Moved();
    }

    private void Moved() { if (length > 0) exact = false; }

    private void Add(bool exactly)
    {
        length++;
        exact &= exactly;
    }
}
