using System.Text.Json;
using System.Text.Json.Nodes;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>The peer answered an rpc call with an error.</summary>
public sealed class PeerRpcException(int code, string message) : IOException(message)
{
    public int Code { get; } = code;
}

/// <summary>
/// Calls between nodes on a peer link's <see cref="ChannelKinds.Rpc"/> channel (M.ORCH-T4084, docs/electron/mesh-transport.md
/// section 9): JSON-RPC 2.0, one object per channel message. The serving side answers each request in turn until the caller ends
/// the channel; <see cref="CallAsync"/> opens the channel, makes one call and closes it. A link carries one rpc channel at a time,
/// so a call made while another is open on the same link is refused and the caller takes its other path.
/// </summary>
public static class PeerRpc
{
    /// <summary>What the peer's gateway answers at <c>GET /health</c>.</summary>
    public const string Health = "health";

    public const int InvalidRequest = -32600, MethodNotFound = -32601, InternalError = -32603;

    /// <summary>Serves the rpc channel on <paramref name="registry"/>: each of <paramref name="methods"/> takes the calling peer's
    /// NodeId and the call's params, and its result is the answer.</summary>
    public static void Register(ChannelRegistry registry, IReadOnlyDictionary<string, Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>> methods,
        Func<string, bool>? allowed = null) =>
        registry.Register(ChannelKinds.Rpc, async (channel, cancel) =>
        {
            try
            {
                while (await channel.ReceiveAsync(cancel) is { } message)
                    await channel.SendAsync(JsonSerializer.SerializeToUtf8Bytes(await AnswerAsync(methods, channel.PeerNodeId, message, cancel)), cancel);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or ObjectDisposedException) { }
        }, allowed);

    /// <summary>Calls <paramref name="method"/> on the link's peer and returns its result. Throws <see cref="PeerRpcException"/> when
    /// the peer answers an error, and <see cref="ChannelRefusedException"/> or an I/O error when the channel can't be had (a peer
    /// from before rpc refuses it).</summary>
    public static async Task<JsonNode?> CallAsync(ChannelRegistry registry, IPeerLink link, string method, JsonNode? args = null, CancellationToken cancel = default)
    {
        await using var channel = await registry.OpenAsync(link, ChannelKinds.Rpc, cancel: cancel);
        var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method };
        if (args is not null) request["params"] = args;
        await channel.SendAsync(JsonSerializer.SerializeToUtf8Bytes(request), cancel);
        if (await channel.ReceiveAsync(cancel) is not { } message) throw new IOException("the peer closed the rpc channel without an answer");
        if (Parse(message) is not { } answer) throw new InvalidDataException("the peer's rpc answer isn't a JSON object");
        if (answer["error"] is JsonObject error)
            throw new PeerRpcException(error["code"] is JsonValue c && c.TryGetValue<int>(out var code) ? code : InternalError,
                error["message"] is JsonValue m && m.TryGetValue<string>(out var why) ? why : "the call failed");
        return answer["result"]?.DeepClone();
    }

    private static async Task<JsonObject> AnswerAsync(IReadOnlyDictionary<string, Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>> methods,
        string peerNodeId, byte[] message, CancellationToken cancel)
    {
        var request = Parse(message);
        var id = request?["id"]?.DeepClone();
        if (request?["method"] is not JsonValue named || !named.TryGetValue<string>(out var method)) return Error(id, InvalidRequest, "no method named");
        if (!methods.TryGetValue(method, out var run)) return Error(id, MethodNotFound, "no such method");
        try { return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = await run(peerNodeId, request["params"], cancel) }; }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException) { return Error(id, InternalError, "the call failed"); }
    }

    private static JsonObject? Parse(byte[] message)
    {
        try { return JsonNode.Parse(message) as JsonObject; }
        catch (JsonException) { return null; }
    }

    private static JsonObject Error(JsonNode? id, int code, string message) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
}
