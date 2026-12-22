using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.CliHost;

/// <summary>
/// Who may type and who owns the size when several viewers share one session (M.ORCH-T930, spike section 3, "Resize ownership
/// with several viewers"). Pure bookkeeping, no I/O: the session calls it under its lock and acts on what it returns.
/// <list type="bullet">
/// <item>One keyboard per session (docs/MESH_ARCHITECTURE.md c, M.ORCH-T2558): the size's owner holds it. Another interactive
/// viewer's input is dropped while the holder typed within the input handoff (the Vault's InputHandoffSeconds); past it, the
/// input is delivered and the keyboard passes to that viewer. TakeSize ("Take keyboard") takes it at once. Read-only viewers'
/// input is always dropped. Between two of the owner's own viewers (<see cref="TermHelloFlags.Owner"/>, M.ORCH-T2806) there is no
/// handoff: the keyboard passes on the first keystroke and none is dropped, since one person can't type on two keyboards at once.
/// The handoff applies whenever a member's viewer is the sender or the holder.</item>
/// <item>The size belongs to the interactive viewer that holds the keyboard: the last to send input or TakeSize. The first
/// interactive viewer to connect takes it while nobody has used it (M.ORCH-T2281). Read-only viewers never do.</item>
/// <item>Each viewer's Resize is kept as the size it would show; it applies at once only from the owner, and the rest's
/// apply when they take the size.</item>
/// <item>When the owner leaves, the interactive viewer that was active most recently takes over.</item>
/// </list>
/// </summary>
internal sealed class ViewerPolicy
{
    private sealed class Entry
    {
        public bool Interactive;
        public ushort Cols, Rows;
        public DateTime LastInput = DateTime.MinValue;
        public long Active;
        public string Label = "";
        public bool Owner;
        public bool Person;
    }

    private readonly TypedDraft draft = new();
    private DateTime? personTyped;

    /// <summary>When a person's viewer last typed, one that has left included, and whether what it typed is unsent (M.ORCH-T5550).</summary>
    public TermTyped Typed => new(personTyped, draft.Unsent);

    /// <summary>The keys of an Input frame from <paramref name="id"/> that <see cref="Input(long, DateTime, TimeSpan)"/> accepted, its
    /// terminal's replies already stripped. A send-keys viewer's aren't a person's, but its Enter sends whatever is in the line.</summary>
    public void Keys(long id, ReadOnlySpan<byte> keys, DateTime now)
    {
        if (!viewers.TryGetValue(id, out var sender)) return;
        if (sender.Person) { if (draft.Feed(keys, now)) personTyped = now; }
        else if (keys.SequenceEqual("\r"u8)) draft.Clear();
    }

    private readonly Dictionary<long, Entry> viewers = [];
    private long clock;

    /// <summary>The largest size a viewer may ask for (bughunt 2026-10-27): past it the ConPTY's short COORD wraps negative and
    /// the emulator is asked for over a billion cells.</summary>
    public const ushort MaxCols = 1000, MaxRows = 500;

    /// <summary>A viewer's wanted size, capped at <see cref="MaxCols"/> x <see cref="MaxRows"/>; 0 stays 0 (no size).</summary>
    public static (ushort Cols, ushort Rows) Clamp(ushort cols, ushort rows) => (Math.Min(cols, MaxCols), Math.Min(rows, MaxRows));

    /// <summary>The viewer whose size applies; null while no interactive viewer is attached.</summary>
    public long? Owner { get; private set; }

    public int Count => viewers.Count;

    /// <summary>The size the owner wants (its last Resize, else its Hello); null without an owner.</summary>
    public (ushort Cols, ushort Rows)? OwnerSize =>
        Owner is { } id && viewers.TryGetValue(id, out var e) && e.Cols > 0 && e.Rows > 0 ? (e.Cols, e.Rows) : null;

    public bool IsInteractive(long id) => viewers.TryGetValue(id, out var e) && e.Interactive;

    /// <summary>The machine of the viewer holding the keyboard (M.ORCH-T2558); null while nobody holds it.</summary>
    public string? HolderLabel => Owner is { } id && viewers.TryGetValue(id, out var e) ? e.Label : null;

    // M.ORCH-T2281: the owner got the size only by joining first, never by typing, TakeSize or a hand-over.
    private bool ownerByJoin;

