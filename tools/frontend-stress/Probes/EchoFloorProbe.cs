using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using MindAttic.Orchestrator.FrontendStress.Drive;
using MindAttic.Orchestrator.FrontendStress.Load;

namespace MindAttic.Orchestrator.FrontendStress.Probes;

/// <summary>The echoes of one probe: how many markers were sent, how many came back, and the median, p95, p99 and worst time.</summary>
public sealed record EchoSummary(string Probe, int Sent, int Echoed, double MedianMs, double P95Ms, double P99Ms, double WorstMs)
{
    public static EchoSummary Of(string probe, IReadOnlyList<double?> echoes)
    {
        var times = echoes.Where(e => e is not null).Select(e => e!.Value).ToList();
        return new EchoSummary(
            probe, echoes.Count, times.Count,
            StallProbe.Percentile(times, 0.5), StallProbe.Percentile(times, 0.95), StallProbe.Percentile(times, 0.99), times.Count == 0 ? 0 : times.Max());
    }
}

/// <summary>Input-to-echo through UiHost's /term alone (M.ORCH-T4270, docs/electron/protocol.md section 6): the harness attaches
/// to one stress-N tab's session as a page would, types a marker line as an input frame every echoSeconds and times it to the
/// fake CLI's echo (<see cref="FakeCli.EchoMarker"/> and the marker) coming back as output. No frontend is involved, so it is
/// the floor the frontend's own cost sits on.</summary>
public static class EchoFloorProbe
{
    /// <summary>Types echoCount markers into the session and answers each one's time in ms, null when none came back within an
    /// interval or five seconds, whichever is longer.</summary>
    public static async Task<List<double?>> MeasureAsync(UiHostClient host, string sessionId, StressOptions options, CancellationToken cancel = default)
    {
        using var term = await host.OpenTermAsync(sessionId);
        using var pump = new Pump(term);
        var echoes = new List<double?>();
        var interval = TimeSpan.FromSeconds(options.EchoSeconds);
        var wait = interval > TimeSpan.FromSeconds(5) ? interval : TimeSpan.FromSeconds(5);
        var run = Guid.NewGuid().ToString("N")[..6];
        try
        {
            for (var i = 0; i < options.EchoCount && !cancel.IsCancellationRequested; i++)
            {
                var next = DateTime.UtcNow + interval;
                var marker = $"echo-floor-{run}-{i}";
                var echoed = pump.Expect(marker);
                var sent = Stopwatch.GetTimestamp();
                await term.SendAsync(Encoding.UTF8.GetBytes(marker + "\r"), WebSocketMessageType.Binary, true, cancel);
                var done = await Task.WhenAny(echoed, Task.Delay(wait, cancel));
                echoes.Add(done == echoed ? Stopwatch.GetElapsedTime(sent, await echoed).TotalMilliseconds : null);
                var rest = next - DateTime.UtcNow;
                if (rest > TimeSpan.Zero) await Task.Delay(rest, cancel).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or OperationCanceledException) { }
        return echoes;
    }

    /// <summary>Reads the socket's output and completes the one marker line expected with the time it was seen.</summary>
    sealed class Pump : IDisposable
    {
        readonly ClientWebSocket socket;
        readonly CancellationTokenSource stop = new();
        readonly object gate = new();
        readonly StringBuilder tail = new();
        Regex? wanted;
        TaskCompletionSource<long>? echoed;

        public Pump(ClientWebSocket socket)
        {
            this.socket = socket;
            _ = Task.Run(ReadAsync);
        }

        public Task<long> Expect(string marker)
        {
            var source = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (gate)
            {
                wanted = new Regex(Regex.Escape(FakeCli.EchoMarker) + @" t=\d+ " + Regex.Escape(marker), RegexOptions.CultureInvariant);
                echoed = source;
            }
            return source.Task;
        }

        async Task ReadAsync()
        {
            var buffer = new byte[1 << 16];
            try
            {
                while (socket.State == WebSocketState.Open)
                {
                    var read = await socket.ReceiveAsync(buffer, stop.Token);
                    if (read.MessageType == WebSocketMessageType.Close) break;
                    if (read.MessageType != WebSocketMessageType.Binary) continue;
                    var seen = Stopwatch.GetTimestamp();
                    lock (gate)
                    {
                        tail.Append(Encoding.UTF8.GetString(buffer, 0, read.Count));
                        if (tail.Length > 8192) tail.Remove(0, tail.Length - 8192);
                        if (wanted is not null && wanted.IsMatch(tail.ToString()))
                        {
                            var source = echoed;
                            wanted = null;
                            echoed = null;
                            source?.TrySetResult(seen);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException) { }
        }

        public void Dispose() => stop.Cancel();
    }
}
