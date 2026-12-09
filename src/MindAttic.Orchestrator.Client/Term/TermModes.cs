using System.Text;

namespace MindAttic.Orchestrator.Client.Term;

/// <summary>
/// The terminal modes a frontend needs that UiHost's <c>/term</c> doesn't forward (it carries no Modes frame,
/// docs/electron/protocol.md section 6), read from the session's output as TermHost's ModeTracker reads them: bracketed paste,
/// turned on by <c>ESC[?2004h</c> and off by <c>ESC[?2004l</c> (also among other modes, <c>ESC[?1;2004h</c>), and forgotten by
/// a full reset (<c>ESC c</c>). A sequence split across chunks is held until the rest arrives. <see cref="Feed"/> runs on one
/// thread at a time (the stream's reader); <see cref="BracketedPaste"/> may be read from any.
/// </summary>
public sealed class TermModes
{
    private const int BracketedPasteMode = 2004;

    /// <summary>An unfinished sequence longer than this is junk, not held for its end.</summary>
    private const int MaxPending = 256;

    private byte[] _pending = [];
    private volatile bool _bracketedPaste;

    /// <summary>Whether the CLI turned bracketed paste on.</summary>
    public bool BracketedPaste => _bracketedPaste;

    /// <summary>Forgets the modes and any held sequence: a new attach's replay says them again.</summary>
    public void Reset()
    {
        _pending = [];
        _bracketedPaste = false;
    }

    /// <summary>Reads the modes <paramref name="chunk"/> of the output sets.</summary>
    public void Feed(ReadOnlySpan<byte> chunk)
    {
        byte[] text;
        if (_pending.Length == 0)
        {
            // Most output holds no ESC at all.
            if (chunk.IndexOf((byte)0x1b) < 0) return;
            text = chunk.ToArray();
        }
        else
        {
            text = new byte[_pending.Length + chunk.Length];
            _pending.CopyTo(text, 0);
            chunk.CopyTo(text.AsSpan(_pending.Length));
        }

        var keep = -1;
        var i = 0;
        while (i < text.Length)
        {
            var esc = Array.IndexOf(text, (byte)0x1b, i);
            if (esc < 0) break;
            if (esc + 1 >= text.Length)
            {
                keep = esc;
                break;
            }
            var next = text[esc + 1];
            if (next == 'c')
            {
                _bracketedPaste = false;
                i = esc + 2;
                continue;
            }
            if (next != '[')
            {
                i = next == 0x1b ? esc + 1 : esc + 2;
                continue;
            }
            var j = esc + 2;
            while (j < text.Length && text[j] is >= 0x20 and <= 0x3F) j++;
            if (j >= text.Length)
            {
                if (text.Length - esc <= MaxPending) keep = esc;
                break;
            }
            // A CSI cut off by a fresh ESC: resume at that ESC.
            if (text[j] == 0x1b)
            {
                i = j;
                continue;
            }
            if (text[j] is (byte)'h' or (byte)'l' && j > esc + 2 && text[esc + 2] == '?')
                Apply(text.AsSpan(esc + 3, j - esc - 3), text[j] == 'h');
            i = j + 1;
        }
        _pending = keep >= 0 ? text[keep..] : [];
    }

    private void Apply(ReadOnlySpan<byte> parameters, bool on)
    {
        foreach (var part in Encoding.ASCII.GetString(parameters).Split(';'))
            if (int.TryParse(part, out var mode) && mode == BracketedPasteMode) _bracketedPaste = on;
    }
}
