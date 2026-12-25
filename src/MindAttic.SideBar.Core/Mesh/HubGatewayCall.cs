using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Sessions;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// How a process without a mesh link (the daemon, UiHost, the CLI) calls the hub's <c>store.*</c> methods (M.ORCH-T5603,
/// docs/contracts/HUB_STORE.md section 4): <c>POST /mesh/hub-call</c> on this machine's own gateway, with the owner's token, which
/// forwards the call over its link. <see cref="MeshConfig.HubCall"/>'s default. The hub's errors come back as the
/// <see cref="MeshStoreException"/> the link itself would throw; a gateway that can't be asked is
/// <see cref="MeshStoreException.Unavailable"/>.
/// </summary>
public static class HubGatewayCall
{
    public const string Route = "/mesh/hub-call";

    /// <summary>The one way the route's methods start: nothing else a hub serves over rpc is reachable here.</summary>
    public const string Prefix = "store.";

    public static async Task<JsonNode?> CallAsync(string method, JsonNode? args, CancellationToken cancel)
    {
        var (status, body) = await GatewayClient.HubCallAsync(new JsonObject { ["method"] = method, ["params"] = args?.DeepClone() }, cancel).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        return Answer(method, status, body);
    }

    /// <summary>The route's answer to <paramref name="method"/>: its result, or its <c>{ code, error, retryAfterMs }</c> thrown.</summary>
    internal static JsonNode? Answer(string method, int status, string body)
    {
        if (status < 0) throw Unavailable($"this machine's gateway couldn't be asked for {method}: {body}");
        JsonNode? answer = null;
        try { answer = JsonNode.Parse(body); }
        catch (JsonException) when (status != 200) { }
        catch (JsonException) { throw Unavailable($"this machine's gateway's answer to {method} isn't JSON"); }
        if (status == 200) return answer;
        if (answer is JsonObject error && error["code"] is JsonValue c && c.TryGetValue<string>(out var code))
            throw new MeshStoreException(code, error["error"] is JsonValue m && m.TryGetValue<string>(out var why) ? why : code,
                error["retryAfterMs"] is JsonValue r && r.TryGetValue<int>(out var after) ? after : null);
        throw Unavailable(status switch
        {
            404 => $"this machine's gateway has no {Route} (it is older than this build, or this node isn't enrolled in the mesh)",
            401 or 403 => "this machine's gateway didn't accept its owner key",
            _ => $"this machine's gateway answered {status} to {method}",
        });
    }

    private static MeshStoreException Unavailable(string why) => new(MeshStoreException.Unavailable, why);
}
