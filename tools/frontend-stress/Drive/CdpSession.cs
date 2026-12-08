using System.Collections.Concurrent;
using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace MindAttic.Orchestrator.FrontendStress.Drive;

/// <summary>One page driven over the Chromium DevTools protocol (M.ORCH-T4267): key events and evaluated script only, never
/// a frontend's own selectors, so Electron, Tauri and MAUI are driven identically.</summary>
public sealed class CdpSession : IAsyncDisposable
{
    readonly ClientWebSocket socket;
    readonly TimeSpan timeout;
    readonly CancellationTokenSource closing = new();
    readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> pending = new();
    readonly SemaphoreSlim sending = new(1, 1);
    readonly Task reading;
    int lastId;

    /// <summary>A DevTools event: its method and params.</summary>
    public event Action<string, JsonElement>? Event;

    CdpSession(ClientWebSocket socket, TimeSpan timeout)
    {
        this.socket = socket;
        this.timeout = timeout;
        reading = Task.Run(ReadAsync);
    }

    /// <summary>Connects to the first page on the loopback debugging port, asking until one is there. Null when none came
    /// within <paramref name="timeout"/> or <paramref name="gaveUp"/> said to stop. Each command then waits that long.</summary>
    public static async Task<CdpSession?> ConnectAsync(int port, TimeSpan timeout, Func<bool>? gaveUp = null, CancellationToken cancel = default)
    {
        using var http = new HttpClient { Timeout = timeout };
        var list = string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{port}/json/list");
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until && gaveUp?.Invoke() != true)
        {
            cancel.ThrowIfCancellationRequested();
            string? url = null;
            try
            {
                using var targets = JsonDocument.Parse(await http.GetStringAsync(list, cancel));
                foreach (var target in targets.RootElement.EnumerateArray())
                {
                    if (Text(target, "type") != "page" || Text(target, "url").StartsWith("devtools://", StringComparison.Ordinal)) continue;
                    url = Text(target, "webSocketDebuggerUrl");
                    break;
                }
            }
            catch (HttpRequestException) { }
            catch (JsonException) { }
            catch (TaskCanceledException) when (!cancel.IsCancellationRequested) { }

            if (!string.IsNullOrEmpty(url))
            {
                var socket = new ClientWebSocket();
                try
                {
                    await socket.ConnectAsync(new Uri(url), cancel);
                    return new CdpSession(socket, timeout);
                }
                catch (WebSocketException) { socket.Dispose(); }
            }
            await Task.Delay(100, cancel);
        }
        return null;
    }

    /// <summary>Sends one command and returns its result. Throws on the protocol's error or when no answer came in time.</summary>
    public async Task<JsonElement> SendAsync(string method, object? parameters = null)
    {
        var id = Interlocked.Increment(ref lastId);
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = answer;
        var frame = JsonSerializer.SerializeToUtf8Bytes(new { id, method, @params = parameters ?? new { } });
        await sending.WaitAsync(closing.Token);
        try { await socket.SendAsync(frame, WebSocketMessageType.Text, true, closing.Token); }
        finally { sending.Release(); }
        try { return await answer.Task.WaitAsync(timeout, closing.Token); }
        finally { pending.TryRemove(id, out _); }
    }

    /// <summary>Evaluates script in the page, awaiting a promise, and returns its value.</summary>
    public async Task<JsonElement> EvaluateAsync(string script)
    {
        var result = await SendAsync("Runtime.evaluate", new { expression = script, returnByValue = true, awaitPromise = true, userGesture = true });
        if (result.TryGetProperty("exceptionDetails", out var thrown))
            throw new InvalidOperationException($"the page's script threw: {Text(thrown, "text")}");
        return result.GetProperty("result").TryGetProperty("value", out var value) ? value : default;
    }

    /// <summary>One key pressed and released, e.g. ("Enter", "Enter", 13). Modifiers: 1 Alt, 2 Ctrl, 4 Meta, 8 Shift.</summary>
    public async Task KeyAsync(string key, string code, int virtualKey, int modifiers = 0)
    {
        await SendAsync("Input.dispatchKeyEvent", new { type = "rawKeyDown", key, code, windowsVirtualKeyCode = virtualKey, modifiers });
        await SendAsync("Input.dispatchKeyEvent", new { type = "keyUp", key, code, windowsVirtualKeyCode = virtualKey, modifiers });
    }

    /// <summary>Text typed into whatever has the focus, as a keyboard's would be.</summary>
    public Task TypeAsync(string text) => SendAsync("Input.insertText", new { text });

    async Task ReadAsync()
    {
        var buffer = new byte[1 << 16];
        using var message = new MemoryStream();
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                var read = await socket.ReceiveAsync(buffer, closing.Token);
                if (read.MessageType == WebSocketMessageType.Close) break;
                message.Write(buffer, 0, read.Count);
                if (!read.EndOfMessage) continue;

                using var document = JsonDocument.Parse(message.GetBuffer().AsMemory(0, (int)message.Length));
                message.SetLength(0);
                var root = document.RootElement;
                if (root.TryGetProperty("id", out var id))
                {
                    if (!pending.TryGetValue(id.GetInt32(), out var answer)) continue;
                    if (root.TryGetProperty("error", out var error)) answer.TrySetException(new InvalidOperationException(Text(error, "message")));
                    else answer.TrySetResult(root.TryGetProperty("result", out var result) ? result.Clone() : default);
                }
                else if (root.TryGetProperty("method", out var method))
                    Event?.Invoke(method.GetString() ?? "", root.TryGetProperty("params", out var parameters) ? parameters.Clone() : default);
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        foreach (var answer in pending.Values) answer.TrySetException(new IOException("the page's debugging connection closed"));
    }

    public async ValueTask DisposeAsync()
    {
        closing.Cancel();
        try { await reading; }
        catch (OperationCanceledException) { }
        socket.Dispose();
        closing.Dispose();
        sending.Dispose();
    }

    static string Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
}
