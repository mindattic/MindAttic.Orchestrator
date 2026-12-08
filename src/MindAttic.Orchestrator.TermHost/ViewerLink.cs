using System.Threading.Channels;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.TermHost;

/// <summary>
/// One attached viewer's pipe. Frames are queued in order by <see cref="Post"/> (called under the host's lock, so the replay
/// and the live stream can't interleave) and written by one writer task, so a viewer that stops reading never stalls the
/// CLI's output: once more than <see cref="MaxBacklog"/> bytes wait, the viewer is dropped instead.
/// </summary>
internal sealed class ViewerLink : IDisposable
{
    public const long MaxBacklog = 32L * 1024 * 1024;

    private readonly Stream pipe;
    private readonly HostLog log;
    private readonly Channel<byte[]> queue = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = false });
    private long backlog;
    private int inFlight;
    private int closed;
    private int failed;

    // The host's flow totals (M.ORCH-T4116); null for a link nothing counts.
    private readonly TermFlowMeter? flow;

    public ViewerLink(Stream pipe, HostLog log, TermFlowMeter? flow = null)
    {
        this.pipe = pipe;
        this.log = log;
        this.flow = flow;
        Writer = Task.Run(WriteLoopAsync);
    }

    /// <summary>This connection's number in its session (M.ORCH-T930).</summary>
    public long Id { get; init; }

    /// <summary>The protocol agreed in Hello: what frames it is sent (Size's owner byte and Typing only from 2).</summary>
    public ushort Protocol { get; init; } = TermProtocol.Version;

    /// <summary>When it was last sent a Typing frame (they are sent at most once a second). Under the session's lock.</summary>
    public DateTime LastTyping { get; set; } = DateTime.MinValue;

    /// <summary>Whether dropping its input (it is read-only) has been logged. Under the session's lock.</summary>
    public bool InputDropLogged { get; set; }

    /// <summary>Raised once the viewer has been sent an Exit frame: it has seen the CLI exit.</summary>
    public event Action? ExitDelivered;

    /// <summary>Whether its Exit frame has been written (bughunt 2026-10-27): the host lingers until every viewer's has.</summary>
    public bool ExitWritten => Volatile.Read(ref exitWritten);
    private bool exitWritten;

    public Task Writer { get; }

    public bool IsClosed => Volatile.Read(ref closed) != 0;

    /// <summary>Bytes of frames queued and not yet written; zero once the viewer is closed (its queue is emptied then).</summary>
    internal long Backlog => Volatile.Read(ref backlog);

    /// <summary>Queues a frame; false when the viewer is gone or too far behind (it is closed then).</summary>
    public bool Post(TermFrameKind kind, ReadOnlySpan<byte> payload)
    {
        if (IsClosed) return false;
        var frame = TermProtocol.Frame(kind, payload);
        if (Interlocked.Add(ref backlog, frame.Length) > MaxBacklog)
        {
            // The frame that tipped it over is never queued, so it is counted out again (M.ORCH-T3201).
            Interlocked.Add(ref backlog, -frame.Length);
            log.Write($"viewer dropped: over {MaxBacklog / (1024 * 1024)} MB of output waiting");
            Failed();
            Dispose();
            return false;
        }
        if (queue.Writer.TryWrite(frame)) return true;
        Interlocked.Add(ref backlog, -frame.Length);
        return false;
    }

    /// <summary>Stops taking frames and closes the pipe once the queued ones are written.</summary>
    public void Complete() => queue.Writer.TryComplete();

    /// <summary>Counts this link as failed or dropped in the host's flow totals, once however many places notice.</summary>
    public void Failed()
    {
        if (Interlocked.Exchange(ref failed, 1) == 0) flow?.Failed();
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            await foreach (var frame in queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                Volatile.Write(ref inFlight, frame.Length);
                if (IsClosed) ReleaseInFlight();
                await pipe.WriteAsync(frame).ConfigureAwait(false);
                await pipe.FlushAsync().ConfigureAwait(false);
                ReleaseInFlight();
                flow?.ViewerSent(frame.Length);
                if (frame[0] == (byte)TermFrameKind.Exit)
                {
                    Volatile.Write(ref exitWritten, true);
                    ExitDelivered?.Invoke();
                }
            }
        }
        // A write that failed on a link nobody had closed is the link failing; one cut short by its own close is not.
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { if (!IsClosed) Failed(); }
        catch (Exception ex) { Failed(); log.Error(ex, "viewer writer failed; contained"); }
        finally
        {
            // The frame whose write failed is never sent either.
            ReleaseInFlight();
            Dispose();
        }
    }

    /// <summary>Counts the frame the writer holds out of the backlog, once, whichever of the writer and Dispose gets there first.</summary>
    private void ReleaseInFlight()
    {
        var n = Interlocked.Exchange(ref inFlight, 0);
        if (n != 0) Interlocked.Add(ref backlog, -n);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref closed, 1) != 0) return;
        queue.Writer.TryComplete();
        // A viewer that is gone holds none of the output it never read (the writer may be reading too, hence a shared reader).
        while (queue.Reader.TryRead(out var unsent)) Interlocked.Add(ref backlog, -unsent.Length);
        // Nor the frame stuck in the writer's write: it is counted out now, not when that write fails later (M.ORCH-T3201).
        ReleaseInFlight();
        try { pipe.Dispose(); } catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }
}
