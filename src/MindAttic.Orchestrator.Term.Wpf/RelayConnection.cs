using System.IO;
using System.IO.Pipes;
using System.Text;
using Microsoft.Terminal.Wpf;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Term.Wpf;

/// <summary>
/// An <see cref="ITerminalConnection"/> whose far end is a TermHost's pipe instead of a local ConPTY (M.ORCH-T926, ported from
/// the Phase 0 prototype prototypes/T923-relay). Start() connects and reads frames on a background task; the replay and the
/// live output reach the renderer through <see cref="TerminalOutput"/>. Closing it drops the pipe only: the host and its CLI
/// keep running.
/// <para>Everything it raises (output, modes, exit, detach) is posted, in order, to the SynchronizationContext captured in
/// <see cref="Start"/>, the UI thread's: feeding the renderer from the pipe's thread while the UI thread resized it deadlocked
/// the viewer (Phase 0 lesson 1). Nothing here throws to its caller.</para>
/// <para>From protocol 2 (M.ORCH-T930) the host serves several viewers: this one says in its Hello whether it is interactive
/// (an interactive one also claims to be the owner's, M.ORCH-T2806: the host's pipe is the owner's alone, and a gateway sets or
/// clears that flag by the viewer's token),
/// learns from Size frames whether it owns the session's size (<see cref="SizeChanged"/>; one that doesn't letterboxes), and
/// takes the size by typing or with <see cref="TakeSize"/>.</para>
/// <para>A link that drops while the host lives is attached again with a backoff (M.ORCH-T966): see <see cref="RunAsync"/>.</para>
/// <para>The link is any <see cref="Stream"/> of frames (M.ORCH-T936): the host's pipe, or a team gateway's WebSocket
/// (<c>WebSocketFrameStream</c>, one frame per message), opened afresh by <c>connect</c> on every attach.</para>
/// </summary>
/// <para>With <c>pendingInputMaxBytes</c> above 0 (a mirrored tab, M.ORCH-T2872), keys typed while the link is down are held, up
/// to that many UTF-8 bytes, and sent in order once an attach reaches the live stream (<see cref="PendingInput"/>); 0, a local
/// TermHost tab's, drops them as before.</para>
/// <para>With <c>node</c> set (another machine's CLI, M.ORCH-T2873), each outage writes one "Reconnecting to <c>node</c>" line into
/// the pane; the next attach's replay starts with a full reset (ESC c), which clears it.</para>
/// <para>With a <c>sink</c> (M.ORCH-T3457, the headless tab view) the replay and the live output go to it, in order, on the reader
/// thread, never to the UI thread or <see cref="TerminalOutput"/>: nothing is batched, held or paced, so a hidden tab keeps
/// parsing (<see cref="Paused"/> only holds its resizes), and the win32-input-mode re-assert, a renderer's concern, is not fed.
/// The other events are posted to the UI thread as ever.</para>
public sealed class RelayConnection(string name, Func<CancellationToken, Task<Stream>> connect, ushort protocol = TermProtocol.Version,
    Func<bool>? hostAlive = null, bool interactive = true, string? viewerId = null, int pendingInputMaxBytes = 0, string? node = null,
    IScreenSink? sink = null)
    : ITerminalConnection
{
    /// <summary>A viewer of the TermHost serving <paramref name="pipeName"/> on this machine.</summary>
    public RelayConnection(string pipeName, ushort protocol = TermProtocol.Version, Func<bool>? hostAlive = null, bool interactive = true,
        IScreenSink? sink = null)
        : this(pipeName, ct => ConnectPipeAsync(pipeName, ct), protocol, hostAlive, interactive, sink: sink)
    {
    }

    /// <summary>The screen model fed in place of the renderer, or null for a renderer's connection.</summary>
    public IScreenSink? Sink => sink;

    // Serializes feeding the sink: the reader feeds it, and a held-keys notice can come from the typing thread.
    private readonly object sinkGate = new();

    /// <summary>Feeds the sink, in order with everything fed before it; nothing once closed. What it throws is contained.</summary>
    private void Feed(IScreenSink screen, ReadOnlySpan<byte> bytes, bool reset = false)
    {
        if (closed) return;
        try
        {
            lock (sinkGate)
            {
                if (reset) screen.Reset();
                if (bytes.Length > 0) screen.Feed(bytes);
            }
        }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Feeding the screen of {Pipe:l} failed; contained", name); }
    }

    /// <summary>Connects to a TermHost's pipe (current user only), giving up after five seconds.</summary>
    public static async Task<Stream> ConnectPipeAsync(string pipeName, CancellationToken ct)
    {
        var p = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await p.ConnectAsync(timeout.Token).ConfigureAwait(false);
            return p;
        }
        catch
        {
            p.Dispose();
            throw;
        }
    }

    /// <summary>Win32-input-mode: the renderer encodes every key as ESC[Vk;Sc;Uc;Kd;Cs;Rc_, which ConPTY decodes back to key events.</summary>
    public const string Win32InputMode = "\u001b[?9001h";

    /// <summary>The most text one Input frame carries (well under 64 KB of UTF-8); a larger paste goes as several, in order.</summary>
    public const int InputChunkChars = 16 * 1024;

    /// <summary>How this dashboard names itself in a protocol 2 Hello (the host logs it).</summary>
    internal static readonly string ViewerId = $"dashboard-{Environment.ProcessId}";

    private readonly object gate = new();
    private readonly Decoder utf8 = Encoding.UTF8.GetDecoder();
    // Frames to write, each with the link it was meant for (M.ORCH-T975): one writer task drains it, so no write ever blocks
    // the UI thread or holds 'gate', and Close() breaks a stalled write by cancelling 'sending'.
    private readonly System.Threading.Channels.Channel<(Stream Link, byte[] Frame)> outbox =
        System.Threading.Channels.Channel.CreateUnbounded<(Stream, byte[])>(new() { SingleReader = true });
    private readonly CancellationTokenSource sending = new();
    private Stream? link;
    private volatile bool closed, exited, ended;
    private uint rows, cols;
    private SynchronizationContext? ui;

    /// <summary>Text for the renderer to draw: the CLI's output, an attach's replay, and this connection's own control sequences and notices.</summary>
    public event EventHandler<TerminalOutputEventArgs>? TerminalOutput;

    /// <summary>The host's tracked modes changed (on attach, and each time the CLI changes one).</summary>
    public event Action<TermModes>? ModesChanged;

    /// <summary>The CLI exited with this code (also sent on attach once it has).</summary>
    public event Action<int>? Exited;

    /// <summary>The pipe is gone for good without this side closing it: the host ended or crashed, the CLI exited, or it never
    /// connected while the host lived; with why. While the host lives, a dropped link raises <see cref="Reconnecting"/> instead.</summary>
    public event Action<string>? Detached;

    /// <summary>The link dropped while the host lives (M.ORCH-T966), with why. It is being attached again.</summary>
    public event Action<string>? Reconnecting;

    /// <summary>An attach reached the live stream (the first one, or one after <see cref="Reconnecting"/>).</summary>
    public event Action? Attached;

    /// <summary>The session's size (cols, rows) and whether this viewer owns it (M.ORCH-T930, protocol 2 hosts only). One that
    /// doesn't own it should show the session at that size and letterbox.</summary>
    public event Action<ushort, ushort, bool>? SizeChanged;

    /// <summary>Who holds the keyboard changed (M.ORCH-T2558): the text to show (<see cref="TermProtocol.KeyboardText"/>), "" when
    /// this viewer holds it.</summary>
    public event Action<string>? OtherTyping;
    private bool heldKeyboard;

    /// <summary>Whether this viewer owns the session's size: true until a protocol 2 host says otherwise.</summary>
    public bool OwnsSize { get; private set; } = true;

    /// <summary>While set, the renderer's resizes aren't sent: they are this viewer following the session's size, not the size
    /// it would show itself.</summary>
    internal bool SuppressResize { get; set; }

    /// <summary>The host's tracked modes: <see cref="TermModes.BracketedPaste"/> decides how a paste is sent (T868).</summary>
    public TermModes Modes { get; private set; }

    /// <summary>Whether <see cref="Close"/> has run: the link is dropped for good.</summary>
    public bool IsClosed => closed;

    // Start() runs on the UI thread (the Connection setter calls it, right after resetting the renderer).
    /// <summary>Puts the renderer in win32-input-mode and, the first time only, starts attaching to the host and the frame writer.</summary>
    public void Start()
    {
        ui = SynchronizationContext.Current;
        dispatcher = System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread);
        // Phase 0 lesson 4: win32-input-mode on the renderer, as EasyTerminalControl does, since the setter's reset cleared it.
        if (sink is null) Raise(Win32InputMode);
        // Set on a renderer made again for a released tab (M.ORCH-T1737): the loops run already, and the link stays.
        if (Interlocked.Exchange(ref started, 1) != 0) return;
        _ = Task.Run(WriteLoopAsync);
        _ = Task.Run(RunAsync);
    }

    /// <summary>Writes the queued frames in order, each to the link it was queued for (a frame for a link that has since dropped
    /// is skipped, so nothing reaches a new link ahead of its Hello). Ends on <see cref="Close"/>. Never throws.</summary>
    private async Task WriteLoopAsync()
    {
        CancellationToken token;
        // Close() ran first and disposed it: nothing left to write (M.ORCH-T1970).
        try { token = sending.Token; }
        catch (ObjectDisposedException) { return; }
        try
        {
            await foreach (var (target, frame) in outbox.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                lock (gate)
                {
                    if (closed || !ReferenceEquals(link, target)) continue;
                }
                try { await target.WriteAsync(frame, token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                // The link dropped under the write: the read loop sees it too and reattaches.
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or NotSupportedException
                                               or OperationCanceledException or System.Net.WebSockets.WebSocketException) { }
                catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Writing to {Pipe:l} failed; contained", name); }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "The writer to {Pipe:l} failed; contained", name); }
    }

    /// <summary>Posts an event (not output) to the UI thread, after any output raised before it: the open batch is sealed, so
    /// output raised after this goes out after it too.</summary>
    private void Post(Action action)
    {
        lock (pendingGate) batch = null;
        PostRaw(action);
    }

    private void PostRaw(Action action)
    {
        if (ui is not { } context)
        {
            Run(action);
            return;
        }
        lock (uiGate)
        {
            uiWork.Enqueue(action);
            if (pumping) return;
            pumping = true;
        }
        if (dispatcher is { } d) d.BeginInvoke(DrawPriority, Pump);
        else context.Post(_ => Pump(), null);
    }

    /// <summary>The priority a batch's first turn is drawn at (M.ORCH-T2919): Input, never the context's Normal. WPF runs Normal
    /// work ahead of keystrokes still in the window's queue but Input work only once none is waiting, so every chunk a streaming
    /// CLI wrote used to be parsed before the keys typed meanwhile reached it.</summary>
    internal const System.Windows.Threading.DispatcherPriority DrawPriority = System.Windows.Threading.DispatcherPriority.Input;

    private static void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "A relay terminal event failed; contained"); }
    }

    /// <summary>The most output (chars) drawn in one UI turn (M.ORCH-T2199): a bigger batch (a redraw, a replay) is drawn in
    /// parts, the rest posted below input priority (the first at <see cref="DrawPriority"/>), so keys typed meanwhile get in between. The renderer's parser streams, so
    /// a part may end mid-sequence; it never ends mid-surrogate-pair.</summary>
    internal const int MaxDrawChars = 64 * 1024;

    // Everything posted to the UI thread, in order (M.ORCH-T2199): one Pump runs it, and while a batch is being drawn in parts
    // whatever is posted after it waits behind it. 'carry' and 'budget' are the UI thread's only.
    private readonly object uiGate = new();
    private readonly Queue<Action> uiWork = new();
    private bool pumping;
    private System.Windows.Threading.Dispatcher? dispatcher;
    private string? carry;
    private int carryAt, budget = int.MaxValue;

    /// <summary>On the UI thread: runs what was posted, in order, until it is done or a turn's drawing is spent; then yields to
    /// input and goes on at Background priority.</summary>
    private void Pump()
    {
        budget = MaxDrawChars;
        try
        {
            while (true)
            {
                if (carry is not null)
                {
                    DrawCarry();
                    if (carry is not null || budget <= 0) break;
                }
                Action next;
                lock (uiGate)
                {
                    if (!uiWork.TryDequeue(out next!))
                    {
                        pumping = false;
                        return;
                    }
                }
                Run(next);
            }
        }
        finally { budget = int.MaxValue; }
        if (dispatcher is { } d) d.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, Pump);
        else ui!.Post(_ => Pump(), null);
    }

    /// <summary>On the UI thread: draws as much of <see cref="carry"/> as this turn's budget allows.</summary>
    private void DrawCarry()
    {
        var text = carry!;
        var n = Math.Min(text.Length - carryAt, budget);
        if (carryAt + n < text.Length && n > 0 && char.IsHighSurrogate(text[carryAt + n - 1])) n--;
        if (n <= 0)
        {
            budget = 0;
            return;
        }
        var part = carryAt == 0 && n == text.Length ? text : text.Substring(carryAt, n);
        carryAt += n;
        budget -= n;
        if (carryAt == text.Length) carry = null;
        TaskCompletionSource? room = null;
        lock (pendingGate)
        {
            pendingChars -= n;
            if (pendingChars <= MaxPendingChars / 2) (room, roomForOutput) = (roomForOutput, null);
        }
        room?.TrySetResult();
        if (closed)
        {
            if (carry is not null) DropCarry();
            return;
        }
        Run(() =>
        {
            using var stall = UiStallProbe.Doing("drawing CLI output");
            TerminalOutput?.Invoke(this, new TerminalOutputEventArgs(part));
        });
    }

    private void DropCarry()
    {
        var rest = carry!.Length - carryAt;
        carry = null;
        lock (pendingGate) pendingChars -= rest;
    }

    /// <summary>The most output text (chars) waiting for the UI thread before the reader stops reading the link (M.ORCH-T1015):
    /// the host then holds the rest, under its own per-viewer cap.</summary>
    internal const int MaxPendingChars = 1 << 20;

    // Output waiting for the UI thread (M.ORCH-T1015): text raised while a batch is open joins it, so a flood is one posted
    // closure per UI turn rather than one per frame; any other event seals the batch, keeping everything in order (Phase 0
    // lesson 1). pendingChars counts every unrendered batch; past MaxPendingChars the reader waits on 'roomForOutput'.
    private readonly object pendingGate = new();
    private StringBuilder? batch;
    private int pendingChars;
    private TaskCompletionSource? roomForOutput;

    private void Raise(string text)
    {
        if (text.Length == 0) return;
        if (sink is { } screen)
        {
            Feed(screen, Encoding.UTF8.GetBytes(text));
            return;
        }
        StringBuilder? opened;
        lock (pendingGate)
        {
            if (muted)
            {
                Hold(text);
                return;
            }
            opened = Queue(text);
        }
        if (opened is not null) PostRaw(() => Drain(opened));
    }

    /// <summary>Under <see cref="pendingGate"/>: adds text to the open batch; returns the batch when this opened it, to post.</summary>
    private StringBuilder? Queue(string text)
    {
        StringBuilder? opened = null;
        pendingChars += text.Length;
        if (batch is null) batch = opened = new StringBuilder();
        batch.Append(text);
        return opened;
    }

    /// <summary>The most output (chars) a paused connection holds for its catch-up; past it the catch-up is the host's replay.
    /// Small on purpose (M.ORCH-T1738): the host's replay of a screen is a few KB, while drawing a quarter of a megabyte of
    /// held redraws took the UI thread five seconds when a Launcher tab was shown again.</summary>
    internal const int MaxHeldChars = 16 * 1024;

    // Paused (M.ORCH-T1734): a viewer nobody is looking at (a hidden tab) reads on, so the taps, the modes and the exit still
    // work, but what it would draw is held, not posted: drawing every hidden tab's output on the one UI thread is what typing
    // into the shown tab waited behind. 'muted' outlasts 'paused' while a resume waits on the host's replay.
    private readonly StringBuilder held = new();
    private volatile bool paused;
    private bool muted, heldOverflowed;
    private volatile bool resync;
    private bool sizeUnsent;

    /// <summary>Under <see cref="pendingGate"/>: keeps text for the catch-up, or only the fact that it was too much to keep.</summary>
    private void Hold(string text)
    {
        if (held.Length + text.Length > MaxHeldChars)
        {
            heldOverflowed = true;
            held.Clear();
            if (text.Length > MaxHeldChars) return;
        }
        held.Append(text);
    }

    /// <summary>
    /// While set, nothing is drawn (M.ORCH-T1734): output is read and tapped as ever, and held. Cleared, the renderer catches
    /// up: with what was held when that is all of it, else with the host's exact screen, by attaching again at once (no
    /// backoff, no <see cref="Reconnecting"/>). Resizes aren't sent while set; the last one is sent when it clears. UI thread.
    /// </summary>
    public bool Paused
    {
        get => paused;
        set
        {
            StringBuilder? opened = null;
            var reattach = false;
            lock (pendingGate)
            {
                if (paused == value) return;
                paused = value;
                if (value)
                {
                    muted = true;
                    return;
                }
                if (!muted) return;
                // Too much was held to keep, and the host can still be asked: its replay unmutes (AttachOnceAsync).
                if (heldOverflowed && !ended && !exited && !closed) reattach = true;
                else opened = Unmute();
            }
            if (opened is not null) PostRaw(() => Drain(opened));
            if (!reattach)
            {
                SendHeldSize();
                return;
            }
            resync = true;
            Stream? p;
            lock (gate) p = link;
            // No link right now: it is being attached already, and that attach's replay unmutes.
            try { p?.Dispose(); }
            catch (Exception) { }
        }
    }

    private int started;

    /// <summary>
    /// The renderer of this paused connection is being released (M.ORCH-T1737): whatever it showed goes with it, so what was
    /// held (a catch-up for that screen) is forgotten and the catch-up on resume becomes the host's whole screen, by attaching
    /// again (as when too much was held). False, changing nothing, unless it is paused and the host can still be asked: an
    /// ended or exited CLI's renderer keeps its last lines. UI thread.
    /// </summary>
    public bool ForgetScreen()
    {
        lock (pendingGate)
        {
            // A sink's screen goes on parsing while paused: there is nothing to forget or catch up on.
            if (sink is not null || !paused || !muted || ended || exited || closed) return false;
            held.Clear();
            heldOverflowed = true;
            return true;
        }
    }

    /// <summary>Under <see cref="pendingGate"/>: draws again, starting with what was held; returns a batch to post, if it opened one.</summary>
    private StringBuilder? Unmute()
    {
        muted = false;
        heldOverflowed = false;
        if (held.Length == 0) return null;
        // What was held may hold a full reset (ESC c), which turns win32-input-mode off in the renderer: asserted after it.
        var text = held.Append(Win32InputMode).ToString();
        held.Clear();
        return Queue(text);
    }

    /// <summary>The host is gone for good while paused output was held: the renderer gets what there is, once it is shown.</summary>
    private void UnmuteAtEnd()
    {
        StringBuilder? opened;
        lock (pendingGate)
        {
            if (!muted || paused) return;
            opened = Unmute();
        }
        if (opened is not null) PostRaw(() => Drain(opened));
    }

    private void SendHeldSize()
    {
        uint r, c;
        lock (gate)
        {
            if (!sizeUnsent) return;
            sizeUnsent = false;
            (r, c) = (rows, cols);
        }
        if (r > 0 && c > 0) Send(TermFrameKind.Resize, TermProtocol.Size((ushort)Math.Min(c, ushort.MaxValue), (ushort)Math.Min(r, ushort.MaxValue)));
    }

    /// <summary>On the UI thread: renders one batch, in parts of at most <see cref="MaxDrawChars"/> a turn when pumped, and lets
    /// a waiting reader go on once there is room.</summary>
    private void Drain(StringBuilder done)
    {
        lock (pendingGate)
        {
            if (ReferenceEquals(batch, done)) batch = null;
            carry = done.ToString();
        }
        carryAt = 0;
        if (carry.Length == 0) carry = null;
        else DrawCarry();
    }

    /// <summary>Waits while too much output is waiting for the UI thread (M.ORCH-T1015); returns at once when there is room or
    /// the connection is closed.</summary>
    private Task RoomForOutputAsync()
    {
        lock (pendingGate)
        {
            if (closed || pendingChars <= MaxPendingChars) return Task.CompletedTask;
            roomForOutput ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return roomForOutput.Task;
        }
    }

    /// <summary>How long to wait before reconnect attempt <paramref name="attempt"/> (0 first): 0.5 s, 1 s, 2 s, 4 s, then 5 s
    /// (M.ORCH-T966).</summary>
    internal static TimeSpan ReconnectDelay(int attempt) =>
        TimeSpan.FromMilliseconds(Math.Min(500.0 * Math.Pow(2, Math.Clamp(attempt, 0, 16)), MaxReconnectDelay.TotalMilliseconds));

    /// <summary>The longest wait between reconnect attempts.</summary>
    internal static readonly TimeSpan MaxReconnectDelay = TimeSpan.FromSeconds(5);

    /// <summary>A link that stayed live this long starts the backoff over when it drops; a shorter one keeps climbing it, so two
    /// viewers of a one-viewer host (protocol 1, where a new connection replaces the old) can't take it from each other fast.</summary>
    internal static readonly TimeSpan StableLink = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Attaches, and while the host is alive (<c>hostAlive</c>) attaches again whenever the link drops, with a growing backoff
    /// (M.ORCH-T966): the host's pipe broke, another viewer took the session, or a transient error. Each new attach gets the
    /// host's replay, which restores the screen. It stops, raising <see cref="Detached"/>, once the host is gone, the CLI has
    /// exited, the host speaks a protocol this viewer can't, or no liveness probe was given.
    /// </summary>
    private async Task RunAsync()
    {
        var attempt = 0;
        var attaches = 0;
        while (!closed)
        {
            var started = DateTime.UtcNow;
            var drop = await AttachOnceAsync(attaches).ConfigureAwait(false);
            if (closed) return;
            if (drop.Live) attaches++;
            if (drop.Final || exited || !HostAlive())
            {
                ended = true;
                pending?.Clear();
                UnmuteAtEnd();
                Post(() => Detached?.Invoke(drop.Why));
                return;
            }
            // A resume dropped the link itself, for the host's replay (M.ORCH-T1734): attached again at once, nothing lost.
            if (resync)
            {
                resync = false;
                continue;
            }
            if (drop.Live && DateTime.UtcNow - started >= StableLink) attempt = 0;
            var wait = ReconnectDelay(attempt++);
            var why = drop.Why;
            // Once per outage (M.ORCH-T2873): a reattach that reaches the live stream clears 'noticed' again.
            if (!noticed && !string.IsNullOrWhiteSpace(node))
            {
                noticed = true;
                Raise(ReconnectingNotice(node));
            }
            Post(() => Reconnecting?.Invoke(why));
            try { await Task.Delay(wait).ConfigureAwait(false); }
            catch (Exception) { }
            if (closed) return;
            if (!HostAlive())
            {
                ended = true;
                pending?.Clear();
                UnmuteAtEnd();
                Post(() => Detached?.Invoke(why + "; the host is gone"));
                return;
            }
        }
    }

    // Whether this outage's "Reconnecting to" line has been written (M.ORCH-T2873); the reader task alone touches it.
    private bool noticed;

    /// <summary>The line a remote pane shows while its link is down (M.ORCH-T2873), on its own line in yellow.</summary>
    internal static string ReconnectingNotice(string node) => $"\r\n\u001b[33mReconnecting to {node.Trim()}…\u001b[0m\r\n";

    /// <summary>Whether the host is still alive, by the probe; false without one, or when it throws.</summary>
    private bool HostAlive()
    {
        if (hostAlive is null) return false;
        try { return hostAlive(); }
        catch (Exception ex)
        {
            OrchestratorLog.For("Terminals").Error(ex, "Probing the host of {Pipe:l} failed; taken as gone", name);
            return false;
        }
    }

    /// <summary>Why one attach ended. <see cref="Final"/>: never try again. <see cref="Live"/>: it got as far as the live stream.</summary>
    private readonly record struct Drop(string Why, bool Final, bool Live);

    /// <summary>One attach: connect, Hello, then frames until the pipe goes. Never throws.</summary>
    private async Task<Drop> AttachOnceAsync(int previousAttaches)
    {
        var live = false;
        Stream? p = null;
        try
        {
            p = await connect(CancellationToken.None).ConfigureAwait(false);
            lock (gate)
            {
                if (closed) return new("closed", true, false);
                link = p;
                // A sequence the last link cut off mid-character mustn't prefix this one's replay with U+FFFD (bughunt 2026-10-27).
                utf8.Reset();
                escEnded = false;
                // The Hello below carries the size, a paused viewer's unsent one included.
                sizeUnsent = false;
                // Queued under the gate that set the link, so the Hello is the first frame this link carries.
                outbox.Writer.TryWrite((p, TermProtocol.Frame(TermFrameKind.Hello,
                    TermProtocol.Hello(protocol, (ushort)(cols > 0 ? cols : 120), (ushort)(rows > 0 ? rows : 30), interactive, TermProtocol.ViewerIdOn(viewerId ?? ViewerId), owner: interactive))));
            }

            while (!closed)
            {
                var (kind, payload) = await TermProtocol.ReadFrameAsync(p).ConfigureAwait(false);
                switch (kind)
                {
                    case TermFrameKind.Hello:
                        if (TermProtocol.ReadHello(payload) is { } hello && TermProtocol.Check(hello.Protocol) is { Ok: false } bad)
                        {
                            // Close() sets 'closed', which drops whatever Raise posts and makes RunAsync return without a
                            // Detached (M.ORCH-T973): the message and the end are posted here, past that check, and logged.
                            var message = bad.Message;
                            OrchestratorLog.For("Terminals").Warning("The host of {Pipe:l} speaks another protocol: {Message:l}", name, message);
                            var text = $"\r\n\u001b[33m{message}\u001b[0m\r\n";
                            if (sink is { } screen) Feed(screen, Encoding.UTF8.GetBytes(text));
                            else Post(() => TerminalOutput?.Invoke(this, new TerminalOutputEventArgs(text)));
                            Post(() => Detached?.Invoke(message));
                            Close();
                            return new(message, true, false);
                        }
                        break;
                    case TermFrameKind.Replay:
                        if (TermProtocol.ReadReplay(payload) is { } replay)
                        {
                            // The replay is the whole screen, so nothing held before it matters (M.ORCH-T1734): a shown viewer
                            // draws from here on; one still paused holds the replay in place of what it held.
                            resync = false;
                            lock (pendingGate)
                            {
                                if (muted)
                                {
                                    held.Clear();
                                    heldOverflowed = false;
                                    muted = paused;
                                }
                            }
                            // A reattach: the renderer still shows the old screen, so it is cleared before the replay redraws it.
                            if (sink is { } screen) OnReplay(screen, replay, previousAttaches > 0);
                            else
                            {
                                if (previousAttaches > 0) Raise("\u001bc");
                                OnReplay(replay);
                            }
                        }
                        break;
                    case TermFrameKind.Live:
                        live = true;
                        noticed = false;
                        Post(() => Attached?.Invoke());
                        FlushPendingInput();
                        break;
                    case TermFrameKind.Output:
                        Emit(payload, live: true);
                        await RoomForOutputAsync().ConfigureAwait(false);
                        break;
                    case TermFrameKind.Modes:
                        SetModes(TermProtocol.ReadModes(payload));
                        break;
                    case TermFrameKind.Size when TermProtocol.ReadSizeOwner(payload) is { Owned: { } owned } size:
                        OwnsSize = owned;
                        Post(() => SizeChanged?.Invoke(size.Cols, size.Rows, owned));
                        break;
                    case TermFrameKind.Typing:
                        var holder = TermProtocol.ReadHolder(payload);
                        var keyboard = TermProtocol.KeyboardText(holder, heldKeyboard);
                        if (holder is { } h) heldKeyboard = h.Yours;
                        Post(() => OtherTyping?.Invoke(keyboard));
                        break;
                    case TermFrameKind.Paused when payload.Length > 0 && payload[0] != 0:
                        // From the team gateway only (M.ORCH-T935): nothing follows until the owner resumes, which clears the screen.
                        Raise("\r\n\u001b[0m\u001b[7m broadcast paused by owner \u001b[0m\r\n");
                        break;
                    case TermFrameKind.Exit:
                        var code = TermProtocol.ReadExit(payload);
                        exited = true;
                        Post(() => Exited?.Invoke(code));
                        break;
                }
            }
            return new("closed", true, live);
        }
        catch (Exception ex) when (closed || ex is IOException or ObjectDisposedException or EndOfStreamException or OperationCanceledException or TimeoutException)
        {
            return new(ex is OperationCanceledException or TimeoutException ? "the host's pipe didn't answer" : "the host closed the pipe", closed, live);
        }
        catch (Exception ex) when (ex is System.Net.WebSockets.WebSocketException or System.Net.Http.HttpRequestException
                                       or System.Security.Authentication.AuthenticationException or InvalidOperationException)
        {
            // A team gateway's link (M.ORCH-T936): unreachable, refused, or the session gone. Expected, so only said, not logged.
            return new("the gateway's stream failed: " + ex.Message, false, live);
        }
        catch (Exception ex)
        {
            OrchestratorLog.For("Terminals").Error(ex, "The relay to {Pipe:l} failed", name);
            return new("failed: " + ex.Message, false, live);
        }
        finally
        {
            lock (gate)
            {
                if (ReferenceEquals(link, p)) link = null;
            }
            try { p?.Dispose(); }
            catch (Exception) { }
        }
    }

    private void SetModes(TermModes modes)
    {
        Modes = modes;
        Post(() => ModesChanged?.Invoke(modes));
    }

    private void OnReplay(TermReplay replay)
    {
        SetModes(replay.Modes);
        Emit(replay.Data);
        if (replay.Reassert.Length > 0) Raise(Encoding.UTF8.GetString(replay.Reassert));
        // A replay that starts at a full reset (ESC c) cleared win32-input-mode again: re-asserted after it.
        Raise(Win32InputMode);
    }

    /// <summary>A replay for the sink (M.ORCH-T3457): a reattach's, or one that starts at a full reset (ESC c), resets the screen
    /// first (the reset itself is then not fed again); the modes' re-assert follows, and no win32-input-mode.</summary>
    private void OnReplay(IScreenSink screen, TermReplay replay, bool reattach)
    {
        SetModes(replay.Modes);
        ReadOnlySpan<byte> data = replay.Data;
        var startsReset = data.Length >= 2 && data[0] == 0x1b && data[1] == (byte)'c';
        Feed(screen, startsReset ? data[2..] : data, reset: reattach || startsReset);
        if (replay.Reassert.Length > 0) Feed(screen, replay.Reassert);
    }

    /// <summary>Handed each chunk of live output as it is decoded, on the reader's thread (M.ORCH-T1118: the dashboard reads
    /// Claude's usage figures off it). Never the replay, which redraws what the screen showed before. It must be cheap; what it
    /// throws is contained.</summary>
    public Action<string>? OutputTap { get; set; }

    private void Emit(ReadOnlySpan<byte> bytes, bool live = false)
    {
        if (sink is { } screen)
        {
            // The screen parses the bytes itself; text is decoded only for a tap.
            Feed(screen, bytes);
            if (live && OutputTap is { } sinkTap) Tap(sinkTap, bytes);
            return;
        }
        var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
        var n = utf8.GetChars(bytes, chars, false);
        if (n == 0) return;
        var text = new string(chars, 0, n);
        Raise(text);
        if (live && OutputTap is { } tap)
        {
            try { tap(text); }
            catch (Exception ex) { OrchestratorLog.For("Terminals").Debug("An output tap on {Pipe:l} failed: {Message:l}", name, ex.Message); }
        }
        // The CLI's own full reset (ESC c) would turn win32-input-mode off in the renderer: also when the host's read split it,
        // ESC ending one chunk and the c starting the next.
        var reset = text.Contains("\u001bc", StringComparison.Ordinal) || (escEnded && text[0] == 'c');
        escEnded = text[^1] == '\u001b';
        if (reset) Raise(Win32InputMode);
    }

    /// <summary>A sink's live output for <see cref="OutputTap"/>: decoded here, since the screen takes the bytes as they are.</summary>
    private void Tap(Action<string> tap, ReadOnlySpan<byte> bytes)
    {
        var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
        var n = utf8.GetChars(bytes, chars, false);
        if (n == 0) return;
        try { tap(new string(chars, 0, n)); }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Debug("An output tap on {Pipe:l} failed: {Message:l}", name, ex.Message); }
    }

    /// <summary>Whether the last chunk <see cref="Emit"/> decoded ended with ESC (reader thread only).</summary>
    private bool escEnded;

    /// <summary>Queues a frame for the current link (M.ORCH-T975): the writer task writes it, never the caller (the UI thread).
    /// Returns false, queueing nothing, when there is no live link to queue it for (checked and enqueued under one lock
    /// acquisition, so a link dropping in between can't produce a frame silently queued for a link that's already gone).</summary>
    private bool Send(TermFrameKind kind, ReadOnlySpan<byte> payload)
    {
        var frame = TermProtocol.Frame(kind, payload);
        lock (gate)
        {
            if (closed || link is not { } p || p is NamedPipeClientStream { IsConnected: false }) return false;
            outbox.Writer.TryWrite((p, frame));
            return true;
        }
    }

    /// <summary>Input was typed or pasted while there was no link to send it on (connecting or reconnecting, M.ORCH-T979): it
    /// was dropped, never queued, since stale keystrokes replayed into a CLI later could do anything. With a pending-input bound
    /// (M.ORCH-T2872) it is raised only when the held keys passed it, once per outage.</summary>
    public event Action? InputDropped;

    // Keys held while the link is down (M.ORCH-T2872); null when the bound is 0. 'inputGate' covers WriteInput and the flush on
    // Live, so keys typed while the held ones are being sent queue behind them, never ahead.
    private readonly PendingInput? pending = pendingInputMaxBytes > 0 ? new PendingInput(pendingInputMaxBytes) : null;
    private readonly object inputGate = new();

    /// <summary>Sends text to the CLI: the renderer's key sequences, or a paste payload (chunked, in order). With no link it is
    /// dropped and <see cref="InputDropped"/> raised (not once the connection is closed or has ended), or, with a pending-input
    /// bound, held for the next attach (and so is everything typed while anything is held). Whether there is a link is decided
    /// by <see cref="Send"/> itself, atomically with queueing (bughunt 2026-10-28): a link dropping between a separate check and
    /// the send used to let a keystroke vanish with no drop raised at all.</summary>
    public void WriteInput(string data)
    {
        // A watch-only viewer never sends input: a protocol 1 host's Hello has no flags, so it can't drop it there (bughunt 2026-10-27).
        if (string.IsNullOrEmpty(data) || !interactive) return;
        lock (inputGate)
        {
            // Held keys (or an outage that already overflowed) go first: these wait behind them.
            if (pending is { } waiting && (waiting.Any || waiting.Overflowed))
            {
                HoldInput(data);
                return;
            }
            // The first keystroke takes the keyboard (M.ORCH-T2793): the host handles frames in order, so the TakeSize lands first
            // and these keys are never dropped as another viewer's handoff.
            TakeSize();
            var at = 0;
            while (at < data.Length)
            {
                var length = Math.Min(InputChunkChars, data.Length - at);
                // Never split a surrogate pair across two frames.
                if (at + length < data.Length && char.IsHighSurrogate(data[at + length - 1])) length--;
                if (!Send(TermFrameKind.Input, Encoding.UTF8.GetBytes(data, at, length)))
                {
                    if (at > 0) InputTap?.Invoke(data[..at]);
                    if (pending is not null) HoldInput(data[at..]);
                    else if (!closed && !ended) Post(() => { if (!closed && !ended) InputDropped?.Invoke(); });
                    return;
                }
                at += length;
            }
            InputTap?.Invoke(data);
        }
    }

    /// <summary>Sends the screen's answer to a CLI query (cursor position, device attributes) as raw input (M.ORCH-T3476): only
    /// from the viewer that owns the size, so a session watched from several places answers once, and never through
    /// <see cref="TakeSize"/> or <see cref="InputTap"/>, since a hidden viewer's reply isn't anyone typing. With no link it is
    /// dropped: a late answer to a query is no answer.</summary>
    public void WriteReply(string data)
    {
        if (string.IsNullOrEmpty(data) || !interactive || !OwnsSize) return;
        lock (inputGate)
        {
            for (var at = 0; at < data.Length;)
            {
                var length = Math.Min(InputChunkChars, data.Length - at);
                if (at + length < data.Length && char.IsHighSurrogate(data[at + length - 1])) length--;
                if (!Send(TermFrameKind.Input, Encoding.UTF8.GetBytes(data, at, length))) return;
                at += length;
            }
        }
    }

    /// <summary>Under <see cref="inputGate"/>: holds keys for the next attach; past the bound says so once, in the pane too.</summary>
    private void HoldInput(string data)
    {
        if (closed || ended || pending is null) return;
        if (pending.Hold(data) != PendingInput.Outcome.Overflowed) return;
        OrchestratorLog.For("Terminals").Information("Keys typed into {Pipe:l} while its link was down passed {Bytes} bytes; dropped", name, pending.MaxBytes);
        Raise($"\r\n\u001b[33mKeys typed while reconnecting passed {pending.MaxBytes} bytes: none of them will be sent.\u001b[0m\r\n");
        Post(() => { if (!closed && !ended) InputDropped?.Invoke(); });
    }

    /// <summary>An attach reached the live stream: sends what was held while the link was down, in order, through
    /// <see cref="WriteInput"/> (anything typed meanwhile waits on the same lock, behind it).</summary>
    private void FlushPendingInput()
    {
        if (pending is null) return;
        lock (inputGate)
        {
            if (pending.Take() is { } text && !closed && !ended) WriteInput(text);
        }
    }

    /// <summary>Handed each piece of input once it is sent (M.ORCH-T1413), on the caller's thread; it must be cheap.</summary>
    public Action<string>? InputTap { get; set; }

    /// <summary>Takes the session's size for this viewer (M.ORCH-T930): a no-op when it owns it already, is read-only, or the
    /// host is protocol 1 (one viewer, which always owns it).</summary>
    public void TakeSize()
    {
        if (!MayTakeSize(OwnsSize, interactive, protocol)) return;
        Send(TermFrameKind.TakeSize, []);
    }

    /// <summary>Whether a viewer sends TakeSize, on focus or before its keys: only an interactive one that doesn't own the size, on
    /// a host that serves several viewers.</summary>
    internal static bool MayTakeSize(bool ownsSize, bool interactive, ushort protocol) =>
        !ownsSize && interactive && protocol >= TermProtocol.MultiViewer;

    /// <summary>Sends the renderer's new size to the host; a no-op for a zero size, an unchanged one, or while <see cref="SuppressResize"/> is set, and held until shown while paused.</summary>
    public void Resize(uint rows, uint columns)
    {
        if (rows == 0 || columns == 0 || SuppressResize) return;
        lock (gate)
        {
            if (this.rows == rows && cols == columns && link is not null) return;
            this.rows = rows;
            cols = columns;
            // A hidden viewer's layout mustn't resize the CLI under the shown one (M.ORCH-T1734): kept, and sent when it is shown.
            if (paused)
            {
                sizeUnsent = true;
                return;
            }
        }
        Send(TermFrameKind.Resize, TermProtocol.Size((ushort)Math.Min(columns, ushort.MaxValue), (ushort)Math.Min(rows, ushort.MaxValue)));
    }

    /// <summary>Drops the link; the host keeps running.</summary>
    public void Close()
    {
        // The writer never holds 'gate' while it writes, so this lock can't wait on a stalled write; the cancel breaks one.
        closed = true;
        pending?.Clear();
        try { sending.Cancel(); }
        catch (ObjectDisposedException) { }
        // The writer's already-broad catches (OperationCanceledException, ObjectDisposedException, ...) cover whatever this
        // disposal races with in WriteLoopAsync, so it's safe right after the cancel (bughunt 2026-10-28: previously never disposed).
        try { sending.Dispose(); }
        catch (Exception) { }
        outbox.Writer.TryComplete();
        TaskCompletionSource? room;
        lock (pendingGate) (room, roomForOutput) = (roomForOutput, null);
        room?.TrySetResult();
        lock (gate)
        {
            closed = true;
            try { link?.Dispose(); }
            catch (Exception) { }
            link = null;
        }
    }
}
