namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>
/// The rendezvous's back-off (M.ORCH-T5193): a source (<see cref="JoinMailbox.Source"/>) that fails the TLS handshake or the mesh
/// gate <paramref name="failures"/> times within <paramref name="window"/> is refused for <paramref name="backoff"/>. A request
/// from an admitted member clears its source, so a stray machine can't keep the members behind the same address out for long. At
/// most <paramref name="maxSources"/> sources are tracked; past that a new one isn't counted.
/// </summary>
public sealed class SourceBackoff(int failures, TimeSpan window, TimeSpan backoff, int maxSources, TimeProvider? clock = null)
{
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly object gate = new();
    private readonly Dictionary<string, Entry> sources = new(StringComparer.Ordinal);

    /// <summary>Whether <paramref name="source"/> is being refused now.</summary>
    public bool Blocked(string source)
    {
        lock (gate) return sources.TryGetValue(source, out var e) && e.Until is { } until && clock.GetUtcNow() < until;
    }

    /// <summary>Counts a failure from <paramref name="source"/>; true when it is the one that starts a back-off.</summary>
    public bool Failed(string source)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            if (sources.TryGetValue(source, out var e) && Lapsed(e, now)) { sources.Remove(source); e = null; }
            if (e is null)
            {
                if (sources.Count >= maxSources)
                    foreach (var key in sources.Where(s => Lapsed(s.Value, now)).Select(s => s.Key).ToList()) sources.Remove(key);
                if (sources.Count >= maxSources) return false;
                sources[source] = e = new Entry(now);
            }
            if (e.Until is not null || ++e.Failures < failures) return false;
            e.Until = now + backoff;
            return true;
        }
    }

    /// <summary>A member was admitted from <paramref name="source"/>: its failures and any back-off are forgotten.</summary>
    public void Admitted(string source)
    {
        lock (gate) sources.Remove(source);
    }

    private bool Lapsed(Entry e, DateTimeOffset now) => now >= (e.Until ?? e.Since + window);

    private sealed class Entry(DateTimeOffset since)
    {
        public DateTimeOffset Since { get; } = since;
        public int Failures { get; set; }
        public DateTimeOffset? Until { get; set; }
    }
}

/// <summary>At most <paramref name="limit"/> of something from each source in every <paramref name="window"/> (the rendezvous's UDP
/// echo, M.ORCH-T5193). At most <paramref name="maxSources"/> sources are counted in a window; past that a new one is let through,
/// since a flood of forged sources would otherwise shut everyone else out.</summary>
public sealed class SourceRate(int limit, TimeSpan window, int maxSources, TimeProvider? clock = null)
{
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly object gate = new();
    private readonly Dictionary<string, int> counts = new(StringComparer.Ordinal);
    private DateTimeOffset ends;

    /// <summary>Counts one from <paramref name="source"/>: false when it is over the limit.</summary>
    public bool Allow(string source)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            if (now >= ends)
            {
                counts.Clear();
                ends = now + window;
            }
            if (!counts.TryGetValue(source, out var count))
            {
                if (counts.Count < maxSources) counts[source] = 1;
                return true;
            }
            if (count >= limit) return false;
            counts[source] = count + 1;
            return true;
        }
    }
}

/// <summary>At most <paramref name="perSource"/> connections open at once from each source (M.ORCH-T5193).</summary>
public sealed class SourceConnections(int perSource)
{
    private readonly object gate = new();
    private readonly Dictionary<string, int> open = new(StringComparer.Ordinal);

    /// <summary>Takes a place for a connection from <paramref name="source"/>; false when it has none left. Each place taken is
    /// given back with <see cref="Leave"/>.</summary>
    public bool TryEnter(string source)
    {
        lock (gate)
        {
            var count = open.GetValueOrDefault(source);
            if (count >= perSource) return false;
            open[source] = count + 1;
            return true;
        }
    }

    public void Leave(string source)
    {
        lock (gate)
        {
            if (!open.TryGetValue(source, out var count)) return;
            if (count <= 1) open.Remove(source);
            else open[source] = count - 1;
        }
    }
}

/// <summary>Reads a request body no further than its cap.</summary>
public static class CappedBody
{
    /// <summary>All of <paramref name="body"/>, or null when <paramref name="declaredLength"/> or what arrives is over
    /// <paramref name="max"/> bytes; a declared oversize is refused unread.</summary>
    public static async Task<byte[]?> ReadAsync(Stream body, long? declaredLength, int max, CancellationToken cancel = default)
    {
        if (declaredLength > max) return null;
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await body.ReadAsync(chunk, cancel).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > max) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
}
