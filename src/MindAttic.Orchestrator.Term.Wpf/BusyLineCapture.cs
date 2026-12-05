using System.Text;

namespace MindAttic.Orchestrator.Term.Wpf;

/// <summary>What one <see cref="BusyLineCapture.Feed"/> call found: the line a plain Enter submitted (null when none did), and
/// whether the input held a control chord (Ctrl+C and the like) that must still reach the CLI.</summary>
public readonly record struct BusyLineResult(string? Submitted, bool PassThrough);

/// <summary>
/// Collects the line a viewer types while its CLI is busy (M.ORCH-T3164), fed each input string the viewer would send
/// (<c>RelayConnection.WriteInput</c> data), with no WPF types so it can be tested on its own. Printable text and pastes are kept
/// (the bracketed paste markers stripped, a paste's CRs and CRLFs as newlines), Backspace deletes the last character, Esc clears
/// the line, and a plain Enter (<see cref="RelayInput.IsSubmit"/>) hands back the captured line and starts a new one. Ctrl+C and
/// other control chords are reported as pass-through so the caller still sends them; navigation keys (win32-input-mode records
/// for the arrows, Home, End and Page keys, or their VT sequences), key-ups and modifier-only keys are ignored.
/// </summary>
public sealed class BusyLineCapture
{
    private const string PasteStart = "\u001b[200~";
    private const string PasteEnd = "\u001b[201~";

    // win32-input-mode control key state bits.
    private const int RightAlt = 1, LeftAlt = 2, RightCtrl = 4, LeftCtrl = 8;

    private readonly StringBuilder line = new();

    /// <summary>The line captured so far.</summary>
    public string Text => line.ToString();

    /// <summary>Drops the captured line.</summary>
    public void Clear() => line.Clear();

    /// <summary>Takes one input string a viewer would send the CLI and returns what it found.</summary>
    public BusyLineResult Feed(string data)
    {
        string? submitted = null;
        var passThrough = false;
        if (string.IsNullOrEmpty(data)) return new(null, false);

        // A whole-string plain Enter, by the same rule the dashboard uses (a bare CR or an unmodified win32 Enter key-down).
        if (data == "\r") return new(Submit(), false);

        var i = 0;
        while (i < data.Length)
        {
            if (string.CompareOrdinal(data, i, PasteStart, 0, PasteStart.Length) == 0)
            {
                var start = i + PasteStart.Length;
                var end = data.IndexOf(PasteEnd, start, StringComparison.Ordinal);
                var body = end < 0 ? data[start..] : data[start..end];
                line.Append(body.Replace("\r\n", "\n").Replace('\r', '\n'));
                i = end < 0 ? data.Length : end + PasteEnd.Length;
                continue;
            }

            var c = data[i];
            if (c == '\u001b')
            {
                if (TryWin32Record(data, i, out var length, out var record))
                {
                    i += length;
                    switch (Apply(record))
                    {
                        case RecordEffect.Submit: submitted = Submit(); break;
                        case RecordEffect.PassThrough: passThrough = true; break;
                    }
                    continue;
                }
                if (i + 1 < data.Length && (data[i + 1] == '[' || data[i + 1] == 'O'))
                {
                    i = SkipVtSequence(data, i);   // VT arrows, Home, End, function keys: navigation, ignored.
                    continue;
                }
                if (i + 1 < data.Length)
                {
                    passThrough = true;            // ESC + key: an Alt chord.
                    i += 2;
                    continue;
                }
                line.Clear();                      // A lone Esc clears the line.
                i++;
                continue;
            }

            if (c == '\r') submitted = Submit();
            else if (c == '\b' || c == '\u007f') Backspace();
            else if (c < ' ') passThrough = true;  // Ctrl+C (\x03), Tab, Ctrl+D and the other control characters.
            else line.Append(c);
            i++;
        }
        return new(submitted, passThrough);
    }

    private string Submit()
    {
        var text = line.ToString();
        line.Clear();
        return text;
    }

    private void Backspace()
    {
        if (line.Length > 0) line.Length--;
    }

    private enum RecordEffect { None, Submit, PassThrough }

    private readonly record struct Win32Record(int Vk, int Uc, bool Down, int State, int Repeat);

    private RecordEffect Apply(Win32Record r)
    {
        if (!r.Down) return RecordEffect.None;
        if (r.Vk is 16 or 17 or 18 or 91 or 92 or 20) return RecordEffect.None;   // Shift, Ctrl, Alt, Windows, Caps Lock.

        var ctrl = (r.State & (LeftCtrl | RightCtrl)) != 0;
        var alt = (r.State & (LeftAlt | RightAlt)) != 0;
        var altGr = ctrl && alt && r.Uc >= ' ';           // AltGr types a character as Ctrl+Alt.

        if (r.Vk == 13)
        {
            if (!ctrl && !alt && (r.State & 16) == 0) return RecordEffect.Submit;
            return RecordEffect.PassThrough;
        }
        if ((ctrl || alt) && !altGr) return RecordEffect.PassThrough;
        if (r.Vk == 8) { for (var n = 0; n < Math.Max(1, r.Repeat); n++) Backspace(); return RecordEffect.None; }
        if (r.Vk == 27) { line.Clear(); return RecordEffect.None; }
        if (r.Uc == 0) return RecordEffect.None;           // Arrows, Home, End, Page keys and other keys with no character.
        if (r.Uc < ' ' || r.Uc == 0x7f) return RecordEffect.PassThrough;
        for (var n = 0; n < Math.Max(1, r.Repeat); n++) line.Append((char)r.Uc);
        return RecordEffect.None;
    }

    // ESC[Vk;Sc;Uc;Kd;Cs;Rc_
    private static bool TryWin32Record(string data, int at, out int length, out Win32Record record)
    {
        length = 0;
        record = default;
        if (at + 1 >= data.Length || data[at + 1] != '[') return false;
        var fields = new int[6];
        var field = 0;
        var i = at + 2;
        var digits = 0;
        while (i < data.Length)
        {
            var c = data[i];
            if (c >= '0' && c <= '9')
            {
                if (digits++ > 9) return false;
                fields[field] = fields[field] * 10 + (c - '0');
            }
            else if (c == ';')
            {
                if (++field >= fields.Length) return false;
                digits = 0;
            }
            else if (c == '_')
            {
                if (field < 3) return false;
                length = i - at + 1;
                record = new(fields[0], fields[2], fields[3] == 1, fields[4], field >= 5 ? fields[5] : 1);
                return true;
            }
            else return false;
            i++;
        }
        return false;
    }

    // Skips a CSI (ESC[ ... final byte) or SS3 (ESC O x) sequence starting at at; returns the index after it.
    private static int SkipVtSequence(string data, int at)
    {
        if (data[at + 1] == 'O') return Math.Min(data.Length, at + 3);
        var i = at + 2;
        while (i < data.Length && (data[i] < '@' || data[i] > '~')) i++;
        return Math.Min(data.Length, i + 1);
    }
}
