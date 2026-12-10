using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace MindAttic.Orchestrator.Chats;

/// <summary>One open connection to ChatHost: text frames out and in.</summary>
public interface IChatHostChannel : IAsyncDisposable
{
    Task SendAsync(string text, CancellationToken cancel);

    /// <summary>The next text frame, or null once ChatHost closed the connection.</summary>
    Task<string?> ReceiveAsync(CancellationToken cancel);
}

/// <summary>Opens a connection to ChatHost; throws when ChatHost isn't running or can't be reached.</summary>
public interface IChatHostConnector
{
    /// <summary>The connection and the per-launch token its <c>session.hello</c> must carry.</summary>
    Task<(IChatHostChannel Channel, string Token)> ConnectAsync(CancellationToken cancel);
}

/// <summary>
/// ChatHost's WebSocket on this machine (UiHost and the Gateway, M.ORCH-T3711): <c>chathost.json</c> in <c>%LOCALAPPDATA%\MindAttic\Orchestrator</c> names its port and
/// path (<c>/bridge</c> when it names none), <c>chathost.token</c> beside it holds the token. The token is never logged.
/// </summary>
public sealed class ChatHostSocket(string? folder = null) : IChatHostConnector
{
    private const string DefaultPath = "/bridge";

    private readonly string folder = folder ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MindAttic", "Orchestrator");

    public async Task<(IChatHostChannel Channel, string Token)> ConnectAsync(CancellationToken cancel)
    {
        var discovery = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "chathost.json"), cancel));
        var token = (await File.ReadAllTextAsync(Path.Combine(folder, "chathost.token"), cancel)).Trim();
        if (discovery?["port"]?.GetValue<int>() is not (> 0 and var port)) throw new InvalidDataException("chathost.json names no port.");
        var path = discovery["path"] is JsonValue p && p.TryGetValue<string>(out var named) && named.Length > 0 ? named : DefaultPath;
        var socket = new ClientWebSocket();
        try
        {
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}{path}"), cancel);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
        return (new Channel(socket), token);
    }

    private sealed class Channel(ClientWebSocket socket) : IChatHostChannel
    {
        private readonly SemaphoreSlim sending = new(1, 1);

        public async Task SendAsync(string text, CancellationToken cancel)
        {
            await sending.WaitAsync(cancel);
            try
            {
                await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, cancel);
            }
            finally
            {
                sending.Release();
            }
        }

        public async Task<string?> ReceiveAsync(CancellationToken cancel)
        {
            var buffer = new byte[16 * 1024];
            using var message = new MemoryStream();
            while (true)
            {
                WebSocketReceiveResult result;
                try
                {
                    result = await socket.ReceiveAsync(buffer, cancel);
                }
                catch (WebSocketException)
                {
                    return null;
                }
                if (result.MessageType == WebSocketMessageType.Close) return null;
                message.Write(buffer, 0, result.Count);
                if (result.EndOfMessage) return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (socket.State == WebSocketState.Open)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", timeout.Token);
                }
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
            {
            }
            socket.Dispose();
            sending.Dispose();
        }
    }
}
