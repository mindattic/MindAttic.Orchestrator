using System.Diagnostics;
using System.Text;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// <see cref="IMirrorTransport"/> over a node's gateway (M.ORCH-T3104): the probe starts and ends through
/// <see cref="GatewayClient.StartMirrorProbeAsync"/> and <see cref="GatewayClient.EndMirrorProbeAsync"/>, and each viewer is a stream
/// from <see cref="GatewayClient.ConnectAsync"/> (interactive, not watch) speaking the TermHost frames: Hello, the Replay up to Live,
/// then live Output and Typing frames, its keys as Input frames.
/// </summary>
public sealed class GatewayMirrorTransport : IMirrorTransport
{
    private readonly Func<CancellationToken, Task<string>> start;
    private readonly Func<string, CancellationToken, Task<Stream>> connect;
    private readonly Func<string, CancellationToken, Task> end;

    /// <summary>Over <paramref name="client"/>'s machine, its streams as <paramref name="transport"/> (the <c>mesh.transport</c> setting)
    /// chooses (<see cref="PeerStreams"/>).</summary>
    public GatewayMirrorTransport(GatewayClient client, string? transport = null) : this(
        async ct =>
        {
            var (session, error) = await client.StartMirrorProbeAsync(ct).ConfigureAwait(false);
            return session ?? throw new InvalidOperationException(error);
        },
        (id, ct) => PeerStreams.For(client, transport)(id, false, ct),
        async (id, ct) =>
        {
            var (ok, why) = await client.EndMirrorProbeAsync(id, ct).ConfigureAwait(false);
            if (!ok) throw new InvalidOperationException(why);
        })
    {
    }

    /// <summary>The seams tests drive: start a probe, open a frame stream to a session, end a probe.</summary>
    internal GatewayMirrorTransport(Func<CancellationToken, Task<string>> start, Func<string, CancellationToken, Task<Stream>> connect,
        Func<string, CancellationToken, Task> end)
    {
        this.start = start;
        this.connect = connect;
        this.end = end;
    }

    public Task<string> StartProbeAsync(CancellationToken ct) => start(ct);

    public Task EndProbeAsync(string sessionId, CancellationToken ct) => end(sessionId, ct);

