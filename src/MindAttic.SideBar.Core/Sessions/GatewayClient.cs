using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Sessions;

/// <summary>A session as a teammate's gateway lists it (<c>GET /sessions</c>, M.ORCH-T933).</summary>
public sealed record RemoteSessionInfo
{
    /// <summary>The session id the gateway knows it by.</summary>
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    /// <summary>The tab title, when it has one.</summary>
    [JsonPropertyName("title")] public string? Title { get; init; }
    /// <summary>The email of the login its CLI runs on.</summary>
    [JsonPropertyName("login")] public string? Login { get; init; }
    /// <summary>The repo it works in.</summary>
    [JsonPropertyName("repo")] public string? Repo { get; init; }
    /// <summary>Terminal width in columns.</summary>
    [JsonPropertyName("cols")] public int Cols { get; init; }
    /// <summary>Terminal height in rows.</summary>
    [JsonPropertyName("rows")] public int Rows { get; init; }
    /// <summary>Its lifecycle state as the gateway names it (running, exited, ...).</summary>
    [JsonPropertyName("state")] public string? State { get; init; }
    /// <summary>The process exit code once it has exited; null while it runs.</summary>
    [JsonPropertyName("exitCode")] public int? ExitCode { get; init; }
    /// <summary>When the session started (UTC).</summary>
    [JsonPropertyName("startedUtc")] public DateTime StartedUtc { get; init; }
    /// <summary>The gateway wire-protocol version the session speaks.</summary>
    [JsonPropertyName("protocol")] public int Protocol { get; init; }

    /// <summary><c>watch</c> or <c>interact</c>: the most this caller may do with it (the grant and the token's scope).</summary>
    [JsonPropertyName("access")] public string? Access { get; init; }

    /// <summary>The remote's Launcher menu pane, not a CLI it opened (M.ORCH-T1256); false for an older gateway that doesn't send it.</summary>
    [JsonPropertyName("isMenu")] public bool IsMenu { get; init; }

    /// <summary>Hub phase 2 (M.ORCH-T1641): the org member whose login the CLI runs on, on a host with member sessions on; else null.</summary>
    [JsonPropertyName("owner")] public string? Owner { get; init; }

    /// <summary>Hub phase 2: an interact grant on it that waits on its owner's consent (ask, pending or denied); null otherwise.</summary>
    [JsonPropertyName("consent")] public string? Consent { get; init; }

    /// <summary>Busy, idle or asking, as its machine's dashboard badges it (M.ORCH-T2816, <see cref="Term.TermActivity"/>); null
    /// while unknown there, or from an older gateway that doesn't send it: unknown, never idle.</summary>
    [JsonPropertyName("activity")] public string? Activity { get; init; }

    /// <summary>Its running subagents, sent with <see cref="Activity"/>; null with it.</summary>
    [JsonPropertyName("subagents")] public int? Subagents { get; init; }

    /// <summary>The agent state behind the badge (M.ORCH-T2833): the agent its CLI runs as; null while unknown there, with no
    /// badge, or from an older gateway that doesn't send it.</summary>
    [JsonPropertyName("agent")] public string? Agent { get; init; }
    /// <summary>Its claude.exe process id on its machine; null as <see cref="Agent"/> is.</summary>
    [JsonPropertyName("cliPid")] public int? CliPid { get; init; }
    /// <summary>The model its CLI runs; null as <see cref="Agent"/> is.</summary>
    [JsonPropertyName("model")] public string? Model { get; init; }
    /// <summary>The ticket it works, masked as its title is; null as <see cref="Agent"/> is.</summary>
    [JsonPropertyName("ticket")] public string? Ticket { get; init; }
    /// <summary>How full its context is, in percent; null as <see cref="Agent"/> is.</summary>
    [JsonPropertyName("contextPercent")] public double? ContextPercent { get; init; }

    /// <summary>Held by the pace gate (M.ORCH-T3515): <see cref="Activity"/> then reads busy, for an older reader; null otherwise
    /// or from an older gateway.</summary>
    [JsonPropertyName("paced")] public bool? Paced { get; init; }
    /// <summary>With <see cref="Paced"/>, when its login's paced window resets (UTC); null when not known.</summary>
    [JsonPropertyName("pacedUntil")] public DateTime? PacedUntilUtc { get; init; }

    /// <summary>What it asks while <see cref="Activity"/> reads asking (M.ORCH-T3496), masked by its gateway; untrusted, plain text
    /// only; null otherwise or from an older gateway.</summary>
    [JsonPropertyName("askingText")] public string? AskingText { get; init; }
    /// <summary>Which question that is (M.ORCH-T5571), sent back with an answer to it; null as <see cref="AskingText"/> is.</summary>
    [JsonPropertyName("askingId")] public string? AskingId { get; init; }

    /// <summary>The name its tab was given on its machine (M.ORCH-T2795), masked as its title is; null when it has none.</summary>
    [JsonPropertyName("tabName")] public string? TabName { get; init; }
    /// <summary>The CLI provider its tab runs (M.ORCH-T3551); null when its tab names none, or from an older gateway (Claude).</summary>
    [JsonPropertyName("provider")] public string? Provider { get; init; }
}

/// <summary>A consent request waiting on this member as a session owner (<c>GET /consents</c>, hub phase 2, M.ORCH-T1641).</summary>
public sealed record RemoteConsent
{
    /// <summary>The consent request id, the handle for approving or denying it.</summary>
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    /// <summary>The session the viewer wants to interact with.</summary>
    [JsonPropertyName("session")] public string Session { get; init; } = "";
    /// <summary>The member asking for interact access.</summary>
    [JsonPropertyName("viewer")] public string Viewer { get; init; } = "";
    /// <summary>The member whose session it is, and who must answer.</summary>
    [JsonPropertyName("owner")] public string Owner { get; init; } = "";
    /// <summary>When the viewer asked (UTC).</summary>
    [JsonPropertyName("askedUtc")] public DateTime AskedUtc { get; init; }
    /// <summary>When the request lapses if unanswered (UTC).</summary>
    [JsonPropertyName("deadlineUtc")] public DateTime DeadlineUtc { get; init; }
}

/// <summary>What a remote start on a mesh peer came to (M.ORCH-T2715): its exit code and line, and the session, agent and CliHost pid
/// the peer started when it named them, and whether it took the opening prompt (an older peer never says so).</summary>
public sealed record PeerStart(int ExitCode, string Output, string? Session = null, string? Agent = null, int? Pid = null, bool Prompted = false);

/// <summary>What one look at a gateway found: its sessions, or why it couldn't be read (offline, refused, no token).</summary>
public sealed record GatewayListing(bool Online, IReadOnlyList<RemoteSessionInfo> Sessions, string? Problem)
{
    /// <summary>Not <see cref="Online"/> because the mesh doesn't let this machine and that one talk: one's roster doesn't name the
    /// other, or refuses it (M.ORCH-T5572). Asking again doesn't change it.</summary>
    public bool Refused { get; init; }

    /// <summary>A listing for a gateway that couldn't be read, with no sessions and <paramref name="problem"/> saying why.</summary>
    public static GatewayListing Offline(string problem) => new(false, [], problem);
}

/// <summary>
/// A client of one teammate's gateway (M.ORCH-T936): lists its sessions and opens a session's stream as a frame
/// <see cref="Stream"/> for a RelayConnection. TLS is checked against the remote's pin (the certificate's SHA-256) when it has
/// one, else by Windows as usual. The token goes only in the <c>Authorization</c> header and is never logged.
/// <see cref="ListAsync"/> never throws; <see cref="ConnectAsync"/> throws when the stream can't be opened, which a
/// RelayConnection contains.
/// </summary>
public sealed partial class GatewayClient : IDisposable
{
    /// <summary>How long a look at <c>/sessions</c> may take before the gateway counts as offline.</summary>
    public static TimeSpan ListTimeout => SessionTimings.GatewayListTimeout;

    /// <summary>How long opening a stream may take.</summary>
    public static TimeSpan ConnectTimeout => SessionTimings.GatewayConnectTimeout;

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private readonly HttpClient http;
    private volatile string? token;
    private readonly string? pin;
    private readonly string? ownerKey;
    private readonly string? memberKey;
    private volatile string? peerKey;
    private readonly SemaphoreSlim minting = new(1, 1);
    private volatile string? mintProblem;

    /// <summary>Why a remote at a Tailscale address is not dialled (M.ORCH-T4441).</summary>
    private const string TailscaleRefused = "its URL is a Tailscale address, and this node forbids Tailscale (MeshForbidTailscale)";

    private readonly Func<GatewayRemote?>? latest;
    private readonly Action? peerKeyRefused;
    private readonly Flow.FlowCounter? flow;

    /// <summary>Whether this is a mesh peer's remote, whose calls go over its link when <c>mesh.transport</c> says so (M.ORCH-T4465).</summary>
    private readonly bool linkPeer;

    /// <summary>Whether this mesh peer is reached only over its link (<see cref="GatewayRemote.Link"/>, M.ORCH-T4558): no URL, pin or
    /// peer key, so its calls never go to a URL of its own.</summary>
    private readonly bool linkOnly;

    /// <summary>Whether <see cref="token"/> is this machine's own gateway's, so calls go over the peer's link.</summary>
    private volatile bool tokenIsLocal;

    /// <summary>This machine's own gateway (<see cref="LocalRemote"/>), and the client calling the peer's own URL when a call over the
    /// link fails under <c>both</c>; each made when first needed.</summary>
    private volatile GatewayClient? local, direct;
    private readonly object clients = new();

    /// <param name="latest">This remote as the settings hold it now (read again each time), so an open stream can send the
    /// gateway the fresh token the member was given since (M.ORCH-T1041); null: streams last only as long as this token.</param>
    /// <param name="peerKeyRefused">Called when the gateway answers 401 to this machine's peer key, once per refusal in a row, so the
    /// daemon can pair with that peer again (M.ORCH-T2602).</param>
    public GatewayClient(GatewayRemote remote, Func<GatewayRemote?>? latest = null, Action? peerKeyRefused = null)
        : this(remote, latest, peerKeyRefused, overLink: true) { }

