using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using System.Windows.Threading;
using Microsoft.Terminal.Wpf;
using MindAttic.Orchestrator.Client.Hosting;
using MindAttic.Orchestrator.Client.Term;

namespace MindAttic.Orchestrator.WpfShell.Terminal;

public enum TermStateKind
{
    Connecting,
    Open,
    Waiting,
    Exited,
}

/// <summary>
/// Where a terminal's stream is, as Electron's <c>TermState</c> (termConnection.ts): <see cref="Attempt"/> counts the tries
/// of a Connecting one, a Waiting one carries the socket's close code and reason and the wait before the next try
/// (<see cref="RetryMs"/> below 0: none is made), an Exited one the CLI's exit code in <see cref="Code"/>.
/// </summary>
public readonly record struct TermState(TermStateKind Kind, int Attempt = 0, int Code = 0, string Reason = "", int RetryMs = 0)
{
    /// <summary>The line the page shows for this state, worded as Electron's TerminalPage; null while the stream is open.</summary>
    public string? Describe() => Kind switch
    {
        TermStateKind.Open => null,
        TermStateKind.Connecting => Attempt == 0 ? "Connecting..." : "Reconnecting...",
        TermStateKind.Exited => $"The CLI exited with code {Code}.",
        _ when RetryMs < 0 => $"Disconnected ({Code}){(Reason.Length > 0 ? $": {Reason}" : "")}",
        _ => $"{WaitingText(Code)} Trying again in {Math.Max(1, (int)Math.Round(RetryMs / 1000.0))}s.",
    };

    private static string WaitingText(int code) => code switch
    {
        TermCloseCode.NotFound => "No running host serves this CLI.",
        TermCloseCode.BackendDown => "The backend isn't running yet.",
        _ => "The terminal's connection dropped.",
    };
}

/// <summary>
/// An <see cref="ITerminalConnection"/> whose far end is one session's stream over UiHost's <c>/term</c> (M.ORCH-T4374,
/// docs/electron/protocol.md section 6), through the Client library's <see cref="TermStream"/>. Start() attaches on a pool
/// thread; the replay and the output are decoded on the stream's reading thread and handed to the renderer in batches the
/// UI thread draws at input priority, at most <see cref="MaxDrawChars"/> a turn, so the reader never runs on the UI thread
/// and the UI thread never waits on the socket. A stream that closes is attached again with Electron's backoff; one whose
/// CLI exited waits for <see cref="Reconnect"/>. Closing it drops the socket only: the session and its CLI go on.
/// </summary>
public sealed class TermStreamConnection(HostConnection host, string sessionId) : ITerminalConnection
{
    /// <summary>Win32-input-mode: the renderer encodes every key as ESC[Vk;Sc;Uc;Kd;Cs;Rc_, which the session's ConPTY decodes back to key events.</summary>
    public const string Win32InputMode = "\u001b[?9001h";

    /// <summary>The most output (chars) drawn in one UI turn; the rest goes on below input priority, so keys get in between.</summary>
    internal const int MaxDrawChars = 64 * 1024;

    /// <summary>The most output (chars) waiting for the UI thread before the stream's reader stops reading.</summary>
    internal const int MaxPendingChars = 1 << 20;

    /// <summary>The size asked for before the renderer has reported one, as UiHost's own default.</summary>
    private const int DefaultCols = 120, DefaultRows = 30;

    private static readonly int[] RetryDelaysMs = [500, 1000, 2000, 5000, 10_000];

    private readonly object _gate = new();
    private readonly Decoder _utf8 = Encoding.UTF8.GetDecoder();
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<Outgoing> _outbox = Channel.CreateUnbounded<Outgoing>(new() { SingleReader = true });

    // Everything for the UI thread, in order: a StringBuilder is output to draw, an Action an event to raise.
    private readonly Queue<object> _work = new();
    private StringBuilder? _tail;
    private bool _pumping;
    private int _pendingChars;
    private string? _carry;
    private int _carryAt;