    /// <summary>Adds a viewer with the size its Hello asked for. True when it took the size: nobody held it, or the owner only
    /// joined and connected after this one (M.ORCH-T2281: ids follow the order viewers connected, while their Hellos are read
    /// side by side, so the first to connect can join second; it still takes the size, as nobody has used it yet). A 0x0 Hello
    /// (the gateway's watcher, even at protocol 1) never takes it. <paramref name="person"/> is false for a send-keys viewer.</summary>
    public bool Join(long id, bool interactive, ushort cols, ushort rows, string label = "", bool owner = false, bool person = true)
    {
        (cols, rows) = Clamp(cols, rows);
        viewers[id] = new Entry { Interactive = interactive, Cols = cols, Rows = rows, Active = ++clock, Label = label, Owner = owner, Person = person };
        if (!interactive || cols == 0 || rows == 0) return false;
        if (Owner is { } current && !(ownerByJoin && id < current)) return false;
        Owner = id;
        ownerByJoin = true;
        return true;
    }

    /// <summary>Removes a viewer. True when it owned the size: <see cref="Owner"/> is then the most recently active interactive
    /// viewer left that has told its size, or null.</summary>
    public bool Leave(long id)
    {
        if (!viewers.Remove(id) || Owner != id) return false;
        ownerByJoin = false;
        Owner =viewers.Where(v => v.Value.Interactive && v.Value.Cols > 0 && v.Value.Rows > 0).OrderByDescending(v => v.Value.Active).Select(v => (long?)v.Key).FirstOrDefault();
        return true;
    }

    /// <summary>What to do with one Input frame.</summary>
    /// <param name="Accept">Write it to the CLI (false: a read-only or unknown viewer's, dropped).</param>
    /// <param name="OwnerChanged">The sender took the size: apply <see cref="OwnerSize"/> and tell every viewer.</param>
    /// <param name="Held">Dropped because another viewer holds the keyboard and typed within the handoff.</param>
    public readonly record struct InputVerdict(bool Accept, bool OwnerChanged, bool Held = false);

    /// <summary>One Input frame from <paramref name="id"/> at <paramref name="now"/>, with the default handoff.</summary>
    public InputVerdict Input(long id, DateTime now) => Input(id, now, TimeSpan.FromSeconds(TermProtocol.DefaultInputHandoffSeconds));

    /// <summary>One Input frame from <paramref name="id"/> at <paramref name="now"/>: delivered when it holds the keyboard or the
    /// holder has been idle for <paramref name="handoff"/> (the keyboard then passes to it), or both are the owner's own viewers;
    /// dropped otherwise.</summary>
    public InputVerdict Input(long id, DateTime now, TimeSpan handoff)
    {
        if (!viewers.TryGetValue(id, out var sender) || !sender.Interactive) return new(false, false);
        if (Owner is { } holder && holder != id && viewers.TryGetValue(holder, out var held) && held.Interactive && now - held.LastInput < handoff
            && !(sender.Owner && held.Owner))
            return new(false, false, Held: true);
        sender.LastInput = now;
        sender.Active = ++clock;
        var changed = Owner != id;
        Owner = id;
        ownerByJoin = false;
        return new(true, changed);
    }

    /// <summary>An explicit TakeSize ("Take keyboard", M.ORCH-T2558) from <paramref name="id"/>: it holds the keyboard at once, and
    /// with <paramref name="now"/> it counts as having just typed, so the previous holder's next keys wait out the handoff. True
    /// when the owner changed; a read-only viewer never takes it.</summary>
    public bool TakeSize(long id, DateTime? now = null)
    {
        if (!viewers.TryGetValue(id, out var e) || !e.Interactive) return false;
        e.Active = ++clock;
        if (now is { } at) e.LastInput = at;
        ownerByJoin = false;
        if (Owner == id) return false;
        Owner = id;
        return true;
    }

    /// <summary>A Resize from <paramref name="id"/>: kept as its wanted size. True when it should apply now (it owns the size).</summary>
    public bool Resize(long id, ushort cols, ushort rows)
    {
        if (cols == 0 || rows == 0 || !viewers.TryGetValue(id, out var e) || !e.Interactive) return false;
        (e.Cols, e.Rows) = Clamp(cols, rows);
        return Owner == id;
    }
}
