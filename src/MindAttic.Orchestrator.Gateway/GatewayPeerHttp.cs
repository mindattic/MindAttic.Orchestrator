using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Gateway;

/// <summary>
/// Serves the gateway channel on this node's mesh links (M.ORCH-T4459, <see cref="PeerHttp"/>): a call from a peer the roster names
/// is replayed against this gateway's own loopback listener with a short-lived peer token minted here for that peer's machine, so
/// the routes' own ACL, grants, masking and audit decide it as they decide a peer's call over its gateway address. Only the routes a
/// peer key may call are taken (<see cref="Allows"/>); anything else answers 404 without reaching a route. A node the roster
/// doesn't name or refuses has its channel refused. No body is logged.
/// </summary>
internal static class GatewayPeerHttp
{
    /// <summary>How long the token minted for one call lives: the route checks it as the call starts.</summary>
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(1);

    /// <summary>The routes a peer key may call, each with everything below it.</summary>
    private static readonly string[] Prefixes =
    [
        "/sessions", "/consents", "/mesh/poke", "/mesh/allocate", "/mesh/repo-pushed", "/mesh/repo-heads", "/mesh/remove",
        "/mesh/mirror-probe", "/mesh/mirror-check", "/mesh/store-status", "/mesh/store-cutover", "/mesh/db-credential", "/tickets",
        "/branches", "/chats",
    ];

    public static void Register(ChannelRegistry channels, GatewayServices g, Func<string, string?> machineOf, Func<string, bool> refuses,
        IPAddress loopback, int port, string pin)
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, cert, _, errors) => GatewayClient.PinMatches(cert, pin, errors) },
        })
        {
            BaseAddress = new UriBuilder(Uri.UriSchemeHttps, loopback.ToString(), port).Uri,
            MaxResponseContentBufferSize = channels.Options.MaxMessage,
            Timeout = Timeout.InfiniteTimeSpan,
        };
        PeerHttp.Register(channels, (node, request, cancel) => ServeAsync(client, g, machineOf(node), refuses(node), request, cancel),
            node => machineOf(node) is { Length: > 0 } && !refuses(node));
    }

    /// <summary>Whether a peer may call <paramref name="pathAndQuery"/> over its link: a path under one of <see cref="Prefixes"/>,
    /// never a session's stream (that is the term-stream channel), and nothing Kestrel would rewrite to another route (an escape,
    /// a backslash, an empty, <c>.</c> or <c>..</c> segment).</summary>
    internal static bool Allows(string pathAndQuery)
    {
        var path = pathAndQuery.Split('?', 2)[0];
        if (!path.StartsWith('/') || path.Contains('%') || path.Contains('\\')) return false;
        var segments = path[1..].Split('/');
        if (segments.Any(s => s is "" or "." or "..")) return false;
        if (segments is ["sessions", _, "stream", ..]) return false;
        return Prefixes.Any(p => path == p || path.StartsWith(p + "/", StringComparison.Ordinal));
    }

    private static async Task<PeerHttpResponse> ServeAsync(HttpClient client, GatewayServices g, string? machine, bool refused,
        PeerHttpRequest request, CancellationToken cancel)
    {
        if (machine is not { Length: > 0 } || refused) return new PeerHttpResponse(StatusCodes.Status403Forbidden);
        if (!Allows(request.PathAndQuery))
        {
            g.Log.Write($"gateway call from peer {machine} over its link refused: {TermProtocol.Sanitize(request.Method)} {TermProtocol.Sanitize(request.PathAndQuery.Split('?', 2)[0])} isn't a route a peer calls");
            return new PeerHttpResponse(StatusCodes.Status404NotFound);
        }
        var (token, _) = g.Tokens.Issue(g.Options.Owner, GatewayScopes.Peer, TokenLifetime, machine);
        using var message = new HttpRequestMessage(new HttpMethod(request.Method), request.PathAndQuery);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (request.Body is { } body)
        {
            message.Content = new ByteArrayContent(body);
            if (request.ContentType is { Length: > 0 } type && MediaTypeHeaderValue.TryParse(type, out var parsed)) message.Content.Headers.ContentType = parsed;
        }
        try
        {
            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseContentRead, cancel).ConfigureAwait(false);
            var bytes = await response.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false);
            return new PeerHttpResponse((int)response.StatusCode, response.Content.Headers.ContentType?.ToString(), bytes.Length == 0 ? null : bytes);
        }
        catch (HttpRequestException ex)
        {
            g.Log.Write($"gateway call from peer {machine} over its link failed on loopback: {ex.Message}");
            return new PeerHttpResponse(StatusCodes.Status502BadGateway);
        }
    }
}