    /// <param name="overLink">Whether a mesh peer's calls may go over its link (M.ORCH-T4465); false for the client that calls the
    /// peer's own URL when the link fails.</param>
    private GatewayClient(GatewayRemote remote, Func<GatewayRemote?>? latest, Action? peerKeyRefused, bool overLink)
    {
        Remote = remote;
        this.latest = latest;
        this.peerKeyRefused = peerKeyRefused;
        token = GatewayRemotes.Token(remote);
        ownerKey = GatewayRemotes.OwnerKey(remote);
        // An org member's own key to the central host (hub phase 1, M.ORCH-T1640): minted with like the owner key, never both.
        memberKey = ownerKey is null ? GatewayRemotes.MemberKey(remote) : null;
        // A mesh peer's own key (M.ORCH-T2556): the owner key wins when both are kept, and a member key never mixes with it.
        peerKey = ownerKey is null && memberKey is null ? GatewayRemotes.PeerKey(remote) : null;
        pin = GatewayRemotes.NormalizePin(remote.CertSha256);
        linkOnly = GatewayRemotes.IsLinkOnly(remote);
        // A link-only peer's base is its route through this machine's own gateway (M.ORCH-T4558); LinkRoute sends each call there
        // with that gateway's token, wherever it runs by then.
        BaseUrl = linkOnly
            ? Term.TermGateway.Running() is { } here ? $"https://127.0.0.1:{here.Port}/mesh/peers/{Uri.EscapeDataString(GatewayRemotes.RosterMachine(remote))}/gw" : null
            : GatewayRemotes.NormalizeUrl(remote.Url);
        linkPeer = overLink && (linkOnly || peerKey is not null && BaseUrl is not null);
        // A Tailscale address or ts.net name is never dialled while this node forbids Tailscale (M.ORCH-T4441): no token is held or
        // minted, so every call answers with this reason instead of connecting.
        if (Term.MeshOverlayChoice.ForbidTailscale && Term.MeshOverlayChoice.IsTailscale(remote.Url))
        {
            token = ownerKey = memberKey = peerKey = null;
            mintProblem = TailscaleRefused;
        }
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, cert, _, errors) => Trusted(cert, errors) },
        };
        // A mesh peer's calls counted on its Flow edge (M.ORCH-T4119), when this process counts them: the counter is taken here, once.
        flow = peerKey is null ? null : Flow.MeshHttpFlow.To(remote.Name);
        if (flow is not null) handler.ConnectCallback = Flow.MeshHttpFlow.Connect(flow);
        http = new HttpClient(linkPeer ? new LinkRoute(this, handler) : handler) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        // Names this process on every call, so the gateway's stale-key notice says who presented a refused key (M.ORCH-T2857).
        http.DefaultRequestHeaders.UserAgent.TryParseAdd(ProcessAgent());
    }

    /// <summary>The User-Agent this client sends: product "MindAttic.Orchestrator" with the process name and id as its comment.</summary>
    private static string ProcessAgent()
    {
        try
        {
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            var name = new string(me.ProcessName.Where(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-').ToArray());
            return $"MindAttic.Orchestrator ({(name.Length == 0 ? "process" : name)} pid {Environment.ProcessId})";
        }
        catch (Exception) { return "MindAttic.Orchestrator"; }
    }

    /// <summary>The teammate's gateway this client talks to.</summary>
    public GatewayRemote Remote { get; }

    /// <summary><c>https://host:port</c>, or null when the remote's URL isn't one.</summary>
    public string? BaseUrl { get; }

    /// <summary>Whether a token was found and could be unsealed for this Windows user.</summary>
    public bool HasToken => token is not null || ownerKey is not null || memberKey is not null || peerKey is not null || OverLink;

    /// <summary>Whether this client mints its own tokens (an owner, member or peer key), so the link renews itself.</summary>
    public bool SelfRenewing => ownerKey is not null || memberKey is not null || peerKey is not null || OverLink;

    /// <summary>Whether a mesh peer's calls go over its link now, with this machine's own gateway's token (M.ORCH-T4465).</summary>
    private bool OverLink => linkPeer && Route().Link;

    /// <summary>A token minted with the owner key lasts this long (the gateway's most).</summary>
    public static int MintMinutes => SessionTimings.GatewayMintMinutes;

    /// <summary>
    /// With the owner key (the owner's own host, M.ORCH-T1473), a member key or a mesh peer key (M.ORCH-T2556), a fresh token from <c>POST /auth/token</c> whenever there is none
    /// or it has under 10 minutes left, so the link never lapses. Without one, nothing: the token given is used until it expires.
    /// Never throws; a failed mint leaves the old token, and the listing says why it's offline.
    /// </summary>
    internal async Task MintIfDueAsync(CancellationToken ct)
    {
        // A mesh peer reached over its link (M.ORCH-T4465) is called with this machine's own gateway's owner token, and none is
        // minted at the peer; under both, with no token here, the peer's own is minted as before.
        var (overLink, directToo) = Route();
        if (overLink)
        {
            var here = Local();
            if (here is not null) await here.MintIfDueAsync(ct).ConfigureAwait(false);
            if (here?.token is { } owner) { token = owner; tokenIsLocal = true; mintProblem = null; return; }
            if (!directToo)
            {
                token = null;
                tokenIsLocal = true;
                mintProblem = "couldn't get a token from this machine's gateway to call it over its mesh link: " + (here is null ? "it isn't running" : here.mintProblem ?? "no owner key here");
                return;
            }
        }
        if (tokenIsLocal) { token = null; tokenIsLocal = false; }
        if (!SelfRenewing || BaseUrl is null) return;
        if (token is { } t && GatewayRemotes.ExpiresUtc(t) is { } exp && exp - DateTime.UtcNow > TimeSpan.FromMinutes(10)) return;
        // Inside the never-throws contract too: a cancelled wait (another call minting) or a disposed client threw out of it.
        try { await minting.WaitAsync(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { mintProblem ??= "no token: " + ex.GetType().Name; return; }
        try
        {
            if (token is { } again && GatewayRemotes.ExpiresUtc(again) is { } e2 && e2 - DateTime.UtcNow > TimeSpan.FromMinutes(10)) return;
            // A peer key the gateway refuses, or accepts only as a superseded one, is re-read from the settings store and the mint
            // tried once more (M.ORCH-T2849): the key may have been replaced since this client read it.
            var retried = false;
            HttpResponseMessage response;
            while (true)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/auth/token")
                {
                    Content = ownerKey is not null ? JsonContent.Create(new { ownerKey, scope = "interact", minutes = MintMinutes })
                        : peerKey is not null ? JsonContent.Create(new { peerKey, scope = "peer", minutes = MintMinutes })
                        : JsonContent.Create(new { memberKey, scope = "interact", minutes = MintMinutes }),
                };
                using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
                bounded.CancelAfter(ListTimeout);
                response = await http.SendAsync(request, bounded.Token).ConfigureAwait(false);
                if (response.StatusCode != HttpStatusCode.Unauthorized || retried || peerKey is null || !ReReadPeerKey()) break;
                response.Dispose();
                retried = true;
            }
            using var held = response;
            if (!response.IsSuccessStatusCode)
            {
                var before = mintProblem;
                mintProblem = memberKey is not null ? response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "it refused your member key (revoked, replaced by a newer invite, or you're no longer an active member: ask the host's owner for a new orchestrator machine invite)",
                    HttpStatusCode.TooManyRequests => "it's refusing keys from here for a while (too many wrong ones)",
                    var code => $"it answered {(int)code} to your member key",
                } : peerKey is not null ? response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "it refused this machine's peer key (this machine was removed from the mesh, or admitted again with a new key: join it again)",
                    HttpStatusCode.TooManyRequests => "it's refusing keys from here for a while (too many wrong ones)",
                    var code => $"it answered {(int)code} to this machine's peer key",
                } : response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "it refused this machine's owner key (the host's key changed: run the connect line it prints again)",
                    HttpStatusCode.TooManyRequests => "it's refusing owner keys from here for a while (too many wrong ones)",
                    var code => $"it answered {(int)code} to the owner key",
                };
                if (peerKey is not null && response.StatusCode == HttpStatusCode.Unauthorized && before != mintProblem)
                    try { peerKeyRefused?.Invoke(); }
                    catch (Exception) { }
                return;
            }
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (doc.RootElement.TryGetProperty("token", out var minted) && minted.GetString() is { Length: > 0 } fresh)
            {
                token = fresh;
                mintProblem = null;
                // The gateway marks a token minted with a superseded key: pick up the newer key now, while the old one still works.
                if (peerKey is not null && doc.RootElement.TryGetProperty("rekey", out var hint) && hint.ValueKind == JsonValueKind.True) ReReadPeerKey();
            }
        }
        catch (HttpRequestException ex) { mintProblem = Describe(ex); }
        catch (Exception ex) when (ex is JsonException or OperationCanceledException or InvalidOperationException) { mintProblem = "no token: " + ex.GetType().Name; }
        finally { minting.Release(); }
    }

    /// <summary>Reads this remote's sealed peer key again from the settings store (M.ORCH-T2849); true when it is a different key than the
    /// one held, which is then the one used. False with no store to read, no key there, or the same key.</summary>
    private bool ReReadPeerKey()
    {
        try
        {
            if ((latest is not null ? latest() : GatewayRemotes.Find(new JsonStore().LoadSettings().Gateway, Remote.Name)) is not { } now || GatewayRemotes.PeerKey(now) is not { Length: > 0 } fresh || fresh == peerKey) return false;
            peerKey = fresh;
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Whether the gateway refuses this machine's peer key outright (M.ORCH-T2821): one fresh <c>POST /auth/token</c> with it,
    /// true only on a 401. An unreachable or throttling gateway proves nothing, so it answers false, as does a remote with no peer key.
    /// Never throws.</summary>
    public async Task<bool> PeerKeyRefusedAsync(CancellationToken ct)
    {
        if (peerKey is null || BaseUrl is null) return false;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/auth/token")
            {
                Content = JsonContent.Create(new { peerKey, scope = "peer", minutes = 1 }),
            };
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(ListTimeout);
            using var response = await http.SendAsync(request, bounded.Token).ConfigureAwait(false);
            return response.StatusCode == HttpStatusCode.Unauthorized;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or ObjectDisposedException) { return false; }
    }

    /// <summary>When the token says it expires (unverified); null when it doesn't say.</summary>
    public DateTime? TokenExpiresUtc => GatewayRemotes.ExpiresUtc(token);

    private bool Trusted(X509Certificate? cert, SslPolicyErrors errors) => PinMatches(cert, pin, errors);

    /// <summary>With a pin, the certificate's SHA-256 must equal it (a self-signed dev certificate is fine); without one, the
    /// usual chain and name checks must have passed.</summary>
    public static bool PinMatches(X509Certificate? cert, string? pin, SslPolicyErrors errors)
    {
        if (cert is null) return false;
        if (pin is null) return errors == SslPolicyErrors.None;
        try { return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(pin), SHA256.HashData(cert.GetRawCertData())); }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { return false; }
    }

    /// <summary>The gateway's sessions this member may see. Never throws: an unreachable or refusing gateway comes back
    /// <see cref="GatewayListing.Online"/> false with why.</summary>
    public Task<GatewayListing> ListAsync(CancellationToken ct) => ListAtAsync("/sessions", Remote.Name, null, ct);

    /// <summary>Mesh machine <paramref name="machine"/>'s sessions over its mesh link (M.ORCH-T5479): its <c>/sessions</c> through this
    /// gateway's <c>/mesh/peers/{machine}/gw</c>, so the client is <see cref="LocalRemote"/>'s. Never throws, as <see cref="ListAsync"/>.</summary>
    public Task<GatewayListing> ListPeerAsync(string machine, CancellationToken ct) =>
        ListAtAsync("/mesh/peers/" + Uri.EscapeDataString(machine) + "/gw/sessions", machine, status => status switch
        {
            HttpStatusCode.NotFound => $"this machine's gateway runs no mesh links, or its roster doesn't name {machine}",
            HttpStatusCode.Forbidden => "it refuses this machine",
            HttpStatusCode.BadGateway => "there is no link to it now",
            _ => null,
        }, ct);

    private async Task<GatewayListing> ListAtAsync(string route, string machine, Func<HttpStatusCode, string?>? says, CancellationToken ct)
    {
        if (BaseUrl is null) return GatewayListing.Offline("its URL isn't an https address");
        await MintIfDueAsync(ct).ConfigureAwait(false);
        if (token is null && mintProblem is { } why) return GatewayListing.Offline(why);
        if (token is null) return GatewayListing.Offline("no token (or it can't be unsealed by this Windows user)");
        if (TokenExpiresUtc is { } expires && expires <= DateTime.UtcNow) return GatewayListing.Offline("its token has expired");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + route);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(ListTimeout);
            using var response = await http.SendAsync(request, bounded.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Unauthorized) return GatewayListing.Offline("it refused the token (expired or revoked)");
            if (!response.IsSuccessStatusCode) return GatewayListing.Offline(says?.Invoke(response.StatusCode) ?? $"it answered {(int)response.StatusCode}") with
                { Refused = says is not null && response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden };
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var sessions = JsonSerializer.Deserialize<List<RemoteSessionInfo>>(body, Json) ?? [];
            return new GatewayListing(true, sessions.Where(s => Takes(machine, s.Id)).ToList(), null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return GatewayListing.Offline("it didn't answer in time"); }
        catch (OperationCanceledException) { return GatewayListing.Offline("cancelled"); }
        catch (HttpRequestException ex) { return GatewayListing.Offline(Describe(ex)); }
        catch (JsonException) { return GatewayListing.Offline("its session list couldn't be read"); }
        catch (Exception ex)
        {
            OrchestratorLog.For("TeamWall").Error(ex, "Listing the sessions of gateway {Name:l} failed; contained", Remote.Name);
            return GatewayListing.Offline("failed: " + ex.GetType().Name);
        }
    }

    /// <summary>The refused session ids already logged, and how many are kept: a machine can make up any number.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> Refused = new();
    private const int MaxRefusedLogged = 200;

    /// <summary>Whether the session <paramref name="id"/> that <paramref name="machine"/> lists is taken: only one
    /// <see cref="PeerSession.IsSafeName"/> passes, since ids reach command lines here (M.ORCH-T5570). A refused one is logged once.</summary>
    internal static bool Takes(string machine, string? id)
    {
        if (PeerSession.IsSafeName(id)) return true;
        var (from, shown) = (Term.TermProtocol.LogSafeId(machine), Term.TermProtocol.LogSafeId(id));
        if (!string.IsNullOrWhiteSpace(id) && Refused.Count < MaxRefusedLogged && Refused.TryAdd($"{from}/{shown}", 0))
            OrchestratorLog.For("TeamWall").Warning("{Machine:l} lists a session with an id that isn't one ({Id:l}); left out", from, shown);
        return false;
    }

    private static string Describe(HttpRequestException ex) =>
        ex.InnerException is AuthenticationException ? "its certificate doesn't match the pin"
        : ex.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError => "its name doesn't resolve",
            HttpRequestError.ConnectionError => "it can't be reached",
            HttpRequestError.SecureConnectionError => "its certificate doesn't match the pin",
            _ => "it can't be reached",
        };

    /// <summary>How long a tickets command run on the host may take, end to end.</summary>
    public static TimeSpan TicketsTimeout => SessionTimings.GatewayTicketsTimeout;

    /// <summary>
    /// Runs the tickets CLI on the host with <paramref name="args"/> (M.ORCH-T1479), in the workspace folder
    /// <paramref name="relativeDirectory"/> names there; needs the owner key (the owner's own host). Returns its exit code and
    /// output; a host that can't be reached or refuses comes back as exit 1 with why. Never throws but on cancellation.
    /// </summary>
    public Task<(int ExitCode, string Output)> RunTicketsAsync(IReadOnlyList<string> args, string? relativeDirectory, CancellationToken ct) =>
        RunOnHostAsync("/tickets", "tickets", args, relativeDirectory, ct);

    /// <summary>
    /// Runs <c>orchestrator branches</c> on the host with <paramref name="args"/> (M.ORCH-T1635): its work-branch listing (such as
    /// <c>branches --ready --json</c>) or a local test run's <c>branches report</c>; the gateway runs nothing else. Needs the owner
    /// key, like <see cref="RunTicketsAsync"/>, and comes back the same way.
    /// </summary>
    public Task<(int ExitCode, string Output)> RunBranchesAsync(IReadOnlyList<string> args, CancellationToken ct) =>
        RunOnHostAsync("/branches", "branches", args, null, ct);

    private async Task<(int ExitCode, string Output)> RunOnHostAsync(string route, string what, IReadOnlyList<string> args, string? relativeDirectory, CancellationToken ct)
    {
        if (BaseUrl is null) return (1, $"The host's gateway URL ({Remote.Url}) isn't an https address.");
        await MintIfDueAsync(ct).ConfigureAwait(false);
        if (token is null) return (1, "Couldn't reach the host for a token: " + (mintProblem ?? "no owner key here (orchestrator machine connect)") + ".");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl + route)
            {
                Content = JsonContent.Create(new { args, directory = relativeDirectory }),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(TicketsTimeout);
            using var response = await http.SendAsync(request, bounded.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) return (1, "The host's gateway is older than this PC's Orchestrator: deploy MindAttic.Orchestrator on the host (orchestrator machine pull, then run.ps1).");
            if (!response.IsSuccessStatusCode) return (1, $"The host refused the {what} command ({(int)response.StatusCode}).");
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var root = doc.RootElement;
            return (root.TryGetProperty("exitCode", out var code) && code.TryGetInt32(out var c) ? c : 1,
                root.TryGetProperty("output", out var output) ? output.GetString() ?? "" : "");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (1, $"The host didn't finish the {what} command in time."); }
        catch (HttpRequestException ex) { return (1, "The host can't be reached: " + Describe(ex) + "."); }
        catch (JsonException) { return (1, "The host's answer couldn't be read."); }
        // Bughunt, M.ORCH-T1538: a well-formed-JSON-but-not-an-object answer (null, an array, a scalar) makes
        // TryGetProperty above throw InvalidOperationException, which escaped uncaught, breaking this method's own "never
        // throws but on cancellation" contract - the same class of host-answer problem JsonException already covers.
        catch (InvalidOperationException) { return (1, "The host's answer couldn't be read."); }
    }

    /// <summary>Starts a CLI on the host in <paramref name="repo"/> on <paramref name="login"/> (the member's own email when null; hub
    /// phase 2, M.ORCH-T1641). Exit 0 and the host's output when it started; otherwise 1 and why. Never throws but on cancellation.</summary>
    public Task<(int ExitCode, string Output)> StartSessionAsync(string repo, string? login, CancellationToken ct) =>
        SendHubAsync(HttpMethod.Post, "/sessions", new { repo, login }, "start", ct);

    /// <summary>Stops one of the member's own CLIs on the host (hub phase 2). Comes back as <see cref="StartSessionAsync"/> does.</summary>
    public Task<(int ExitCode, string Output)> StopSessionAsync(string sessionId, CancellationToken ct) =>
        SendHubAsync(HttpMethod.Delete, "/sessions/" + Uri.EscapeDataString(sessionId.Trim()), null, "stop", ct);

    /// <summary>The consent requests waiting on this member as a session owner (hub phase 2); null when the host couldn't be asked
    /// (offline, refused, or member sessions are off there). Never throws but on cancellation.</summary>
    public async Task<IReadOnlyList<RemoteConsent>?> ConsentsAsync(CancellationToken ct)
    {
        var (code, body) = await SendRawAsync(HttpMethod.Get, "/consents", null, ct).ConfigureAwait(false);
        if (code != 200) return null;
        try { return JsonSerializer.Deserialize<List<RemoteConsent>>(body, Json) is { } list ? list.Where(c => !string.IsNullOrWhiteSpace(c.Id)).ToList() : []; }
        catch (JsonException) { return null; }
    }

    /// <summary>Answers consent request <paramref name="id"/> (hub phase 2). Exit 0 when the host took it; 1 and why otherwise.</summary>
    public async Task<(int ExitCode, string Output)> AnswerConsentAsync(string id, bool allow, CancellationToken ct)
    {
        var (code, body) = await SendRawAsync(HttpMethod.Post, "/consents/" + Uri.EscapeDataString(id.Trim()), new { allow }, ct).ConfigureAwait(false);
        return code switch
        {
            200 => (0, allow ? "Allowed: their next attach types into your CLI." : "Refused: they keep watching only, for as long as their grant lasts."),
            404 => (1, "No such request waiting on you: it lapsed (no answer in time leaves them watching), was answered, or isn't about your CLI."),
            < 0 => (1, body),
            _ => (1, $"The host answered {code}."),
        };
    }

    /// <summary>Asks this mesh peer's gateway to cut <paramref name="machine"/> off (<c>orchestrator mesh remove</c>, M.ORCH-T2591):
    /// exit 0 when it did, 1 and why otherwise.</summary>
    public async Task<(int ExitCode, string Output)> RemovePeerAsync(string machine, CancellationToken ct)
    {
        var (code, body) = await SendRawAsync(HttpMethod.Post, "/mesh/remove", new { machine }, ct).ConfigureAwait(false);
        return code switch
        {
            200 => (0, body.Contains("\"revoked\":true", StringComparison.Ordinal) ? "revoked its key" : "it held no live key there"),
            404 => (1, "its Orchestrator is older than this one (no /mesh/remove)"),
            < 0 => (1, body),
            _ => (1, $"it answered {code}"),
        };
    }

    /// <summary>Hands this mesh peer a database credential this machine granted it (M.ORCH-T2718): its gateway keeps it only when
    /// this machine hosts that database. Exit 0 when kept, 1 and why otherwise; never throws but on cancellation.</summary>
    public async Task<(int ExitCode, string Output)> DeliverDbCredentialAsync(Mesh.MeshDbShare.Credential credential, CancellationToken ct)
    {
        var (code, body) = await SendRawAsync(HttpMethod.Post, "/mesh/db-credential", new
        {
            name = credential.Name, host = credential.Host, database = credential.Database, login = credential.Login, password = credential.Password,
        }, ct).ConfigureAwait(false);
        return code switch
        {
            200 => (0, "kept"),
            404 => (1, "its Orchestrator is older than this one (no /mesh/db-credential)"),
            403 => (1, "it refused: " + Mesh.MeshDbShare.Redact(body, credential.Password)),
            < 0 => (1, body),
            _ => (1, $"it answered {code}"),
        };
    }

    /// <summary>Tells this mesh peer that <paramref name="what"/> changed here (M.ORCH-T2693), so its dashboards read the mesh at once;
    /// whether it took it, and why not; a <c>ui</c> poke names the shared UI state's revision and epoch (M.ORCH-T3021). Never throws but
    /// on cancellation.</summary>
    public async Task<(bool Ok, string Why)> PokeAsync(string what, CancellationToken ct, long? rev = null, long? epoch = null)
    {
        object request = rev is null ? new { what } : new { what, rev, epoch };
        var (code, body) = await SendRawAsync(HttpMethod.Post, "/mesh/poke", request, ct).ConfigureAwait(false);
        return code switch
        {
            200 => (true, ""),
            404 => (false, "its Orchestrator is older than this one (no /mesh/poke)"),
            < 0 => (false, body),
            _ => (false, $"it answered {code}"),
        };
    }

    /// <summary>Where a mesh peer's gateway takes <see cref="SetAllocateOnPeerAsync"/> (POST) and answers <see cref="ClisOnPeerAsync"/> (GET).</summary>
    public const string AllocateRoute = "/mesh/allocate";

    /// <summary>Turns /allocate <paramref name="on"/> or off in this mesh peer's CLIs (M.ORCH-T4293), through its peer key: those of
    /// <paramref name="sessionIds"/>, with <paramref name="target"/> "others" every CLI of its but those, with "all" every one.
    /// How many it changed; null and why when it didn't take it. Never throws but on cancellation.</summary>
    public async Task<(int? Changed, string Why)> SetAllocateOnPeerAsync(IReadOnlyList<string>? sessionIds, string? target, bool on, CancellationToken ct)
    {
        var (code, body) = await SendRawAsync(HttpMethod.Post, AllocateRoute, new { sessionIds = sessionIds ?? [], target, on }, ct).ConfigureAwait(false);
        if (code != 200)
            return (null, code switch
            {
                404 => "its Orchestrator is older than this one (no " + AllocateRoute + ")",
                403 => "it takes that from a mesh peer only",
                < 0 => body,
                _ => $"it answered {code}",
            });
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("changed", out var n) &&
                n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var changed) ? (changed, "") : (null, "its answer names no count");
        }
        catch (JsonException ex) { return (null, "its answer isn't JSON: " + ex.Message); }
    }

    /// <summary>One open CLI of a mesh peer as its gateway lists it at <see cref="AllocateRoute"/>.</summary>
    public sealed record PeerCli(string SessionId, int Pid, string Repo, bool Allocate, IReadOnlyList<string>? AllocateRepos, bool Idle);

    private sealed record PeerClis(List<PeerCli>? Clis);

    /// <summary>This mesh peer's open CLIs with /allocate on or off in each (M.ORCH-T4306), through its peer key; null and why
    /// when it didn't answer them. Never throws but on cancellation.</summary>
    public async Task<(IReadOnlyList<PeerCli>? Clis, string Why)> ClisOnPeerAsync(CancellationToken ct)
    {
        var (code, body) = await SendRawAsync(HttpMethod.Get, AllocateRoute, null, ct).ConfigureAwait(false);
        if (code != 200)
            return (null, code switch
            {
                404 or 405 => "its Orchestrator is older than this one (no GET " + AllocateRoute + ")",
                403 => "it answers that to a mesh peer only",
                < 0 => body,
                _ => $"it answered {code}",
            });
        try
        {
            return JsonSerializer.Deserialize<PeerClis>(body, Json)?.Clis is { } clis
                ? ([.. clis.Where(c => !string.IsNullOrWhiteSpace(c.SessionId))], "") : (null, "its answer lists no CLIs");
        }
        catch (JsonException ex) { return (null, "its answer isn't JSON: " + ex.Message); }
    }

    /// <summary>Hands this mesh peer a repo-pushed event (M.ORCH-T3355, docs/contracts/REPO_PUSHED.md): <paramref name="eventJson"/>,
    /// the contract's JSON object, posted as it is to <c>POST /mesh/repo-pushed</c>. Whether it took it, and why not. Never throws
    /// but on cancellation.</summary>
    public async Task<(bool Ok, string Why)> SendRepoPushedAsync(string eventJson, CancellationToken ct)
    {
        JsonElement body;
        try { using var doc = JsonDocument.Parse(eventJson); body = doc.RootElement.Clone(); }
        catch (JsonException ex) { return (false, "the event isn't JSON: " + ex.Message); }
        var (code, text) = await SendRawAsync(HttpMethod.Post, Term.MeshRepoPushWire.Route, body, ct).ConfigureAwait(false);
        return code switch
        {
            200 => (true, ""),
            404 => (false, "its Orchestrator is older than this one (no " + Term.MeshRepoPushWire.Route + ")"),
            < 0 => (false, text),
            _ => (false, $"it answered {code}"),
        };
    }

    /// <summary>The last repo-pushed event per repo and branch this mesh peer knows of (M.ORCH-T3355), each the contract's JSON
    /// object as text, from <c>GET /mesh/repo-heads</c>; null and why when it couldn't be read. Never throws but on cancellation.</summary>
    public async Task<(IReadOnlyList<string>? Events, string Why)> RepoHeadsAsync(CancellationToken ct)
    {
        var (code, text) = await SendRawAsync(HttpMethod.Get, Term.MeshRepoPushWire.HeadsRoute, null, ct).ConfigureAwait(false);
        if (code != 200)
            return (null, code switch
            {
                404 => "its Orchestrator is older than this one (no " + Term.MeshRepoPushWire.HeadsRoute + ")",
                < 0 => text,
                _ => $"it answered {code}",
            });
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return (null, "its answer isn't a JSON array");
            return ([.. doc.RootElement.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(e => e.GetRawText())], "");
        }
        catch (JsonException ex) { return (null, "its answer isn't JSON: " + ex.Message); }
    }

    /// <summary>Starts a CLI on this mesh peer (M.ORCH-T2616) in <paramref name="repo"/> on <paramref name="login"/>, through its peer
    /// key: the peer runs its own <c>orchestrator start --peer</c>, with its own checks. Exit 0 and its output when it started; 1 and why
    /// (its refusal, or "update that machine" for a peer from before remote starts). Never throws but on cancellation.</summary>
    public async Task<(int ExitCode, string Output)> StartOnPeerAsync(string repo, string login, CancellationToken ct)
    {
        var started = await StartOnPeerAsync(repo, login, null, ct).ConfigureAwait(false);
        return (started.ExitCode, started.Output);
    }

    /// <summary><see cref="StartOnPeerAsync(string, string, CancellationToken)"/> with <paramref name="prompt"/> as the CLI's opening
    /// prompt when given (M.ORCH-T2715), naming the session, agent and CliHost pid the peer started when it says.</summary>
    public async Task<PeerStart> StartOnPeerAsync(string repo, string login, string? prompt, CancellationToken ct)
    {
        object body = prompt is null ? new { repo, login } : new { repo, login, prompt };
        var (code, text) = await SendRawAsync(HttpMethod.Post, "/sessions", body, ct).ConfigureAwait(false);
        var (exit, output) = PeerAnswer(Remote.Name, code, text, "start", stop: false);
        return code == 200 ? Started(text, exit, output) : new PeerStart(exit, output);
    }

    /// <summary>A started CLI as a peer's <c>POST /sessions</c> answer names it; an older peer's answer names none of it.</summary>
    internal static PeerStart Started(string text, int exit, string output)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new PeerStart(exit, output);
            string? Text(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            return new PeerStart(exit, output, Text("session"), Text("agent"),
                root.TryGetProperty("pid", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var pid) ? pid : null,
                root.TryGetProperty("prompted", out var q) && q.ValueKind == JsonValueKind.True);
        }
        catch (JsonException) { return new PeerStart(exit, output); }
    }

    /// <summary>Opens <paramref name="login"/>'s browser sign-in on this mesh peer (M.ORCH-T4991), through its peer key: <c>POST
    /// /logins/sign-in</c>, and the person signs in in the browser on that machine, so no credential comes back here. Exit 0 and its
    /// line when it opened; 1 and why (another sign-in open there, the API key, or "update that machine" for a peer from before it).
    /// Never throws but on cancellation.</summary>
    public async Task<(int ExitCode, string Output)> SignInOnPeerAsync(string login, CancellationToken ct)
    {
        var (code, text) = await SendRawAsync(HttpMethod.Post, "/logins/sign-in", new { login = login.Trim() }, ct).ConfigureAwait(false);
        if (code < 0) return (1, text);
        if (code == 404)
            return (1, $"{Remote.Name}'s Orchestrator is older than this one and can't sign logins in for other mesh machines: update that machine.");
        if (code == 401) return (1, $"{Remote.Name} didn't accept this machine's peer key (not paired with it, or its key was revoked): pair again with orchestrator mesh join --again.");
        if (code == 400 && !text.Contains("\"output\"", StringComparison.Ordinal)) return (1, $"{Remote.Name} didn't take the sign-in: name a login's whole email.");
        return code == 202 ? (0, HubAnswer(200, text, "sign-in").Output) : HubAnswer(code, text, "sign-in");
    }

    /// <summary>Ends CLI <paramref name="sessionId"/> on this mesh peer (M.ORCH-T2616). Comes back as <see cref="StartOnPeerAsync"/> does.</summary>
    public async Task<(int ExitCode, string Output)> StopOnPeerAsync(string sessionId, CancellationToken ct)
    {
        var (code, text) = await SendRawAsync(HttpMethod.Delete, "/sessions/" + Uri.EscapeDataString(sessionId.Trim()), null, ct).ConfigureAwait(false);
        return PeerAnswer(Remote.Name, code, text, "stop", stop: true);
    }

    /// <summary>Restarts CLI <paramref name="sessionId"/> where it is on this gateway's machine (M.ORCH-T2798): <c>POST /sessions/{id}/restart</c>,
    /// through a peer key or a member's own token. Exit 0 and the host's output when it took it; 1 and why. Never throws but on cancellation.</summary>
    public async Task<(int ExitCode, string Output)> RestartAsync(string sessionId, CancellationToken ct)
    {
        var (code, text) = await SendRawAsync(HttpMethod.Post, "/sessions/" + Uri.EscapeDataString(sessionId.Trim()) + "/restart", null, ct).ConfigureAwait(false);
        return ControlAnswer(Remote.Name, code, text, "restart");
    }

    /// <summary>Moves CLI <paramref name="sessionId"/> on this gateway's machine to <paramref name="login"/> (M.ORCH-T2798):
    /// <c>POST /sessions/{id}/move</c>. Comes back as <see cref="RestartAsync"/> does.</summary>
    public async Task<(int ExitCode, string Output)> MoveAsync(string sessionId, string login, CancellationToken ct)
    {
        var (code, text) = await SendRawAsync(HttpMethod.Post, "/sessions/" + Uri.EscapeDataString(sessionId.Trim()) + "/move", new { login }, ct).ConfigureAwait(false);
        return ControlAnswer(Remote.Name, code, text, "move");
    }

    /// <summary>A restart or move answer as an exit code and a line: 404 is no such CLI of the caller's, or a gateway from before them.</summary>
    internal static (int ExitCode, string Output) ControlAnswer(string machine, int code, string text, string what)
    {
        if (code < 0) return (1, text);
        if (code == 404) return (1, $"No CLI of yours with that id on {machine} (it may have ended), or its Orchestrator is older than this one (no {what}): update that machine.");
        if (code == 401) return (1, $"{machine} didn't accept this machine's token or peer key.");
        if (code == 400) return (1, $"{machine} didn't take the {what}: name a signed-in login (an email).");
        return HubAnswer(code, text, what);
    }

    /// <summary>A peer's answer to a remote start or stop as an exit code and a line: a start answered 404 comes from a peer whose
    /// gateway predates remote starts (it only knew the hub's), so it says to update that machine rather than failing obscurely.</summary>
    internal static (int ExitCode, string Output) PeerAnswer(string machine, int code, string text, string what, bool stop)
    {
        if (code < 0) return (1, text);
        if (code == 404 && !stop)
            return (1, $"{machine}'s Orchestrator is older than this one and can't start CLIs for other mesh machines: update that machine (orchestrator machine pull, then run.ps1 there).");
        if (code == 404) return (1, $"No CLI with that id on {machine} (it may have ended already).");
        if (code == 401) return (1, $"{machine} didn't accept this machine's peer key (not paired with it, or its key was revoked): pair again with orchestrator mesh join --again.");
        return HubAnswer(code, text, what);
    }

    private async Task<(int ExitCode, string Output)> SendHubAsync(HttpMethod method, string route, object? body, string what, CancellationToken ct)
    {
        var (code, text) = await SendRawAsync(method, route, body, ct).ConfigureAwait(false);
        if (code < 0) return (1, text);
        if (code == 404 && method != HttpMethod.Delete) return (1, "The host doesn't let members start CLIs (its owner hasn't turned on HubMemberSessions, or its Orchestrator is older than this PC's).");
        if (code == 404) return (1, "No CLI of yours with that id on the host.");
        return HubAnswer(code, text, what);
    }

    private static (int ExitCode, string Output) HubAnswer(int code, string text, string what)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var output = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("output", out var o) && o.ValueKind == JsonValueKind.String ? o.GetString() ?? "" : "";
            return (code == 200 ? 0 : 1, output.Length > 0 ? output : $"The host answered {code} to the {what}.");
        }
        catch (JsonException) { return (code == 200 ? 0 : 1, code == 200 ? "" : $"The host answered {code} to the {what}."); }
    }

    /// <summary>This mesh peer's dashboard as it looks now (M.ORCH-T2792): <c>GET /mesh/capture</c> through its peer key, the PNG its
    /// dashboard rendered of itself and where its sidebar is in it, or null and why not. Never throws but on cancellation.</summary>
    public async Task<(byte[]? Png, Mesh.PixelRect? Sidebar, string? Error)> CaptureAsync(TimeSpan timeout, CancellationToken ct)
    {
        if (BaseUrl is null) return (null, null, $"its gateway URL ({Remote.Url}) isn't an https address");
        await MintIfDueAsync(ct).ConfigureAwait(false);
        if (token is null) return (null, null, "couldn't get a token from it: " + (mintProblem ?? "no peer key here (orchestrator mesh join)"));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + "/mesh/capture");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(timeout);
            using var response = await http.SendAsync(request, bounded.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var sidebar = response.Headers.TryGetValues(CaptureSidebarHeader, out var values) ? Mesh.PixelRect.TryParse(values.FirstOrDefault()) : null;
                return (await response.Content.ReadAsByteArrayAsync(bounded.Token).ConfigureAwait(false), sidebar, null);
            }
            var text = (await response.Content.ReadAsStringAsync(bounded.Token).ConfigureAwait(false)).Trim();
            return (null, null, (int)response.StatusCode switch
            {
                404 => "its Orchestrator is older than this one (no /mesh/capture): update that machine",
                401 => "it didn't accept this machine's peer key (not paired with it, or its key was revoked): pair again with orchestrator mesh join --again",
                403 => "it only gives its capture to its mesh peers' keys",
                _ => text.Length > 0 ? text : $"it answered {(int)response.StatusCode}",
            });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (null, null, $"it didn't answer within {timeout.TotalSeconds:0}s"); }
        catch (HttpRequestException ex) { return (null, null, "it can't be reached: " + Describe(ex)); }
    }

    /// <summary>This mesh peer's shared UI state (M.ORCH-T2997): <c>GET /mesh/ui-dump</c> through its peer key, the JSON its
    /// <c>orchestrator ui dump --json</c> printed, or null and why not; <paramref name="live"/>, its running dashboard's own replica
    /// (<c>GET /mesh/ui-live</c>, M.ORCH-T3042). Never throws but on cancellation.</summary>
    public async Task<(string? Json, string? Error)> UiDumpAsync(TimeSpan timeout, CancellationToken ct, bool live = false)
    {
        var route = live ? "/mesh/ui-live" : "/mesh/ui-dump";
        if (BaseUrl is null) return (null, $"its gateway URL ({Remote.Url}) isn't an https address");
        await MintIfDueAsync(ct).ConfigureAwait(false);
        if (token is null) return (null, "couldn't get a token from it: " + (mintProblem ?? "no peer key here (orchestrator mesh join)"));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + route);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(timeout);
            using var response = await http.SendAsync(request, bounded.Token).ConfigureAwait(false);
            var text = (await response.Content.ReadAsStringAsync(bounded.Token).ConfigureAwait(false)).Trim();
            if (response.StatusCode == HttpStatusCode.OK) return (text, null);
            return (null, (int)response.StatusCode switch
            {
                404 => $"its Orchestrator is older than this one (no {route}): update that machine",
                401 => "it didn't accept this machine's peer key (not paired with it, or its key was revoked): pair again with orchestrator mesh join --again",
                403 => "it only gives its UI state to its mesh peers' keys",
                _ => text.Length > 0 ? text : $"it answered {(int)response.StatusCode}",
            });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (null, $"it didn't answer within {timeout.TotalSeconds:0}s"); }
        catch (HttpRequestException ex) { return (null, "it can't be reached: " + Describe(ex)); }
    }

    /// <summary>This mesh peer's Flow summary under Tailscale (M.ORCH-T4706): <c>GET /mesh/flow</c> through its peer key, the same
    /// ids and counts its rpc channel answers, or null and why not (null and no error when it has none yet); <paramref name="watch"/>
    /// says this machine watches its metrics, so it keeps sampling them. Never throws but on cancellation.</summary>
    public async Task<(Ui.Dashboard.Flow.FlowSummary? Summary, string? Error)> FlowAsync(bool watch, TimeSpan timeout, CancellationToken ct)
    {
        var route = Mesh.Transport.FlowExchange.Route + (watch ? "?watch=1" : "");
        if (BaseUrl is null) return (null, $"its gateway URL ({Remote.Url}) isn't an https address");
        await MintIfDueAsync(ct).ConfigureAwait(false);
        if (token is null) return (null, "couldn't get a token from it: " + (mintProblem ?? "no peer key here (orchestrator mesh join)"));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + route);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(timeout);
            using var response = await http.SendAsync(request, bounded.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NoContent) return (null, null);
            var text = (await response.Content.ReadAsStringAsync(bounded.Token).ConfigureAwait(false)).Trim();
            if (response.StatusCode == HttpStatusCode.OK)
            {
                try
                {
                    return JsonSerializer.Deserialize<Ui.Dashboard.Flow.FlowSummary>(text, Mesh.Transport.CapacityBook.Json) is { V: Ui.Dashboard.Flow.FlowSummary.Version } summary
                        ? (summary, null) : (null, "its Flow summary is of another version");
                }
                catch (JsonException) { return (null, "its Flow summary couldn't be read"); }
            }
            return (null, (int)response.StatusCode switch
            {
                404 => $"its Orchestrator is older than this one (no {Mesh.Transport.FlowExchange.Route}): update that machine",
                401 => "it didn't accept this machine's peer key (not paired with it, or its key was revoked): pair again with orchestrator mesh join --again",
                403 => "it only gives its Flow summary to its mesh peers' keys",
                _ => text.Length > 0 ? text : $"it answered {(int)response.StatusCode}",
            });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (null, $"it didn't answer within {timeout.TotalSeconds:0}s"); }
        catch (HttpRequestException ex) { return (null, "it can't be reached: " + Describe(ex)); }
    }

    /// <summary>Starts an unlisted echo-shell probe session on this gateway's machine for <c>orchestrator mesh mirror-check</c>
    /// (M.ORCH-T3104): <c>POST /mesh/mirror-probe</c>, its <c>{ session }</c>, or null and why not. Never throws but on cancellation.</summary>
    public async Task<(string? Session, string? Error)> StartMirrorProbeAsync(CancellationToken ct)
    {
        var (code, body) = await SendRawAsync(HttpMethod.Post, "/mesh/mirror-probe", null, ct).ConfigureAwait(false);
        if (code == 200)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("session", out var s)
                    && s.ValueKind == JsonValueKind.String && s.GetString() is { Length: > 0 } session)
                    return (session, null);
            }
            catch (JsonException) { }
            return (null, "it answered without a session id");
        }
        return (null, MirrorProbeProblem(code, body));
    }

    /// <summary>Ends mirror probe <paramref name="sessionId"/> on this gateway's machine (M.ORCH-T3104): <c>DELETE /mesh/mirror-probe/{id}</c>.
    /// Whether it ended, and why not. Never throws but on cancellation.</summary>
    public async Task<(bool Ok, string Why)> EndMirrorProbeAsync(string sessionId, CancellationToken ct)
    {
        var (code, body) = await SendRawAsync(HttpMethod.Delete, "/mesh/mirror-probe/" + Uri.EscapeDataString(sessionId.Trim()), null, ct).ConfigureAwait(false);
        return code switch
        {
            200 => (true, ""),
            404 => (false, "no such probe there (it already ended, or its Orchestrator is older than this one)"),
            _ => (false, MirrorProbeProblem(code, body)),
        };
    }

    /// <summary>Has this mesh peer run the mirror check back against this machine's gateway (M.ORCH-T3106): <c>POST /mesh/mirror-check</c>
    /// through its peer key, the JSON its <c>orchestrator mesh mirror-check --json</c> printed (a failed check's too), or null and why not.
    /// Never throws but on cancellation.</summary>
    public async Task<(string? Json, string? Error)> MirrorCheckAsync(TimeSpan timeout, CancellationToken ct)
    {
        if (BaseUrl is null) return (null, $"its gateway URL ({Remote.Url}) isn't an https address");
        await MintIfDueAsync(ct).ConfigureAwait(false);
        if (token is null) return (null, "couldn't get a token from it: " + (mintProblem ?? "no peer key here (orchestrator mesh join)"));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/mesh/mirror-check");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(timeout);
            using var response = await http.SendAsync(request, bounded.Token).ConfigureAwait(false);
            var text = (await response.Content.ReadAsStringAsync(bounded.Token).ConfigureAwait(false)).Trim();
            if (response.StatusCode == HttpStatusCode.OK) return (text, null);
            return (null, (int)response.StatusCode switch
            {
                404 => "its Orchestrator is older than this one (no /mesh/mirror-check): update that machine",
                401 => "it didn't accept this machine's peer key (not paired with it, or its key was revoked): pair again with orchestrator mesh join --again",
                403 => "it only runs a mirror check back for its mesh peers' keys",
                _ => text.Length > 0 ? text : $"it answered {(int)response.StatusCode}",
            });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (null, $"it didn't answer within {timeout.TotalSeconds:0}s"); }
        catch (HttpRequestException ex) { return (null, "it can't be reached: " + Describe(ex)); }
    }

    /// <summary>Has this mesh peer run <c>orchestrator db cutover --yes</c> there, allowed <paramref name="cutoverSeconds"/>, or with
    /// none, bare <c>orchestrator db</c> (M.ORCH-T3299): <c>POST /mesh/store-cutover</c> or <c>GET /mesh/store-status</c> through its
    /// peer key, its exit code and output, or null and why not. Never throws but on cancellation.</summary>
    public async Task<(int? ExitCode, string Output, string? Error)> StoreAsync(int? cutoverSeconds, TimeSpan timeout, CancellationToken ct)
    {
        var cutover = cutoverSeconds is not null;
        var route = cutover ? "/mesh/store-cutover" : "/mesh/store-status";
        if (BaseUrl is null) return (null, "", $"its gateway URL ({Remote.Url}) isn't an https address");
        await MintIfDueAsync(ct).ConfigureAwait(false);
        if (token is null) return (null, "", "couldn't get a token from it: " + (mintProblem ?? "no peer key here (orchestrator mesh join)"));
        try
        {
            using var request = new HttpRequestMessage(cutover ? HttpMethod.Post : HttpMethod.Get, BaseUrl + route + (cutover ? $"?timeout={cutoverSeconds}" : ""));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(timeout);
            using var response = await http.SendAsync(request, bounded.Token).ConfigureAwait(false);
            var text = (await response.Content.ReadAsStringAsync(bounded.Token).ConfigureAwait(false)).Trim();
            if (response.StatusCode == HttpStatusCode.OK)
            {
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    if (doc.RootElement.TryGetProperty("exitCode", out var code) && code.TryGetInt32(out var exit))
                        return (exit, doc.RootElement.TryGetProperty("output", out var output) ? output.GetString() ?? "" : "", null);
                }
                catch (JsonException) { }
                return (null, "", "it answered without an exit code");
            }
            return (null, "", (int)response.StatusCode switch
            {
                404 => $"its Orchestrator is older than this one (no {route}): update that machine",
                401 => "it didn't accept this machine's peer key (not paired with it, or its key was revoked): pair again with orchestrator mesh join --again",
                403 => "it only runs its store commands for its mesh peers' keys and the owner's",
                _ => text.Length > 0 ? text : $"it answered {(int)response.StatusCode}",
            });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (null, "", $"it didn't answer within {timeout.TotalSeconds:0}s"); }
        catch (HttpRequestException ex) { return (null, "", "it can't be reached: " + Describe(ex)); }
    }

    /// <summary>A mesh peer's gateway health over its mesh link (M.ORCH-T4084): <c>GET /mesh/peers/{machine}/health</c> on this
    /// machine's own gateway (<see cref="LocalRemote"/>), the JSON the peer's own <c>/health</c> answers, or null and why not. Never
    /// throws but on cancellation.</summary>
    public Task<(string? Json, string? Error)> PeerHealthAsync(string machine, TimeSpan timeout, CancellationToken ct) =>
        PeerReadAsync(machine, "health", timeout, ct);

    /// <summary>A mesh peer's dashboard as it looks now, over its mesh link (M.ORCH-T4242): <c>GET /mesh/peers/{machine}/capture</c> on
    /// this machine's own gateway, as <see cref="CaptureAsync"/> answers on the peer's.</summary>
    public async Task<(byte[]? Png, Mesh.PixelRect? Sidebar, string? Error)> PeerCaptureAsync(string machine, TimeSpan timeout, CancellationToken ct)
    {
        var (json, error) = await PeerReadAsync(machine, "capture", timeout, ct).ConfigureAwait(false);
        return json is null ? (null, null, error) : PeerCapture(json);
    }

    /// <summary>A mesh peer's shared UI state, or with <paramref name="live"/> its running dashboard's replica, over its mesh link
    /// (M.ORCH-T4242): <c>GET /mesh/peers/{machine}/ui-dump</c> or <c>/ui-live</c> on this machine's own gateway, as
    /// <see cref="UiDumpAsync"/> answers on the peer's.</summary>
    public async Task<(string? Json, string? Error)> PeerUiDumpAsync(string machine, TimeSpan timeout, CancellationToken ct, bool live = false)
    {
        var (json, error) = await PeerReadAsync(machine, live ? "ui-live" : "ui-dump", timeout, ct).ConfigureAwait(false);
        return json is null ? (null, error) : PeerText(json);
    }

    /// <summary>Asks a mesh peer to admit this machine over its mesh link (M.ORCH-T4243): <c>POST /mesh/peers/{machine}/join</c> on
    /// this machine's own gateway with <c>POST /mesh/join</c>'s body, the key the peer minted for this machine, or null and why not.
    /// Never throws but on cancellation.</summary>
    public async Task<(string? PeerKey, string? Problem)> PeerJoinAsync(string peer, string machine, string nonce, string keyForPeer, TimeSpan timeout, CancellationToken ct)
    {
        var (json, error) = await PeerReadAsync(peer, "join", timeout, ct, JsonSerializer.Serialize(new { machine, nonce, peerKeyForYou = keyForPeer })).ConfigureAwait(false);
        return json is null ? (null, error) : PeerJoined(json);
    }

    /// <summary>The peer's rpc answer to a join: <c>{ peerKey }</c>, or its <c>{ error }</c>.</summary>
    public static (string? PeerKey, string? Problem) PeerJoined(string answer)
    {
        try
        {
            using var doc = JsonDocument.Parse(answer);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("peerKey", out var key) && key.ValueKind == JsonValueKind.String) return (key.GetString(), null);
            return (null, PeerError(root) ?? "its answer over its mesh link held no peer key");
        }
        catch (JsonException) { return (null, "its answer over its mesh link wasn't JSON"); }
    }

    /// <summary>The peer's rpc answer to a capture: <c>{ png, sidebar }</c>, or its <c>{ error }</c>.</summary>
    public static (byte[]? Png, Mesh.PixelRect? Sidebar, string? Error) PeerCapture(string answer)
    {
        try
        {
            using var doc = JsonDocument.Parse(answer);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("png", out var png) && png.ValueKind == JsonValueKind.String)
                return (png.GetBytesFromBase64(), root.TryGetProperty("sidebar", out var s) && s.ValueKind == JsonValueKind.String ? Mesh.PixelRect.TryParse(s.GetString()) : null, null);
            return (null, null, PeerError(root) ?? "its answer over its mesh link held no capture");
        }
        catch (Exception ex) when (ex is JsonException or FormatException) { return (null, null, "its answer over its mesh link wasn't a capture"); }
    }

    /// <summary>The peer's rpc answer to a ui dump: <c>{ json }</c>, or its <c>{ error }</c>.</summary>
    public static (string? Json, string? Error) PeerText(string answer)
    {
        try
        {
            using var doc = JsonDocument.Parse(answer);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("json", out var json) && json.ValueKind == JsonValueKind.String) return (json.GetString(), null);
            return (null, PeerError(root) ?? "its answer over its mesh link held no UI state");
        }
        catch (JsonException) { return (null, "its answer over its mesh link wasn't JSON"); }
    }

    /// <summary>Asks mesh machine <paramref name="machine"/> about one of its CLIs over its mesh link (M.ORCH-T5480): <c>POST
    /// /mesh/peers/{machine}/cli/{call}</c> on this machine's own gateway, <paramref name="call"/> being <c>peek</c>, <c>answer</c> or
    /// <c>reply</c>. The machine's answer, or null and why not. Never throws but on cancellation.</summary>
    public async Task<(System.Text.Json.Nodes.JsonObject? Answer, string? Problem, bool Unknown)> PeerCliAsync(string machine, string call,
        System.Text.Json.Nodes.JsonObject args, TimeSpan timeout, CancellationToken ct)
    {
        var (json, error, unknown) = await PeerCallAsync(machine, "cli/" + call, timeout, ct, args.ToJsonString()).ConfigureAwait(false);
        if (json is null) return (null, error, unknown);
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(json) is not System.Text.Json.Nodes.JsonObject answer) return (null, "its answer over its mesh link wasn't an object", true);
            return answer["error"] is { } why ? (null, why.ToString(), false) : answer["unknown"] is { } lost ? (null, lost.ToString(), true) : (answer, null, false);
        }
        catch (JsonException) { return (null, "its answer over its mesh link wasn't JSON", true); }
    }

    private static string? PeerError(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    /// <summary><c>GET /mesh/peers/{machine}/{call}</c> on this machine's own gateway: the peer's rpc answer as JSON, or null and why
    /// not. Never throws but on cancellation.</summary>
    private async Task<(string? Json, string? Error)> PeerReadAsync(string machine, string call, TimeSpan timeout, CancellationToken ct, string? body = null)
    {
        var (json, error, _) = await PeerCallAsync(machine, call, timeout, ct, body).ConfigureAwait(false);
        return (json, error);
    }

    private async Task<(string? Json, string? Error, bool Unknown)> PeerCallAsync(string machine, string call, TimeSpan timeout, CancellationToken ct, string? body = null)
    {
        if (BaseUrl is null) return (null, $"its gateway URL ({Remote.Url}) isn't an https address", false);
        await MintIfDueAsync(ct).ConfigureAwait(false);
        if (token is null) return (null, "couldn't get a token from this machine's gateway: " + (mintProblem ?? "no owner key here"), false);
        try
        {
            using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, $"{BaseUrl}/mesh/peers/{Uri.EscapeDataString(machine)}/{call}");
            if (body is not null) request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(timeout);
            using var response = await http.SendAsync(request, bounded.Token).ConfigureAwait(false);
            var text = (await response.Content.ReadAsStringAsync(bounded.Token).ConfigureAwait(false)).Trim();
            if (response.StatusCode == HttpStatusCode.OK) return (text, null, false);
            return (null, (int)response.StatusCode switch
            {
                404 => $"this machine's gateway runs no mesh links, or its roster doesn't name {machine}",
                401 or 403 => "this machine's gateway didn't accept its own owner key",
                502 => text.Length > 0 ? text : $"no mesh link to {machine}",
                _ => text.Length > 0 ? text : $"this machine's gateway answered {(int)response.StatusCode}",
            }, response.StatusCode is HttpStatusCode.GatewayTimeout or HttpStatusCode.InternalServerError);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (null, $"it didn't answer over its mesh link within {timeout.TotalSeconds:0}s", true); }
        catch (HttpRequestException ex) { return (null, "this machine's gateway can't be reached: " + Describe(ex),
            ex.HttpRequestError is not (HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError)); }
    }

    /// <summary>
    /// <c>GET /mesh/flow</c> on this machine's own gateway (M.ORCH-T4430): its mesh links with their Flow counters and each
    /// channel kind's. Null when it runs no links, refuses its own owner key or doesn't answer within
    /// <paramref name="timeout"/>. Never throws.
    /// </summary>
    public async Task<IReadOnlyList<Flow.MeshFlow.Link>?> MeshFlowAsync(TimeSpan timeout, CancellationToken ct)
    {
        if (BaseUrl is null) return null;
        await MintIfDueAsync(ct).ConfigureAwait(false);
        if (token is null) return null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + Flow.MeshFlow.Route);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(timeout);
            using var response = await http.SendAsync(request, bounded.Token).ConfigureAwait(false);
            return response.StatusCode == HttpStatusCode.OK
                ? await response.Content.ReadFromJsonAsync<List<Flow.MeshFlow.Link>>(bounded.Token).ConfigureAwait(false)
                : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>How this remote's calls go now (M.ORCH-T4465): a mesh peer's as <see cref="PeerRpc.HttpRoute"/> chooses from
    /// <c>mesh.transport</c>, anything else's to its own URL.</summary>
    private (bool Link, bool Direct) Route() =>
        linkOnly ? (linkPeer, false) : linkPeer ? Mesh.Transport.PeerRpc.HttpRoute(SessionTimings.MeshTransport) : (false, true);

    /// <summary>A client of this machine's own gateway, made when first needed; null while it isn't running.</summary>
    private GatewayClient? Local()
    {
        if (local is { } made) return made;
        if (LocalRemote() is not { } remote) return null;
        lock (clients) return local ??= new GatewayClient(remote);
    }

    /// <summary>Forgets <see cref="Local"/>'s client after it couldn't be reached, so the next call reads where the gateway runs again.</summary>
    private void DropLocal(GatewayClient gone)
    {
        lock (clients) if (ReferenceEquals(local, gone)) local = null;
    }

    private GatewayClient Direct()
    {
        if (linkOnly) throw new InvalidOperationException($"{Remote.Name} is reached only over its mesh link, which can't carry this call.");
        if (direct is { } made) return made;
        lock (clients) return direct ??= new GatewayClient(Remote, latest, peerKeyRefused, overLink: false);
    }

    /// <summary>
    /// Sends a mesh peer's calls over its link while <see cref="token"/> is this machine's gateway's (M.ORCH-T4465): each request
    /// goes to that gateway at <c>/mesh/peers/{machine}/gw/...</c> with its owner token, which carries it over the peer's link. Under
    /// <c>both</c>, a call the link can't carry (this gateway unreachable, or a 502, or a 404 from a gateway without the route or a
    /// roster without the machine) is made again at the peer's own URL with a token minted there; under <c>mindattic</c> it never is.
    /// </summary>
    private sealed class LinkRoute(GatewayClient owner, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (!owner.tokenIsLocal || request.RequestUri is not { } uri) return await base.SendAsync(request, ct).ConfigureAwait(false);
            if (owner.Local() is { BaseUrl: { } here, token: { } local } client)
            {
                try
                {
                    var path = uri.PathAndQuery;
                    if (owner.linkOnly && owner.BaseUrl is { } linkBase && new Uri(linkBase).AbsolutePath is var prefix && path.StartsWith(prefix, StringComparison.Ordinal))
                        path = path[prefix.Length..];
                    var response = await client.http.SendAsync(Copy(request, $"{here}/mesh/peers/{Uri.EscapeDataString(GatewayRemotes.RosterMachine(owner.Remote))}/gw{path}", local), ct).ConfigureAwait(false);
                    if (response.StatusCode is not (HttpStatusCode.BadGateway or HttpStatusCode.NotFound) || !owner.Route().Direct) return response;
                    response.Dispose();
                }
                catch (HttpRequestException)
                {
                    owner.DropLocal(client);
                    if (!owner.Route().Direct) throw;
                }
            }
            else if (!owner.Route().Direct) throw new HttpRequestException("this machine's gateway isn't running, so there's no mesh link to call it over");
            var direct = owner.Direct();
            await direct.MintIfDueAsync(ct).ConfigureAwait(false);
            if (direct.token is not { } token) throw new HttpRequestException(direct.mintProblem ?? "no token from its own URL");
            return await direct.http.SendAsync(Copy(request, uri.ToString(), token), ct).ConfigureAwait(false);
        }

        /// <summary><paramref name="request"/> sent to <paramref name="url"/> with <paramref name="token"/>. The content is shared, not
        /// copied, so the copy is never disposed: the caller's request owns it.</summary>
        private static HttpRequestMessage Copy(HttpRequestMessage request, string url, string token)
        {
            var copy = new HttpRequestMessage(request.Method, url) { Content = request.Content, Version = request.Version };
            foreach (var (name, values) in request.Headers)
                if (!string.Equals(name, "Authorization", StringComparison.OrdinalIgnoreCase)) copy.Headers.TryAddWithoutValidation(name, values);
            copy.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return copy;
        }
    }

    /// <summary>This machine's own gateway as a remote, minting with its owner key (M.ORCH-T3798); null when it isn't running.</summary>
    public static GatewayRemote? LocalRemote()
    {
        if (Term.TermGateway.Running() is not { } running) return null;
        var key = Term.TermGatewayTokens.Base64Url(Term.TermGatewayTokens.LoadOrCreateKey(Term.TermGateway.DefaultDirectory, Term.TermGatewayTokens.OwnerKeyFile));
        return new GatewayRemote { Name = TeamWall.LocalGateway, Url = $"https://127.0.0.1:{running.Port}", CertSha256 = running.CertSha256, SealedOwnerKey = GatewayRemotes.Seal(key) };
    }

    /// <summary>
    /// <c>POST /mesh/deploy</c> on this machine's own gateway (M.ORCH-T3798): ships the build in <paramref name="folder"/> to
    /// <paramref name="node"/> over its mesh link, as the build for <paramref name="rid"/> (null: this machine's runtime identifier;
    /// M.ORCH-T4752). The result's <c>OverLink</c> is false when there is no link and nothing was sent, and its <c>Rid</c> is what the
    /// node said it runs. An error instead when the gateway didn't run the route at all. Never throws.
    /// </summary>
    public async Task<(Mesh.Transport.DeployResult? Result, string? Error)> DeployAsync(string node, string app, string commit, int version, string folder, TimeSpan timeout, CancellationToken ct, string? rid = null)
    {
        const string route = "/mesh/deploy";
        if (BaseUrl is null) return (null, $"its gateway URL ({Remote.Url}) isn't an https address");
        await MintIfDueAsync(ct).ConfigureAwait(false);
        if (token is null) return (null, "couldn't get a token from this machine's gateway: " + (mintProblem ?? "no owner key here"));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl + route) { Content = JsonContent.Create(new { node, app, commit, version, folder, rid }) };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(timeout);
            using var response = await http.SendAsync(request, bounded.Token).ConfigureAwait(false);
            var text = (await response.Content.ReadAsStringAsync(bounded.Token).ConfigureAwait(false)).Trim();
            if (response.StatusCode == HttpStatusCode.OK)
            {
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("ok", out var ok) && root.TryGetProperty("overLink", out var overLink))
                        return (new(ok.GetBoolean(), root.TryGetProperty("exit", out var exit) && exit.TryGetInt32(out var code) ? code : 0,
                            root.TryGetProperty("reason", out var reason) ? reason.GetString() : null, overLink.GetBoolean(),
                            root.TryGetProperty("rid", out var told) && told.ValueKind == JsonValueKind.String ? told.GetString() : null), null);
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
                return (null, "this machine's gateway answered without a result");
            }
            return (null, (int)response.StatusCode switch
            {
                404 => $"this machine's gateway has no {route} (it is older than this CLI, or this node isn't enrolled in the mesh)",
                401 or 403 => "this machine's gateway didn't accept its owner key",
                _ => text.Length > 0 ? text : $"this machine's gateway answered {(int)response.StatusCode}",
            });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (null, $"this machine's gateway didn't answer within {timeout.TotalMinutes:0} minutes"); }
        catch (HttpRequestException ex) { return (null, "this machine's gateway can't be reached: " + Describe(ex)); }
    }

    internal static string MirrorProbeProblem(int code, string body) => code switch
    {
        < 0 => body,
        404 => "its Orchestrator is older than this one (no /mesh/mirror-probe): update that machine",
        401 => "it didn't accept this machine's peer key (not paired with it, or its key was revoked): pair again with orchestrator mesh join --again",
        403 => "it only runs mirror probes for its owner's own tokens and its mesh peers' keys",
        _ => body.Trim() is { Length: > 0 } text ? $"it answered {code}: {text}" : $"it answered {code}",
    };

    /// <summary>The response header <c>GET /mesh/capture</c> names the sidebar's rectangle in (<c>x,y,width,height</c>).</summary>
    public const string CaptureSidebarHeader = "X-Sidebar";

    /// <summary>One authenticated request to the host: its status and body, or a negative status and why it couldn't be sent.</summary>
    private async Task<(int Status, string Body)> SendRawAsync(HttpMethod method, string route, object? body, CancellationToken ct)
    {
        if (BaseUrl is null) return (-1, $"The host's gateway URL ({Remote.Url}) isn't an https address.");
        await MintIfDueAsync(ct).ConfigureAwait(false);
        if (token is null) return (-1, "Couldn't reach the host for a token: " + (mintProblem ?? "no key here (orchestrator machine connect)") + ".");
        try
        {
            using var request = new HttpRequestMessage(method, BaseUrl + route);
            if (body is not null) request.Content = JsonContent.Create(body);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(TicketsTimeout);
            using var response = await http.SendAsync(request, bounded.Token).ConfigureAwait(false);
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (-1, "The host didn't answer in time."); }
        catch (HttpRequestException ex) { return (-1, "The host can't be reached: " + Describe(ex) + "."); }
    }

    /// <summary>
    /// Opens session <paramref name="sessionId"/>'s stream: a WebSocket to <c>/sessions/{id}/stream</c> (<c>?mode=watch</c> when
    /// <paramref name="watch"/>) with permessage-deflate, as a frame stream. Throws when it can't be opened (offline, refused, the
    /// session gone).
    /// </summary>
    public Task<Stream> ConnectAsync(string sessionId, bool watch, CancellationToken ct) =>
        OpenStreamAsync("/sessions/" + Uri.EscapeDataString(sessionId) + "/stream", watch, refreshes: true, ct);

    /// <summary>
    /// Opens mesh machine <paramref name="machine"/>'s session <paramref name="sessionId"/> over this machine's mesh link
    /// (M.ORCH-T3882): a WebSocket to this gateway's <c>/mesh/peers/{machine}/sessions/{id}/stream</c>, so the client is
    /// <see cref="LocalRemote"/>'s. No token refresher: the link carries no credential. Throws when it can't be opened (no link,
    /// a machine the roster doesn't name, the peer refusing).
    /// </summary>
    public Task<Stream> ConnectPeerAsync(string machine, string sessionId, bool watch, CancellationToken ct) =>
        OpenStreamAsync("/mesh/peers/" + Uri.EscapeDataString(machine) + "/sessions/" + Uri.EscapeDataString(sessionId) + "/stream", watch, refreshes: false, ct);

    private async Task<Stream> OpenStreamAsync(string route, bool watch, bool refreshes, CancellationToken ct)
    {
        // A link-only peer's session stream opens on this machine's own gateway, which carries it over the link (M.ORCH-T4558).
        if (linkOnly)
            return Local() is { } here
                ? await here.OpenStreamAsync("/mesh/peers/" + Uri.EscapeDataString(GatewayRemotes.RosterMachine(Remote)) + route, watch, refreshes: false, ct).ConfigureAwait(false)
                : throw new InvalidOperationException("This machine's gateway isn't running, so there's no mesh link to open it over.");
        // A stream isn't an HTTP call the link route carries (M.ORCH-T4465): a peer's opens at its own URL, as before.
        if (linkPeer) return await Direct().OpenStreamAsync(route, watch, refreshes, ct).ConfigureAwait(false);
        if (BaseUrl is null) throw new InvalidOperationException($"Gateway {Remote.Name}'s URL isn't an https address.");
        await MintIfDueAsync(ct).ConfigureAwait(false);
        if (token is null) throw new InvalidOperationException($"Gateway {Remote.Name} has no token this Windows user can open.");
        var url = new Uri("wss" + BaseUrl["https".Length..] + route + (watch ? "?mode=watch" : ""));
        var socket = new ClientWebSocket();
        try
        {
            socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
            // permessage-deflate (spike section 5): VT compresses 5 to 10x. The gateway offers it with a 15-bit window and
            // context takeover (M.ORCH-T933); asking for the same makes it negotiate.
            socket.Options.DangerousDeflateOptions = new WebSocketDeflateOptions
            {
                ClientMaxWindowBits = 15,
                ServerMaxWindowBits = 15,
                ClientContextTakeover = true,
                ServerContextTakeover = true,
            };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ConnectTimeout);
            await ConnectSocketAsync(socket, url, timeout.Token).ConfigureAwait(false);
            return new WebSocketFrameStream(socket, !refreshes || latest is null && ownerKey is null && memberKey is null ? null : FreshToken, token);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Opens this mesh peer's shared UI stream (M.ORCH-T3031): a WebSocket to <c>GET /mesh/ui/stream</c> with a token minted from
    /// this machine's peer key, over the pinned certificate, Ping/Pong every <paramref name="keepAlive"/> so a dead link is found.
    /// The caller sends the hello and reads the batches (<see cref="Term.MeshUiStreamWire"/>). Throws when it can't be opened
    /// (offline, refused, a build from before the stream).
    /// </summary>
    public async Task<ClientWebSocket> OpenUiStreamAsync(TimeSpan keepAlive, CancellationToken ct)
    {
        if (linkPeer) return await Direct().OpenUiStreamAsync(keepAlive, ct).ConfigureAwait(false);
        if (BaseUrl is null) throw new InvalidOperationException($"Gateway {Remote.Name}'s URL isn't an https address.");
        await MintIfDueAsync(ct).ConfigureAwait(false);
        if (token is null) throw new InvalidOperationException(mintProblem ?? $"Gateway {Remote.Name} has no token this Windows user can open.");
        var url = new Uri("wss" + BaseUrl["https".Length..] + Term.MeshUiStreamWire.Path);
        var socket = new ClientWebSocket();
        try
        {
            socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
            socket.Options.KeepAliveInterval = keepAlive;
            socket.Options.KeepAliveTimeout = keepAlive * 2;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ConnectTimeout);
            await ConnectSocketAsync(socket, url, timeout.Token).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Opens mesh machine <paramref name="machine"/>'s chat <paramref name="chatId"/> over this machine's mesh link (M.ORCH-T4783): a
    /// WebSocket to this gateway's <c>/mesh/peers/{machine}/chats/{id}/stream</c> with the owner token, over the pinned certificate and
    /// without permessage-deflate, so the client is <see cref="LocalRemote"/>'s. The caller sends and reads the chat's JSON-RPC
    /// text messages. Throws an <see cref="HttpRequestException"/> naming what the gateway answered (404 a machine or chat the
    /// roster or peer refuses, 502 no link, 401 or 403 the token), or an <see cref="InvalidOperationException"/> when it can't be tried.
    /// Neither the token nor a message is logged or put in the exception.
    /// </summary>
    public async Task<ClientWebSocket> OpenPeerChatAsync(string machine, string chatId, CancellationToken ct)
    {
        if (linkOnly || linkPeer) throw new InvalidOperationException("A peer's chat opens on this machine's own gateway.");
        if (BaseUrl is null) throw new InvalidOperationException($"Gateway {Remote.Name}'s URL isn't an https address.");
        await MintIfDueAsync(ct).ConfigureAwait(false);
        if (token is null) throw new InvalidOperationException(mintProblem ?? $"Gateway {Remote.Name} has no token this Windows user can open.");
        var url = new Uri("wss" + BaseUrl["https".Length..] + "/mesh/peers/" + Uri.EscapeDataString(machine) + "/chats/" + Uri.EscapeDataString(chatId) + "/stream");
        var socket = new ClientWebSocket();
        try
        {
            socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ConnectTimeout);
            try { await ConnectSocketAsync(socket, url, timeout.Token).ConfigureAwait(false); }
            catch (WebSocketException ex) when (socket.HttpStatusCode is var status && (int)status >= 400)
            {
                throw new HttpRequestException(status switch
                {
                    HttpStatusCode.NotFound => $"{machine} doesn't have that chat, or isn't a machine this one may open it on.",
                    HttpStatusCode.BadGateway => $"There is no mesh link to {machine} right now.",
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "This machine's gateway refused the owner token.",
                    _ => $"This machine's gateway answered {(int)status} opening {machine}'s chat.",
                }, ex, status);
            }
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Connects <paramref name="socket"/> to <paramref name="url"/> over the pinned certificate. A mesh peer's stream is
    /// counted on its Flow edge as its HTTP calls are (M.ORCH-T4229): the socket connects through a handler of its own with
    /// <see cref="Flow.MeshHttpFlow.Connect"/>, which holds the certificate check there, since a socket given a handler takes
    /// none of its own; the upgraded connection is the socket's, so the handler goes once it is open.</summary>
    private async Task ConnectSocketAsync(ClientWebSocket socket, Uri url, CancellationToken ct)
    {
        if (flow is null)
        {
            socket.Options.RemoteCertificateValidationCallback = (_, cert, _, errors) => Trusted(cert, errors);
            await socket.ConnectAsync(url, ct).ConfigureAwait(false);
            return;
        }
        using var invoker = new HttpMessageInvoker(new SocketsHttpHandler
        {
            ConnectCallback = Flow.MeshHttpFlow.Connect(flow),
            PooledConnectionLifetime = TimeSpan.Zero,
            UseCookies = false,
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, cert, _, errors) => Trusted(cert, errors) },
        });
        await socket.ConnectAsync(url, invoker, ct).ConfigureAwait(false);
    }

    /// <summary>The member's token for this gateway as the settings hold it now: only while the remote still names the same
    /// gateway (URL and pin), so a token meant for another one never goes to this one. Null when there is none.</summary>
    internal string? FreshToken()
    {
        // The owner's own host: the token this client minted last (the wall's listing re-mints it before it runs low).
        if (ownerKey is not null || memberKey is not null) return token;
        if (latest?.Invoke() is not { } now) return null;
        if (GatewayRemotes.NormalizeUrl(now.Url) != BaseUrl || GatewayRemotes.NormalizePin(now.CertSha256) != pin) return null;
        return GatewayRemotes.Token(now);
    }

    /// <summary>Disposes the HTTP client and the token-minting lock.</summary>
    public void Dispose()
    {
        http.Dispose();
        minting.Dispose();
        local?.Dispose();
        direct?.Dispose();
    }
}
