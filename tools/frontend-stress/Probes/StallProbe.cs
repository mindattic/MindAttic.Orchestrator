using System.Globalization;
using System.Text.Json;
using MindAttic.Orchestrator.FrontendStress.Drive;

namespace MindAttic.Orchestrator.FrontendStress.Probes;

/// <summary>What one window of the page's frames and long tasks showed. Frame times are the gaps between animation frames;
/// the thresholds are the run's frameMs. ObserverCallMicros is what one frame callback of the observer costs, measured by
/// running it in a loop in the page, and ObserverOverheadPercent is that cost over the window's frames as a share of the
/// window.</summary>
public sealed record StallSample(
    string Frontend, double WindowMs, int Frames, int FramesOverThreshold, double WorstFrameMs, double P95FrameMs,
    int LongTasks, int LongTasksOverThreshold, double WorstLongTaskMs,
    double ObserverCallMicros, double ObserverOverheadPercent, string Visibility, string Note);

/// <summary>Records frame gaps and long tasks in the page while terminals stream (M.ORCH-T4269). An observer injected into the
/// page asks for an animation frame again and again and keeps each gap, and a PerformanceObserver keeps each long task; the
/// harness reads and clears both at the end of the window. Nothing is kept in the page but numbers, and the observer's own
/// cost is measured in the same page and stated beside the result.</summary>
public static class StallProbe
{
    /// <summary>The observer is put in once per document; a page that navigated gets it again.</summary>
    public static async Task InstallAsync(CdpSession page) => await page.EvaluateAsync(InstallScript);

    /// <summary>Everything seen since the observer went in or was last read, which starts the next window.</summary>
    public static async Task<StallSample?> ReadAsync(CdpSession page, string frontend, StressOptions options)
    {
        var text = (await page.EvaluateAsync(ReadScript)).GetString();
        if (string.IsNullOrEmpty(text)) return null;
        using var state = JsonDocument.Parse(text);
        var root = state.RootElement;
        var frames = Numbers(root.GetProperty("frames"));
        var tasks = Numbers(root.GetProperty("tasks"));
        var windowMs = root.GetProperty("windowMs").GetDouble();
        var callMicros = root.GetProperty("callMicros").GetDouble();
        var visibility = root.GetProperty("visibility").GetString() ?? "";
        var limit = options.Thresholds.FrameMs;
        var note = frames.Count == 0 ? $"no frame in the window (the page is {visibility})" : "";
        var overhead = windowMs > 0 ? callMicros / 1000 * frames.Count / windowMs * 100 : 0;
        return new StallSample(
            frontend, windowMs, frames.Count, frames.Count(f => f > limit), frames.Count == 0 ? 0 : frames.Max(), Percentile(frames, 0.95),
            tasks.Count, tasks.Count(t => t > limit), tasks.Count == 0 ? 0 : tasks.Max(), callMicros, overhead, visibility, note);
    }

    /// <summary>The value below which this share of the values fall, nearest rank; 0 for none.</summary>
    public static double Percentile(IReadOnlyList<double> values, double share)
    {
        if (values.Count == 0) return 0;
        var sorted = values.Order().ToList();
        return sorted[Math.Clamp((int)Math.Ceiling(share * sorted.Count) - 1, 0, sorted.Count - 1)];
    }

    static List<double> Numbers(JsonElement array) => array.EnumerateArray().Select(e => e.GetDouble()).ToList();

    const string InstallScript = """
        (() => {
          if (location.href === 'about:blank' || !document.documentElement) return false;
          if (globalThis.__stressStall) return true;
          const s = globalThis.__stressStall = { frames: [], tasks: [], last: null, since: performance.now(), callMicros: 0 };
          const record = (list, last, now) => { if (last !== null) list.push(now - last); };
          const tick = now => { record(s.frames, s.last, now); s.last = now; requestAnimationFrame(tick); };
          const scratch = [];
          const begin = performance.now();
          for (let i = 0, last = null; i < 20000; i++) { record(scratch, last, i); last = i; }
          s.callMicros = (performance.now() - begin) / 20000 * 1000;
          try {
            new PerformanceObserver(list => { for (const e of list.getEntries()) s.tasks.push(e.duration); }).observe({ type: 'longtask' });
          } catch (e) { s.noLongTasks = true; }
          requestAnimationFrame(tick);
          return true;
        })()
        """;

    const string ReadScript = """
        (() => {
          const s = globalThis.__stressStall;
          if (!s) return '';
          const now = performance.now();
          const answer = JSON.stringify({
            windowMs: now - s.since, frames: s.frames, tasks: s.tasks, callMicros: s.callMicros, visibility: document.visibilityState,
          });
          s.frames = []; s.tasks = []; s.last = null; s.since = now;
          return answer;
        })()
        """;
}
