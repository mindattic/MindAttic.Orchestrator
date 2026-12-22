using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Flow;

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

    /// <summary>UiHost's options (M.ORCH-T5539): <paramref name="s"/>'s, sampled no more often than its other polls. The daemon and the
    /// CliHosts keep FlowSampleMs.</summary>
    public static FlowOptions ForSideBar(OrchestratorSettings s) =>
        From(s with { FlowSampleMs = (int)Math.Max(s.FlowSampleMs, OrchestratorSettings.SecondsSpan(s.SideBarPollSeconds, 0.1).TotalMilliseconds) });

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
    private bool reported;
    private long roundTripTicks = -1;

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

    /// <summary>
    /// Takes the totals another process counted for the edge and reported at <paramref name="at"/> (M.ORCH-T4136: a CliHost's):
    /// they replace this counter's, never add to them. The rate is the difference from the report before over the time between
    /// the two, on the reporter's clock. A total lower than the last one (the reporter restarted) or a report no later than
    /// the last starts a new baseline and leaves the rate as it was. Off the data path. Returns the current rate.
    /// </summary>
    public FlowRate Report(long bytesSent, long bytesReceived, long messagesSent, long messagesReceived, long errors, DateTimeOffset at)
    {
        lock (sampling)
        {
            var was = Totals;
            Interlocked.Exchange(ref this.bytesSent, bytesSent);
            Interlocked.Exchange(ref this.bytesReceived, bytesReceived);
            Interlocked.Exchange(ref this.messagesSent, messagesSent);
            Interlocked.Exchange(ref this.messagesReceived, messagesReceived);
            Interlocked.Exchange(ref this.errors, errors);
            if (bytesSent != was.BytesSent || bytesReceived != was.BytesReceived || messagesSent != was.MessagesSent || messagesReceived != was.MessagesReceived)
                Volatile.Write(ref lastActivityTicks, at.UtcTicks);

            var totals = Totals;
            var restarted = bytesSent < was.BytesSent || bytesReceived < was.BytesReceived || messagesSent < was.MessagesSent || messagesReceived < was.MessagesReceived;
            if (reported && !restarted && baselineAt is { } since && at > since)
            {
                var seconds = (at - since).TotalSeconds;
                Keep(new(at,
                    (totals.BytesSent - baseline.BytesSent) / seconds,
                    (totals.BytesReceived - baseline.BytesReceived) / seconds,
                    (totals.MessagesSent - baseline.MessagesSent) / seconds,
                    (totals.MessagesReceived - baseline.MessagesReceived) / seconds));
            }
            reported = true;
            baseline = totals;
            baselineAt = at;
            return rate;
        }
    }

    /// <summary>Takes the edge's round trip as its owner last measured it (M.ORCH-T4119): a peer HTTP connection's open, a
    /// <see cref="Health.LinkProbe"/> reading. Off the data path.</summary>
    public void ReportRoundTrip(TimeSpan roundTrip) => Volatile.Write(ref roundTripTicks, Math.Max(0, roundTrip.Ticks));

    /// <summary>The last round trip reported; null when none has been.</summary>
    public TimeSpan? RoundTrip => Volatile.Read(ref roundTripTicks) is >= 0 and var ticks ? new TimeSpan(ticks) : null;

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
    /// added to the ring, the oldest falling off; sooner, nothing changes. A counter fed by <see cref="Report"/> keeps the rate
    /// its reports gave; its reporter is silent while nothing moves, so two windows without a report make the rate zero.
    /// Returns the current rate.
    /// </summary>
    public FlowRate Sample()
    {
        lock (sampling)
        {
            var now = clock.GetUtcNow();
            if (reported)
            {
                if (baselineAt is { } last && now - last >= window + window && rate with { At = default } != default)
                    Keep(new(now, 0, 0, 0, 0));
                return rate;
            }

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
            Keep(new(now,
                (totals.BytesSent - baseline.BytesSent) / seconds,
                (totals.BytesReceived - baseline.BytesReceived) / seconds,
                (totals.MessagesSent - baseline.MessagesSent) / seconds,
                (totals.MessagesReceived - baseline.MessagesReceived) / seconds));
            baseline = totals;
            baselineAt = now;
            return rate;
        }
    }

    private void Keep(FlowRate taken)
    {
        rate = taken;
        ring[next] = taken;
        next = (next + 1) % ring.Length;
        filled = Math.Min(filled + 1, ring.Length);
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
