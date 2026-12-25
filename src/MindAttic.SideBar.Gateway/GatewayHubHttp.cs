using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// The hub's store operations over HTTPS, <c>POST /mesh/hub/{op}</c>, for a mesh peer's token while Tailscale is kept (M.ORCH-T5167,
/// docs/contracts/HUB_STORE.md decision 6). The caller is the roster node of the machine its token was minted for, never anything the
/// body says, and the call then runs through <see cref="GatewayHubStore.CallAsync"/> as one from that node's link does: the same
/// checks, caps, request ids and audit line. A machine the roster names no node or several for is refused.
/// </summary>
internal sealed class GatewayHubHttp(GatewayHubStore hub, Func<RosterBody?> roster, int maxRequestKb)
{
    public const string Route = HubUrlFallback.Route + "{op}";

    /// <summary>Answers <paramref name="op"/> for <paramref name="peer"/>, the token's machine: its result as JSON, or
    /// <c>{ code, error, retryAfterMs }</c>.</summary>
    public async Task<IResult> ServeAsync(string op, string peer, Stream body, CancellationToken cancel)
    {
        if (!hub.Methods.TryGetValue(HubUrlFallback.Prefix + op, out var call)) return Results.NotFound();
        try
        {
            if (roster()?.Find(peer, DateTimeOffset.UtcNow).Where(m => string.Equals(m.Machine, peer, StringComparison.OrdinalIgnoreCase)).ToList() is not [var member])
                throw new MeshStoreException(MeshStoreException.Refused, "the hub's roster doesn't take this node");
            var read = new MemoryStream();
            var buffer = new byte[16 * 1024];
            for (int n; (n = await body.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0;)
            {
                read.Write(buffer, 0, n);
                if (read.Length > maxRequestKb * 1024L)
                    throw new MeshStoreException(MeshStoreException.TooLarge, $"the params pass the hub's MeshHubMaxRequestKb ({maxRequestKb} KB)");
            }
            JsonObject? args = null;
            try
            {
                args = JsonNode.Parse(read.ToArray()) as JsonObject;
                _ = args?.Count; // a repeated name throws here
            }
            catch (Exception e) when (e is JsonException or ArgumentException) { args = null; }
            if (args is null) return Results.Text("the body isn't a JSON object", statusCode: StatusCodes.Status400BadRequest);
            // A row naming another machine is named at the top too, where the hub refuses the write and leaves its audit line.
            if (args["rows"] is JsonArray rows && rows.OfType<JsonObject>().Select(r => r["machine"]).FirstOrDefault(m => m is not null
                && !(m is JsonValue v && v.TryGetValue<string>(out var named) && string.Equals(named, member.Machine, StringComparison.OrdinalIgnoreCase))) is { } foreign)
                args["machine"] = foreign.DeepClone();
            var answer = await call(member.NodeId, args, cancel).ConfigureAwait(false);
            return Results.Text(answer?.ToJsonString() ?? "null", "application/json");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return Results.Empty; }
        catch (MeshStoreException e)
        {
            return Results.Json(new { code = e.Reason, error = e.Message, retryAfterMs = e.RetryAfterMs }, statusCode: e.Reason switch
            {
                MeshStoreException.Refused => StatusCodes.Status403Forbidden,
                MeshStoreException.TooLarge => StatusCodes.Status413PayloadTooLarge,
                MeshStoreException.Busy => StatusCodes.Status429TooManyRequests,
                MeshStoreException.Unavailable => StatusCodes.Status503ServiceUnavailable,
                _ => StatusCodes.Status409Conflict,
            });
        }
    }
}
