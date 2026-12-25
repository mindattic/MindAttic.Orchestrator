using System.Text.Json;
using System.Text.Json.Nodes;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>The peer answered an rpc call with an error.</summary>
public class PeerRpcException(int code, string message) : IOException(message)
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

    /// <summary>What the peer's gateway answers a mesh peer at <c>GET /mesh/capture</c>, <c>/mesh/ui-dump</c> and
    /// <c>/mesh/ui-live</c> (M.ORCH-T4242): <c>{ png, sidebar }</c> (the PNG as base64) or <c>{ json }</c>, or <c>{ error }</c>
    /// saying why not.</summary>
    public const string Capture = "capture", UiDump = "ui-dump", UiLive = "ui-live";

    /// <summary>What the peer's gateway answers at <c>POST /mesh/join</c> (M.ORCH-T4243), with that body as its params:
    /// <c>{ peerKey }</c>, the key it minted for the caller, or <c>{ error }</c>. The link's own NodeId says who asks.</summary>
    public const string Join = "join";

    /// <summary>The node's Flow summary (M.ORCH-T4704): its <see cref="Ui.Dashboard.Flow.FlowSummary"/> as
    /// <see cref="FlowExchange.Answer"/> gives it, ids and counts only, or null when UiHost hasn't written one.</summary>
    public const string Flow = "flow";

    /// <summary>One of the node's CLIs, named by <c>id</c>, as a sidebar elsewhere asks about it (M.ORCH-T5480): its last screen lines
    /// (<c>{ lines }</c>), a Yes or No to what it asks (<c>yes</c>) and a quick reply typed into it (<c>text</c>), each <c>{ sent }</c>;
    /// or <c>{ error }</c> saying why not.</summary>
    public const string CliPeek = "cli.peek", CliAnswer = "cli.answer", CliReply = "cli.reply";

    /// <summary>A member reached as <paramref name="transport"/> (the <c>mesh.transport</c> setting) chooses, in
    /// <see cref="MeshDoctor.HealthOver"/>'s order: <paramref name="link"/> when the setting includes the MindAttic transport, then,
    /// when it includes Tailscale too and the link failed, <paramref name="tailscale"/>, whose failure then names the link's too.
    /// <c>Via</c> is <see cref="MeshDoctor.ViaLink"/> or <see cref="MeshPaths.Tailscale"/>, whichever answered last.</summary>
    public static async Task<(T? Answer, string? Error, string Via)> OverAsync<T>(string? transport,
        Func<Task<(T? Answer, string? Error)>> link, Func<Task<(T? Answer, string? Error)>> tailscale) where T : class
    {
        string? failed = null;
        foreach (var kind in Term.MeshTransportChoice.Kinds(transport))
        {
            if (kind == Term.MeshOverlayKind.MindAtticTransport)
            {
                var (answer, error) = await link().ConfigureAwait(false);
                if (answer is not null) return (answer, null, MeshDoctor.ViaLink);
                failed = error ?? "no answer over its mesh link";
            }
            else if (kind == Term.MeshOverlayKind.Tailscale)
            {
                var (answer, error) = await tailscale().ConfigureAwait(false);
                if (answer is not null || failed is null) return (answer, error, MeshPaths.Tailscale);
                return (null, $"{error}; over its mesh link: {failed}", MeshPaths.Tailscale);
            }
        }
        return (null, failed, MeshDoctor.ViaLink);
    }

    /// <summary>How a peer's gateway calls go under <paramref name="transport"/> (M.ORCH-T4465): <c>Link</c>, through this machine's
    /// own gateway and the peer's mesh link, when the setting includes the MindAttic transport; <c>Direct</c>, to the peer's own URL,
    /// when it includes Tailscale, and then a call that fails over the link is made there.</summary>
    public static (bool Link, bool Direct) HttpRoute(string? transport)
    {
        var kinds = Term.MeshTransportChoice.Kinds(transport);
        return (kinds.Contains(Term.MeshOverlayKind.MindAtticTransport), kinds.Contains(Term.MeshOverlayKind.Tailscale));
    }

    public const int InvalidRequest = -32600, MethodNotFound = -32601, InternalError = -32603;

    /// <summary>Serves the rpc channel on <paramref name="registry"/>: each of <paramref name="methods"/> takes the calling peer's
    /// NodeId and the call's params, and its result is the answer. A <see cref="ChannelRegistry.Limited"/> peer has only
    /// <see cref="Health"/> and the hub's <c>store.*</c>, which keep a kept node to its keeper's org themselves.</summary>
    public static void Register(ChannelRegistry registry, IReadOnlyDictionary<string, Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>> methods,
        Func<string, bool>? allowed = null) =>
        registry.Register(ChannelKinds.Rpc, async (channel, cancel) =>
        {
            try
            {
                while (await channel.ReceiveAsync(cancel) is { } message)
                    await channel.SendAsync(JsonSerializer.SerializeToUtf8Bytes(await AnswerAsync(registry.Limited(channel.PeerNodeId)
                        ? methods.Where(m => m.Key == Health || m.Key.StartsWith(HubGatewayCall.Prefix, StringComparison.Ordinal)).ToDictionary()
                        : methods, channel.PeerNodeId, message, cancel)), cancel);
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
        {
            if (error["data"]?["code"] is JsonValue r && r.TryGetValue<string>(out var reason))
                throw new MeshStoreException(reason, error["message"] is JsonValue sm && sm.TryGetValue<string>(out var said) ? said : reason,
                    error["data"]?["retryAfterMs"] is JsonValue ra && ra.TryGetValue<int>(out var after) ? after : null);
            throw new PeerRpcException(error["code"] is JsonValue c && c.TryGetValue<int>(out var code) ? code : InternalError,
                error["message"] is JsonValue m && m.TryGetValue<string>(out var why) ? why : "the call failed");
        }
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
        catch (MeshStoreException e)
        {
            var error = Error(id, MeshStoreException.ErrorCode, e.Message);
            error["error"]!["data"] = new JsonObject { ["code"] = e.Reason, ["retryAfterMs"] = e.RetryAfterMs };
            return error;
        }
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