    public async Task<IMirrorViewer> AttachAsync(string sessionId, string label, CancellationToken ct)
    {
        var stream = await connect(sessionId, ct).ConfigureAwait(false);
        try { return await Viewer.AttachAsync(stream, TermProtocol.LogSafeId(TermProtocol.ViewerIdOn($"mirror-{label}-{Environment.ProcessId}")), ct).ConfigureAwait(false); }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>One attached viewer: a loop reads its live frames into what the waits look at.</summary>
    internal sealed class Viewer : IMirrorViewer
    {
        private readonly Stream stream;
        private readonly object gate = new();
        private readonly StringBuilder output = new();
        private readonly List<string> holders = [];
        private readonly SemaphoreSlim writing = new(1, 1);
        private readonly CancellationTokenSource stop = new();
        private TaskCompletionSource changed = NewSignal();
        private string? closed;
        private Task reading = Task.CompletedTask;

        private Viewer(Stream stream, string viewerId, string replay)
        {
            this.stream = stream;
            Machine = TermProtocol.MachineOf(viewerId, Environment.MachineName);
            Replay = replay;
        }

        public string Machine { get; }

        public string Replay { get; }

        /// <summary>Sends Hello as <paramref name="viewerId"/> and reads up to Live, keeping the Replay's text.</summary>
        internal static async Task<Viewer> AttachAsync(Stream stream, string viewerId, CancellationToken ct)
        {
            // 0x0: never takes the session's size (ViewerPolicy.Join/OwnerSize, M.ORCH-T2302), as TermSendKeys does.
            await stream.WriteAsync(TermProtocol.Frame(TermFrameKind.Hello,
                TermProtocol.Hello(TermProtocol.MultiViewer, 0, 0, interactive: true, viewerId)), ct).ConfigureAwait(false);
            var replay = "";
            while (true)
            {
                var (kind, payload) = await TermProtocol.ReadFrameAsync(stream, ct).ConfigureAwait(false);
                switch (kind)
                {
                    case TermFrameKind.Replay when TermProtocol.ReadReplay(payload) is { } r:
                        replay = Encoding.UTF8.GetString(r.Data);
                        break;
                    case TermFrameKind.Exit:
                        throw new IOException($"the probe session has already exited (code {TermProtocol.ReadExit(payload)})");
                    case TermFrameKind.Live:
                        var viewer = new Viewer(stream, viewerId, replay);
                        viewer.reading = Task.Run(viewer.ReadLoopAsync);
                        return viewer;
                }
            }
        }

        private async Task ReadLoopAsync()
        {
            var why = "the stream closed";
            try
            {
                while (true)
                {
                    var (kind, payload) = await TermProtocol.ReadFrameAsync(stream, stop.Token).ConfigureAwait(false);
                    switch (kind)
                    {
                        case TermFrameKind.Output:
                            lock (gate) output.Append(Encoding.UTF8.GetString(payload));
                            break;
                        case TermFrameKind.Typing when TermProtocol.ReadHolder(payload) is { Yours: false, Holder: { Length: > 0 } holder }:
                            lock (gate) holders.Add(holder);
                            break;
                        case TermFrameKind.Exit:
                            why = $"the probe session exited (code {TermProtocol.ReadExit(payload)})";
                            return;
                        default:
                            continue;
                    }
                    Pulse();
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (ex is not OperationCanceledException and not EndOfStreamException) why = "the stream broke: " + ex.Message;
            }
            finally
            {
                lock (gate) closed = why;
                Pulse();
            }
        }

        public async Task TypeAsync(string text, CancellationToken ct)
        {
            await writing.WaitAsync(ct).ConfigureAwait(false);
            try { await stream.WriteAsync(TermProtocol.Frame(TermFrameKind.Input, Encoding.UTF8.GetBytes(text)), ct).ConfigureAwait(false); }
            finally { writing.Release(); }
        }

        public async Task<TimeSpan?> WaitForOutputAsync(string needle, TimeSpan timeout, CancellationToken ct)
        {
            var watch = Stopwatch.StartNew();
            return await WaitAsync(() => output.ToString().Contains(needle, StringComparison.Ordinal) ? needle : null, timeout, ct)
                .ConfigureAwait(false) is not null ? watch.Elapsed : null;
        }

        public Task<string?> WaitForTypingAsync(TimeSpan timeout, CancellationToken ct)
        {
            int from;
            lock (gate) from = holders.Count;
            return WaitAsync(() => holders.Count > from ? holders[from] : null, timeout, ct);
        }

        /// <summary>Re-checks <paramref name="probe"/> (under the lock) on every frame until it answers, the time is up (null), or the
        /// stream ends without it (which throws, naming why).</summary>
        private async Task<string?> WaitAsync(Func<string?> probe, TimeSpan timeout, CancellationToken ct)
        {
            var deadline = Stopwatch.StartNew();
            while (true)
            {
                Task signal;
                lock (gate)
                {
                    if (probe() is { } hit) return hit;
                    if (closed is not null) throw new IOException(closed);
                    signal = changed.Task;
                }
                var left = timeout - deadline.Elapsed;
                if (left <= TimeSpan.Zero) return null;
                try { await signal.WaitAsync(left, ct).ConfigureAwait(false); }
                catch (TimeoutException) { return null; }
            }
        }

        private void Pulse()
        {
            TaskCompletionSource old;
            lock (gate)
            {
                old = changed;
                changed = NewSignal();
            }
            old.TrySetResult();
        }

        private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask DisposeAsync()
        {
            stop.Cancel();
            await stream.DisposeAsync().ConfigureAwait(false);
            try { await reading.ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            stop.Dispose();
            writing.Dispose();
        }
    }
}
