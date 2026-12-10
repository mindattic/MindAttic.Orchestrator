using System.Diagnostics;
using System.Text.Json;
using MindAttic.Orchestrator.FrontendStress.Drive;

namespace MindAttic.Orchestrator.FrontendStress.Probes;

/// <summary>Input-to-echo through a frontend (M.ORCH-T4270): a marker typed into the focused terminal as keyboard events over
/// DevTools, then Enter, timed from that Enter to the first frame presented after it that differs from the last one before it.
/// The terminal draws to a canvas, so the page's text can't say when the echo is there; the frames are the page's screencast
/// (Page.startScreencast), compared as the browser sends them. While the stress-N tabs stream, the screen changes with or
/// without the echo, so each time is the time to the next changed frame: the echo's paint is no later than it says, and the
/// floor from <see cref="EchoFloorProbe"/> is what to read it against.</summary>
public static class EchoPaintProbe
{
    /// <summary>Types echoCount markers into whatever has the page's focus and answers each one's time in ms, null when no
    /// changed frame came within an interval or five seconds, whichever is longer. A page that closed ends it early.</summary>
    public static async Task<List<double?>> MeasureAsync(CdpSession page, StressOptions options, CancellationToken cancel = default)
    {
        var echoes = new List<double?>();
        var interval = TimeSpan.FromSeconds(options.EchoSeconds);
        var wait = interval > TimeSpan.FromSeconds(5) ? interval : TimeSpan.FromSeconds(5);
        var gate = new object();
        var lastHash = 0;
        var changed = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var armed = false;

        void OnEvent(string method, JsonElement parameters)
        {
            if (method != "Page.screencastFrame") return;
            var seen = Stopwatch.GetTimestamp();
            var hash = parameters.TryGetProperty("data", out var data) && data.GetString() is { } picture ? picture.GetHashCode() : 0;
            lock (gate)
            {
                if (armed && hash != lastHash) { armed = false; changed.TrySetResult(seen); }
                lastHash = hash;
            }
            if (parameters.TryGetProperty("sessionId", out var id))
                _ = page.SendAsync("Page.screencastFrameAck", new { sessionId = id.GetInt32() }).ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }

        page.Event += OnEvent;
        try
        {
            await page.SendAsync("Page.startScreencast", new { format = "jpeg", quality = 30, everyNthFrame = 1 });
            var run = Guid.NewGuid().ToString("N")[..6];
            for (var i = 0; i < options.EchoCount && !cancel.IsCancellationRequested; i++)
            {
                var next = DateTime.UtcNow + interval;
                await page.TypeAsync($"echo-paint-{run}-{i}");
                await Task.Delay(100, cancel);
                var seen = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (gate) { changed = seen; armed = true; }
                var sent = Stopwatch.GetTimestamp();
                await page.KeyAsync("Enter", "Enter", 13);
                var done = await Task.WhenAny(seen.Task, Task.Delay(wait, cancel));
                lock (gate) armed = false;
                echoes.Add(done == seen.Task ? Stopwatch.GetElapsedTime(sent, await seen.Task).TotalMilliseconds : null);
                var rest = next - DateTime.UtcNow;
                if (rest > TimeSpan.Zero) await Task.Delay(rest, cancel).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException or System.Net.WebSockets.WebSocketException or ObjectDisposedException or OperationCanceledException) { }
        finally
        {
            page.Event -= OnEvent;
            try { await page.SendAsync("Page.stopScreencast"); }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException or System.Net.WebSockets.WebSocketException or ObjectDisposedException) { }
        }
        return echoes;
    }
}
