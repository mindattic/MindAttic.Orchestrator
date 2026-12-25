using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// What a member's own machine refuses at its gateway (M.ORCH-T5007, docs/MESH_ARCHITECTURE.md section l): nothing there is started
/// by a request, only by its own windows and CLIs, which start CLIs themselves and never through this gateway. So the routes that
/// start something answer 403 to every caller, the owner's token, a peer's and a call replayed from a mesh link alike, whatever
/// version it runs. Whose machine this is comes from <see cref="GatewayServices.Ownership"/>, asked on each request; one that can't
/// say refuses too. On the owner's own machines nothing changes.
/// </summary>
internal static partial class GatewayApp
{
    /// <summary>The routes that start something on this machine, as they are mapped, each with what it starts.</summary>
    internal static readonly IReadOnlyDictionary<string, string> StartingRoutes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["/sessions"] = "remote CLI starts",
        ["/sessions/{id}/restart"] = "remote CLI restarts",
        ["/sessions/{id}/move"] = "remote CLI restarts",
        ["/chats"] = "remote chat starts",
        [MindAttic.SideBar.Sessions.GatewayClient.AllocateRoute] = "remote /allocate",
        ["/logins/sign-in"] = "remote sign-ins",
        ["/mesh/mirror-probe"] = "remote CLI starts",
        ["/mesh/mirror-check"] = "remote checks",
        ["/mesh/store-cutover"] = "remote cutovers",
    };

    /// <summary>What a <paramref name="method"/> request to the route <paramref name="pattern"/> would start here; null when nothing.</summary>
    internal static string? Starts(string method, string? pattern) =>
        HttpMethods.IsPost(method) && pattern is not null && StartingRoutes.TryGetValue(pattern, out var what) ? what : null;

    /// <summary>Refuses <see cref="StartingRoutes"/> on a kept node. It reads the route the request matched, so no spelling of the path
    /// gets around it; a caller with no good token goes on to the route, which answers 401 without saying whose machine this is.</summary>
    private static void UseKeptNodeRefusals(WebApplication app, GatewayServices g)
    {
        app.UseRouting();
        app.Use(async (http, next) =>
        {
            if (Starts(http.Request.Method, (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText) is not { } what
                || g.Ownership().Refusal(what) is not { } why || Authenticate(http, g) is not { } who)
            {
                await next(http).ConfigureAwait(false);
                return;
            }
            var from = RemoteOf(http);
            var by = PeerOf(who) is { } peer ? $"peer {peer}: " : "";
            g.Log.Write($"{http.Request.Method} {TermProtocol.Sanitize(http.Request.Path)} for {who.Subject} {by}from {from} refused: {why}");
            g.Audit.Write(Record(g, TermGatewayAudit.Refused, who.Subject, "", "none", from, detail: by + why));
            await Results.Json(new TicketsResponse(1, $"The host refused it: {why}."), statusCode: StatusCodes.Status403Forbidden).ExecuteAsync(http).ConfigureAwait(false);
        });
    }
}
