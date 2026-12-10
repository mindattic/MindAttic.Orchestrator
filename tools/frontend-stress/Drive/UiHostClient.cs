using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MindAttic.Orchestrator.FrontendStress.Drive;

/// <summary>The harness as a client of UiHost's /ui socket (M.ORCH-T4305, docs/electron/protocol.md): found by UiHost's
/// discovery file and the token file beside it, it says hello, calls cmd.* commands and reads whole state snapshots. It
/// offers no state.patch, so every change of a path it follows comes whole. The same kit hello reaches a ChatHost by its
/// chathost.json (M.ORCH-T4775).</summary>
public sealed class UiHostClient : IAsyncDisposable
{
    readonly ClientWebSocket socket = new();
    readonly TimeSpan timeout;
    readonly Dictionary<string, JsonNode?> state = new(StringComparer.Ordinal);
    string token = "";
    string hostName = "UiHost";
    int port;
    int lastId;

    UiHostClient(TimeSpan timeout) => this.timeout = timeout;

    /// <summary>Connects to the host <paramref name="discoveryFile"/> names and says hello, with the token of the file
    /// beside it named the same with .token for .json (uihost.token, chathost.token). Throws <see cref="IOException"/> with
    /// the reason when no <paramref name="hostName"/> is there or it refuses.</summary>
    public static async Task<UiHostClient> ConnectAsync(string discoveryFile, TimeSpan timeout, string hostName = "UiHost")
    {
        if (!File.Exists(discoveryFile)) throw new IOException($"no {hostName} is running: {discoveryFile} is not there");
        int port;
        string path;
        try
        {
            var discovery = JsonNode.Parse(File.ReadAllText(discoveryFile));
            port = discovery?["port"]?.GetValue<int>() ?? throw new IOException($"{discoveryFile} names no port");
            path = discovery["path"]?.GetValue<string>() ?? "/ui";
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            throw new IOException($"{discoveryFile}: {e.Message}");
        }
        var tokenFile = Path.ChangeExtension(Path.GetFullPath(discoveryFile), ".token");
        if (!File.Exists(tokenFile)) throw new IOException($"{tokenFile} is not there");
        var token = File.ReadAllText(tokenFile).Trim();

        var client = new UiHostClient(timeout) { token = token, hostName = hostName };
        client.port = port;
        try
        {
            using var connecting = new CancellationTokenSource(timeout);
            await client.socket.ConnectAsync(new Uri(string.Create(CultureInfo.InvariantCulture, $"ws://127.0.0.1:{port}{path}")), connecting.Token);
            await client.CallAsync("session.hello", new
            {
                token,
                protocolVersion = 1,
                client = "frontend-stress",
                clientVersion = typeof(UiHostClient).Assembly.GetName().Version?.Major.ToString(CultureInfo.InvariantCulture) ?? "",
                capabilities = new[] { "state" },
                role = "test",
            });
            return client;
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException)
        {
            await client.DisposeAsync();
            throw new IOException($"{hostName} on port {port} did not take the harness: {e.Message}");
        }
    }

    /// <summary>Calls one method and returns its result. Throws <see cref="IOException"/> with the host's message on its
    /// error, or when no answer came in time.</summary>
    public async Task<JsonNode?> CallAsync(string method, object parameters)
    {
        var id = ++lastId;
        using var sending = new CancellationTokenSource(timeout);
        await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", id, method, @params = parameters }),
            WebSocketMessageType.Text, true, sending.Token);
        var until = DateTime.UtcNow + timeout;
        while (await ReadAsync(until) is { } message)
        {
            if (message["id"] is not JsonValue answered || !answered.TryGetValue<int>(out var answeredId) || answeredId != id) continue;
            if (message["error"] is { } error) throw new IOException($"{method}: {error["message"]?.GetValue<string>()}");
            return message["result"];
        }
        throw new IOException($"{method}: {hostName} did not answer in {timeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} seconds");
    }

    /// <summary>Attaches a /term socket to one session (docs/electron/protocol.md section 6) with the launch token as its first
    /// frame, the token in no address and no message of the harness's. Throws <see cref="IOException"/> when the socket can't
    /// be opened or UiHost closes it.</summary>
    public async Task<ClientWebSocket> OpenTermAsync(string sessionId, int cols = 120, int rows = 30)
    {
        var term = new ClientWebSocket();
        try
        {
            using var connecting = new CancellationTokenSource(timeout);
            await term.ConnectAsync(new Uri(string.Create(CultureInfo.InvariantCulture, $"ws://127.0.0.1:{port}/term")), connecting.Token);
            await term.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { token, sessionId, cols, rows }), WebSocketMessageType.Text, true, connecting.Token);
            return term;
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException)
        {
            term.Dispose();
            throw new IOException($"UiHost's /term did not take the harness: {e.Message}");
        }
    }

    /// <summary>Follows <paramref name="path"/> and returns its value now.</summary>
    public async Task<JsonNode?> SubscribeAsync(string path)
    {
        await CallAsync("state.subscribe", new { paths = new[] { path } });
        return await WaitAsync(path, _ => true)
            ?? throw new IOException($"UiHost sent no {path} state in {timeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} seconds");
    }

    /// <summary>The value of a followed <paramref name="path"/> once <paramref name="reached"/> says so, or null when it
    /// did not within the timeout.</summary>
    public async Task<JsonNode?> WaitAsync(string path, Func<JsonNode, bool> reached)
    {
        var until = DateTime.UtcNow + timeout;
        do
        {
            if (state.TryGetValue(path, out var value) && value is not null && reached(value)) return value;
        }
        while (await ReadAsync(until) is not null);
        return null;
    }

    /// <summary>The next message, a snapshot kept as its path's value first. Null when none came by <paramref name="until"/>.</summary>
    async Task<JsonNode?> ReadAsync(DateTime until)
    {
        var left = until - DateTime.UtcNow;
        if (left <= TimeSpan.Zero) return null;
        using var reading = new CancellationTokenSource(left);
        var buffer = new byte[1 << 16];
        using var frame = new MemoryStream();
        try
        {
            while (true)
            {
                var read = await socket.ReceiveAsync(buffer, reading.Token);
                if (read.MessageType == WebSocketMessageType.Close)
                    throw new IOException($"{hostName} closed the connection: {socket.CloseStatusDescription}");
                frame.Write(buffer, 0, read.Count);
                if (read.EndOfMessage) break;
            }
        }
        catch (OperationCanceledException) { return null; }

        var message = JsonNode.Parse(frame.GetBuffer().AsSpan(0, (int)frame.Length));
        if (message?["method"]?.GetValue<string>() == "state.snapshot" && message["params"] is JsonObject snapshot
            && snapshot["path"]?.GetValue<string>() is { } path)
            state[path] = snapshot["value"];
        return message;
    }

    public ValueTask DisposeAsync()
    {
        socket.Dispose();
        return ValueTask.CompletedTask;
    }
}
