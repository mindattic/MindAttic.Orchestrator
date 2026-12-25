using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// The way a spoke's <c>store.*</c> call goes while Tailscale is kept (M.ORCH-T5167, docs/contracts/HUB_STORE.md decision 6): its mesh
/// link first, and only under <c>mesh.transport=both</c>, when there is no link or it drops, <c>POST /mesh/hub/{op}</c> on the hub's
/// recorded gateway URL with this machine's peer token. The hub's own answers and refusals are never asked again there. Under
/// <c>both</c> each call leaves one line saying which way carried it, never its params. Removed when the owner signs off the cut-over.
/// </summary>
public static class HubUrlFallback
{
    /// <summary>The route's start; the operation follows without its <c>store.</c>.</summary>
    public const string Route = "/mesh/hub/", Prefix = "store.";

    /// <summary><paramref name="link"/> with the fallback to <paramref name="hub"/>'s URL; null when there is no hub to call.
    /// <paramref name="linked"/> says whether a link to the hub is up, <paramref name="post"/> is the HTTPS call (<see cref="PostAsync"/> by default).</summary>
    public static Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>? Wrap(Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>? link,
        string? hub, Func<bool> linked, Func<OrchestratorSettings?> settings, Action<string>? log = null,
        Func<GatewayRemote, string, JsonNode?, CancellationToken, Task<JsonNode?>>? post = null) =>
        link is null || hub is null ? null : async (method, args, cancel) =>
        {
            var url = settings() is { } s && Falls(s) ? Remote(s.Gateway, hub) : null;
            if (url is null) return await link(method, args, cancel).ConfigureAwait(false);
            if (linked())
                try
                {
                    var answer = await link(method, args, cancel).ConfigureAwait(false);
                    log?.Invoke($"hub store call: {method} over the mesh link");
                    return answer;
                }
                // A write that reached the hub before its link dropped is not done twice: its request id is the same.
                catch (IOException e) when (e is not PeerRpcException) { }
            log?.Invoke($"hub store call: {method} over the hub's URL, since its link didn't carry it");
            return await (post ?? PostAsync)(url, method, args, cancel).ConfigureAwait(false);
        };

    /// <summary>The URL a call to <paramref name="hub"/> falls back to under these settings; null when it only ever goes over the link.</summary>
    public static string? UrlFor(OrchestratorSettings settings, string hub) => Falls(settings) ? Remote(settings.Gateway, hub)?.Url : null;

    private static bool Falls(OrchestratorSettings s) =>
        MeshTransportChoice.Normalize(s.Gateway.MeshTransport) == MeshTransportChoice.Both && MeshPaths.UsesTailscale(s.Gateway.MeshTransport);

    private static GatewayRemote? Remote(GatewaySettings gateway, string hub) => gateway.Remotes.FirstOrDefault(r =>
        string.Equals(r.Name, hub, StringComparison.OrdinalIgnoreCase) && GatewayRemotes.IsMeshPeer(r) && !GatewayRemotes.IsLinkOnly(r));

    private static async Task<JsonNode?> PostAsync(GatewayRemote remote, string method, JsonNode? args, CancellationToken cancel)
    {
        var (status, body) = await GatewayClient.HubStoreAsync(remote, Route + Uri.EscapeDataString(method[Prefix.Length..]), args, cancel).ConfigureAwait(false);
        return Answer(method, status, body);
    }

    /// <summary>The hub's answer to <paramref name="method"/>, or its error as the contract's code; an answer with no code (an older
    /// hub, a refused token, no connection) is <see cref="MeshStoreException.Unavailable"/>.</summary>
    internal static JsonNode? Answer(string method, int status, string body)
    {
        if (status < 0) throw new MeshStoreException(MeshStoreException.Unavailable, $"the hub couldn't be reached for {method} at its URL: {body}");
        JsonNode? answer = null;
        try { answer = JsonNode.Parse(body); }
        catch (JsonException) when (status != 200) { }
        catch (JsonException) { throw new MeshStoreException(MeshStoreException.Unavailable, $"the hub's answer to {method} at its URL isn't JSON"); }
        if (status == 200) return answer;
        if (answer is JsonObject error && error["code"] is JsonValue c && c.TryGetValue<string>(out var code))
            throw new MeshStoreException(code, error["error"] is JsonValue m && m.TryGetValue<string>(out var why) ? why : code,
                error["retryAfterMs"] is JsonValue r && r.TryGetValue<int>(out var after) ? after : null);
        throw new MeshStoreException(MeshStoreException.Unavailable, $"the hub answered {status} to {method} at its URL");
    }
}
