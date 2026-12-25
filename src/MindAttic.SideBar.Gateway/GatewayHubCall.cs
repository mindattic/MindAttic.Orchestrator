using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// <c>POST /mesh/hub-call</c> (M.ORCH-T5603, docs/contracts/HUB_STORE.md section 4): the hub's <c>store.*</c> methods for this
/// machine's processes that hold no mesh link. The body is <c>{ method, params }</c>; the answer is the method's result, or
/// <c>{ code, error, retryAfterMs }</c> with the contract's code. The hub sees this node as the caller, whoever asked here.
/// </summary>
internal static class GatewayHubCall
{
    /// <summary>What the envelope may add to params of <c>MeshHubMaxRequestKb</c>.</summary>
    private const int EnvelopeBytes = 1024;

    /// <summary>The route's way to the hub: <paramref name="hub"/> itself when the roster says this node (<paramref name="self"/>) is it,
    /// otherwise <paramref name="link"/> (<see cref="MeshConfig.HubCall"/>).</summary>
    public static Func<string, JsonObject, CancellationToken, Task<JsonNode?>> For(GatewayHubStore hub, string self, Func<RosterBody?> roster,
        Func<string, JsonNode?, CancellationToken, Task<JsonNode?>>? link, MeshHubOptions options) => (method, args, cancel) =>
    {
        if (roster()?.Member(self) is not { } here || !options.IsHub(here.Machine)) return new HubMeshStore(link, options).CallAsync(method, args, cancel);
        return hub.Methods.TryGetValue(method, out var run) ? run(self, args, cancel)
            : throw new MeshStoreException(MeshStoreException.Unavailable, $"the hub has no {method}");
    };

    /// <summary>Runs one call. The caller has already checked who may.</summary>
    public static async Task<IResult> ServeAsync(GatewayServices g, HttpRequest request, CancellationToken cancel)
    {
        if (g.HubCall is not { } send) return Results.NotFound();
        if (!request.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        try
        {
            var body = new MemoryStream();
            var buffer = new byte[16 * 1024];
            for (int n; (n = await request.Body.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0;)
            {
                body.Write(buffer, 0, n);
                if (body.Length > g.Options.MeshHub.MaxRequestKb * 1024L + EnvelopeBytes)
                    throw new MeshStoreException(MeshStoreException.TooLarge, $"the params pass MeshHubMaxRequestKb ({g.Options.MeshHub.MaxRequestKb} KB)");
            }
            if (Parse(body.ToArray()) is not { } call)
                return Results.Text($"the body isn't {{ method, params }} with a {HubGatewayCall.Prefix}* method", statusCode: StatusCodes.Status400BadRequest);
            var answer = await send(call.Method, call.Args, cancel).ConfigureAwait(false);
            return Results.Text(answer?.ToJsonString() ?? "null", "application/json");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return Results.Empty; }
        catch (MeshStoreException e) { return Error(e.Reason, e.Message, e.RetryAfterMs); }
        // A hub from before this operation answers "no such method".
        catch (PeerRpcException e) { return Error(MeshStoreException.Unavailable, $"the hub couldn't take the call: {e.Message}", null); }
    }

    /// <summary>The call in <paramref name="body"/>, or null when it isn't one or names no <c>store.*</c> method.</summary>
    internal static (string Method, JsonObject Args)? Parse(byte[] body)
    {
        try
        {
            if (JsonNode.Parse(body) is not JsonObject call || call["method"] is not JsonValue named || !named.TryGetValue<string>(out var method)
                || !method.StartsWith(HubGatewayCall.Prefix, StringComparison.Ordinal)) return null;
            var args = call["params"];
            if (args is null) return (method, new JsonObject());
            if (args is not JsonObject given) return null;
            _ = given.Count; // a repeated name throws here
            return (method, (JsonObject)given.DeepClone());
        }
        catch (Exception e) when (e is JsonException or ArgumentException) { return null; }
    }

    private static IResult Error(string code, string why, int? retryAfterMs) =>
        Results.Json(new { code, error = why, retryAfterMs }, statusCode: code switch
        {
            MeshStoreException.Refused => StatusCodes.Status403Forbidden,
            MeshStoreException.TooLarge => StatusCodes.Status413PayloadTooLarge,
            MeshStoreException.Busy => StatusCodes.Status429TooManyRequests,
            MeshStoreException.Unavailable => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status409Conflict,
        });
}
