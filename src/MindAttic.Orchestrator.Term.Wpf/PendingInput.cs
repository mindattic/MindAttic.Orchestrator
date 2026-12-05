using System.Text;

namespace MindAttic.Orchestrator.Term.Wpf;

/// <summary>
/// Keys typed into a mirrored tab while its stream is down (M.ORCH-T2807): held, up to <see cref="MaxBytes"/> of UTF-8, and sent
/// in order once the tab is attached again (<see cref="Take"/> after Live). Past the bound everything held is discarded, and so
/// is whatever is typed after it until the next <see cref="Take"/>: a run of keys with its middle missing could do anything, so
/// none of it is sent. A bound of 0 holds nothing (every key is discarded, the old drop behaviour). Thread-safe.
/// </summary>
public sealed class PendingInput(int maxBytes)
{
    /// <summary>What became of keys handed to <see cref="Hold"/>.</summary>
    public enum Outcome
    {
        /// <summary>Kept, to be sent after reattach.</summary>
        Held,
        /// <summary>These keys passed the bound: everything held was discarded; say so once.</summary>
        Overflowed,
        /// <summary>Discarded because this outage already overflowed (already said).</summary>
        Discarded,
    }

    private readonly object gate = new();
    private readonly StringBuilder held = new();
    private int bytes;
    private bool overflowed;

    /// <summary>The most UTF-8 bytes held for one outage.</summary>
    public int MaxBytes { get; } = Math.Max(0, maxBytes);

    /// <summary>The UTF-8 bytes held now.</summary>
    public int Bytes { get { lock (gate) return bytes; } }

    /// <summary>Whether anything is held: keys typed now must queue behind it, not overtake it.</summary>
    public bool Any { get { lock (gate) return held.Length > 0; } }

    /// <summary>Whether this outage passed the bound (until <see cref="Take"/>).</summary>
    public bool Overflowed { get { lock (gate) return overflowed; } }

    /// <summary>Holds <paramref name="data"/>, or discards it with everything held once the bound is passed.</summary>
    public Outcome Hold(string data)
    {
        if (string.IsNullOrEmpty(data)) return Outcome.Held;
        lock (gate)
        {
            if (overflowed) return Outcome.Discarded;
            var size = Encoding.UTF8.GetByteCount(data);
            if (bytes + size > MaxBytes)
            {
                overflowed = true;
                held.Clear();
                bytes = 0;
                return Outcome.Overflowed;
            }
            held.Append(data);
            bytes += size;
            return Outcome.Held;
        }
    }

    /// <summary>The link is live again: returns what was held (null for nothing) and starts the next outage afresh.</summary>
    public string? Take()
    {
        lock (gate)
        {
            var text = held.Length > 0 ? held.ToString() : null;
            held.Clear();
            bytes = 0;
            overflowed = false;
            return text;
        }
    }

    /// <summary>The tab ended or closed: nothing held is ever sent.</summary>
    public void Clear() => Take();
}
