using System.ComponentModel;
using System.IO.Pipes;
using System.Text;
using MindAttic.SideBar.Platform.Pty;
using MindAttic.SideBar.Term;
using MindAttic.SideBar.CliHost.Replay;

namespace MindAttic.SideBar.CliHost;

/// <summary>
/// One CLI on a ConPTY and the named pipe its viewers attach to (M.ORCH-T924, promoted from the T923 prototype). Any number
/// of viewers at once (M.ORCH-T930): output goes to every one, input from interactive ones is merged and from read-only ones
/// dropped, and the size is the owner's (<see cref="ViewerPolicy"/>); the rest are told it with Size frames and letterbox.
/// When the CLI exits every viewer is sent Exit, and the host lingers (<see cref="HostOptions.Linger"/>) until a viewer has
/// seen the exit, then ends. Nothing here throws out of its thread: every failure is logged and contained.
/// </summary>
internal sealed class TermSession
{
    private static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(10);

    private readonly HostOptions options;
    private readonly HostLog log;
    private readonly object gate = new();
    private readonly object inputGate = new();
    // M.ORCH-T2199: the replay state (ring, modes, emulator), and the order output goes out in. The emulator's parse of each
    // chunk runs under it alone, so typing (which takes gate) never waits on it. Lock order: screenGate, then gate.
    private readonly object screenGate = new();
    private readonly ManualResetEventSlim done = new();
    private readonly ManualResetEventSlim exitSeen = new();

    private static readonly TimeSpan TypingThrottle = TimeSpan.FromSeconds(1);
    private const int DrainLimitMs = 100, DrainQuietMs = 20;

    // M.ORCH-T997: how long the exit waits for the output pump to reach EOF before Exit goes out.
    private const int PumpDrainMs = 5_000, PumpDrainMaxMs = 30_000, PumpQuietMs = 500;

    // bughunt 2026-10-27: once one viewer has seen the exit, how long the rest get to write theirs before the pipes go.
    private const int ExitFlushMaxMs = 5_000;

    // M.ORCH-T994: the most a Replay frame's data may take: half a viewer's backlog, leaving the rest for the live output that
    // queues behind it while it is written.
    private const int ReplayBudget = (int)(ViewerLink.MaxBacklog / 2);

    // M.ORCH-T4639: the CLI on its pseudoterminal; null until it started. With ContainTree it holds the kill-on-close Job
    // Object (M.ORCH-T1674) the CLI and everything it starts run in, until the CLI has exited (or this host goes, however it
    // goes: Windows closes the handle with the process), which ends whatever is left of the tree.
    private IPseudoTerminal? pty;

    /// <summary>The escape hatch (M.ORCH-T1674): <c>MINDATTIC_TERM_JOB=off</c> in the host's environment runs the CLI without a job.</summary>
    internal const string JobSwitch = "MINDATTIC_TERM_JOB";

    // M.ORCH-T991: the pseudoconsole's lifetime. Every resize and the close take ptyGate; the close sets ptyClosed first, and
    // the pseudoterminal's own gate keeps a resize from reaching it once closed. Never taken while holding gate.
    private readonly object ptyGate = new();
    private volatile bool ptyClosed;

    // When the pump last handed on output (Environment.TickCount64): a resize waits for a quiet gap after it (M.ORCH-T930).
    private long lastOutputTicks;
    private Thread? pump;
    private NamedPipeServerStream? firstInstance;
    private ushort cols = 120, rows = 30;
    // M.ORCH-T930: every attached viewer, and who types and owns the size. Both under gate.
    private readonly List<ViewerLink> viewers = [];
    private readonly ViewerPolicy policy = new();
    // M.ORCH-T5749: who watches the screen as text. They aren't viewers. Under gate.
    private readonly List<ScreenWatch> screenWatches = [];
    private long nextViewerId;
    private bool exited;
    private int exitCode;
    private string? title;

    // M.ORCH-T927: the late-attach replay. Fed and copied only under screenGate.
    private readonly Ring ring = new();
    private readonly ModeTracker modes = new();
    private TermModes lastModes = TermModes.CursorVisible;

    // M.ORCH-T925: the registry file and the term-session announcements.
    private Registration? registration;

    // M.ORCH-T4116: what passes through this host. The data path only adds to it; the registration reports it on its own thread.
    private readonly TermFlowMeter flow = new();

    // M.ORCH-T929: the headless emulator the exact replay is taken from; null when it couldn't start or has failed, and the
    // ring above serves alone. Fed, resized and snapshotted only under screenGate.
    private HeadlessScreen? screen;

    public TermSession(HostOptions options, HostLog log)
    {
        this.options = options;
        this.log = log;
        title = options.Title;
    }

