using System.Buffers;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace MindAttic.Orchestrator.Blazor.Host;

/// <summary>The protocol's error codes (docs/electron/protocol.md section 3).</summary>
public static class HostErrorCodes
{
    public const int Cancelled = -32800;
    public const int HostUnavailable = 1001;
    public const int NotFound = 1002;
    public const int Conflict = 1003;
    public const int Refused = 1004;
    public const int Busy = 1005;
    public const int Forbidden = 1006;
    public const int NotAvailableHere = 2000;
    public const int CommandRefused = 2001;
    public const int UnknownCommand = 2002;

    /// <summary>Client-side only: the call was not answered within <see cref="OrchestratorClientOptions.RequestTimeoutMs"/>.</summary>
    public const int Timeout = -1;
}

/// <summary>A call the host answered with an error, or that never reached it. <see cref="Exception.Message"/> is the host's plain English.</summary>
public sealed class HostCallException(int code, string message, JsonElement? data = null) : Exception(message)
{
    /// <summary>One of <see cref="HostErrorCodes"/>, or a JSON-RPC standard code.</summary>
    public int Code { get; } = code;

    /// <summary>The error's <c>data</c>, when it carried any.</summary>
    public JsonElement? ErrorData { get; } = data;

    /// <summary>A rule refused the call; the message is shown to the person as is.</summary>
    public bool Refused => Code == HostErrorCodes.Refused;
}

/// <summary>
/// The pages' client of UiHost (M.ORCH-T4204, docs/electron/protocol.md): JSON-RPC 2.0 over the socket the app's
/// <see cref="IHostLink"/> already said hello on. It reads the socket, answers calls, keeps the watched slices current in
/// <see cref="Slices"/> and hands out the host's events. When the read ends it tells the link, and on the next socket it
/// resumes every watched slice. It never sees the token and logs no frame, only method names and the host's error messages.
/// Written here until the MAUI kit has a protocol client (M.COMP-T503).
/// </summary>
public sealed class OrchestratorClient : IAsyncDisposable
{
    /// <summary>The protocol's JSON (<see cref="ContractJson"/>).</summary>
    public static JsonSerializerOptions Json => ContractJson.Options;

    private readonly IHostLink _link;
    private readonly OrchestratorClientOptions _options;
    private readonly ILogger<OrchestratorClient> _logger;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _send = new(1, 1);
    private readonly ConcurrentDictionary<long, (TaskCompletionSource<JsonNode?> Answer, WebSocket Socket)> _pending = new();
    private readonly Dictionary<string, List<Action<JsonElement>>> _handlers = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private WebSocket? _socket;
    private long _lastId;

    public OrchestratorClient(IHostLink link, SliceStore slices, OrchestratorClientOptions options, ILogger<OrchestratorClient> logger)
    {
        _link = link;
        _options = options;
        _logger = logger;
        Slices = slices;
        slices.Wanted += path => Background(SubscribeAsync([path]), "state.subscribe");
        slices.Gap += path => Background(SubscribeAsync([path]), "state.subscribe");
        slices.Unwanted += path => Background(SendAsync("state.unsubscribe", Paths([path]), default), "state.unsubscribe");
        link.Changed += OnLinkChanged;
        OnLinkChanged();
    }

    /// <summary>The slices watched now.</summary>
    public SliceStore Slices { get; }

    /// <summary>Where the connection stands.</summary>
    public ConnectionState State => _link.State;

    /// <summary>Why the last attempt failed or the host was lost.</summary>
    public string? LastError => _link.LastError;

    /// <summary>Raised on whichever thread changed <see cref="State"/>.</summary>
    public event Action? StateChanged;

    /// <summary>Watches a contract state path until the result is disposed; see <see cref="SliceStore.Watch"/>.</summary>
    public IDisposable Watch(string path, Action changed) => Slices.Watch(path, changed);

    /// <summary>A watched path's value as its contract record; default until its first snapshot.</summary>
    public T? Slice<T>(string path) => Slices.Get<T>(path);

    /// <summary>
    /// Calls a contract method with its params record and reads the result as <typeparamref name="TResult"/>. Fails with
    /// <see cref="HostCallException"/>: the host's own error, <see cref="HostErrorCodes.HostUnavailable"/> when not
    /// connected or the connection is lost first, <see cref="HostErrorCodes.Timeout"/> when it is not answered in time.
    /// </summary>
    public async Task<TResult?> CallAsync<TResult>(string method, object? parameters = null, CancellationToken cancel = default)
    {
        var result = await SendAsync(method, parameters is null ? null : JsonSerializer.SerializeToNode(parameters, parameters.GetType(), Json), cancel).ConfigureAwait(false);
        return result is null ? default : result.Deserialize<TResult>(Json);
    }

