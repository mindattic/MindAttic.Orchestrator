using System.Buffers;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using MindAttic.Orchestrator.Client;
using MindAttic.Orchestrator.Client.Term;

namespace MindAttic.Orchestrator.Client.Hosting;

/// <summary>Where the app stands with UiHost.</summary>
public enum HostState
{
    /// <summary>Not asked to connect yet.</summary>
    Idle,
    /// <summary>Looking for a running UiHost or starting one.</summary>
    Starting,
    /// <summary>Connected: <c>session.hello</c> was answered.</summary>
    Running,
    /// <summary>UiHost went away; waiting to find or start it again.</summary>
    Restarting,
    /// <summary>UiHost can't be found or keeps exiting; nothing more is tried.</summary>
    Down,
}

/// <summary>
/// The app's connection to UiHost (M.ORCH-T4203, docs/electron/maui.md): reuses a running one from its discovery file when
/// its hello answers, else starts the exe detached with a fresh token, and finds or starts it again with backoff when its
/// process goes away, as the Electron kit's supervisor does with <c>outlivesUi</c>. The token is held here and nowhere
/// else: it is not logged, not in the socket's address and not readable from this class, which sends it in the hello and in a
/// terminal stream's first frame (<see cref="OpenTermAsync"/>). Disposing closes the socket and
/// stops no host. It is the pages' <see cref="IHostLink"/> (M.ORCH-T4204): their client reads the socket hello was answered
/// on, and when that read ends while UiHost's process lives the host is found again the same way.
/// </summary>
public sealed class HostConnection(BackendOptions options, ILogger<HostConnection> logger) : IAsyncDisposable, IHostLink
{
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private readonly List<long> _exits = [];
    private Task? _run;
    private ClientWebSocket? _socket;
    private string? _token;
    private TaskCompletionSource<string>? _dropped;
    private Action? _changed;

    /// <summary>The state now.</summary>
    public HostState State { get; private set; } = HostState.Idle;

    /// <summary>The UiHost connected to, while <see cref="State"/> is <see cref="HostState.Running"/>.</summary>
    public HostEndpoint? Endpoint { get; private set; }

    /// <summary>Why the last attempt failed or the host was lost; never holds the token.</summary>
    public string? LastError { get; private set; }

    /// <summary>The capabilities offered in <c>session.hello</c>; set before <see cref="Start"/>.</summary>
    public IReadOnlyList<string> Capabilities { get; set; } = ["cancel", "state", "state.patch", "state.resume", "events"];

    /// <summary>Raised on whichever thread changed the state.</summary>
    public event Action<HostState>? StateChanged;

    ConnectionState IHostLink.State => State switch
    {
        HostState.Running => ConnectionState.Connected,
        HostState.Restarting => ConnectionState.Reconnecting,
        HostState.Down => ConnectionState.Down,
        _ => ConnectionState.Connecting,
    };

    WebSocket? IHostLink.Socket => State == HostState.Running ? _socket : null;

    event Action? IHostLink.Changed
    {
        add => _changed += value;
        remove => _changed -= value;
    }

    void IHostLink.Dropped(WebSocket socket, string why)
    {
        if (ReferenceEquals(socket, _socket)) _dropped?.TrySetResult(why);
    }

    /// <summary>Starts finding or starting UiHost in the background; a second call does nothing.</summary>
    public void Start()
    {
        lock (_gate) _run ??= Task.Run(() => RunAsync(_stop.Token));
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        Task? run;
        lock (_gate) run = _run;
        if (run is not null) await run.ConfigureAwait(false);
        DropSocket();
        _stop.Dispose();
    }