    private Dispatcher? _dispatcher;
    private TermStream? _stream;
    private TaskCompletionSource _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _cols, _rows, _started;
    private bool _escEnded, _fresh;
    private volatile bool _closed;

    private readonly record struct Outgoing(TermStream Stream, byte[]? Input, int Cols, int Rows);

    /// <summary>Text for the renderer to draw. Raised on the UI thread.</summary>
    public event EventHandler<TerminalOutputEventArgs>? TerminalOutput;

    /// <summary>The state changed. Raised on the UI thread, in order with the output.</summary>
    public event Action<TermState>? StateChanged;

    /// <summary>The session's size (cols, rows) and whether this page owns it (false: show it at that size and letterbox; a
    /// replay's size counts as this page's when it is the size asked for). Raised on the UI thread.</summary>
    public event Action<int, int, bool>? SizeChanged;

    public TermState State { get; private set; } = new(TermStateKind.Connecting);

    /// <summary>The CLI's modes, read from its output: /term forwards no Modes frame (M.ORCH-T4477).</summary>
    public TermModes Modes { get; } = new();

    /// <summary>While set, the renderer's resizes aren't sent: they are it following the session's size.</summary>
    internal bool SuppressResize { get; set; }

    // Start() runs on the UI thread: the renderer's Connection setter calls it right after resetting the renderer.
    public void Start()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        Draw(Win32InputMode);
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        _ = Task.Run(WriteLoopAsync);
        _ = Task.Run(RunAsync);
    }

    /// <summary>Sends the renderer's key sequences or a paste as input; dropped while no stream is open.</summary>
    public void WriteInput(string data)
    {
        if (string.IsNullOrEmpty(data) || _closed) return;
        lock (_gate)
        {
            if (_stream is { } stream) _outbox.Writer.TryWrite(new(stream, Encoding.UTF8.GetBytes(data), 0, 0));
        }
    }

    /// <summary>Sends the renderer's new size as a resize; kept for the next attach while no stream is open.</summary>
    public void Resize(uint rows, uint columns)
    {
        if (SuppressResize || !TermStream.IsSize((int)Math.Min(rows, int.MaxValue)) || !TermStream.IsSize((int)Math.Min(columns, int.MaxValue))) return;
        lock (_gate)
        {
            if (_rows == (int)rows && _cols == (int)columns) return;
            (_rows, _cols) = ((int)rows, (int)columns);
            if (_stream is { } stream) _outbox.Writer.TryWrite(new(stream, null, _cols, _rows));
        }
    }

    /// <summary>Attaches again now: ends the wait after a drop, or the stop after the CLI's exit.</summary>
    public void Reconnect()
    {
        lock (_gate)
        {
            _fresh = true;
            _wake.TrySetResult();
        }
    }

    /// <summary>Drops the socket; the session and its CLI go on.</summary>
    public void Close()
    {
        TermStream? stream;
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            stream = _stream;
            _stream = null;
            _wake.TrySetResult();
            Monitor.PulseAll(_gate);
        }
        _outbox.Writer.TryComplete();
        try { _stop.Cancel(); }
        catch (ObjectDisposedException) { }
        if (stream is not null) _ = Task.Run(async () => await stream.DisposeAsync().ConfigureAwait(false));
    }

    private async Task RunAsync()
    {
        var attempt = 0;
        var attached = false;
        while (!_closed)
        {
            SetState(new(TermStateKind.Connecting, attempt));
            var end = await AttachOnceAsync(attached).ConfigureAwait(false);
            if (_closed) return;
            if (end.Opened) (attached, attempt) = (true, 0);
            int wait;
            if (end.Exit is { } exit)
            {
                SetState(new(TermStateKind.Exited, Code: exit));
                (wait, attempt) = (Timeout.Infinite, 0);
            }
            else if (end.Code == TermCloseCode.TooBig)
            {
                SetState(new(TermStateKind.Waiting, Code: end.Code, Reason: end.Reason, RetryMs: -1));
                wait = Timeout.Infinite;
            }
            else
            {
                wait = RetryDelaysMs[Math.Min(attempt++, RetryDelaysMs.Length - 1)];
                SetState(new(TermStateKind.Waiting, Code: end.Code, Reason: end.Reason, RetryMs: wait));
            }
            Task wake;
            lock (_gate) wake = _wake.Task;
            await Task.WhenAny(wake, Task.Delay(wait, _stop.Token)).ConfigureAwait(false);
            lock (_gate)
            {
                if (_wake.Task.IsCompleted && !_closed) _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
                // Reconnect starts the backoff over, as termConnection.ts's reconnect().
                if (_fresh) (_fresh, attempt) = (false, 0);
            }
        }
    }

    private readonly record struct End(int Code, string Reason, bool Opened, int? Exit);

    /// <summary>One attach: opens the stream and stays until it closes. Never throws.</summary>
    private async Task<End> AttachOnceAsync(bool reattach)
    {
        int cols, rows;
        lock (_gate) (cols, rows) = (_cols > 0 ? _cols : DefaultCols, _rows > 0 ? _rows : DefaultRows);
        TermStream stream;
        try
        {
            stream = await host.OpenTermAsync(sessionId, cols, rows, _stop.Token).ConfigureAwait(false);
        }
        catch (InvalidOperationException e)
        {
            return new(TermCloseCode.BackendDown, e.Message, false, null);
        }
        catch (Exception e)
        {
            return new(TermCloseCode.Abnormal, e.Message, false, null);
        }

        var done = new TaskCompletionSource<(int Code, string Reason)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var opened = false;
        int? exit = null;
        // The stream's reading thread alone runs these. The first message of an attach means the host took it: a reattach's
        // renderer still shows the old screen, so it is cleared before the replay redraws it.
        void First()
        {
            if (opened) return;
            opened = true;
            _utf8.Reset();
            Modes.Reset();
            _escEnded = false;
            if (reattach) Draw("\u001bc" + Win32InputMode);
            SetState(new(TermStateKind.Open));
        }
        stream.Output += bytes =>
        {
            First();
            Modes.Feed(bytes.Span);
            Emit(bytes.Span);
        };
        stream.Resized += (c, r, owned) =>
        {
            First();
            // A replay's size has no owner: it is another viewer's when it isn't the size this page asks for (M.ORCH-T4320).
            bool mine;
            lock (_gate) mine = owned ?? (c == (_cols > 0 ? _cols : DefaultCols) && r == (_rows > 0 ? _rows : DefaultRows));
            Post(() => SizeChanged?.Invoke(c, r, mine));
        };
        stream.Exited += code =>
        {
            First();
            exit = code;
            Draw($"\r\n\u001b[0m\u001b[7m The CLI exited with code {code}. \u001b[0m\r\n");
        };
        stream.Closed += (code, reason) => done.TrySetResult((code, reason));

        lock (_gate)
        {
            if (!_closed)
            {
                _stream = stream;
                // The renderer changed size while the socket was opening: the first frame carried the old one.
                if (_cols > 0 && _rows > 0 && (_cols != cols || _rows != rows)) _outbox.Writer.TryWrite(new(stream, null, _cols, _rows));
            }
        }
        if (_closed)
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            return new(TermCloseCode.Normal, "", false, null);
        }
        stream.Start();
        var closed = await done.Task.ConfigureAwait(false);
        lock (_gate)
        {
            if (ReferenceEquals(_stream, stream)) _stream = null;
        }
        await stream.DisposeAsync().ConfigureAwait(false);
        return new(closed.Code, closed.Reason, opened, exit);
    }

    /// <summary>Writes the queued input and resizes in order, each to the stream it was queued for. Never throws.</summary>
    private async Task WriteLoopAsync()
    {
        try
        {
            await foreach (var item in _outbox.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            {
                lock (_gate)
                {
                    if (!ReferenceEquals(_stream, item.Stream)) continue;
                }
                try
                {
                    if (item.Input is { } input) await item.Stream.SendInputAsync(input, _stop.Token).ConfigureAwait(false);
                    else await item.Stream.ResizeAsync(item.Cols, item.Rows, _stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_closed)
                {
                    return;
                }
                // The socket dropped under the write: the stream's reader sees it too and the attach ends.
                catch (Exception e) when (e is System.Net.WebSockets.WebSocketException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
                {
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>On the stream's reading thread: decodes a chunk (its buffer is reused, so nothing of it is kept), queues the
    /// text, and waits while more than <see cref="MaxPendingChars"/> are still to be drawn.</summary>
    private void Emit(ReadOnlySpan<byte> bytes)
    {
        var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
        var n = _utf8.GetChars(bytes, chars, false);
        if (n == 0) return;
        var text = new string(chars, 0, n);
        // A full reset (ESC c), also one the host's read split in two, turns win32-input-mode off in the renderer.
        var reset = text.Contains("\u001bc", StringComparison.Ordinal) || (_escEnded && text[0] == 'c');
        _escEnded = text[^1] == '\u001b';
        Draw(reset ? text + Win32InputMode : text);
        lock (_gate)
        {
            while (!_closed && _pendingChars > MaxPendingChars) Monitor.Wait(_gate);
        }
    }

    private void Draw(string text)
    {
        if (text.Length == 0) return;
        lock (_gate)
        {
            if (_closed) return;
            _pendingChars += text.Length;
            if (_tail is null) _work.Enqueue(_tail = new StringBuilder());
            _tail.Append(text);
            Schedule();
        }
    }

    /// <summary>Queues an event for the UI thread, after the output queued before it.</summary>
    private void Post(Action action)
    {
        lock (_gate)
        {
            if (_closed) return;
            _tail = null;
            _work.Enqueue(action);
            Schedule();
        }
    }

    private void SetState(TermState state) => Post(() =>
    {
        State = state;
        StateChanged?.Invoke(state);
    });

    /// <summary>Under the gate: has the UI thread pump the queue, unless it is doing so already.</summary>
    private void Schedule()
    {
        if (_pumping || _dispatcher is null) return;
        _pumping = true;
        // Input, not Normal: WPF runs Normal work ahead of the keys still in the window's queue.
        _dispatcher.BeginInvoke(DispatcherPriority.Input, Pump);
    }

    /// <summary>On the UI thread: runs what was queued, in order, until it is done or this turn's drawing is spent.</summary>
    private void Pump()
    {
        var budget = MaxDrawChars;
        while (true)
        {
            if (_carry is null)
            {
                object? next;
                lock (_gate)
                {
                    if (_closed || !_work.TryDequeue(out next))
                    {
                        _pumping = false;
                        return;
                    }
                    if (ReferenceEquals(next, _tail)) _tail = null;
                }
                if (next is Action action)
                {
                    Run(action);
                    continue;
                }
                _carry = next.ToString()!;
                _carryAt = 0;
            }
            var n = Math.Min(_carry.Length - _carryAt, budget);
            // A part never ends inside a surrogate pair.
            if (n > 0 && _carryAt + n < _carry.Length && char.IsHighSurrogate(_carry[_carryAt + n - 1])) n--;
            if (n <= 0) break;
            var part = _carryAt == 0 && n == _carry.Length ? _carry : _carry.Substring(_carryAt, n);
            _carryAt += n;
            budget -= n;
            if (_carryAt == _carry.Length) _carry = null;
            lock (_gate)
            {
                _pendingChars -= n;
                Monitor.PulseAll(_gate);
            }
            Run(() => TerminalOutput?.Invoke(this, new TerminalOutputEventArgs(part)));
        }
        _dispatcher!.BeginInvoke(DispatcherPriority.Background, Pump);
    }

    private static void Run(Action action)
    {
        try { action(); }
        catch (Exception e) { Trace.TraceError("A terminal stream's event failed; contained: {0}", e); }
    }
}