    /// <summary>Hears a host event by its contract name (no <c>event.</c> prefix) until the result is disposed.</summary>
    public IDisposable On(string name, Action<JsonElement> handler)
    {
        lock (_gate)
        {
            if (!_handlers.TryGetValue(name, out var handlers)) _handlers[name] = handlers = [];
            handlers.Add(handler);
        }
        return new Hearing(this, name, handler);
    }

    /// <summary>Hears a host event as its contract record.</summary>
    public IDisposable On<T>(string name, Action<T> handler) =>
        On(name, parameters => { if (parameters.Deserialize<T>(Json) is { } value) handler(value); });

    public ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested) return ValueTask.CompletedTask;
        _stop.Cancel();
        _link.Changed -= OnLinkChanged;
        FailPending(null);
        return ValueTask.CompletedTask;
    }

    private void OnLinkChanged()
    {
        if (_stop.IsCancellationRequested) return;
        var socket = _link.Socket;
        WebSocket? opened = null;
        WebSocket? closed = null;
        lock (_gate)
        {
            if (!ReferenceEquals(socket, _socket))
            {
                closed = _socket;
                _socket = opened = socket;
            }
        }
        if (closed is not null) FailPending(closed);
        if (opened is not null) _ = Task.Run(() => ReadAsync(opened));
        StateChanged?.Invoke();
    }

    private async Task ReadAsync(WebSocket socket)
    {
        Background(ResumeAsync(), "state.resume");
        string why;
        try
        {
            var frame = new ArrayBufferWriter<byte>();
            for (;;)
            {
                frame.ResetWrittenCount();
                ValueWebSocketReceiveResult read;
                do
                {
                    read = await socket.ReceiveAsync(frame.GetMemory(8192), _stop.Token).ConfigureAwait(false);
                    frame.Advance(read.Count);
                }
                while (!read.EndOfMessage);

                if (read.MessageType == WebSocketMessageType.Close)
                {
                    why = $"the host closed the connection ({(int?)socket.CloseStatus} {socket.CloseStatusDescription})";
                    break;
                }
                if (read.MessageType == WebSocketMessageType.Text) Dispatch(frame.WrittenSpan);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException or IOException or InvalidOperationException)
        {
            why = e.Message;
        }

        if (_stop.IsCancellationRequested) return;
        FailPending(socket);
        _link.Dropped(socket, why);
    }

    private void Dispatch(ReadOnlySpan<byte> frame)
    {
        JsonObject? message;
        try
        {
            message = JsonNode.Parse(frame) as JsonObject;
        }
        catch (JsonException)
        {
            message = null;
        }
        if (message is null)
        {
            _logger.LogWarning("A frame from the host was not a JSON object; dropped.");
            return;
        }

        try
        {
            if (message["method"] is JsonValue methodValue)
            {
                Notified(methodValue.GetValue<string>(), message["params"] as JsonObject);
                return;
            }
            if (message["id"] is not JsonValue idValue || !idValue.TryGetValue<long>(out var id) || !_pending.TryRemove(id, out var call)) return;
            if (message["error"] is JsonObject error)
            {
                call.Answer.TrySetException(new HostCallException(
                    error["code"]?.GetValue<int>() ?? 0,
                    error["message"]?.GetValue<string>() ?? "The host answered with an error.",
                    error["data"] is { } data ? JsonSerializer.SerializeToElement(data) : null));
                return;
            }
            var result = message["result"];
            message.Remove("result");
            call.Answer.TrySetResult(result);
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or JsonException)
        {
            _logger.LogWarning("A frame from the host was not of the protocol's shape ({Why}); dropped.", e.Message);
        }
    }

    private void Notified(string method, JsonObject? parameters)
    {
        if (parameters is null) return;
        switch (method)
        {
            case "state.snapshot":
                var value = parameters["value"];
                parameters.Remove("value");
                Slices.Snapshot(parameters["path"]!.GetValue<string>(), parameters["epoch"]!.GetValue<string>(), parameters["seq"]!.GetValue<long>(), value);
                _logger.LogInformation("Slice {Path} received (seq {Seq}).", parameters["path"]!.GetValue<string>(), parameters["seq"]!.GetValue<long>());
                break;
            case "state.patch":
                Slices.Patch(parameters["path"]!.GetValue<string>(), parameters["seq"]!.GetValue<long>(), parameters["ops"] as JsonArray ?? []);
                break;
            case var _ when method.StartsWith("event.", StringComparison.Ordinal):
                Action<JsonElement>[] handlers;
                lock (_gate) handlers = _handlers.TryGetValue(method["event.".Length..], out var found) ? [.. found] : [];
                if (handlers.Length == 0) break;
                var element = JsonSerializer.SerializeToElement(parameters);
                foreach (var handler in handlers) handler(element);
                break;
        }
    }

    private async Task<JsonNode?> SendAsync(string method, JsonNode? parameters, CancellationToken cancel)
    {
        var socket = _socket;
        if (socket is null || _stop.IsCancellationRequested)
            throw new HostCallException(HostErrorCodes.HostUnavailable, "Not connected to UiHost.");

        var id = Interlocked.Increment(ref _lastId);
        var answer = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = (answer, socket);
        try
        {
            var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
            if (parameters is not null) request["params"] = parameters;
            await WriteAsync(socket, request).ConfigureAwait(false);
            return await answer.Task.WaitAsync(TimeSpan.FromMilliseconds(_options.RequestTimeoutMs), cancel).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Background(CancelAsync(socket, id), "$/cancel");
            throw new HostCallException(HostErrorCodes.Timeout, $"{method} was not answered in {_options.RequestTimeoutMs} ms.");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Background(CancelAsync(socket, id), "$/cancel");
            throw;
        }
        catch (Exception e) when (e is WebSocketException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
            throw new HostCallException(HostErrorCodes.HostUnavailable, "The connection to UiHost was lost.");
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private Task CancelAsync(WebSocket socket, long id) =>
        WriteAsync(socket, new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "$/cancel", ["params"] = new JsonObject { ["id"] = id } });

    private async Task WriteAsync(WebSocket socket, JsonObject message)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message);
        await _send.WaitAsync(_stop.Token).ConfigureAwait(false);
        try
        {
            await socket.SendAsync(bytes, WebSocketMessageType.Text, true, _stop.Token).ConfigureAwait(false);
        }
        finally
        {
            _send.Release();
        }
    }

    private Task SubscribeAsync(IReadOnlyList<string> paths) => SendAsync("state.subscribe", Paths(paths), default);

    /// <summary>On a new socket: the slices held are resumed from their seq, the rest subscribed afresh.</summary>
    private async Task ResumeAsync()
    {
        var paths = Slices.Paths;
        if (paths.Count == 0) return;
        var seqs = Slices.Seqs;
        var epoch = Slices.Epoch;
        try
        {
            if (epoch is not null && seqs.Count > 0)
            {
                var held = new JsonObject();
                foreach (var (path, seq) in seqs) held[path] = seq;
                await SendAsync("state.resume", new JsonObject { ["epoch"] = epoch, ["paths"] = held }, default).ConfigureAwait(false);
                paths = [.. paths.Except(seqs.Keys, StringComparer.Ordinal)];
            }
            if (paths.Count > 0) await SubscribeAsync(paths).ConfigureAwait(false);
        }
        catch (HostCallException e) when (e.Code != HostErrorCodes.HostUnavailable)
        {
            _logger.LogWarning("Resuming the slices failed ({Why}); subscribing each afresh.", e.Message);
            foreach (var path in Slices.Paths) Background(SubscribeAsync([path]), "state.subscribe");
        }
    }

    private void FailPending(WebSocket? socket)
    {
        foreach (var (id, call) in _pending)
        {
            if (socket is not null && !ReferenceEquals(call.Socket, socket)) continue;
            if (_pending.TryRemove(id, out _))
                call.Answer.TrySetException(new HostCallException(HostErrorCodes.HostUnavailable, "The connection to UiHost was lost."));
        }
    }

    private void Background(Task task, string what) =>
        task.ContinueWith(
            done => _logger.LogDebug("{What} failed: {Why}", what, done.Exception!.GetBaseException().Message),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    private static JsonObject Paths(IReadOnlyList<string> paths) =>
        new() { ["paths"] = new JsonArray([.. paths.Select(path => (JsonNode)path)]) };

    private void Unhear(string name, Action<JsonElement> handler)
    {
        lock (_gate)
        {
            if (_handlers.TryGetValue(name, out var handlers) && handlers.Remove(handler) && handlers.Count == 0) _handlers.Remove(name);
        }
    }

    private sealed class Hearing(OrchestratorClient client, string name, Action<JsonElement> handler) : IDisposable
    {
        public void Dispose() => client.Unhear(name, handler);
    }
}
