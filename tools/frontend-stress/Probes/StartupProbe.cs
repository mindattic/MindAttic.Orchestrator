using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using MindAttic.Orchestrator.FrontendStress.Drive;
using MindAttic.Orchestrator.FrontendStress.Load;

namespace MindAttic.Orchestrator.FrontendStress.Probes;

/// <summary>One start of a frontend. Each time is milliseconds from the start of its process; null when it wasn't reached
/// within startupTimeoutSeconds. ConnectedAtMost: the stress- tab was already in the page at the first look, so the time
/// is that look's and the real one is no later.</summary>
public sealed record StartupSample(
    string Start, int Repeat, double? AttachedMs, double? FirstPaintMs, double? FirstContentfulPaintMs, double? ConnectedMs,
    bool ConnectedAtMost, string Note);

/// <summary>Starts a frontend and times it to first paint and to the first live slice on screen (M.ORCH-T4268). The paint
/// times are the page's own performance timeline's; connected is the first stress- tab name in the page's text, noticed by
/// an observer in the page. Both are laid on the process's start time by the page's time origin.</summary>
public static class StartupProbe
{
    public const string Cold = "cold", Warm = "warm";

    /// <summary>The frontend is started, timed and ended. Null, with the reason written, when it isn't installed or opened
    /// no debugging port.</summary>
    public static async Task<StartupSample?> MeasureAsync(FrontendOptions frontend, StressOptions options, string start, int repeat, TextWriter output)
    {
        using var launched = FrontendLauncher.Start(frontend, options, output);
        if (launched is null) return null;
        var startedMs = (launched.Process.StartTime.ToUniversalTime() - DateTime.UnixEpoch).TotalMilliseconds;

        await using var page = await FrontendLauncher.AttachAsync(launched, options, output);
        if (page is null) return null;
        var attachedMs = (DateTime.UtcNow - DateTime.UnixEpoch).TotalMilliseconds - startedMs;

        var until = DateTime.UtcNow + TimeSpan.FromSeconds(options.StartupTimeoutSeconds);
        // One evaluation waits in the page no longer than this, so it answers inside a DevTools command's own timeout.
        var script = Script(Math.Min(options.DriveTimeoutSeconds / 2, 5) * 1000);
        double? firstPaint = null, contentful = null, connected = null;
        var atMost = false;
        string note = "", visibility = "", refused = "";
        // A cold start has no host running before it, so no stress host and no stress- tab: only a warm start waits for one
        // (M.ORCH-T4794); a cold one stops at its first contentful paint.
        var waitForTab = start == Warm;
        while (true)
        {
            var answered = false;
            try
            {
                var text = (await page.EvaluateAsync(script)).GetString();
                if (!string.IsNullOrEmpty(text))
                {
                    using var state = JsonDocument.Parse(text);
                    var root = state.RootElement;
                    var origin = root.GetProperty("origin").GetDouble() - startedMs;
                    firstPaint = At(root, "firstPaint", origin);
                    contentful = At(root, "firstContentfulPaint", origin);
                    connected = At(root, "connected", origin);
                    atMost = root.GetProperty("atMost").GetBoolean();
                    visibility = root.GetProperty("visibility").GetString() ?? "";
                    answered = true;
                }
            }
            // The page navigated under the evaluation: its next document is asked.
            catch (InvalidOperationException ex) { refused = ex.Message; }
            catch (TimeoutException) { }
            catch (Exception ex) when (ex is IOException or WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
                note = "its page closed";
                break;
            }

            if (contentful is not null && (connected is not null || !waitForTab))
            {
                if (connected is null) note = $"no {CliLoad.TabPrefix}N tab timed (a cold start has no stress host)";
                break;
            }
            if (launched.Process.HasExited) { note = "it ended"; break; }
            if (DateTime.UtcNow >= until)
            {
                var missing = new List<string>();
                if (contentful is null) missing.Add(visibility.Length == 0 ? $"no answer from the page ({refused})" : $"no paint (the page is {visibility})");
                if (connected is null)
                    missing.Add(waitForTab ? $"no {CliLoad.TabPrefix}N tab in the page" : $"no {CliLoad.TabPrefix}N tab timed (a cold start has no stress host)");
                note = string.Create(CultureInfo.InvariantCulture, $"{string.Join(", ", missing)} within {options.StartupTimeoutSeconds}s");
                break;
            }
            if (!answered) await Task.Delay(50);
        }
        return new StartupSample(start, repeat, attachedMs, firstPaint, contentful, connected, atMost, note);
    }

    static double? At(JsonElement state, string property, double origin) =>
        state.GetProperty(property).ValueKind == JsonValueKind.Number ? origin + state.GetProperty(property).GetDouble() : null;

    /// <summary>Installs the page's observers once per document, waits for both or <paramref name="sliceMs"/>, and answers
    /// what the document has so far.</summary>
    static string Script(double sliceMs) => string.Create(CultureInfo.InvariantCulture, $$"""
        (async () => {
          if (location.href === 'about:blank' || !document.documentElement) return '';
          const state = globalThis.__stressStartup ??= (() => {
            const s = { connected: null, atMost: false };
            const tab = /(^|[^\w-]){{CliLoad.TabPrefix}}\d+(?![\w-])/;
            const seen = () => tab.test(document.body ? document.body.textContent : '');
            s.shown = new Promise(resolve => {
              if (seen()) { s.connected = performance.now(); s.atMost = true; resolve(); return; }
              const observer = new MutationObserver(() => {
                if (!seen()) return;
                s.connected = performance.now();
                observer.disconnect();
                resolve();
              });
              observer.observe(document.documentElement, { childList: true, subtree: true, characterData: true });
            });
            s.painted = new Promise(resolve => new PerformanceObserver((list, observer) => {
              if (!list.getEntriesByName('first-contentful-paint').length) return;
              observer.disconnect();
              resolve();
            }).observe({ type: 'paint', buffered: true }));
            return s;
          })();
          await Promise.race([Promise.all([state.shown, state.painted]), new Promise(resolve => setTimeout(resolve, {{sliceMs}}))]);
          const paint = name => performance.getEntriesByName(name, 'paint')[0]?.startTime ?? null;
          return JSON.stringify({
            origin: performance.timeOrigin,
            firstPaint: paint('first-paint'),
            firstContentfulPaint: paint('first-contentful-paint'),
            connected: state.connected,
            atMost: state.atMost,
            visibility: document.visibilityState,
          });
        })()
        """);
}
