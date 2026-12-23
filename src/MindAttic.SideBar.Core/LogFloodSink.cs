using Serilog.Core;
using Serilog.Events;
using Serilog.Parsing;

namespace MindAttic.SideBar;

/// <summary>
/// Collapses a flood of one repeating log entry (M.ORCH-T5568: a failing call retried in a loop wrote 500,000 rows in two
/// minutes). Entries are the same event when their level, source, message template and exception (type and message) match; a
/// template that is only placeholders (<c>{Line:l}</c>) carries no identity, so its rendered text stands in. The first
/// <c>burst</c> of an event in an interval reach <c>inner</c>; the rest are counted and written as one line per interval, and
/// once an interval passes without a repeat the event starts afresh. Fatal entries and the health events
/// <see cref="Activity.HealthEvents"/> counts always pass. At most <c>maxKeys</c> events are remembered; past that a new one
/// passes unlimited rather than being dropped.
/// </summary>
internal sealed class LogFloodSink : ILogEventSink, IDisposable
{
    private static readonly MessageTemplate Summary =
        new MessageTemplateParser().Parse("Suppressed {Suppressed} repeats in {Seconds}s of: {Repeated:l}");

    private readonly ILogEventSink inner;
    private readonly int burst;
    private readonly int maxKeys;
    private readonly long intervalMs;
    private readonly Func<long> clockMs;
    private readonly Dictionary<Key, Seen> seen = new();
    private readonly Lock gate = new();
    private readonly Timer? timer;

    /// <summary><paramref name="clockMs"/> replaces the process clock and the sweep timer, for a caller that calls <see cref="Sweep"/> itself.</summary>
    public LogFloodSink(ILogEventSink inner, int burst, TimeSpan interval, int maxKeys, Func<long>? clockMs = null)
    {
        this.inner = inner;
        this.burst = Math.Max(1, burst);
        this.maxKeys = Math.Max(1, maxKeys);
        intervalMs = Math.Max(1, (long)interval.TotalMilliseconds);
        this.clockMs = clockMs ?? (() => Environment.TickCount64);
        if (clockMs is null)
            timer = new Timer(_ => Sweep(), null, TimeSpan.FromMilliseconds(intervalMs), TimeSpan.FromMilliseconds(intervalMs));
    }

    public void Emit(LogEvent logEvent)
    {
        if (logEvent.Level == LogEventLevel.Fatal || Activity.HealthEvents.IsTracked(logEvent.MessageTemplate.Text))
        {
            inner.Emit(logEvent);
            return;
        }
        var key = KeyOf(logEvent);
        LogEvent? summary = null;
        var pass = true;
        lock (gate)
        {
            var now = clockMs();
            if (seen.TryGetValue(key, out var entry))
            {
                if (now - entry.Since >= intervalMs) summary = Roll(entry, now);
                pass = entry.Count < burst;
                if (pass) entry.Count++;
                else entry.Suppressed++;
            }
            else if (seen.Count < maxKeys) seen[key] = new Seen(logEvent, now) { Count = 1 };
        }
        if (summary is not null) inner.Emit(summary);
        if (pass) inner.Emit(logEvent);
    }

    /// <summary>Writes the summary of every event whose interval is over and forgets those that didn't repeat past the burst.</summary>
    internal void Sweep()
    {
        List<LogEvent> summaries = [];
        lock (gate)
        {
            var now = clockMs();
            foreach (var (key, entry) in seen)
            {
                if (now - entry.Since < intervalMs) continue;
                if (Roll(entry, now) is { } summary) summaries.Add(summary);
                else seen.Remove(key); // Remove doesn't invalidate a Dictionary's enumeration
            }
        }
        foreach (var summary in summaries)
        {
            try { inner.Emit(summary); }
            catch (Exception) { } // on the timer's thread: logging never takes the process down
        }
    }

    public void Dispose()
    {
        timer?.Dispose();
        List<LogEvent> summaries = [];
        lock (gate)
        {
            var now = clockMs();
            foreach (var entry in seen.Values)
                if (Roll(entry, now) is { } summary) summaries.Add(summary);
            seen.Clear();
        }
        foreach (var summary in summaries) inner.Emit(summary);
        (inner as IDisposable)?.Dispose();
    }

    /// <summary>Starts <paramref name="entry"/>'s next interval: the summary of what the last one suppressed, or null when nothing
    /// was. A still-flooding event stays past its burst, so it writes only its summary.</summary>
    private LogEvent? Roll(Seen entry, long now)
    {
        var seconds = Math.Max(1, (now - entry.Since + 500) / 1000);
        var suppressed = entry.Suppressed;
        entry.Since = now;
        entry.Suppressed = 0;
        entry.Count = suppressed > 0 ? burst : 0;
        if (suppressed == 0) return null;
        List<LogEventProperty> properties =
        [
            new("Suppressed", new ScalarValue(suppressed)),
            new("Seconds", new ScalarValue(seconds)),
            new("Repeated", new ScalarValue(entry.First.RenderMessage())),
        ];
        foreach (var name in new[] { Constants.SourceContextPropertyName, "Component" })
            if (entry.First.Properties.TryGetValue(name, out var value)) properties.Add(new(name, value));
        return new LogEvent(DateTimeOffset.Now, entry.First.Level, null, Summary, properties);
    }

    private static Key KeyOf(LogEvent e)
    {
        var template = e.MessageTemplate.Text;
        var hasText = e.MessageTemplate.Tokens.Any(t => t is TextToken text && text.Text.Any(char.IsLetter));
        var source = e.Properties.TryGetValue(Constants.SourceContextPropertyName, out var value) && value is ScalarValue { Value: string s } ? s : "";
        return new Key(e.Level, source, hasText ? template : e.RenderMessage(), e.Exception?.GetType(), e.Exception?.Message);
    }

    private readonly record struct Key(LogEventLevel Level, string Source, string Message, Type? Exception, string? ExceptionMessage);

    private sealed class Seen(LogEvent first, long since)
    {
        public LogEvent First { get; } = first;
        public long Since = since;
        public int Count;
        public long Suppressed;
    }
}
