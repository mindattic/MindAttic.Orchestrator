using System.Globalization;
using System.Text.Json;
using MindAttic.Orchestrator.FrontendStress.Drive;

namespace MindAttic.Orchestrator.FrontendStress.Probes;

/// <summary>One shortcut sent and how long the page took to paint what it changed. Ms is null when nothing in the page
/// changed within a switch's interval.</summary>
public sealed record TabSwitch(string Shortcut, double? Ms);

/// <summary>The switches of one window: how many painted, and the median, p95 and worst time.</summary>
public sealed record TabSwitchSummary(string Frontend, int Sent, int Painted, double MedianMs, double P95Ms, double WorstMs);

/// <summary>Switches tabs by the shortcuts every frontend shares, once an interval, and times each from its key to the next
/// painted frame (M.ORCH-T4269). The shortcuts are Ctrl+Tab (the next login's tab) and Ctrl+1 to Ctrl+3 (the Code, Tickets
/// and Flow areas), sent as keyboard events over DevTools, so the page and the frontend handle them as a key pressed. The
/// page's observer notes the key's time, waits for the document to change, then for the animation frame after the change
/// and the task after that frame, which is when its paint has gone out.</summary>
public static class TabSwitchProbe
{
    /// <summary>Ctrl+Tab, then Ctrl+1 to Ctrl+3, round and round.</summary>
    static readonly (string Name, string Key, string Code, int VirtualKey)[] Shortcuts =
    [
        ("Ctrl+Tab", "Tab", "Tab", 9),
        ("Ctrl+1", "1", "Digit1", 49),
        ("Ctrl+2", "2", "Digit2", 50),
        ("Ctrl+3", "3", "Digit3", 51),
    ];

    const int Ctrl = 2;

    /// <summary>Sends a shortcut each switchSeconds until <paramref name="window"/> has passed, and answers each one's time.
    /// A page that closed or navigated ends the window early with what it had.</summary>
    public static async Task<List<TabSwitch>> MeasureAsync(CdpSession page, StressOptions options, TimeSpan window, CancellationToken cancel = default)
    {
        await page.EvaluateAsync(InstallScript);
        var switches = new List<TabSwitch>();
        var interval = TimeSpan.FromSeconds(options.TabSwitchSeconds);
        var until = DateTime.UtcNow + window;
        for (var i = 0; DateTime.UtcNow < until && !cancel.IsCancellationRequested; i++)
        {
            var next = DateTime.UtcNow + interval;
            var (name, key, code, virtualKey) = Shortcuts[i % Shortcuts.Length];
            try
            {
                await page.KeyAsync(key, code, virtualKey, Ctrl);
                var wait = Math.Max(1, (int)Math.Min(interval.TotalMilliseconds, 5000) - 50);
                await page.EvaluateAsync(string.Create(CultureInfo.InvariantCulture, $"globalThis.__stressSwitch.settle({wait})"));
                var text = await page.EvaluateAsync("globalThis.__stressSwitch.take()");
                switches.Add(new TabSwitch(name, text.ValueKind == JsonValueKind.Number ? text.GetDouble() : null));
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException or System.Net.WebSockets.WebSocketException or ObjectDisposedException)
            {
                break;
            }
            var rest = next - DateTime.UtcNow;
            if (rest > TimeSpan.Zero) await Task.Delay(rest, cancel).ConfigureAwait(false);
        }
        return switches;
    }

    public static TabSwitchSummary Summarize(string frontend, IReadOnlyList<TabSwitch> switches)
    {
        var times = switches.Where(s => s.Ms is not null).Select(s => s.Ms!.Value).ToList();
        return new TabSwitchSummary(
            frontend, switches.Count, times.Count,
            StallProbe.Percentile(times, 0.5), StallProbe.Percentile(times, 0.95), times.Count == 0 ? 0 : times.Max());
    }

    const string InstallScript = """
        (() => {
          if (location.href === 'about:blank' || !document.documentElement) return false;
          if (globalThis.__stressSwitch) return true;
          const s = globalThis.__stressSwitch = { key: null, changed: null, ms: null, resolve: null };
          addEventListener('keydown', e => {
            if (!e.ctrlKey) return;
            s.key = e.timeStamp; s.changed = null; s.ms = null;
          }, true);
          new MutationObserver(() => {
            if (s.key === null || s.changed !== null) return;
            s.changed = performance.now();
            requestAnimationFrame(() => {
              const channel = new MessageChannel();
              channel.port1.onmessage = () => {
                s.ms = performance.now() - s.key;
                if (s.resolve) s.resolve();
              };
              channel.port2.postMessage(0);
            });
          }).observe(document.documentElement, { childList: true, subtree: true, attributes: true, characterData: true });
          s.settle = ms => s.ms !== null ? Promise.resolve() : new Promise(resolve => {
            s.resolve = resolve;
            setTimeout(resolve, ms);
          });
          s.take = () => { const ms = s.ms; s.key = null; s.changed = null; s.ms = null; s.resolve = null; return ms; };
          return true;
        })()
        """;
}
