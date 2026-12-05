using System.Data.Common;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// The shared UI state's sync latency (M.ORCH-T3022, docs/research/MESH_UI_SYNC.md section 7): each row another machine wrote that
/// this machine applies is logged with how long after its write it showed here, <c>now - set_at</c> with <c>now</c> moved onto the
/// store's clock by <see cref="MeshClock.LastSkew"/>, and the path it came by (<see cref="Push"/>, <see cref="Hint"/> or
/// <see cref="Poll"/>). The samples are kept in the local orchestrator.db <c>state</c> row <see cref="StateName"/>, the newest
/// <see cref="MaxSamples"/> within <see cref="Window"/>, so every process on the machine adds to one set and <c>orchestrator mesh
/// doctor</c> reports p50 and p95 per peer from it (<see cref="Summarize"/>).
/// </summary>
public sealed class MeshUiLatency(JsonStore? store)
{
    /// <summary>The <c>state</c> row the samples are kept in.</summary>
    public const string StateName = "mesh-ui-latency";

    /// <summary>The paths a row comes by: pushed on a stream, read after a peer's hint, read by the timed poll.</summary>
    public const string Push = "push", Hint = "hint", Poll = "poll";

    /// <summary>How many samples are kept, newest first out.</summary>
    public const int MaxSamples = 1000;

    /// <summary>How old a kept sample may be.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    /// <summary>One applied row: the machine that wrote it, the path it came by, its latency and when it was applied (UTC).</summary>
    public sealed record Sample(string Peer, string Path, double Ms, DateTime At, string Key = "", long Rev = 0);

    /// <summary>One peer's figures: how many rows, the median and 95th percentile latency, and how many came by each path.</summary>
    public sealed record PeerFigures(string Peer, int Rows, double P50Ms, double P95Ms, double MaxMs, int Push, int Hint, int Poll);

    /// <summary>What is kept.</summary>
    public sealed class Saved
    {
        public List<Sample> Samples { get; set; } = [];
    }

    private static readonly Serilog.ILogger log = OrchestratorLog.For("MeshUi");

    /// <summary>The samples for the changes another machine wrote: tombstones count, changes with no new row (a snapshot dropping a
    /// key) and rows this machine (<paramref name="self"/>) wrote don't. <paramref name="skew"/> is the store's clock minus this
    /// machine's; a latency below zero (clocks read apart) counts as zero.</summary>
    public static IReadOnlyList<Sample> Measure(IEnumerable<MeshUiReplica.Change> changes, string path, string? self, TimeSpan skew, DateTime nowUtc)
    {
        var storeNow = nowUtc + skew;
        var samples = new List<Sample>();
        foreach (var change in changes)
        {
            if (change.New is not { } row) continue;
            if (!string.IsNullOrEmpty(self) && string.Equals(row.SetBy, self, StringComparison.OrdinalIgnoreCase)) continue;
            var setAt = row.SetAt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(row.SetAt, DateTimeKind.Utc) : row.SetAt.ToUniversalTime();
            var ms = Math.Max(0, (storeNow - setAt).TotalMilliseconds);
            samples.Add(new(string.IsNullOrWhiteSpace(row.SetBy) ? "unknown" : row.SetBy, path, ms, nowUtc, row.Key, row.Rev));
        }
        return samples;
    }

    /// <summary>Measures <paramref name="changes"/> (see <see cref="Measure"/>) against <see cref="MeshClock.LastSkew"/>, logs each sample
    /// and keeps them. Never throws for a store that can't be written.</summary>
    public IReadOnlyList<Sample> Record(IEnumerable<MeshUiReplica.Change> changes, string path, string? self, DateTime? nowUtc = null)
    {
        var samples = Measure(changes, path, self, MeshClock.LastSkew ?? TimeSpan.Zero, nowUtc ?? DateTime.UtcNow);
        if (samples.Count == 0) return samples;
        foreach (var s in samples)
            log.Debug("ui row {Key:l} rev {Rev} from {Peer:l} applied after {Ms:0} ms via {Path:l}", s.Key, s.Rev, s.Peer, s.Ms, s.Path);
        if (store is null) return samples;
        try
        {
            store.Update<Saved>(StateName, saved =>
            {
                var cutoff = (nowUtc ?? DateTime.UtcNow) - Window;
                saved.Samples = [.. (saved.Samples ?? []).Concat(samples).Where(s => s.At >= cutoff).OrderBy(s => s.At).TakeLast(MaxSamples)];
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or DbException) { }
        return samples;
    }

    /// <summary>The kept samples within <see cref="Window"/> of <paramref name="nowUtc"/>; none when the store keeps none or can't be read.</summary>
    public static IReadOnlyList<Sample> Load(JsonStore store, DateTime? nowUtc = null)
    {
        try
        {
            if (!store.TryLoad<Saved>(StateName, out var saved)) return [];
            var cutoff = (nowUtc ?? DateTime.UtcNow) - Window;
            return [.. (saved.Samples ?? []).Where(s => s.At >= cutoff)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or DbException) { return []; }
    }

    /// <summary>Each peer's figures, by peer name.</summary>
    public static IReadOnlyList<PeerFigures> Summarize(IEnumerable<Sample> samples) =>
        [.. samples.GroupBy(s => s.Peer, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var ms = g.Select(s => s.Ms).Order().ToList();
            return new PeerFigures(g.Key, ms.Count, Percentile(ms, 50), Percentile(ms, 95), ms[^1],
                g.Count(s => s.Path == Push), g.Count(s => s.Path == Hint), g.Count(s => s.Path == Poll));
        })];

    /// <summary>The <paramref name="percent"/>th percentile of <paramref name="sorted"/> (ascending) by nearest rank; 0 for none.</summary>
    public static double Percentile(IReadOnlyList<double> sorted, double percent)
    {
        if (sorted.Count == 0) return 0;
        var rank = (int)Math.Ceiling(Math.Clamp(percent, 0, 100) / 100 * sorted.Count);
        return sorted[Math.Clamp(rank - 1, 0, sorted.Count - 1)];
    }
}