    private async Task RunAsync(CancellationToken stop)
    {
        SetState(HostState.Starting);
        while (!stop.IsCancellationRequested)
        {
            string how;
            try
            {
                var dropped = _dropped = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                var endpoint = await LaunchAsync(stop).ConfigureAwait(false);
                Endpoint = endpoint;
                LastError = null;
                SetState(HostState.Running);
                string? closed = null;
                while (closed is null && HostDiscovery.IsProcessAlive(endpoint.Pid))
                {
                    var wait = Task.Delay(options.WatchIntervalMs, stop);
                    if (await Task.WhenAny(dropped.Task, wait).ConfigureAwait(false) == wait) await wait.ConfigureAwait(false);
                    else closed = await dropped.Task.ConfigureAwait(false);
                }
                how = closed is null ? "its process is gone" : $"its socket closed ({closed})";
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (FileNotFoundException e)
            {
                Fail(e.Message);
                return;
            }
            catch (Exception e)
            {
                how = e.Message;
            }

            Endpoint = null;
            DropSocket();
            LastError = how;
            var now = Environment.TickCount64;
            _exits.RemoveAll(at => now - at >= options.CrashLoopWindowMs);
            _exits.Add(now);
            if (_exits.Count > options.CrashLoopMaxRestarts)
            {
                Fail($"UiHost was lost ({how}) {_exits.Count} times in {options.CrashLoopWindowMs / 1000} s; not restarting it.");
                return;
            }

            var delay = options.BackoffDelayMs(_exits.Count, Random.Shared.NextDouble());
            logger.LogWarning("UiHost was lost ({How}); trying again in {Delay} ms.", how, delay);
            SetState(HostState.Restarting);
            try
            {
                await Task.Delay(delay, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task<HostEndpoint> LaunchAsync(CancellationToken stop)
    {
        var found = HostDiscovery.Read(options.DiscoveryFolder);
        if (found.Ok)
        {
            try
            {
                await HelloAsync(found.Endpoint!, found.Token!, stop).ConfigureAwait(false);
                logger.LogInformation("Reusing {Host} {Version} (pid {Pid}).", found.Endpoint!.Host, found.Endpoint.HostVersion, found.Endpoint.Pid);
                return found.Endpoint;
            }
            catch (Exception e) when (!stop.IsCancellationRequested)
            {
                logger.LogInformation("Not reusing a UiHost: hello to port {Port} failed: {Why}.", found.Endpoint!.Port, e.Message);
            }
        }
        else
        {
            logger.LogInformation("Not reusing a UiHost: {Why}.", found.Reason);
        }

#if DEBUG
        const bool debugFirst = true;
#else
        const bool debugFirst = false;
#endif
        var exe = HostDiscovery.LocateExe(HostDiscovery.ExeCandidates(
            AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), Environment.GetEnvironmentVariable(BackendOptions.ExeEnvVar), debugFirst));
        logger.LogInformation("Starting {Exe}.", exe);

        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        var hash = HostDiscovery.TokenHash(token);
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe)! };
        start.Environment[BackendOptions.TokenEnvVar] = token;
        start.Environment.Remove(BackendOptions.PortEnvVar);
        using var child = Process.Start(start) ?? throw new InvalidOperationException("UiHost could not start.");

        var deadline = Environment.TickCount64 + options.DiscoveryTimeoutMs;
        try
        {
            for (;;)
            {
                var written = HostDiscovery.Read(options.DiscoveryFolder);
                if (written.Ok && written.Endpoint!.Pid == child.Id && HostDiscovery.HashesEqual(written.Endpoint.TokenHash, hash))
                {
                    await HelloAsync(written.Endpoint, token, stop).ConfigureAwait(false);
                    logger.LogInformation("{Host} is listening on 127.0.0.1:{Port} (pid {Pid}).", written.Endpoint.Host, written.Endpoint.Port, written.Endpoint.Pid);
                    return written.Endpoint;
                }
                if (child.HasExited)
                    throw new InvalidOperationException($"UiHost exited before it was ready (code {child.ExitCode}).");
                if (Environment.TickCount64 >= deadline)
                    throw new TimeoutException("UiHost did not write its discovery file in time.");
                await Task.Delay(options.DiscoveryPollMs, stop).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is TimeoutException or WebSocketException)
        {
            try { if (!child.HasExited) child.Kill(); } catch (InvalidOperationException) { }
            throw;
        }
    }

    /// <summary>Opens the host's socket and sends <c>session.hello</c> with the token; keeps the socket when it is answered.</summary>
    private async Task HelloAsync(HostEndpoint endpoint, string token, CancellationToken stop)
    {
        var socket = await OpenHelloAsync(options, Capabilities, endpoint, token, stop).ConfigureAwait(false);
        DropSocket();
        _socket = socket;
        _token = token;
    }

    /// <summary>
    /// Opens <paramref name="endpoint"/>'s socket and sends <c>session.hello</c> with the token; answers the socket once the
    /// hello is answered. Throws <see cref="TimeoutException"/> past <see cref="BackendOptions.HelloTimeoutMs"/>.
    /// </summary>
    internal static async Task<ClientWebSocket> OpenHelloAsync(BackendOptions options, IReadOnlyList<string> capabilities, HostEndpoint endpoint, string token, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(options.HelloTimeoutMs);
        var socket = new ClientWebSocket();
        try
        {
            await socket.ConnectAsync(endpoint.SocketUri, timeout.Token).ConfigureAwait(false);
            var hello = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 0,
                ["method"] = "session.hello",
                ["params"] = new JsonObject
                {
                    ["protocolVersion"] = BackendOptions.ProtocolVersion,
                    ["token"] = token,
                    ["client"] = options.Client,
                    ["clientVersion"] = (Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly()).GetName().Version?.ToString(3) ?? "0.0.0",
                    ["role"] = options.Role,
                    ["capabilities"] = new JsonArray([.. capabilities.Select(c => (JsonNode)c)]),
                },
            };
            await socket.SendAsync(Encoding.UTF8.GetBytes(hello.ToJsonString()), WebSocketMessageType.Text, true, timeout.Token).ConfigureAwait(false);

            var frame = new ArrayBufferWriter<byte>();
            for (;;)
            {
                var read = await socket.ReceiveAsync(frame.GetMemory(4096), timeout.Token).ConfigureAwait(false);
                if (read.MessageType == WebSocketMessageType.Close)
                    throw new WebSocketException($"the host closed the connection during hello ({(int?)socket.CloseStatus} {socket.CloseStatusDescription})");
                frame.Advance(read.Count);
                if (read.EndOfMessage) break;
            }
            using var answer = JsonDocument.Parse(frame.WrittenMemory);
            if (!answer.RootElement.TryGetProperty("result", out var result)
                || !result.TryGetProperty("protocolVersion", out var version) || version.GetInt32() != BackendOptions.ProtocolVersion)
                throw new WebSocketException("the host refused session.hello");
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            socket.Dispose();
            throw new TimeoutException($"session.hello was not answered in {options.HelloTimeoutMs} ms");
        }
        catch
        {
            socket.Dispose();
            throw;
        }
        return socket;
    }

    /// <summary>
    /// Opens the connected UiHost's <c>/term</c> for one session (M.ORCH-T4362, docs/electron/protocol.md section 6) and sends
    /// its first frame, <c>{ token, sessionId, cols, rows }</c>, here, so the token goes nowhere else. Subscribe to the
    /// stream, then start it; a refusal (4400, 4401, 4404, 4408) is its <see cref="TermStream.Closed"/>. Throws when UiHost
    /// is not connected (a frontend's 1013) or its socket can't be opened.
    /// </summary>
    public async Task<TermStream> OpenTermAsync(string sessionId, int cols, int rows, CancellationToken cancel = default)
    {
        if (string.IsNullOrEmpty(sessionId) || sessionId.Length > TermStream.MaxSessionIdLength) throw new ArgumentException("A terminal stream needs a session id.", nameof(sessionId));
        if (!TermStream.IsSize(cols)) throw new ArgumentOutOfRangeException(nameof(cols));
        if (!TermStream.IsSize(rows)) throw new ArgumentOutOfRangeException(nameof(rows));
        var endpoint = Endpoint;
        var token = _token;
        if (State != HostState.Running || endpoint is null || token is null) throw new InvalidOperationException("UiHost is not connected.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel, _stop.Token);
        timeout.CancelAfter(options.HelloTimeoutMs);
        var socket = new ClientWebSocket();
        try
        {
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{endpoint.Port}{TermStream.Path}"), timeout.Token).ConfigureAwait(false);
            var first = new JsonObject { ["token"] = token, ["sessionId"] = sessionId, ["cols"] = cols, ["rows"] = rows };
            await socket.SendAsync(Encoding.UTF8.GetBytes(first.ToJsonString()), WebSocketMessageType.Text, true, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested && !_stop.IsCancellationRequested)
        {
            socket.Dispose();
            throw new TimeoutException($"UiHost's terminal socket did not open in {options.HelloTimeoutMs} ms");
        }
        catch
        {
            socket.Dispose();
            throw;
        }
        logger.LogInformation("Terminal stream opened for session {Session} ({Cols}x{Rows}).", sessionId, cols, rows);
        return new TermStream(socket);
    }

    private void DropSocket()
    {
        _token = null;
        Interlocked.Exchange(ref _socket, null)?.Dispose();
    }

    private void Fail(string why)
    {
        LastError = why;
        Endpoint = null;
        DropSocket();
        logger.LogError("{Why}", why);
        SetState(HostState.Down);
    }

    private void SetState(HostState state)
    {
        if (state == State) return;
        State = state;
        StateChanged?.Invoke(state);
        _changed?.Invoke();
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
