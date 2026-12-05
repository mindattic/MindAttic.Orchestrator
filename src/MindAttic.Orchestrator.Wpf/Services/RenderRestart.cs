using System.Globalization;
using System.IO;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Wpf.Services;

/// <summary>
/// Whether the Desktop restarts itself into session restore after its render thread failed (M.ORCH-T3041): once WPF composition
/// has failed it never draws again, so the first fault of a burst (<see cref="RenderFaults"/>) restarts it, at most
/// <see cref="OrchestratorSettings.RenderRestartMax"/> times inside <see cref="OrchestratorSettings.RenderRestartWindowMinutes"/>,
/// waiting <see cref="OrchestratorSettings.RenderRestartCommitWaitSeconds"/> first while the commit charge is still critical.
/// The restarts are kept in a file, so the count survives the restarts themselves.
/// </summary>
public sealed class RenderRestart(string? path = null)
{
    /// <summary>The file the restarts' times are kept in, one UTC round-trip time a line.</summary>
    public string Path { get; } = path ?? System.IO.Path.Combine(JsonStore.LiveDirectory, "render-restarts.txt");

    /// <summary>What to do about one burst's first fault.</summary>
    public sealed record Decision(bool Restart, TimeSpan Delay, string Why);

    /// <summary>Restart unless <paramref name="max"/> restarts already fall inside <paramref name="window"/> before
    /// <paramref name="now"/> (or <paramref name="max"/> is 0); wait <paramref name="wait"/> first when <paramref name="commitPercent"/>
    /// is at or past <paramref name="criticalPercent"/>.</summary>
    public static Decision Decide(IEnumerable<DateTimeOffset> restarts, DateTimeOffset now, int max, TimeSpan window,
        double? commitPercent, double criticalPercent, TimeSpan wait)
    {
        if (max <= 0) return new(false, TimeSpan.Zero, "render-fault restarts are off (RenderRestartMax 0)");
        var recent = Recent(restarts, now, window).Count;
        if (recent >= max)
            return new(false, TimeSpan.Zero, $"{recent} restart(s) in the last {window.TotalMinutes:0.#} min already (RenderRestartMax {max})");
        var critical = commitPercent is { } c && c >= criticalPercent;
        var delay = critical && wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        return new(true, delay, critical
            ? $"restart {recent + 1} of {max}, after {delay.TotalSeconds:0.#} s: commit {commitPercent:0.0}% is at or past {criticalPercent:0.#}%"
            : $"restart {recent + 1} of {max}");
    }

    /// <summary>The restarts inside <paramref name="window"/> before <paramref name="now"/>, oldest first; a time in the future
    /// (a clock set back) counts as recent.</summary>
    public static List<DateTimeOffset> Recent(IEnumerable<DateTimeOffset> restarts, DateTimeOffset now, TimeSpan window) =>
        restarts.Where(t => now - t < window).OrderBy(t => t).ToList();

    /// <summary>The restarts kept; none when the file is missing or unreadable, a bad line skipped.</summary>
    public List<DateTimeOffset> Load()
    {
        try
        {
            if (!File.Exists(Path)) return [];
            var times = new List<DateTimeOffset>();
            foreach (var line in File.ReadAllLines(Path))
                if (DateTimeOffset.TryParse(line.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t)) times.Add(t);
            return times;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Adds a restart at <paramref name="now"/>, dropping those outside <paramref name="window"/>. False when the file
    /// couldn't be written.</summary>
    public bool Record(DateTimeOffset now, TimeSpan window)
    {
        try
        {
            var kept = Recent(Load(), now, window);
            kept.Add(now);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.WriteAllLines(Path, kept.Select(t => t.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Decides for a fault at <paramref name="now"/> from <paramref name="s"/> and the restarts kept, and records the
    /// restart when it is one.</summary>
    public Decision Next(OrchestratorSettings s, DateTimeOffset now, double? commitPercent)
    {
        var window = TimeSpan.FromMinutes(Math.Max(s.RenderRestartWindowMinutes, 0));
        var d = Decide(Load(), now, s.RenderRestartMax, window, commitPercent, s.MemoryCriticalCommitPercent,
            TimeSpan.FromSeconds(Math.Max(s.RenderRestartCommitWaitSeconds, 0)));
        if (d.Restart) Record(now, window);
        return d;
    }
}
