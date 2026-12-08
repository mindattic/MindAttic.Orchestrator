using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using MindAttic.Orchestrator.Blazor.Host;
using MindAttic.Orchestrator.Maui.Hosting;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Blazor.Tests.Hosting;

/// <summary>
/// <see cref="HostConnection"/> against a fake UiHost on loopback (M.ORCH-T4287). Every test points
/// <c>MINDATTIC_UIHOST_EXE</c> at a file that does not exist, so no real UiHost is ever started.
/// </summary>
[TestFixture]
[NonParallelizable]
public class HostConnectionTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private FakeUiHost _host = null!;
    private Logs _logs = null!;
    private string? _exeBefore;

    [SetUp]
    public void SetUp()
    {
        _host = new FakeUiHost();
        _logs = new Logs();
        _exeBefore = Environment.GetEnvironmentVariable(BackendOptions.ExeEnvVar);
        Environment.SetEnvironmentVariable(BackendOptions.ExeEnvVar, Path.Combine(_host.Folder, "no-such-uihost.exe"));
    }

    [TearDown]
    public async Task TearDown()
    {
        Environment.SetEnvironmentVariable(BackendOptions.ExeEnvVar, _exeBefore);
        await _host.DisposeAsync();
    }

    private HostConnection Connection(Func<BackendOptions, BackendOptions>? change = null)
    {
        var options = new BackendOptions
        {
            DiscoveryFolder = _host.Folder,
            HelloTimeoutMs = 3_000,
            WatchIntervalMs = 100,
            BackoffInitialMs = 10,
            BackoffMaxMs = 20,
            BackoffJitter = 0,
        };
        return new HostConnection(change?.Invoke(options) ?? options, _logs);
    }

    private static async Task WaitForAsync(HostConnection connection, HostState state)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(HostState now) { if (now == state) reached.TrySetResult(); }
        connection.StateChanged += OnChanged;
        try
        {
            if (connection.State != state) await reached.Task.WaitAsync(Patience);
        }
        finally
        {
            connection.StateChanged -= OnChanged;
        }
    }

    /// <summary>Reports the current socket dropped and waits for the next one.</summary>
    private static async Task DropAndReconnectAsync(IHostLink link, string why)
    {
        var dropped = link.Socket!;
        var again = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged() { if (link.Socket is { } socket && !ReferenceEquals(socket, dropped)) again.TrySetResult(); }
        link.Changed += OnChanged;
        try
        {
            link.Dropped(dropped, why);
            await again.Task.WaitAsync(Patience);
        }
        finally
        {
            link.Changed -= OnChanged;
        }
    }

    [Test]
    public async Task Start_reuses_a_live_host_whose_hello_answers()
    {
        await using var connection = Connection();
        IHostLink link = connection;

        connection.Start();
        await WaitForAsync(connection, HostState.Running);

        Assert.Multiple(() =>
        {
            Assert.That(connection.Endpoint!.Port, Is.EqualTo(_host.Port));
            Assert.That(connection.Endpoint.Pid, Is.EqualTo(Environment.ProcessId));
            Assert.That(connection.LastError, Is.Null);
            Assert.That(link.State, Is.EqualTo(ConnectionState.Connected));
            Assert.That(link.Socket?.State, Is.EqualTo(WebSocketState.Open));
            Assert.That(_host.Hellos, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task Hello_is_the_first_frame_with_the_token_the_protocol_the_role_and_the_capabilities()
    {
        await using var connection = Connection();

        connection.Start();
        await WaitForAsync(connection, HostState.Running);

        Assert.That(_host.Hellos.TryPeek(out var hello), Is.True);
        var parameters = hello.GetProperty("params");
        Assert.Multiple(() =>
        {
            Assert.That(hello.GetProperty("method").GetString(), Is.EqualTo("session.hello"));
            Assert.That(parameters.GetProperty("token").GetString(), Is.EqualTo(_host.Token));
            Assert.That(parameters.GetProperty("protocolVersion").GetInt32(), Is.EqualTo(BackendOptions.ProtocolVersion));
            Assert.That(parameters.GetProperty("role").GetString(), Is.EqualTo(BackendOptions.Role));
            Assert.That(parameters.GetProperty("client").GetString(), Is.EqualTo(BackendOptions.Client));
            Assert.That(parameters.GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()),
                Is.EquivalentTo(new[] { "cancel", "state", "state.patch", "state.resume", "events" }));
            Assert.That(_host.Paths, Is.All.EqualTo(FakeUiHost.SocketPath), "the token is not in the socket's address");
        });
    }

    [Test]
    public async Task A_second_Start_does_nothing()
    {
        await using var connection = Connection();

        connection.Start();
        connection.Start();
        await WaitForAsync(connection, HostState.Running);
        await Task.Delay(300);

        Assert.That(_host.Hellos, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task With_no_host_to_reuse_and_no_exe_it_is_Down_and_names_where_it_searched()
    {
        File.Delete(Path.Combine(_host.Folder, BackendOptions.DiscoveryFileName));
        await using var connection = Connection();
        IHostLink link = connection;

        connection.Start();
        await WaitForAsync(connection, HostState.Down);

        Assert.Multiple(() =>
        {
            Assert.That(connection.Endpoint, Is.Null);
            Assert.That(connection.LastError, Does.Contain("no-such-uihost.exe"));
            Assert.That(link.State, Is.EqualTo(ConnectionState.Down));
            Assert.That(link.Socket, Is.Null);
            Assert.That(_host.Hellos, Is.Empty);
        });
    }

    [Test]
    public async Task A_host_that_refuses_hello_is_not_reused()
    {
        _host.AnswerHello = false;
        await using var connection = Connection();

        connection.Start();
        await WaitForAsync(connection, HostState.Down);

        Assert.Multiple(() =>
        {
            Assert.That(_host.Hellos, Has.Count.EqualTo(1));
            Assert.That(connection.Endpoint, Is.Null);
        });
    }

    [Test]
    public async Task A_host_that_never_answers_hello_times_out_and_is_not_reused()
    {
        _host.Silent = true;
        await using var connection = Connection(options => options with { HelloTimeoutMs = 200 });

        connection.Start();
        await WaitForAsync(connection, HostState.Down);

        Assert.That(_logs.Lines, Has.Some.Contain("200 ms"));
    }

    [Test]
    public async Task A_dropped_socket_while_the_process_lives_is_connected_again()
    {
        await using var connection = Connection();
        IHostLink link = connection;
        var states = new ConcurrentQueue<HostState>();
        connection.StateChanged += states.Enqueue;
        connection.Start();
        await WaitForAsync(connection, HostState.Running);

        await DropAndReconnectAsync(link, "the test closed it");

        Assert.Multiple(() =>
        {
            Assert.That(states, Is.EqualTo(new[] { HostState.Starting, HostState.Running, HostState.Restarting, HostState.Running }));
            Assert.That(_host.Hellos, Has.Count.EqualTo(2));
            Assert.That(link.Socket!.State, Is.EqualTo(WebSocketState.Open));
            Assert.That(connection.LastError, Is.Null);
            Assert.That(_logs.Lines, Has.Some.Contain("the test closed it"));
        });
    }

    [Test]
    public async Task Dropped_for_a_socket_that_is_not_the_current_one_is_ignored()
    {
        await using var connection = Connection();
        IHostLink link = connection;
        connection.Start();
        await WaitForAsync(connection, HostState.Running);
        using var stale = new ClientWebSocket();

        link.Dropped(stale, "stale");
        await Task.Delay(400);

        Assert.Multiple(() =>
        {
            Assert.That(connection.State, Is.EqualTo(HostState.Running));
            Assert.That(_host.Hellos, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task More_losses_than_the_limit_in_the_window_stop_the_retries()
    {
        await using var connection = Connection(options => options with { CrashLoopMaxRestarts = 1 });
        IHostLink link = connection;
        connection.Start();
        await WaitForAsync(connection, HostState.Running);

        await DropAndReconnectAsync(link, "first");
        link.Dropped(link.Socket!, "second");
        await WaitForAsync(connection, HostState.Down);

        Assert.That(connection.LastError, Does.Contain("not restarting"));
    }

    [Test]
    public async Task The_token_is_in_no_log_line_and_no_error()
    {
        await using (var connection = Connection())
        {
            IHostLink link = connection;
            connection.Start();
            await WaitForAsync(connection, HostState.Running);
            await DropAndReconnectAsync(link, "dropped");
            Assert.That(connection.LastError ?? "", Does.Not.Contain(_host.Token));
        }

        Assert.That(_logs.Lines, Is.Not.Empty);
        Assert.That(_logs.Lines, Has.None.Contain(_host.Token));
    }

    [Test]
    public async Task Disposing_closes_the_socket_and_leaves_the_host_listening()
    {
        var connection = Connection();
        IHostLink link = connection;
        connection.Start();
        await WaitForAsync(connection, HostState.Running);
        var socket = link.Socket!;

        await connection.DisposeAsync();

        Assert.That(socket.State, Is.Not.EqualTo(WebSocketState.Open));
        await using var second = Connection();
        second.Start();
        await WaitForAsync(second, HostState.Running);
        Assert.That(_host.Hellos, Has.Count.EqualTo(2));
    }

    private sealed class Logs : ILogger<HostConnection>
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public IReadOnlyCollection<string> Lines => _lines;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _lines.Enqueue(formatter(state, exception) + exception);
    }

    /// <summary>A loopback WebSocket listener with UiHost's discovery and token files, naming this process as the host.</summary>
    private sealed class FakeUiHost : IAsyncDisposable
    {
        public const string SocketPath = "/ui";

        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _stop = new();
        private readonly ConcurrentBag<WebSocket> _sockets = [];

        public FakeUiHost()
        {
            using (var probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                Port = ((IPEndPoint)probe.LocalEndpoint).Port;
            }
            _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
            _listener.Start();
            File.WriteAllText(Path.Combine(Folder, BackendOptions.TokenFileName), Token);
            File.WriteAllText(Path.Combine(Folder, BackendOptions.DiscoveryFileName), JsonSerializer.Serialize(new
            {
                protocolVersion = BackendOptions.ProtocolVersion,
                minProtocolVersion = BackendOptions.ProtocolVersion,
                pid = Environment.ProcessId,
                port = Port,
                path = SocketPath,
                host = "UiHost",
                hostVersion = "v0",
                epoch = "e1",
                tokenHash = HostDiscovery.TokenHash(Token),
            }));
            _ = AcceptAsync();
        }

        public string Folder { get; } = Directory.CreateTempSubdirectory("maui-host-").FullName;

        public string Token { get; } = "fake-token-" + Guid.NewGuid().ToString("N");

        public int Port { get; }

        /// <summary>Every first frame received.</summary>
        public ConcurrentQueue<JsonElement> Hellos { get; } = new();

        /// <summary>The path and query of every socket opened.</summary>
        public ConcurrentQueue<string> Paths { get; } = new();

        /// <summary>False: hello is answered by closing with 4401.</summary>
        public bool AnswerHello { get; set; } = true;

        /// <summary>True: hello is read and never answered.</summary>
        public bool Silent { get; set; }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _listener.Close();
            foreach (var socket in _sockets) socket.Abort();
            await Task.Delay(50);
            try { Directory.Delete(Folder, recursive: true); } catch (IOException) { }
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var context = await _listener.GetContextAsync();
                    if (!context.Request.IsWebSocketRequest)
                    {
                        context.Response.StatusCode = 400;
                        context.Response.Close();
                        continue;
                    }
                    Paths.Enqueue(context.Request.Url!.PathAndQuery);
                    var socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
                    _sockets.Add(socket);
                    _ = ServeAsync(socket);
                }
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
            }
        }

        private async Task ServeAsync(WebSocket socket)
        {
            var buffer = new ArraySegment<byte>(new byte[16 * 1024]);
            try
            {
                var first = await socket.ReceiveAsync(buffer, _stop.Token);
                using (var hello = JsonDocument.Parse(buffer.AsMemory(0, first.Count)))
                    Hellos.Enqueue(hello.RootElement.Clone());

                if (!AnswerHello)
                {
                    await socket.CloseAsync((WebSocketCloseStatus)4401, "wrong token", _stop.Token);
                    return;
                }
                if (!Silent)
                {
                    var answer = JsonSerializer.Serialize(new
                    {
                        jsonrpc = "2.0",
                        id = 0,
                        result = new { protocolVersion = BackendOptions.ProtocolVersion, host = "UiHost", hostVersion = "v0", pid = Environment.ProcessId, capabilities = Array.Empty<string>(), sessionId = "s1" },
                    });
                    await socket.SendAsync(Encoding.UTF8.GetBytes(answer), WebSocketMessageType.Text, true, _stop.Token);
                }
                while (socket.State == WebSocketState.Open)
                {
                    if ((await socket.ReceiveAsync(buffer, _stop.Token)).MessageType == WebSocketMessageType.Close) break;
                }
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }
    }
}
