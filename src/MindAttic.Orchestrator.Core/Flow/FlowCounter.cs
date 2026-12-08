using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Flow;

/// <summary>An edge's totals since its counter began: bytes and messages each way, errors, and the last send or receive.</summary>
public readonly record struct FlowTotals(long BytesSent, long BytesReceived, long MessagesSent, long MessagesReceived, long Errors, DateTimeOffset? LastActivity);

/// <summary>An edge's rates over one sample window, per second each way, ending at <paramref name="At"/>.</summary>
public readonly record struct FlowRate(DateTimeOffset At, double BytesSent, double BytesReceived, double MessagesSent, double MessagesReceived);

/// <summary>How Flow samples its counters (docs/electron/flow.md section 4): the window each rate is taken over and how many
/// rates each edge keeps, both from settings.</summary>
public sealed record FlowOptions(TimeSpan RateWindow, int HistoryLength)
{
    public static FlowOptions From(OrchestratorSettings s)
    {
        var windowMs = Math.Max(1, s.FlowSampleMs);
        return new(TimeSpan.FromMilliseconds(windowMs), (int)Math.Max(1, Math.Ceiling(s.FlowHistoryMinutes * 60_000.0 / windowMs)));
    }

    public static FlowOptions Default { get; } = From(new OrchestratorSettings());
}

/// <summary>
/// One edge's always-on counters (M.ORCH-T3907, docs/electron/flow.md section 4). The data path (<see cref="Sent"/>,
/// <see cref="Received"/>, <see cref="Failed"/>) only adds with <see cref="Interlocked"/>: no lock, no allocation. Rates are
/// never counted; <see cref="Sample"/> works them out from the totals once per <see cref="FlowOptions.RateWindow"/> and keeps
/// the last <see cref="FlowOptions.HistoryLength"/> of them in a ring.
/// </summary>
public sealed class FlowCounter
{
    private readonly TimeProvider clock;
    private readonly TimeSpan window;
    private readonly FlowRate[] ring;
    private readonly object sampling = new();
    private long bytesSent, bytesReceived, messagesSent, messagesReceived, errors, lastActivityTicks;
    private FlowTotals baseline;
    private DateTimeOffset? baselineAt;
    private FlowRate rate;
    private int next, filled;

    public FlowCounter(FlowEdgeId id, FlowOptions options, TimeProvider? clock = null)
    {
        Id = id;
        this.clock = clock ?? TimeProvider.System;
        window = options.RateWindow > TimeSpan.Zero ? options.RateWindow : TimeSpan.FromSeconds(1);
        ring = new FlowRate[Math.Max(1, options.HistoryLength)];
    }

    public FlowEdgeId Id { get; }

    /// <summary>Counts one message of <paramref name="bytes"/> sent on the edge.</summary>
    public void Sent(int bytes)
    {
        Interlocked.Add(ref bytesSent, bytes);
        Interlocked.Increment(ref messagesSent);
        Touch();
    }

    /// <summary>Counts one message of <paramref name="bytes"/> received on the edge.</summary>
    public void Received(int bytes)
    {
        Interlocked.Add(ref bytesReceived, bytes);
        Interlocked.Increment(ref messagesReceived);
        Touch();
    }

    /// <summary>Counts one error on the edge.</summary>
    public void Failed() => Interlocked.Increment(ref errors);

    private void Touch() => Volatile.Write(ref lastActivityTicks, clock.GetUtcNow().UtcTicks);

    public FlowTotals Totals
    {
        get
        {
            var last = Volatile.Read(ref lastActivityTicks);
            return new(Interlocked.Read(ref bytesSent), Interlocked.Read(ref bytesReceived), Interlocked.Read(ref messagesSent),
                Interlocked.Read(ref messagesReceived), Interlocked.Read(ref errors), last == 0 ? null : new DateTimeOffset(last, TimeSpan.Zero));
        }
    }

    /// <summary>The rate of the last full window; zero until two samples a window apart have been taken.</summary>
    public FlowRate Rate
    {
        get { lock (sampling) return rate; }
    }

    /// <summary>
    /// Takes a sample: once a full window has passed since the last one, the rate over it is worked out from the totals and
    /// added to the ring, the oldest falling off; sooner, nothing changes. Returns the current rate.
    /// </summary>
    public FlowRate Sample()
    {
        lock (sampling)
        {
            var now = clock.GetUtcNow();
            var totals = Totals;
            if (baselineAt is not { } since || now < since)
            {
                baseline = totals;
                baselineAt = now;
                return rate;
            }

            var elapsed = now - since;
            if (elapsed < window) return rate;

            var seconds = elapsed.TotalSeconds;
            rate = new(now,
                (totals.BytesSent - baseline.BytesSent) / seconds,
                (totals.BytesReceived - baseline.BytesReceived) / seconds,
                (totals.MessagesSent - baseline.MessagesSent) / seconds,
                (totals.MessagesReceived - baseline.MessagesReceived) / seconds);
            ring[next] = rate;
            next = (next + 1) % ring.Length;
            filled = Math.Min(filled + 1, ring.Length);
            baseline = totals;
            baselineAt = now;
            return rate;
        }
    }

    /// <summary>The rates kept, oldest first.</summary>
    public FlowRate[] History()
    {
        lock (sampling)
        {
            var copy = new FlowRate[filled];
            var start = (next - filled + ring.Length) % ring.Length;
            for (var i = 0; i < filled; i++) copy[i] = ring[(start + i) % ring.Length];
            return copy;
        }
    }
}
