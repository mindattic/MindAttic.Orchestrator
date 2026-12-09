using System.Text;
using System.Text.Json;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>One call to a peer's gateway: the HTTP method, the path with its query, and the body with its content type (both null
/// when it has none).</summary>
public sealed record PeerHttpRequest(string Method, string PathAndQuery, string? ContentType = null, byte[]? Body = null);

/// <summary>A peer gateway's answer: the HTTP status, and the body with its content type (both null when it has none).</summary>
public sealed record PeerHttpResponse(int Status, string? ContentType = null, byte[]? Body = null);

/// <summary>
/// Calls to a peer's gateway on a peer link's <see cref="ChannelKinds.Gateway"/> channel (M.ORCH-T4458,
/// docs/electron/mesh-transport.md section 9): each call opens its own channel, sends the request as one channel message, reads the
/// answer as one and closes it, so a link carries many at once where <see cref="PeerRpc"/>'s one rpc channel refuses a second.
/// Request and answer are each one JSON message within <see cref="ChannelOptions.MaxMessage"/> (the <c>MeshChannelMessageKb</c>
/// setting), the body base64 in it; a request too big for it isn't sent, and an answer too big for it comes back as a 502.
/// </summary>
public static class PeerHttp
{
    public const int Version = 1;

    private sealed record Message(int V, string? Method = null, string? Path = null, int Status = 0, string? ContentType = null, byte[]? Body = null);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Serves the gateway channel on <paramref name="registry"/>: <paramref name="serve"/> takes the calling peer's NodeId
    /// and the request, and its response is the answer. A request that can't be read answers 400 and a serve that throws 500.</summary>
    public static void Register(ChannelRegistry registry, Func<string, PeerHttpRequest, CancellationToken, Task<PeerHttpResponse>> serve,
        Func<string, bool>? allowed = null) =>
        registry.Register(ChannelKinds.Gateway, async (channel, cancel) =>
        {
            try
            {
                if (await channel.ReceiveAsync(cancel) is not { } bytes) return;
                var answer = await AnswerAsync(serve, channel.PeerNodeId, bytes, cancel);
                var wire = Encode(new Message(Version, Status: answer.Status, ContentType: answer.ContentType, Body: answer.Body));
                if (wire.Length > channel.MaxMessage)
                    wire = Encode(Text(502, $"the answer ({wire.Length} bytes) is larger than the channel carries ({channel.MaxMessage} bytes)"));
                await channel.SendAsync(wire, cancel);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or ObjectDisposedException) { }
        }, allowed);

    /// <summary>Sends <paramref name="request"/> to the link's peer's gateway and returns its answer, waiting at most
    /// <paramref name="timeout"/> for the channel and the answer. Throws <see cref="TimeoutException"/> past it,
    /// <see cref="ChannelRefusedException"/> or an I/O error when the channel can't be had (a peer from before the gateway channel
    /// refuses it), and <see cref="InvalidDataException"/> for a request too big for a channel message or an answer that can't be
    /// read.</summary>
    public static async Task<PeerHttpResponse> CallAsync(ChannelRegistry registry, IPeerLink link, PeerHttpRequest request, TimeSpan timeout,
        CancellationToken cancel = default)
    {
        var wire = Encode(new Message(Version, request.Method, request.PathAndQuery, ContentType: request.ContentType, Body: request.Body));
        if (wire.Length > registry.Options.MaxMessage)
            throw new InvalidDataException($"the request ({wire.Length} bytes) is larger than a channel message ({registry.Options.MaxMessage} bytes)");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(timeout);
        try
        {
            await using var channel = await registry.OpenAsync(link, ChannelKinds.Gateway, cancel: limit.Token);
            await channel.SendAsync(wire, limit.Token);
            if (await channel.ReceiveAsync(limit.Token) is not { } bytes) throw new IOException("the peer closed the gateway channel without an answer");
            if (Decode(bytes) is not { V: Version, Status: >= 100 and <= 599 } answer) throw new InvalidDataException("the peer's gateway answer can't be read");
            return new PeerHttpResponse(answer.Status, answer.ContentType, answer.Body);
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !cancel.IsCancellationRequested)
        {
            throw new TimeoutException($"the peer's gateway didn't answer {request.Method} {request.PathAndQuery} within {timeout.TotalSeconds:0.#}s");
        }
    }

    private static async Task<Message> AnswerAsync(Func<string, PeerHttpRequest, CancellationToken, Task<PeerHttpResponse>> serve,
        string peerNodeId, byte[] bytes, CancellationToken cancel)
    {
        if (Decode(bytes) is not { V: Version, Method: { Length: > 0 } method, Path: { Length: > 0 } path } request || !path.StartsWith('/'))
            return Text(400, "the request can't be read");
        try
        {
            var answer = await serve(peerNodeId, new PeerHttpRequest(method, path, request.ContentType, request.Body), cancel);
            return new Message(Version, Status: answer.Status, ContentType: answer.ContentType, Body: answer.Body);
        }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException) { return Text(500, "the call failed"); }
    }

    private static Message Text(int status, string text) => new(Version, Status: status, ContentType: "text/plain; charset=utf-8", Body: Encoding.UTF8.GetBytes(text));

    private static byte[] Encode(Message message) => JsonSerializer.SerializeToUtf8Bytes(message, Json);

    private static Message? Decode(byte[] bytes)
    {
        try { return JsonSerializer.Deserialize<Message>(bytes, Json); }
        catch (JsonException) { return null; }
    }
}
