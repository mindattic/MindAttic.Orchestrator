namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>A hybrid logical clock reading (M.ORCH-T3803): wall milliseconds since the Unix epoch, a counter for readings in the
/// same millisecond or behind a peer's clock, and the node that took it, so two readings order the same way on every node.</summary>
public readonly record struct Hlc(long Wall, int Counter, string Node) : IComparable<Hlc>
{
    public int CompareTo(Hlc other) =>
        Wall != other.Wall ? Wall.CompareTo(other.Wall)
        : Counter != other.Counter ? Counter.CompareTo(other.Counter)
        : string.CompareOrdinal(Node, other.Node);
}

/// <summary>A node's hybrid logical clock: <see cref="Now"/> never goes back and stays ahead of every reading <see cref="Observe"/>d
/// from a peer, so an edit made after seeing another always orders after it, whatever the machines' clocks say.</summary>
public sealed class HlcClock(string node, Func<DateTime>? now = null)
{
    private readonly object gate = new();
    private long wall;
    private int counter;

    public string Node => node;

    /// <summary>A reading for an edit made now.</summary>
    public Hlc Now()
    {
        lock (gate)
        {
            var physical = Physical();
            if (physical > wall) (wall, counter) = (physical, 0);
            else counter++;
            return new(wall, counter, node);
        }
    }

    /// <summary>Moves the clock past <paramref name="remote"/>, a reading taken in from a peer.</summary>
    public void Observe(Hlc remote)
    {
        lock (gate)
        {
            var next = Math.Max(Physical(), Math.Max(wall, remote.Wall));
            counter = next == wall && next == remote.Wall ? Math.Max(counter, remote.Counter) + 1
                : next == wall ? counter + 1
                : next == remote.Wall ? remote.Counter + 1
                : 0;
            wall = next;
        }
    }

    private long Physical() => ((now?.Invoke() ?? DateTime.UtcNow) - DateTime.UnixEpoch).Ticks / TimeSpan.TicksPerMillisecond;
}

/// <summary>A shared-UI edit made without the store (M.ORCH-T3803): its key, JSON value (null deletes), the store revision held for
/// the key when it was made, the node that wrote it, its HLC reading, its op id and when it was made. Of two for one key the higher
/// <see cref="Hlc"/> wins; it stands over the store's row until the store numbers a revision above <see cref="BaseRev"/>.</summary>
public sealed record PeerEdit(string Key, string? Value, long BaseRev, string Writer, Hlc Hlc, Guid OpId, DateTime At);

/// <summary>The <c>replica.sync</c> setting (M.ORCH-T3803): how shared-UI rows travel between nodes. <c>sql</c> only through the
/// shared database; <c>peer</c> also over mesh links, every edit not yet answered by the store going to the peers as an HLC row;
/// <c>both</c> (the default, as before) also over mesh links, edits going as HLC rows while the store can't be reached.</summary>
public static class ReplicaSyncChoice
{
    public const string Sql = "sql", Peer = "peer", Both = "both", Default = Both;

    public static IReadOnlyList<string> Names { get; } = [Sql, Peer, Both];

    /// <summary>The value named by <paramref name="value"/> (any case, trimmed); null when it names none.</summary>
    public static string? Normalize(string? value) =>
        Names.FirstOrDefault(n => string.Equals(n, value?.Trim(), StringComparison.OrdinalIgnoreCase));
}
