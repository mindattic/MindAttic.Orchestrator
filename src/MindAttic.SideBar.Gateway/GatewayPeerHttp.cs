using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Gateway;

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
        "/branches", "/chats", "/logins",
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
        PeerHttp.Register(channels, (node, request, cancel) =>
            {
                var machine = machineOf(node);
                var kept = channels.Limited(node);
                return ServeAsync(client, g, machine, refuses(node) || (kept && channels.KeeperUnsettled(node)), kept,
                    () => machineOf(node) == machine && !refuses(node) && channels.Limited(node) == kept, request, cancel);
            },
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

    /// <summary>Whether a link with a kept node on it carries <paramref name="request"/> (M.ORCH-T5004).</summary>
    private static bool AllowsKept(PeerHttpRequest request) => MemberNodeScope.AllowsRoute(request.Method, request.PathAndQuery.Split('?', 2)[0]);

    private static async Task<PeerHttpResponse> ServeAsync(HttpClient client, GatewayServices g, string? machine, bool refused,
        bool kept, Func<bool> onRoster, PeerHttpRequest request, CancellationToken cancel)
    {
        if (machine is not { Length: > 0 } || refused) return new PeerHttpResponse(StatusCodes.Status403Forbidden);
        var who = kept ? g.MemberNodes?.Principal(machine) : new GatewayPrincipal(g.Options.Owner, GatewayScopes.Peer, DateTime.MaxValue, machine);
        if (who is null) return new PeerHttpResponse(StatusCodes.Status403Forbidden);
        if (!Allows(request.PathAndQuery) || (kept && !AllowsKept(request)))
        {
            g.Log.Write($"gateway call from peer {machine} over its link refused: {TermProtocol.Sanitize(request.Method)} {TermProtocol.Sanitize(request.PathAndQuery.Split('?', 2)[0])} isn't a route a peer calls");
            return new PeerHttpResponse(StatusCodes.Status404NotFound);
        }
        var (token, _) = g.Tokens.Issue(who.Subject, who.Scope, TokenLifetime, machine);
        using var held = g.LinkTokens.Hold(token, onRoster);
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

    /// <summary>Any method: this machine's dashboard and CLIs call a peer's gateway route over the peer's mesh link
    /// (M.ORCH-T4462), the path after <c>gw</c> being the route on the peer.</summary>
    public const string Route = "/mesh/peers/{machine}/gw/{**path}";

    /// <summary><see cref="Route"/>'s caller on a node enrolled in the mesh: <paramref name="manager"/>'s link to the machine, named
    /// through the roster's members that aren't refused; null for a machine it doesn't name, <see cref="NoPeerLinkException"/> when
    /// there's no link to it.</summary>
    public static Func<string, PeerHttpRequest, CancellationToken, Task<PeerHttpResponse?>> For(PeerConnectionManager manager)
    {
        var roster = new RosterStore(RosterStore.DefaultFile);
        return For(manager, () => roster.Roster);
    }

    public static Func<string, PeerHttpRequest, CancellationToken, Task<PeerHttpResponse?>> For(PeerConnectionManager? manager, Func<RosterBody?> roster) =>
        async (machine, request, cancel) =>
        {
            var body = roster();
            var now = DateTimeOffset.UtcNow;
            if (body?.Members.FirstOrDefault(m => string.Equals(m.Machine, machine, StringComparison.OrdinalIgnoreCase) && !body.Refuses(m.NodeId, now)) is not { } member)
                return null;
            // M.ORCH-T5004: this end refuses it too, so nothing of the call reaches a member's own machine, nor leaves one.
            if (manager?.Channels.Limited(member.NodeId) == true && !AllowsKept(request)) return new PeerHttpResponse(StatusCodes.Status403Forbidden);
            if (manager?.Link(member.NodeId) is not { } link) throw new NoPeerLinkException(machine);
            return await PeerHttp.CallAsync(manager.Channels, link, request, SessionTimings.GatewayTicketsTimeout, cancel).ConfigureAwait(false);
        };

    /// <summary>Sends the request to <paramref name="machine"/>'s gateway at <paramref name="path"/> and answers its status and body:
    /// 404 for a machine the roster doesn't name, 502 with the reason when there's no link or the call fails. The caller has already
    /// checked who may. No body is logged.</summary>
    public static async Task ServeAsync(HttpContext http, GatewayServices g, string machine, string? path)
    {
        if (g.PeerHttp is not { } call) { http.Response.StatusCode = StatusCodes.Status404NotFound; return; }
        byte[]? body = null;
        if (http.Request.ContentLength is > 0 || http.Request.Headers.TransferEncoding.Count > 0)
        {
            using var read = new MemoryStream();
            await http.Request.Body.CopyToAsync(read, http.RequestAborted).ConfigureAwait(false);
            if (read.Length > 0) body = read.ToArray();
        }
        var request = new PeerHttpRequest(http.Request.Method, "/" + path + http.Request.QueryString.Value, http.Request.ContentType, body);
        PeerHttpResponse? answer;
        try
        {
            answer = await call(machine, request, http.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is NoPeerLinkException or IOException or InvalidDataException or TimeoutException)
        {
            await Results.Text(ex.Message, statusCode: StatusCodes.Status502BadGateway).ExecuteAsync(http).ConfigureAwait(false);
            return;
        }
        if (answer is null) { http.Response.StatusCode = StatusCodes.Status404NotFound; return; }
        http.Response.StatusCode = answer.Status;
        if (answer.ContentType is { Length: > 0 } type) http.Response.ContentType = type;
        if (answer.Body is { Length: > 0 } bytes) await http.Response.Body.WriteAsync(bytes, http.RequestAborted).ConfigureAwait(false);
    }
}

/// <summary>
/// The tokens <see cref="GatewayPeerHttp"/> mints for calls arriving over a mesh link, held only while the call is replayed on
/// loopback (M.ORCH-T4462). A link's peer was authenticated by the link (its pinned certificate and the roster), and may hold no
/// key in <c>peers.json</c> at all, so a held token's peer is live while the roster still names that link's node as the machine and
/// doesn't refuse it; every other peer token is still checked against <c>peers.json</c>. Once the call ends the token is dropped,
/// and from then on it is an ordinary peer token, live only if <c>peers.json</c> says so.
/// </summary>
internal sealed class LinkPeerTokens
{
    private readonly ConcurrentDictionary<string, Func<bool>> held = new(StringComparer.Ordinal);

    public IDisposable Hold(string token, Func<bool> onRoster)
    {
        held[token] = onRoster;
        return new Release(this, token);
    }

    /// <summary>Whether a held token's peer is still on the roster; null for a token not held.</summary>
    public bool? OnRoster(string token) => held.TryGetValue(token, out var onRoster) ? onRoster() : null;

    private sealed class Release(LinkPeerTokens tokens, string token) : IDisposable
    {
        public void Dispose() => tokens.held.TryRemove(token, out _);
    }
}