    /// <summary>A server instance of this session's pipe: on a host started under a member's own account for a peer (hub phase 2b,
    /// M.ORCH-T1667, <see cref="HostOptions.PeerSid"/>), ACL'd to this account and that peer alone (<see cref="TermPipeAcl"/>); on
    /// every other host, <see cref="NewServer"/>'s as before.</summary>
    private NamedPipeServerStream Serve(bool firstInstance = false) =>
        TermPipeAcl.ParseSid(options.PeerSid) is { } peer ? TermPipeAcl.CreateServer(options.PipeName, peer, firstInstance) : NewServer(firstInstance);

    /// <summary>Runs until the CLI has exited and the linger is over. 0 when the CLI ran, 1 when it couldn't start, 3 when the
    /// session id is already taken by another host.</summary>
    public int Run()
    {
        var commandLine = options.CommandLine(HostOptions.FindOnPath);
        log.Write($"host start id={options.Id} pipe={options.PipeName} cwd={options.Cwd} cmd={commandLine}");

        // Claim the pipe name first: a second host with the same id must not serve the same pipe.
        try { firstInstance = Serve(firstInstance: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Write($"session id {options.Id} is taken (pipe {options.PipeName} exists): {ex.Message}; exiting");
            return 3;
        }

        // Registered once the id is ours, before the CLI starts, so a launcher waiting for the file finds it at once.
        if (options.Unlisted) log.Write("unlisted: no registry file, no term-session announcement");
        else
        {
            try { registration = new Registration(options, commandLine, cols, rows, log, flow, ViewerCount); registration.Start(); }
            catch (Exception ex) { log.Error(ex, "registering the session failed; running unregistered"); registration = null; }
        }

        StartScreen();
        var started = TryStartCli(commandLine);
        _ = Task.Run(AcceptLoopAsync);
        if (started)
        {
            // Set before WatchExit starts, so its wait for the pump never misses a pump that hasn't run yet (M.ORCH-T997).
            pump = new Thread(PumpOutput) { IsBackground = true, Name = "pty-out" };
            pump.Start();
            new Thread(WatchExit) { IsBackground = true, Name = "pty-exit" }.Start();
        }
        else new Thread(() => Linger(exitCode)) { IsBackground = true, Name = "linger" }.Start();

        done.Wait();
        EndJob();
        lock (screenGate)
        lock (gate)
        {
            foreach (var v in viewers) v.Dispose();
            viewers.Clear();
            screen?.Dispose();
            screen = null;
        }
        registration?.End();
        // The ended announcement's retries run off this thread: wait for them (bounded) before the process exits (M.ORCH-T1017).
        TermBus.WaitForRetries();
        log.Write("host exit");
        return started ? 0 : 1;
    }

    private bool TryStartCli(string commandLine)
    {
        try
        {
            StartCli(commandLine);
            return true;
        }
        catch (Exception ex)
        {
            var code = ex is Win32Exception w ? w.NativeErrorCode : -1;
            var why = code == 2 || code == 3 ? $"command not found: {commandLine}" : ex.Message;
            log.Write($"the CLI couldn't start ({why}, error {code}): {ex}");
            // The launcher freed its pseudoconsole, pipes and job itself (bughunt 2026-10-28); nothing is resized after.
            lock (ptyGate) ptyClosed = true;
            lock (screenGate)
            lock (gate)
            {
                exited = true;
                exitCode = code == 0 ? -1 : code;
                MarkExited(exitCode);
                // What a viewer that attaches is shown, so it can tell why nothing ran.
                var message = Encoding.UTF8.GetBytes($"\u001b[31mCliHost: the CLI couldn't start: {why} (error {code})\u001b[0m\r\n");
                ring.Append(message);
                FeedScreen(message);
            }
            return false;
        }
    }

    private void StartCli(string commandLine)
    {
        var contain = !string.Equals(Environment.GetEnvironmentVariable(JobSwitch)?.Trim(), "off", StringComparison.OrdinalIgnoreCase);
        if (!contain) log.Write($"no job object: {JobSwitch}=off");
        pty = PseudoTerminals.Start(new PtyStartInfo
        {
            CommandLine = commandLine,
            WorkingDirectory = options.Cwd,
            Columns = cols,
            Rows = rows,
            ContainTree = contain,
            Log = log.Write,
        });
    }

    /// <summary>Closes the CLI's job, which ends every process still in it (M.ORCH-T1674). Safe to call twice, and from any thread.</summary>
    private void EndJob()
    {
        try { pty?.KillTree(); }
        catch (Exception ex) { log.Error(ex, "closing the CLI's job object failed; contained"); }
    }

    private void PumpOutput()
    {
        var buffer = new byte[16384];
        try
        {
            int n;
            while ((n = pty!.Output.Read(buffer, 0, buffer.Length)) > 0) OnOutput(buffer.AsSpan(0, n));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        catch (Exception ex) { log.Error(ex, "the output pump failed; contained"); }
        log.Write("pty output ended");
    }

    private void OnOutput(ReadOnlySpan<byte> chunk)
    {
        flow.CliOutput(chunk.Length);
        Volatile.Write(ref lastOutputTicks, Environment.TickCount64);
        lock (screenGate)
        {
            ring.Append(chunk);
            FeedScreen(chunk);
            modes.Feed(chunk);
            var flags = modes.Flags;
            var cliTitle = modes.Title;
            lock (gate)
            {
                foreach (var watch in screenWatches) watch.Changed();
                Broadcast(TermFrameKind.Output, chunk);
                if (flags != lastModes)
                {
                    lastModes = flags;
                    Broadcast(TermFrameKind.Modes, TermProtocol.Modes(flags));
                }
                if (cliTitle is not null && cliTitle != title)
                {
                    title = cliTitle;
                    registration?.Update(s => s with { Title = cliTitle });
                    Broadcast(TermFrameKind.Title, TermProtocol.Title(cliTitle));
                }
            }
        }
    }

    private void WatchExit()
    {
        var code = -1;
        try
        {
            code = pty!.WaitForExit();
            log.Write($"cli exited code={code}");
            // Whatever the CLI left running goes with it (M.ORCH-T1674), before the pseudoconsole closes: a leftover child that
            // still held the console would keep the pump from reaching EOF.
            EndJob();
            // Closing the pseudoconsole flushes its last output; the pump keeps reading meanwhile and ends at EOF.
            ClosePty();
            WaitForPump();
        }
        catch (Exception ex) { log.Error(ex, "watching the CLI failed; contained"); }
        // Closed even when watching failed, so a resize after the exit never reaches the pseudoconsole.
        try { ClosePty(); } catch (Exception ex) { log.Error(ex, "closing the pseudoconsole failed; contained"); }
        lock (gate)
        {
            exited = true;
            exitCode = code;
            MarkExited(code);
            Broadcast(TermFrameKind.Exit, TermProtocol.Exit(code));
        }
        Linger(code);
    }

    /// <summary>Waits for the output pump to reach EOF before Exit is broadcast (M.ORCH-T997), so the CLI's last output reaches
    /// the viewers ahead of Exit and isn't lost when the host leaves. Bounded: <see cref="PumpDrainMs"/>, and on to
    /// <see cref="PumpDrainMaxMs"/> while output still flows (none for <see cref="PumpQuietMs"/> ends it).</summary>
    private void WaitForPump()
    {
        if (pump is not { } p) return;
        var start = Environment.TickCount64;
        while (!p.Join(50))
        {
            var now = Environment.TickCount64;
            if (now - start >= PumpDrainMaxMs) break;
            if (now - start >= PumpDrainMs && now - Volatile.Read(ref lastOutputTicks) >= PumpQuietMs) break;
        }
        if (p.IsAlive) log.Write($"the output pump hasn't ended {Environment.TickCount64 - start}ms after the exit; sending Exit anyway");
    }

    /// <summary>Closes the pseudoconsole once (M.ORCH-T991): under <see cref="ptyGate"/> it is marked closed first, so a resize
    /// racing the exit finds it closed. The close itself runs outside the lock: it can wait for the output pump to drain.</summary>
    private void ClosePty()
    {
        lock (ptyGate) ptyClosed = true;
        pty?.Close();
    }

    private void MarkExited(int code) =>
        registration?.Update(s => s with { State = TermSessionStates.Exited, ExitCode = code });

    private void Linger(int code)
    {
        try
        {
            log.Write($"exit code={code}; lingering up to {options.Linger.TotalSeconds:0}s for a viewer to see it");
            if (exitSeen.Wait(options.Linger))
            {
                log.Write("a viewer has seen the exit");
                // Every other viewer gets to write its Exit too, bounded, so a slow one isn't cut off before the final output
                // and the code (bughunt 2026-10-27).
                var until = Environment.TickCount64 + ExitFlushMaxMs;
                while (Environment.TickCount64 < until)
                {
                    lock (gate) { if (viewers.TrueForAll(v => v.IsClosed || v.ExitWritten)) break; }
                    Thread.Sleep(50);
                }
                // Let its writer finish the last frames before the pipe goes.
                Thread.Sleep(500);
            }
        }
        catch (Exception ex) { log.Error(ex, "lingering failed; contained"); }
        done.Set();
    }

    /// <summary>Whether this host process itself runs elevated (M.ORCH-T1656): computed once, since a process's own token
    /// elevation never changes while it runs.</summary>
    private static readonly bool IsElevated = HostPipes.IsProcessElevated();

    /// <summary>Where every pipe instance comes from (M.ORCH-T1656): today's <see cref="CurrentUserPipeFactory"/> for an
    /// unelevated host, <see cref="ElevatedPipeFactory"/> (user-only DACL, Medium label) for an elevated one. Tests replace it.</summary>
    internal IHostPipeFactory Pipes { get; init; } = HostPipes.For(IsElevated);

    private NamedPipeServerStream NewServer(bool firstInstance = false) => Pipes.Create(options.PipeName, firstInstance);

    private async Task AcceptLoopAsync()
    {
        while (!done.IsSet)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = Interlocked.Exchange(ref firstInstance, null) ?? Serve();
                await server.WaitForConnectionAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                log.Write("accept failed: " + ex.Message);
                server?.Dispose();
                await Task.Delay(500).ConfigureAwait(false);
                continue;
            }
            var connection = server;
            // M.ORCH-T2281: the id is taken here, in the order viewers connected, not once each one's Hello is read: those reads
            // run side by side, so a viewer that connected second could be numbered (and take the size) first.
            var id = Interlocked.Increment(ref nextViewerId);
            _ = Task.Run(() => ServeAsync(connection, id));
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, long id)
    {
        ViewerLink? mine = null;
        try
        {
            (TermFrameKind Kind, byte[] Payload) hello;
            using (var timeout = new CancellationTokenSource(HelloTimeout))
                hello = await TermProtocol.ReadFrameAsync(pipe, timeout.Token).ConfigureAwait(false);
            if (hello.Kind != TermFrameKind.Hello || TermProtocol.ReadViewerHello(hello.Payload) is not { } h)
            {
                log.Write($"connection dropped: it opened with {hello.Kind}, not a Hello");
                return;
            }
            var agreed = TermProtocol.Negotiate(h.Protocol);
            mine = new ViewerLink(pipe, log, flow) { Id = id, Protocol = agreed ?? TermProtocol.Version };
            mine.ExitDelivered += exitSeen.Set;
            if (agreed is null)
            {
                log.Write($"viewer speaks protocol {h.Protocol}, this host {TermProtocol.Version}: answered and closed");
                ushort c, r;
                lock (gate) { c = cols; r = rows; }
                mine.Post(TermFrameKind.Hello, TermProtocol.Hello(TermProtocol.Version, c, r));
                mine.Complete();
                await mine.Writer.ConfigureAwait(false);
                return;
            }
            if (h.Typed && agreed >= TermProtocol.ScreenTextVersion)
            {
                await AnswerTypedAsync(pipe, id, agreed.Value).ConfigureAwait(false);
                return;
            }
            if (h.ScreenText && h.WatchScreen && agreed >= TermProtocol.ScreenTextVersion)
            {
                await ServeScreenWatchAsync(pipe, id, agreed.Value, h.Cols).ConfigureAwait(false);
                return;
            }
            if (h.ScreenText && agreed >= TermProtocol.ScreenTextVersion)
            {
                await AnswerScreenTextAsync(pipe, id, agreed.Value).ConfigureAwait(false);
                return;
            }
            bool owns;
            lock (gate) owns = policy.Join(mine.Id, h.Interactive, h.Cols, h.Rows, TermProtocol.MachineOf(h.ViewerId, Environment.MachineName), h.Owner,
                person: !TermProtocol.IsSendKeys(h.ViewerId));
            log.Write($"viewer {mine.Id} connected: protocol {agreed}, {(h.Interactive ? "interactive" : "read-only")}{(h.Owner ? ", the owner's" : "")}" +
                      (h.ViewerId.Length > 0 ? $", id {TermProtocol.LogSafeId(h.ViewerId)}" : "") + (owns ? ", owns the size" : ""));
            // The owner's size first, so the replay below is taken at it. Read from the policy, not this Hello (M.ORCH-T2281): an
            // earlier-connected viewer whose Hello was read later can have taken the size since (ViewerPolicy.Join), and a
            // stale ApplySize here would resize the session to a viewer that no longer owns it.
            if (owns) ApplyOwnerSize(ownerChanged: true);
            if (Attach(mine)) _ = Task.Run(() => Nudge(mine));
            // Who holds the keyboard now (M.ORCH-T2558), so a viewer that joins mid-session shows it before anyone types.
            lock (gate)
                if (mine.Protocol >= TermProtocol.MultiViewer && policy.HolderLabel is { } holder)
                    mine.Post(TermFrameKind.Typing, TermProtocol.Holder(policy.Owner == mine.Id, holder));
            await ReadViewerAsync(pipe, mine).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or ObjectDisposedException or InvalidDataException or OperationCanceledException) { }
        catch (Exception ex) { log.Error(ex, "serving a viewer failed; contained"); }
        finally
        {
            var handOver = false;
            if (mine is not null)
            {
                long? heir;
                lock (gate)
                {
                    viewers.Remove(mine);
                    handOver = policy.Leave(mine.Id);
                    heir = policy.Owner;
                }
                log.Write($"viewer {mine.Id} detached" + (handOver ? $"; the size goes to {(heir is { } o ? "viewer " + o : "nobody")}" : ""));
            }
            mine?.Dispose();
            try { pipe.Dispose(); } catch (Exception) { }
            if (handOver)
            {
                try { ApplyOwnerSize(ownerChanged: true); }
                catch (Exception ex) { log.Error(ex, "handing the size over failed; contained"); }
            }
        }
    }

    /// <summary>Adds <paramref name="link"/> to the viewers: sends it the session so far and subscribes it to the live stream,
    /// under the locks the output pump takes, so no byte is lost or doubled between them. A protocol 2 viewer is told the
    /// size and whether it owns it before the replay, so it letterboxes before drawing. True when the replay came from the
    /// ring and wants the redraw nudge; the emulator's snapshot is exact at the session's size (M.ORCH-T929).</summary>
    private bool Attach(ViewerLink link)
    {
        lock (screenGate)
        lock (gate)
        {
            if (link.IsClosed) return false;
            // The emulator's snapshot only between escape sequences: mid-sequence (a read that ended inside one) the ring, which
            // holds its first bytes, so the live stream's next frame completes it rather than printing as text.
            var (data, reassert, exact) = ReplayScreen.Build(screen is { MidSequence: false } s ? s.Snapshot : null, ring.ToArray, modes,
                ex => StopScreen(ex, "the emulator's snapshot failed"));
            // M.ORCH-T994: a replay over the viewer's backlog would drop it on every attach, so its oldest scrollback goes.
            var fitted = ReplayScreen.Fit(data, ReplayBudget - reassert.Length);
            if (fitted.Length != data.Length)
            {
                log.Write($"viewer {link.Id}: the replay ({data.Length}B) is over {ReplayBudget}B; its oldest scrollback is left out");
                data = fitted;
            }
            var ok = link.Post(TermFrameKind.Hello, TermProtocol.Hello(link.Protocol, cols, rows))
                     && (link.Protocol < TermProtocol.MultiViewer || link.Post(TermFrameKind.Size, SizeFor(link)))
                     && link.Post(TermFrameKind.Replay, TermProtocol.Replay(cols, rows, modes.Flags, data, reassert))
                     && link.Post(TermFrameKind.Live, [])
                     && (title is null || link.Post(TermFrameKind.Title, TermProtocol.Title(title)))
                     && (!exited || link.Post(TermFrameKind.Exit, TermProtocol.Exit(exitCode)));
            if (!ok) { Drop(link); return false; }
            viewers.Add(link);
            log.Write($"viewer {link.Id} attached cols={cols} rows={rows} replay={data.Length}B from the {(exact ? "emulator" : "ring")}; {viewers.Count} viewer(s)");
            return !exact;
        }
    }

    /// <summary>Called under <see cref="gate"/>: queues a frame for every viewer, dropping any that can't take it.</summary>
    private void Broadcast(TermFrameKind kind, ReadOnlySpan<byte> payload)
    {
        for (var i = viewers.Count - 1; i >= 0; i--)
        {
            var v = viewers[i];
            if (!v.Post(kind, payload)) Drop(v);
        }
    }

    /// <summary>Called under <see cref="gate"/>: tells every viewer the session's size, and each protocol 2 one whether it owns it.</summary>
    private void BroadcastSize()
    {
        for (var i = viewers.Count - 1; i >= 0; i--)
        {
            var v = viewers[i];
            if (!v.Post(TermFrameKind.Size, SizeFor(v))) Drop(v);
        }
    }

    /// <summary>The Size frame for viewer <paramref name="v"/>: with whether it owns the size for a protocol 2 viewer. Called under <see cref="gate"/>.</summary>
    private byte[] SizeFor(ViewerLink v) =>
        v.Protocol >= TermProtocol.MultiViewer ? TermProtocol.Size(cols, rows, policy.Owner == v.Id) : TermProtocol.Size(cols, rows);

    /// <summary>Answers a screen text request (M.ORCH-T4071): the Hello, then the emulator's visible rows and whether the CLI is
    /// asking (from <see cref="TermActivity"/>), then the pipe closes. The request never joins the viewers: no replay, no size,
    /// no keyboard. With no emulator running only the Hello goes, so the viewer reads the close as no screen.</summary>
    private async Task AnswerScreenTextAsync(NamedPipeServerStream pipe, long id, ushort protocol)
    {
        using var link = new ViewerLink(pipe, log, flow) { Id = id, Protocol = protocol };
        ushort c, r;
        lock (gate) { c = cols; r = rows; }
        var text = ScreenTextNow();
        link.Post(TermFrameKind.Hello, TermProtocol.Hello(protocol, c, r));
        if (text is not null) link.Post(TermFrameKind.Screen, text.Payload());
        link.Complete();
        await link.Writer.ConfigureAwait(false);
        log.Write($"viewer {id}: screen text {(text is null ? "not available (no emulator)" : $"{text.Lines.Count} row(s)")}");
    }

    /// <summary>Serves a screen watch (M.ORCH-T5749): the Hello that says so, then the screen text at once and whenever it differs, at
    /// most <paramref name="perSecond"/> times a second, until the watcher or this host goes. Like a screen text request it never
    /// joins the viewers, and seeing the exit isn't its to do.</summary>
    private async Task ServeScreenWatchAsync(NamedPipeServerStream pipe, long id, ushort protocol, int perSecond)
    {
        async Task Send(TermFrameKind kind, byte[] payload, CancellationToken ct)
        {
            var frame = TermProtocol.Frame(kind, payload);
            await pipe.WriteAsync(frame, ct).ConfigureAwait(false);
            await pipe.FlushAsync(ct).ConfigureAwait(false);
            flow.ViewerSent(frame.Length);
        }

        using var gone = new CancellationTokenSource();
        var watch = new ScreenWatch(perSecond);
        ushort c, r;
        lock (gate) { c = cols; r = rows; screenWatches.Add(watch); }
        log.Write($"viewer {id}: watching the screen text, at most {perSecond} a second");
        var reading = Task.CompletedTask;
        try
        {
            await Send(TermFrameKind.Hello, TermScreenText.WatchReply(protocol, c, r), gone.Token).ConfigureAwait(false);
            reading = UntilGoneAsync(pipe, gone);
            // The CLI's badge can turn to asking after the output that asks, so a rewritten badge file counts as a change too.
            using var badges = ScreenWatch.OnRewrite(TermActivity.DefaultPath, watch.Changed);
            await watch.RunAsync(ScreenTextNow, text => Send(TermFrameKind.Screen, text, gone.Token), gone.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (gate) screenWatches.Remove(watch);
            await gone.CancelAsync().ConfigureAwait(false);
            await reading.ConfigureAwait(false);
        }
    }

    /// <summary>Reads <paramref name="pipe"/>, dropping what comes, until its other end closes; then cancels <paramref name="gone"/>. Never throws.</summary>
    private static async Task UntilGoneAsync(Stream pipe, CancellationTokenSource gone)
    {
        var dropped = new byte[256];
        try { while (await pipe.ReadAsync(dropped, gone.Token).ConfigureAwait(false) > 0) { } }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
        await gone.CancelAsync().ConfigureAwait(false);
    }

    /// <summary>The emulator's visible rows now, and whether the CLI is asking; null when no emulator runs.</summary>
    private TermScreenText? ScreenTextNow()
    {
        var asking = TermActivity.Read(DateTime.UtcNow).TryGetValue(options.Id, out var badge) && badge.Activity == TermActivity.Asking;
        lock (screenGate) return ScreenText(screen, asking, ex => StopScreen(ex, "the emulator's screen text failed"));
    }

    /// <summary>Answers what a person has typed (M.ORCH-T5550): the Hello, then <see cref="ViewerPolicy.Typed"/>, then the pipe
    /// closes. Like a screen text request it never joins the viewers.</summary>
    private async Task AnswerTypedAsync(NamedPipeServerStream pipe, long id, ushort protocol)
    {
        using var link = new ViewerLink(pipe, log, flow) { Id = id, Protocol = protocol };
        ushort c, r;
        TermTyped typed;
        lock (gate) { c = cols; r = rows; typed = policy.Typed; }
        link.Post(TermFrameKind.Hello, TermProtocol.Hello(protocol, c, r));
        link.Post(TermFrameKind.Typed, typed.Payload());
        link.Complete();
        await link.Writer.ConfigureAwait(false);
    }

    /// <summary>What a screen text request gets from <paramref name="screen"/>: null when it isn't running or fails
    /// (<paramref name="failed"/> is told).</summary>
    internal static TermScreenText? ScreenText(HeadlessScreen? screen, bool asking, Action<Exception> failed)
    {
        if (screen is null) return null;
        try { return new TermScreenText(asking, (ushort)screen.Cols, (ushort)screen.Rows, screen.VisibleLines()); }
        catch (Exception ex) { failed(ex); return null; }
    }

    /// <summary>Starts the headless emulator (M.ORCH-T929) at the session's size. When it can't start, the ring serves alone.</summary>
    private void StartScreen()
    {
        try
        {
            var started = new HeadlessScreen(cols, rows);
            lock (screenGate) screen = started;
            log.Write($"emulator started (libghostty-vt) {cols}x{rows}, scrollback {started.ScrollbackLines} lines");
        }
        catch (Exception ex) { log.Error(ex, "the emulator couldn't start; the replay uses the raw ring"); }
    }

    /// <summary>Feeds CLI output to the headless emulator, if it runs; a failure stops it for good. Called under <see cref="screenGate"/>.</summary>
    private void FeedScreen(ReadOnlySpan<byte> chunk)
    {
        if (screen is null) return;
        try { screen.Feed(chunk); }
        catch (Exception ex) { StopScreen(ex, "the emulator failed on output"); }
    }

    /// <summary>Called under <see cref="screenGate"/>. Drops the emulator for good: once it has missed output it can't be exact.</summary>
    private void StopScreen(Exception ex, string what)
    {
        log.Error(ex, what + "; the replay uses the raw ring from now on");
        var dead = screen;
        screen = null;
        try { dead?.Dispose(); } catch (Exception) { }
    }

    private async Task ReadViewerAsync(Stream pipe, ViewerLink link)
    {
        while (!link.IsClosed)
        {
            var (kind, payload) = await TermProtocol.ReadFrameAsync(pipe).ConfigureAwait(false);
            flow.ViewerReceived(5 + payload.Length);
            switch (kind)
            {
                case TermFrameKind.Input:
                    OnInput(link, payload);
                    break;
                case TermFrameKind.Resize when TermProtocol.ReadSize(payload) is { } size:
                    bool apply;
                    lock (gate) apply = policy.Resize(link.Id, size.Cols, size.Rows);
                    if (apply) ApplySize(size.Cols, size.Rows, ownerChanged: false);
                    break;
                case TermFrameKind.TakeSize:
                    bool took;
                    lock (gate) took = policy.TakeSize(link.Id, DateTime.UtcNow);
                    if (took)
                    {
                        log.Write($"viewer {link.Id} took the size");
                        ApplyOwnerSize(ownerChanged: true);
                    }
                    break;
                case TermFrameKind.Hello:
                    break;
                default:
                    log.Write($"ignored a {kind} frame from viewer {link.Id}");
                    break;
            }
        }
    }

    /// <summary>One Input frame (M.ORCH-T930): dropped from a read-only viewer. From an interactive one it is written to the CLI
    /// when that viewer holds the keyboard or the holder has been idle for <see cref="HostOptions.InputHandoff"/> (M.ORCH-T2558),
    /// and makes it the holder and the size's owner (its size applied first); otherwise it is dropped and the viewer is told who
    /// holds the keyboard (at most once a second). The terminal's own replies and focus reports
    /// (<see cref="AutoReplies"/>, M.ORCH-T993) are not typing: they pass only from the size's owner (or from anyone while nobody
    /// owns it), so the CLI gets one answer per query and the owner's focus, and they never move the ownership.</summary>
    private void OnInput(ViewerLink link, byte[] payload)
    {
        var typed = AutoReplies.Strip(payload, out var hasReplies);
        var verdict = new ViewerPolicy.InputVerdict(false, false);
        byte[] write;
        lock (gate)
        {
            if (!policy.IsInteractive(link.Id))
            {
                if (!link.InputDropLogged) log.Write($"viewer {link.Id} is read-only: its input is dropped");
                link.InputDropLogged = true;
                return;
            }
            if (typed.Length > 0) verdict = policy.Input(link.Id, DateTime.UtcNow, options.InputHandoff);
            if (verdict.Held)
            {
                var now = DateTime.UtcNow;
                if (link.Protocol >= TermProtocol.MultiViewer && now - link.LastTyping >= TypingThrottle)
                {
                    link.LastTyping = now;
                    if (!link.Post(TermFrameKind.Typing, TermProtocol.Holder(false, policy.HolderLabel ?? ""))) Drop(link);
                }
                // Keys from a viewer that doesn't hold the keyboard go nowhere, nor do its terminal's replies.
                return;
            }
            if (verdict.Accept) policy.Keys(link.Id, typed, DateTime.UtcNow);
            // After any typing in this frame the sender owns the size, so its replies here pass with it.
            write = !hasReplies || policy.Owner is null || policy.Owner == link.Id ? payload : typed;
        }
        if (verdict.OwnerChanged)
        {
            log.Write($"viewer {link.Id} typed: it owns the size");
            ApplyOwnerSize(ownerChanged: true);
        }
        if (write.Length > 0) WriteInput(write);
    }

    /// <summary>
    /// The redraw nudge (M.ORCH-T927), after a ring replay only: one drawn at older sizes can garble the live region, so after it the ConPTY is
    /// resized to cols-1, then back to cols. Claude Code and other TUIs repaint on a resize, so the visible screen comes out
    /// right (the dtach trick). The session's size never changes, so no Size frame is sent.
    /// </summary>
    private void Nudge(ViewerLink link)
    {
        try
        {
            Thread.Sleep(150);
            // The narrow step under ptyGate with the size it is taken from (M.ORCH-T992), so a resize can't slip in between.
            lock (ptyGate)
            {
                ushort c, r;
                lock (gate) { if (!viewers.Contains(link) || exited || ptyClosed) return; c = cols; r = rows; }
                if (c <= 1) return;
                SetPtySize((ushort)(c - 1), r);
            }
            Thread.Sleep(150);
            lock (gate) { if (exited || ptyClosed) return; }
            // Back to the session's size as it is now, whatever resizes came meanwhile.
            SyncPtySize();
        }
        catch (Exception ex) { log.Error(ex, "the redraw nudge failed; contained"); }
    }

    /// <summary>Applies the owner's wanted size (<see cref="ViewerPolicy.OwnerSize"/>). With <paramref name="ownerChanged"/>, every
    /// viewer is told the size even when it stays the same, since who owns it changed.</summary>
    private void ApplyOwnerSize(bool ownerChanged)
    {
        (ushort Cols, ushort Rows)? wanted;
        lock (gate) wanted = policy.OwnerSize;
        if (wanted is { } w) ApplySize(w.Cols, w.Rows, ownerChanged);
        else if (ownerChanged) lock (gate) BroadcastSize();
        if (ownerChanged) lock (gate) BroadcastHolder();
    }

    /// <summary>Called under <see cref="gate"/>: tells every protocol 2 viewer who holds the keyboard now (M.ORCH-T2558).</summary>
    private void BroadcastHolder()
    {
        if (policy.HolderLabel is not { } holder) return;
        for (var i = viewers.Count - 1; i >= 0; i--)
        {
            var v = viewers[i];
            if (v.Protocol >= TermProtocol.MultiViewer && !v.Post(TermFrameKind.Typing, TermProtocol.Holder(policy.Owner == v.Id, holder))) Drop(v);
        }
    }

    /// <summary>
    /// Resizes the session to <paramref name="c"/> x <paramref name="r"/> (M.ORCH-T930). Like VS Code, output the CLI already
    /// wrote is flushed to the viewers first (<see cref="DrainOutput"/>), then every viewer is sent Size before the ConPTY is
    /// resized, so a letterboxed viewer draws the old output at the old size and the repaint at the new one.
    /// </summary>
    private void ApplySize(ushort c, ushort r, bool ownerChanged)
    {
        // Capped, whatever the caller passed (the Hello's size reaches here unclamped) (bughunt 2026-10-27).
        (c, r) = ViewerPolicy.Clamp(c, r);
        bool resize;
        lock (gate) resize = c > 0 && r > 0 && !exited && !ptyClosed && (c != cols || r != rows);
        if (resize) DrainOutput();
        lock (screenGate)
        lock (gate)
        {
            resize = c > 0 && r > 0 && !exited && !ptyClosed && (c != cols || r != rows);
            if (resize)
            {
                cols = c;
                rows = r;
                registration?.Update(s => s with { Cols = c, Rows = r });
                // The emulator follows the session's size (reflowing as a terminal would), so a snapshot is taken at it.
                if (screen is not null)
                {
                    try { screen.Resize(c, r); }
                    catch (Exception ex) { StopScreen(ex, "the emulator failed to resize"); }
                }
            }
            if (resize) foreach (var watch in screenWatches) watch.Changed();
            if (resize || ownerChanged) BroadcastSize();
        }
        // Outside gate, as the prototype did: the output pump must stay free to drain the repaint the resize causes. Through the
        // sequencer (M.ORCH-T992), so two racing resizes can't reach the ConPTY in the wrong order.
        if (resize) SyncPtySize();
    }

    /// <summary>The one resize sequencer (M.ORCH-T992): under <see cref="ptyGate"/> it reads the session's size as it is now and
    /// applies it to the ConPTY. Callers change cols and rows under <see cref="gate"/> first and then call this, so whichever
    /// reaches the ConPTY last applies the latest size: the PTY always ends at the size viewers, registry and emulator have.
    /// Lock order: ptyGate, then gate.</summary>
    private void SyncPtySize()
    {
        lock (ptyGate)
        {
            ushort c, r;
            lock (gate) { c = cols; r = rows; }
            SetPtySize(c, r);
        }
    }

    /// <summary>Lets output already on its way reach the viewers before a Size frame: waits, up to <see cref="DrainLimitMs"/>, for
    /// the pump to go <see cref="DrainQuietMs"/> without output. (Peeking at the ConPTY's pipe isn't possible: the pump's blocking
    /// read holds it, and a peek waits behind that read.) Never throws.</summary>
    private void DrainOutput()
    {
        try
        {
            var until = Environment.TickCount64 + DrainLimitMs;
            while (Environment.TickCount64 < until && Environment.TickCount64 - Volatile.Read(ref lastOutputTicks) < DrainQuietMs) Thread.Sleep(5);
        }
        catch (Exception ex) { log.Error(ex, "flushing output before a resize failed; contained"); }
    }

    /// <summary>Resizes the ConPTY, never once it is closed (M.ORCH-T991): the check and the call are under <see cref="ptyGate"/>,
    /// which the close takes too. To the session's size only through <see cref="SyncPtySize"/>.</summary>
    private void SetPtySize(ushort c, ushort r)
    {
        try
        {
            lock (ptyGate)
            {
                if (ptyClosed || pty is null) return;
                try { if (pty.Resize(c, r)) log.Write($"resize {c}x{r}"); }
                catch (Win32Exception ex) { log.Write($"resize {c}x{r} failed hr=0x{ex.NativeErrorCode:x}"); }
            }
        }
        catch (Exception ex) { log.Error(ex, "resize failed; contained"); }
    }

    private void WriteInput(byte[] bytes)
    {
        lock (gate) { if (exited) return; }
        lock (inputGate)
        {
            try { pty!.Input.Write(bytes); pty.Input.Flush(); flow.CliInput(bytes.Length); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        }
    }

    /// <summary>The viewers attached now, for the registration's flow report (its own thread, never the data path).</summary>
    private int ViewerCount() { lock (gate) return viewers.Count; }

    /// <summary>Removes <paramref name="link"/> from the viewers and closes it. Called under <see cref="gate"/>.</summary>
    private void Drop(ViewerLink link)
    {
        // Its reader ends on the closed pipe, and hands the size over if it owned it (ServeAsync).
        if (viewers.Remove(link)) log.Write($"viewer {link.Id} dropped");
        link.Failed();
        link.Dispose();
    }
}
