using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.HttpResults;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Gateway;

/// <summary>The mesh link endpoint's handler (it runs the inner mutual TLS and keeps the link while the request lives) and the
/// WebSocket's keep-alive and idle timeout, from the link settings.
/// <c>Accept</c> runs its second argument once the peer proved a mesh certificate, which takes back the throttle's count.</summary>
internal sealed record MeshLinkEndpoint(Func<Stream, Action, CancellationToken, Task> Accept, TimeSpan KeepAlive, TimeSpan IdleTimeout);

/// <summary>Everything the endpoints use; the gateway's Program builds the real one, a test its own.</summary>
internal sealed class GatewayServices
{
    public required GatewayOptions Options { get; init; }
    public required GatewayTokens Tokens { get; init; }
    public required byte[] OwnerKey { get; init; }
    public required IGatewayGrants Grants { get; init; }
    public required ISessionSource Sessions { get; init; }
    public required IPipeConnector Pipes { get; init; }
    public required GatewayLog Log { get; init; }

    /// <summary>Whose machine this is (M.ORCH-T5007), asked on each request that would start something here.</summary>
    public Func<MindAttic.SideBar.Mesh.Transport.NodeOwnership> Ownership { get; init; } = MindAttic.SideBar.Mesh.Transport.NodeOwnership.Here;
    public LoginThrottle Throttle { get; } = new();
    public LoginThrottle PeerAddressThrottle { get; } = new(maxFailures: LoginThrottle.MaxPeerKeyFailuresPerAddress);

    /// <summary>Each session's title as <c>GET /sessions</c> last listed it while not paused, by lower-case id: what it lists
    /// while the session is paused (M.ORCH-T981). Only live sessions are kept.</summary>
    internal ConcurrentDictionary<string, string?> ListedTitles { get; } = new(StringComparer.Ordinal);

    /// <summary>Each hosted CLI's badge as this machine's dashboard shows it, by session id (M.ORCH-T2816): <see cref="TermActivity.Read"/>
    /// by default, a test's own otherwise.</summary>
    public Func<IReadOnlyDictionary<string, TermActivityEntry>> ReadActivity { get; init; } = () => TermActivity.Read(DateTime.UtcNow);

    /// <summary>A Claude session's turn as its state file says it now (M.ORCH-T5571): <see cref="ContextCycler.ReadTurn"/> by default.</summary>
    public Func<string, SessionTurn?> ReadTurn { get; init; } = session => new ContextCycler().ReadTurn(session, DateTime.UtcNow);

    /// <summary>Where answered questions are kept; null for <see cref="CliAnswer.DefaultDirectory"/>.</summary>
    public string? AnsweredDirectory { get; init; }

    /// <summary>Caps how many unauthenticated refusals reach the audit (M.ORCH-T988).</summary>
    public RefusalBudget Refusals { get; } = new();

    /// <summary>Every attach, detach, refusal and remote input count (M.ORCH-T934); the gateway's Program spools them.</summary>
    public IGatewayAudit Audit { get; init; } = NoAudit.Instance;

    /// <summary>How often a stream writes its input counts and checks its access again (a revoked grant closes it).</summary>
    public TimeSpan AuditInterval { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>The clock audit records are stamped with.</summary>
    public Func<DateTime> Clock { get; init; } = () => DateTime.UtcNow;

    /// <summary>The owner's choices of what is shared, masked and paused (M.ORCH-T935): <c>broadcast.json</c>, reread as it
    /// changes. The default shares nothing.</summary>
    public IBroadcastControl Broadcast { get; init; } = new FixedBroadcast(new TermBroadcastSettings());

    /// <summary>What the masker hides: the token shapes, and the Vault's values once loaded.</summary>
    public SecretMasker Secrets { get; init; } = SecretMasker.ShapesOnly;

    /// <summary>Who is attached remotely, announced on the status bus.</summary>
    public WatcherBoard Watchers { get; init; } = new(null, null);

    /// <summary>The org members' own keys (hub phase 1, M.ORCH-T1640): <c>members.json</c>, reread as it changes. The default has
    /// none, so only the owner key mints a token.</summary>
    public IMemberKeys MemberKeys { get; init; } = NoMemberKeys.Instance;

    /// <summary>The mesh peers' keys (M.ORCH-T2556): <c>peers.json</c>, reread as it changes. The default has none.</summary>
    public IPeerKeys PeerKeys { get; init; } = NoPeerKeys.Instance;

    /// <summary>Admitting a new mesh machine at <c>POST /mesh/join</c> (M.ORCH-T2589); none by default.</summary>
    public IMeshJoin MeshJoin { get; init; } = NoMeshJoin.Instance;

    /// <summary>Join-code enrolment at <c>POST /mesh/enrol</c> and <c>/mesh/enrol/collect</c> (M.ORCH-T3780), and key rotation at
    /// <c>POST /mesh/rotate</c> (M.ORCH-T3791): the step (<c>submit</c>, <c>collect</c> or <c>rotate</c>), the caller's address and the body, to an exit code and output (<c>orchestrator mesh
    /// enrol</c>'s). None by default, and then each answers 404.</summary>
    public Func<string, string, string, CancellationToken, Task<(int ExitCode, string Output)>>? MeshEnrol { get; init; }

    /// <summary>Hands a mesh peer's <c>GET /mesh/link</c> WebSocket to this node's link manager (M.ORCH-T3700,
    /// <c>PeerConnectionManager.AcceptWssAsync</c>). None by default, and then it answers 404.</summary>
    public MeshLinkEndpoint? MeshLink { get; init; }

    /// <summary>This machine's mesh links with their path and round trip, at <c>GET /mesh/paths</c> on loopback (M.ORCH-T3707,
    /// <see cref="MindAttic.SideBar.Mesh.MeshPaths.Of"/>). None by default, and then it answers 404.</summary>
    public Func<IReadOnlyList<MindAttic.SideBar.Mesh.MeshPaths.Link>>? MeshPaths { get; init; }

    /// <summary>How this machine's last registration with its rendezvous went, at <c>GET /mesh/rendezvous</c> on loopback
    /// (M.ORCH-T5182). None, or null from it, answers 404.</summary>
    public Func<MindAttic.SideBar.Mesh.Transport.RendezvousStatus?>? MeshRendezvous { get; init; }

    /// <summary>This machine's mesh links with their Flow counters and each channel kind's, at <c>GET /mesh/flow</c> on loopback
    /// for the owner's own token (M.ORCH-T4117, <see cref="MindAttic.SideBar.Flow.MeshFlow.Report"/>). None by default, and
    /// then it answers 404.</summary>
    public Func<IReadOnlyList<MindAttic.SideBar.Flow.MeshFlow.Link>>? MeshFlow { get; init; }

    /// <summary>Ships a build on this machine to a peer over its mesh link at <c>POST /mesh/deploy</c> (M.ORCH-T3798,
    /// <see cref="GatewayMeshDeploy.For(MindAttic.SideBar.Mesh.Transport.PeerConnectionManager, MindAttic.SideBar.Mesh.Transport.DeployOptions)"/>).
    /// None by default, and then it answers 404.</summary>
    public Func<MeshDeployRequest, CancellationToken, Task<MindAttic.SideBar.Mesh.Transport.DeployResult>>? MeshDeploy { get; init; }

    /// <summary>Sends this machine's prompt-log rows to the hub at <c>POST /mesh/hub/activity</c> (M.ORCH-T5174,
    /// <see cref="GatewayHubActivity"/>). None by default, and then it answers 404.</summary>
    public Func<System.Text.Json.Nodes.JsonObject, CancellationToken, Task<System.Text.Json.Nodes.JsonNode?>>? HubActivity { get; init; }

    /// <summary>The hub's store operations at <c>POST /mesh/hub/{op}</c> for a peer's token (M.ORCH-T5167). None by default: 404.</summary>
    internal GatewayHubHttp? HubHttp { get; init; }

    /// <summary>Calls the hub's <c>store.*</c> methods for this machine's own processes at <c>POST /mesh/hub-call</c> (M.ORCH-T5603,
    /// <see cref="GatewayHubCall"/>). None by default, and then it answers 404.</summary>
    public Func<string, System.Text.Json.Nodes.JsonObject, CancellationToken, Task<System.Text.Json.Nodes.JsonNode?>>? HubCall { get; init; }

    /// <summary>Sends a file on this machine to a peer over its mesh link at <c>POST /mesh/send</c> (M.ORCH-T5189,
    /// <see cref="GatewayPeerFile"/>). None by default, and then it answers 404.</summary>
    public Func<MeshSendRequest, CancellationToken, Task<(bool Known, MindAttic.SideBar.Mesh.Transport.FileTransferResult? Result)>>? MeshSend { get; init; }

    /// <summary>Opens a peer's session over its mesh link for <c>GET /mesh/peers/{machine}/sessions/{id}/stream</c> (M.ORCH-T3880,
    /// <see cref="GatewayPeerStream.For(MindAttic.SideBar.Mesh.Transport.PeerConnectionManager)"/>): the machine, the session,
    /// whether only to watch; null when the roster names no such machine. None by default, and then it answers 404.</summary>
    public Func<string, string, bool, CancellationToken, Task<Stream?>>? PeerStream { get; init; }

    /// <summary>Opens a peer's chat over its mesh link for <c>GET /mesh/peers/{machine}/chats/{id}/stream</c> (M.ORCH-T4732,
    /// <see cref="GatewayPeerChatStream.For(MindAttic.SideBar.Mesh.Transport.PeerConnectionManager)"/>): the machine and the chat;
    /// null when the roster names no such machine. None by default, and then it answers 404.</summary>
    public Func<string, string, CancellationToken, Task<MindAttic.SideBar.Mesh.Transport.PeerChannel?>>? PeerChat { get; init; }

    /// <summary>Calls a method of a peer's rpc channel over its mesh link for <c>GET /mesh/peers/{machine}/health</c> (M.ORCH-T4084,
    /// <see cref="GatewayPeerRpc.For(MindAttic.SideBar.Mesh.Transport.PeerConnectionManager)"/>): the machine and the method, to
    /// whether the roster names the machine and the call's result. None by default, and then it answers 404.</summary>
    public Func<string, string, CancellationToken, Task<(bool Known, System.Text.Json.Nodes.JsonNode? Result)>>? PeerRpc { get; init; }

    /// <summary>Asks a peer about one of its CLIs over its mesh link for <see cref="GatewayPeerCli.Route"/> (M.ORCH-T5480): the machine,
    /// the rpc method and its params, to whether the roster names the machine and its answer. None by default, and then it answers 404.</summary>
    public Func<string, string, System.Text.Json.Nodes.JsonNode, CancellationToken, Task<(bool Known, System.Text.Json.Nodes.JsonNode? Result)>>? PeerCli { get; init; }

    /// <summary>Asks a peer to admit this machine over its mesh link for <c>POST /mesh/peers/{machine}/join</c> (M.ORCH-T4243,
    /// <see cref="GatewayPeerRpc.JoinFor(MindAttic.SideBar.Mesh.Transport.PeerConnectionManager)"/>): the machine and the join's
    /// params, to whether the roster names the machine and its answer. None by default, and then it answers 404.</summary>
    public Func<string, System.Text.Json.Nodes.JsonNode, CancellationToken, Task<(bool Known, System.Text.Json.Nodes.JsonNode? Result)>>? PeerJoin { get; init; }

    /// <summary>Calls a peer's gateway route over its mesh link for <c>/mesh/peers/{machine}/gw/{**path}</c> (M.ORCH-T4462,
    /// <see cref="GatewayPeerHttp.For(MindAttic.SideBar.Mesh.Transport.PeerConnectionManager)"/>): the machine and the request,
    /// to the peer's answer, or null when the roster names no such machine. None by default, and then it answers 404.</summary>
    public Func<string, MindAttic.SideBar.Mesh.Transport.PeerHttpRequest, CancellationToken, Task<MindAttic.SideBar.Mesh.Transport.PeerHttpResponse?>>? PeerHttp { get; init; }

    /// <summary>The peer tokens minted for calls arriving over a mesh link while each is replayed (M.ORCH-T4462): checked against the
    /// roster instead of <c>peers.json</c>.</summary>
    public LinkPeerTokens LinkTokens { get; } = new();

    /// <summary>Hands a mesh peer's poke at <c>POST /mesh/poke</c> to this machine's dashboards (M.ORCH-T2693); none by default.</summary>
    public Action<MeshPokeEvent> MeshPoked { get; init; } = _ => { };

    /// <summary>Hands a repo-pushed event a mesh peer posted at <c>POST /mesh/repo-pushed</c> to this machine's daemon (M.ORCH-T3355):
    /// true when it got there or will be retried; none by default.</summary>
    public Func<MeshRepoPushedMessage, string, bool> RepoPushed { get; init; } = (_, _) => false;

    /// <summary>The daemon's last repo-pushed event per repo and branch, a JSON array, for <c>GET /mesh/repo-heads</c> (M.ORCH-T3355);
    /// <c>[]</c> by default.</summary>
    public Func<string> RepoHeads { get; init; } = () => "[]";

    /// <summary>The GitHub push webhook's secret (M.ORCH-T3360), read from the Vault; null or empty while the owner hasn't stored it,
    /// and then <c>POST /github/push</c> answers 404. None by default.</summary>
    public Func<byte[]?> GitHubWebhookSecret { get; init; } = () => null;

    /// <summary>Hands a signed GitHub branch push to this machine's daemon (M.ORCH-T3360): true when it got there or will be retried;
    /// none by default.</summary>
    public Func<GitHubPushMessage, bool> GitHubPushed { get; init; } = _ => false;

    /// <summary>The shared UI state <c>GET /mesh/ui/stream</c> serves (M.ORCH-T3030), fed by <see cref="MeshUiFeed"/> (M.ORCH-T3044); none
    /// by default, and then, or until its first snapshot, the endpoint answers 503.</summary>
    public MeshUiMirror? MeshUi { get; init; }

    /// <summary>This machine's topics, sent on <c>GET /mesh/ui/stream</c> to a peer that asks for them (M.ORCH-T5753); none by default.</summary>
    public MindAttic.SideBar.Mesh.PeerTopics? Topics { get; init; }

    /// <summary>Hands the topics a peer sent up <c>GET /mesh/ui/stream</c> to this machine's daemon (M.ORCH-T5753); none by default.</summary>
    public Action<IReadOnlyList<MindAttic.SideBar.Status.ChangeNotice>> TopicsTaken { get; init; } = _ => { };

    /// <summary>The session owners' consents to other members' interact grants (hub phase 2, M.ORCH-T1641), in memory.</summary>
    public GatewayConsents Consents { get; init; } = new();

    /// <summary>The Windows account each hosted session runs under (hub phase 2): this gateway's own user by default; the served
    /// gateway answers a member's account for the hosts it started under one (<see cref="MemberAwareAccounts"/>, M.ORCH-T1667).</summary>
    public ISessionAccounts SessionAccounts { get; init; } = HostUserAccounts.Instance;

    /// <summary>Starts and stops CLIs for members' clients (hub phase 2); none by default.</summary>
    public ISessionLauncher Launcher { get; init; } = NoLauncher.Instance;

    /// <summary>Unlisted echo-shell sessions for <c>orchestrator mesh mirror-check</c> (M.ORCH-T2832), at <c>POST /mesh/mirror-probe</c>;
    /// none by default.</summary>
    public IMirrorProbes MirrorProbes { get; init; } = NoMirrorProbes.Instance;

    /// <summary>Runs <c>orchestrator mesh mirror-check &lt;peer&gt; --json</c> here for <c>POST /mesh/mirror-check</c> (M.ORCH-T3106): its exit
    /// code and output.</summary>
    public Func<string, CancellationToken, Task<(int ExitCode, string Output)>> MirrorCheck { get; init; } = TicketsRunner.RunMirrorCheckAsync;

    /// <summary>Runs <c>orchestrator db cutover --yes</c> here for <c>POST /mesh/store-cutover</c> (M.ORCH-T3299), allowed the time given: its exit code and report.</summary>
    public Func<TimeSpan, CancellationToken, Task<(int ExitCode, string Output)>> StoreCutover { get; init; } = TicketsRunner.RunStoreCutoverAsync;

    /// <summary>Runs bare <c>orchestrator db</c> here for <c>GET /mesh/store-status</c> (M.ORCH-T3299): its exit code and output.</summary>
    public Func<CancellationToken, Task<(int ExitCode, string Output)>> StoreStatus { get; init; } = TicketsRunner.RunStoreStatusAsync;

    /// <summary>Whose machines a mesh link joins and what scope <c>member-node</c> may see (M.ORCH-T5004); null serves no such link.</summary>
    public MemberNodes? MemberNodes { get; init; }

    /// <summary>Where the hosted sessions' tab files are (M.ORCH-T2795, <see cref="TermTab"/>): the sessions folder when null.</summary>
    public string? TabDirectory { get; init; }

    /// <summary>This machine's ChatHost, which the <c>/chats</c> routes call (M.ORCH-T4689).</summary>
    public MindAttic.SideBar.Chats.IChatHostConnector ChatHost { get; init; } = new MindAttic.SideBar.Chats.ChatHostSocket();
}

/// <summary>A session as <c>GET /sessions</c> lists it: never its command line, folder, config dir, pipe or host pid.</summary>
internal sealed record GatewaySession(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("login")] string? Login,
    [property: JsonPropertyName("repo")] string? Repo,
    [property: JsonPropertyName("cols")] int Cols,
    [property: JsonPropertyName("rows")] int Rows,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("exitCode")] int? ExitCode,
    [property: JsonPropertyName("startedUtc")] DateTime StartedUtc,
    [property: JsonPropertyName("protocol")] int Protocol,
    [property: JsonPropertyName("access")] string Access,
    [property: JsonPropertyName("paused")] bool Paused,
    [property: JsonPropertyName("isMenu")] bool IsMenu,
    // Hub phase 2 (M.ORCH-T1641), only while it's on (null otherwise, and left out): the member who owns the session, and where an
    // interact grant that waits on their consent stands (ask, pending or denied; gone once they allow it).
    [property: JsonPropertyName("owner")] string? Owner = null,
    [property: JsonPropertyName("consent")] string? Consent = null,
    // M.ORCH-T2816: busy, idle or asking and its running subagents, as this machine's dashboard badges it (TermActivity); left out
    // while unknown (no dashboard running, a Launcher menu, a paused session), which a reader takes as unknown, never idle.
    [property: JsonPropertyName("activity")] string? Activity = null,
    [property: JsonPropertyName("subagents")] int? Subagents = null,
    // M.ORCH-T2833: the agent state behind that badge (TermActivityEntry, M.ORCH-T2831): the agent its CLI runs as, its claude.exe
    // pid, its model, the ticket it works (masked as the title is) and its context fill; each left out while unknown, and with the
    // badge while it is paused, a Launcher menu or exited.
    [property: JsonPropertyName("agent")] string? Agent = null,
    [property: JsonPropertyName("cliPid")] int? CliPid = null,
    [property: JsonPropertyName("model")] string? Model = null,
    [property: JsonPropertyName("ticket")] string? Ticket = null,
    [property: JsonPropertyName("contextPercent")] double? ContextPercent = null,
    // M.ORCH-T2795: the tab name (masked as the title is) and #RRGGBB colour its host keeps with it (TermTab); left out when it has none.
    [property: JsonPropertyName("tabName")] string? TabName = null,
    [property: JsonPropertyName("tabColor")] string? TabColor = null,
    // M.ORCH-T3515: held by the pace gate (TermActivity.Paced), sent as activity "busy" so an older peer reads it as busy, and when
    // its login's paced window resets (UTC); each left out otherwise.
    [property: JsonPropertyName("paced")] bool? Paced = null,
    [property: JsonPropertyName("pacedUntil")] DateTime? PacedUntilUtc = null,
    // M.ORCH-T3496: what it asks while its badge reads asking (TermActivityEntry.AskingText), masked as the title is; left out otherwise.
    [property: JsonPropertyName("askingText")] string? AskingText = null,
    // M.ORCH-T3551: the CLI provider its tab runs (TermTab.Provider), so another node labels it as this one's tab does; left out when
    // its tab file names none.
    [property: JsonPropertyName("provider")] string? Provider = null,
    // M.ORCH-T5571: which question AskingText is, for an answer to name; left out as it is.
    [property: JsonPropertyName("askingId")] string? AskingId = null);

/// <summary><c>PUT /sessions/{id}/tab</c>'s body (M.ORCH-T2795): a name and a <c>#RRGGBB</c> colour, each left as it is when absent
/// and cleared when "".</summary>
internal sealed record TabRequest(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("color")] string? Color);

internal sealed record TokenRequest(
    [property: JsonPropertyName("ownerKey")] string? OwnerKey,
    [property: JsonPropertyName("scope")] string? Scope,
    [property: JsonPropertyName("minutes")] int? Minutes,
    [property: JsonPropertyName("memberKey")] string? MemberKey = null,
    [property: JsonPropertyName("peerKey")] string? PeerKey = null);

/// <summary><c>POST /tickets</c>'s body: the tickets CLI's arguments, and the folder (relative to the workspace root) it was
/// typed in, which picks the repo a command without <c>--repo</c> means.</summary>
internal sealed record TicketsRequest(
    [property: JsonPropertyName("args")] List<string>? Args,
    [property: JsonPropertyName("directory")] string? Directory);

internal sealed record TicketsResponse(
    [property: JsonPropertyName("exitCode")] int ExitCode,
    [property: JsonPropertyName("output")] string Output);

internal sealed record TokenResponse(
    [property: JsonPropertyName("token")] string Token,
    [property: JsonPropertyName("subject")] string Subject,
    [property: JsonPropertyName("scope")] string Scope,
    [property: JsonPropertyName("expiresUtc")] DateTime ExpiresUtc,
    [property: JsonPropertyName("rekey"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Rekey = false);

/// <summary>
/// The gateway's HTTP surface (M.ORCH-T933):
/// <list type="bullet">
/// <item><c>GET /health</c>: unauthenticated liveness, <c>{ ok, version, protocol }</c> (protocol: the mesh protocol, M.ORCH-T2568).</item>
/// <item><c>POST /auth/token</c>: <c>{ ownerKey, scope?, minutes? }</c> to a short-lived bearer token; five wrong keys from one
/// address in five minutes and it answers 429 until they age out. <c>{ memberKey, ... }</c> instead (hub phase 1, M.ORCH-T1640):
/// an active org member's own key, from <c>orchestrator machine invite</c>, to a token whose subject is their email. <c>{ peerKey, ... }</c>
/// (M.ORCH-T2556): a mesh peer's key, to an owner token with scope <c>peer</c>.</item>
/// <item><c>POST /mesh/join</c>: <c>{ machine, nonce, peerKeyForYou }</c> from a new mesh machine (M.ORCH-T2589), unauthenticated
/// but throttled like <c>/auth/token</c>: admitted only when Tailscale whois puts the caller under this machine's own Tailscale user
/// and the nonce is the one on its <c>mesh_members</c> row; <c>{ peerKey }</c> back, the key minted for it.</item>
/// <item><c>POST /mesh/enrol</c>: <c>{ code, machine, user, os, csr, mac }</c> from a machine joining with a code (M.ORCH-T3780),
/// unauthenticated but throttled like <c>/mesh/join</c>; <c>{ id, issuerMac, expires }</c> back once the code and the MAC over this
/// gateway's certificate check out, the join then waiting on a person's <c>orchestrator mesh approve</c>. <c>POST
/// /mesh/enrol/collect</c>: <c>{ id, proof }</c>, signed with the joiner's key, answers 202 while it waits and 200 with the
/// certificate, chain, root and peers once approved. Neither body is ever logged.</item>
/// <item><c>POST /mesh/rotate</c>: <c>{ oldCertificate, csr, proof }</c> from a member rotating its key (M.ORCH-T3791), signed with
/// its current key; throttled, capped and never logged like <c>/mesh/enrol</c>. An issuer answers 200 with the certificate on the
/// new key, its chain and the roster recording the rotation, 403 when the old certificate isn't a valid, unrevoked member.</item>
/// <item><c>GET /mesh/link</c>, a WebSocket from a mesh peer whose UDP is blocked (M.ORCH-T3700): no token; inside it the peer and
/// this node run mutual TLS 1.3 with their mesh certificates, and the link stays up as long as the request. Throttled like
/// <c>/mesh/join</c> (M.ORCH-T3787): an address whose peers fail the handshake five times in five minutes gets 429.</item>
/// <item><c>POST /mesh/remove</c>: <c>{ machine }</c> with the owner's or a peer's token (M.ORCH-T2591): revokes that machine's peer
/// key here and drops its peer remote; its tokens stop working on the next request.</item>
/// <item><c>POST /mesh/poke</c>: <c>{ what }</c> (members, sessions or stats) with a peer's token (M.ORCH-T2693): something changed on
/// that machine, so this machine's dashboards read the mesh at once (<see cref="MeshPokeBus"/>); <c>{ what: "ui", rev, epoch }</c>
/// (M.ORCH-T3021): it wrote the shared UI state, raised here as <c>mesh-ui</c> so the daemon and dashboards catch up.</item>
/// <item><c>POST /mesh/repo-pushed</c>: one repo-pushed event (docs/contracts/REPO_PUSHED.md) with a peer's token (M.ORCH-T3355):
/// a branch moved on that machine's push, so it goes on the daemon's inbox, which dedupes it by event id. <c>GET /mesh/repo-heads</c>
/// with a peer's token: the daemon's last event per repo and branch, for a peer back from offline to compare its checkouts with.</item>
/// <item><c>GET /mesh/ui/stream</c>, a WebSocket, with a peer's token (M.ORCH-T3030): the shared UI state's rows, a catch-up from
/// the client's epoch and watermark and then each row as it commits (<see cref="GatewayUiStream"/>, <see cref="MeshUiStreamWire"/>), and both machines' topics with their
/// numbers (M.ORCH-T5753).</item>
/// <item><c>GET /mesh/capture</c> with a peer's token (M.ORCH-T2792): a PNG of this machine's dashboard, which renders itself
/// (<c>orchestrator mesh capture</c>), the sidebar's <c>x,y,width,height</c> in its <c>X-Sidebar</c> header; 503 and why when none.</item>
/// <item><c>GET /mesh/ui-dump</c> with a peer's token (M.ORCH-T2997): this machine's shared UI state as <c>orchestrator ui dump
/// --json</c> prints it, for <c>orchestrator mesh compare</c>; 503 and why when it couldn't be read.</item>
/// <item><c>GET /mesh/ui-live</c> with a peer's token (M.ORCH-T3042): the shared UI replica this machine's running dashboard holds,
/// rows, epoch, watermark and outbox as <c>orchestrator mesh replica --json</c> prints it, for <c>mesh compare --live</c>; 503 and why
/// when there's no dashboard or it didn't answer.</item>
/// <item><c>GET /mesh/flow</c> with a peer's token (M.ORCH-T4706): this node's Flow summary as its rpc channel answers it
/// (<see cref="Mesh.Transport.FlowExchange.Answer"/>), for a peer reached under Tailscale; <c>?watch=1</c> says the peer watches its
/// metrics. 204 when UiHost hasn't written one.</item>
/// <item><c>POST /mesh/mirror-probe</c> and <c>DELETE /mesh/mirror-probe/{id}</c> with the owner's or a peer's interact token
/// (M.ORCH-T2832): start an unlisted echo-shell probe (<c>{ session }</c> back) or end one. A probe is never in <c>GET /sessions</c>;
/// its stream is reached by id with such a token alone, past the broadcast and grants.</item>
/// <item><c>POST /mesh/store-cutover</c> and <c>GET /mesh/store-status</c> with a peer's or the owner's interact token (M.ORCH-T3299):
/// runs <c>orchestrator db cutover --yes</c> or bare <c>orchestrator db</c> here, answering its exit code and output.</item>
/// <item><c>POST /mesh/mirror-check</c> with a peer's token (M.ORCH-T3106): runs <c>orchestrator mesh mirror-check &lt;that peer&gt; --json</c>
/// here, back against the calling peer's gateway, and answers its result as JSON (a failed check too); 503 and why when it couldn't run.</item>
/// <item><c>POST /tickets</c>: <c>{ args, directory? }</c> runs the tickets CLI here for the owner's own client (M.ORCH-T1479):
/// the owner's interact token, <c>{ exitCode, output }</c> back; or an active org member's interact token for
/// <see cref="MemberTickets"/>' allowlist, run as them and audited per member (hub phase 1, M.ORCH-T1640).</item>
/// <item><c>POST /branches</c>: <c>{ args }</c> runs <c>orchestrator branches</c> here (its listing or <c>report</c>, nothing else)
/// for the owner's own client's local test runs of work branches (M.ORCH-T1635); same token rule and answer as <c>/tickets</c>.</item>
/// <item><c>GET /sessions</c>: this machine's hosted sessions the caller may see.</item>
/// <item><c>GET /sessions/{id}/stream</c>, a WebSocket (permessage-deflate offered): the session's frames, both ways
/// (<see cref="TermBridge"/>); <c>?mode=watch</c> asks for read-only. It lasts as long as its token, or the latest fresh one
/// the viewer sends in a RefreshToken frame (M.ORCH-T1041); one that lapses ends it as "token expired", a replaced signing key
/// as "access revoked".</item>
/// </list>
/// Everything but <c>/health</c> and <c>/auth/token</c> needs <c>Authorization: Bearer &lt;token&gt;</c>. Every handler contains
/// its exceptions; nothing logs a token, a key or a header.
/// </summary>
internal static partial class GatewayApp
{
    public static string Version { get; } = typeof(GatewayApp).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>Whether this machine's dashboard runs in an interactive desktop session, for <c>/health</c> (M.ORCH-T2817): the mesh
    /// handshake fails a node whose dashboard is down or was started unseen in session 0 over SSH.</summary>
    /// <summary>What <c>GET /health</c> answers, and the rpc channel's <c>health</c> to a mesh peer (M.ORCH-T4084).</summary>
    internal static object Health() => new { ok = true, version = Version, protocol = TermGateway.MeshProtocol, dashboard = DashboardInteractive() };

    private static bool DashboardInteractive()
    {
        var any = false;
        foreach (var p in AppExes.DashboardNames.SelectMany(System.Diagnostics.Process.GetProcessesByName))
            using (p)
                try { any |= p.SessionId > 0; }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return any;
    }

    /// <summary>How many access checks in a row may fail before a stream is closed (M.ORCH-T984).</summary>
    public const int MaxWatchFailures = 2;

    /// <summary>How many refused token refreshes one stream logs and audits (M.ORCH-T1041); later ones are dropped unsaid.</summary>
    public const int MaxRefusedRefreshes = 5;

    /// <summary>Builds the app on <paramref name="builder"/> (Kestrel and TLS are the caller's).</summary>
    public static WebApplication Build(WebApplicationBuilder builder, GatewayServices services)
    {
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(services);
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull);
        var app = builder.Build();
        // A handler that throws past its own catch: a bare 500, never a developer page with details.
        app.UseExceptionHandler(e => e.Run(context =>
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            return Task.CompletedTask;
        }));
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
        UseKeptNodeRefusals(app, services);
        Map(app, services);
        return app;
    }

    private static void Map(WebApplication app, GatewayServices g)
    {
        app.MapGet("/health", () => Results.Json(Health()));

        // The mesh install key's public half (M.ORCH-T2628; MeshInstallKey.PublicKeyPath in Core), for enable-mesh-install.ps1
        // on a new machine: public, so no token.
        app.MapGet("/mesh/install-key", () =>
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MindAttic", "Mesh", "install-key.pub");
            return File.Exists(path) && File.ReadAllText(path).Trim() is { Length: > 0 } key ? Results.Text(key + "\n") : Results.NotFound();
        });

        app.MapPost("/auth/token", Results<Ok<TokenResponse>, UnauthorizedHttpResult, BadRequest, StatusCodeHttpResult> (TokenRequest? request, HttpContext http) =>
        {
            try
            {
                var from = http.Connection.RemoteIpAddress ?? IPAddress.None;
                // Counted before the key is checked (M.ORCH-T987), so concurrent guesses can't slip past the limit.
                // A peer's key is counted by itself, not its address (M.ORCH-T2850): one stale client of a machine can't lock the machine out.
                var throttleId = request is not null && string.IsNullOrEmpty(request.OwnerKey) && !string.IsNullOrWhiteSpace(request.PeerKey)
                    ? LoginThrottle.KeyId(request.PeerKey) : LoginThrottle.Key(from).ToString();
                // A peer key is also capped per source address, higher than the per-key ceiling, so guessing many different keys stays bounded (M.ORCH-T2860).
                var perKey = throttleId != LoginThrottle.Key(from).ToString();
                var addrAttempt = default(LoginThrottle.Attempt);
                var addrId = LoginThrottle.Key(from).ToString();
                if (perKey && !g.PeerAddressThrottle.TryBegin(addrId, out addrAttempt)) return TypedResults.StatusCode(StatusCodes.Status429TooManyRequests);
                if (!g.Throttle.TryBegin(throttleId, out var attempt))
                {
                    if (perKey) g.PeerAddressThrottle.Succeeded(addrId, addrAttempt);
                    return TypedResults.StatusCode(StatusCodes.Status429TooManyRequests);
                }
                if (request is null) return TypedResults.BadRequest();
                string subject;
                string? forcedScope = null, peerName = null;
                var superseded = false;
                if (GatewayKeys.Matches(g.OwnerKey, request.OwnerKey)) subject = g.Options.Owner;
                else if (string.IsNullOrEmpty(request.OwnerKey) && !string.IsNullOrWhiteSpace(request.PeerKey))
                {
                    // One of the owner's own mesh peers (docs/MESH_ARCHITECTURE.md b, M.ORCH-T2556): its token's subject is the owner,
                    // but its scope is always peer, which never reaches /branches, /tickets or the owner-key administration.
                    if (g.PeerKeys.Find(request.PeerKey) is not { } found)
                    {
                        var agent = TermStaleKeys.Agent(http.Request.Headers.UserAgent.ToString());
                        g.Log.Write($"token refused: unknown or revoked peer key {TermStaleKeys.ShortHash(request.PeerKey)} from {from}, presented by {agent}");
                        TermStaleKeys.Record(g.Options.DataDir, TermStaleKeys.ShortHash(request.PeerKey), agent, from.ToString(), DateTime.UtcNow);
                        AuditRefusal(g, "", from.ToString(), "unknown or revoked peer key");
                        return TypedResults.Unauthorized();
                    }
                    var peer = found.Peer;
                    // M.ORCH-T5004: never as the owner's peer to or from a member's own machine, whenever its key was made.
                    if (g.MemberNodes?.PeerRefusal(peer) is { } notOurs)
                    {
                        g.Log.Write($"token refused: peer key of {peer} from {from}: {notOurs}");
                        AuditRefusal(g, "", from.ToString(), $"peer key of {peer}: {notOurs}");
                        return TypedResults.Unauthorized();
                    }
                    superseded = found.Superseded;
                    g.Log.Write($"peer key of {peer}{(superseded ? " (superseded, in its grace)" : "")} presented from {from}");
                    subject = g.Options.Owner;
                    forcedScope = GatewayScopes.Peer;
                    peerName = peer;
                }
                else if (string.IsNullOrEmpty(request.OwnerKey) && !string.IsNullOrWhiteSpace(request.MemberKey))
                {
                    // An org member's own key (hub phase 1, M.ORCH-T1640): its token is theirs, never the owner's, and only while they
                    // are an active member; the ACL decides what it sees, the tickets allowlist what it runs.
                    var member = g.MemberKeys.Match(request.MemberKey);
                    if (member is null)
                    {
                        g.Log.Write($"token refused: unknown or revoked member key from {from}");
                        AuditRefusal(g, "", from.ToString(), "unknown or revoked member key");
                        return TypedResults.Unauthorized();
                    }
                    if (!g.Grants.IsActiveMember(member) || string.Equals(member, g.Options.Owner.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        g.Log.Write($"token refused: {member} isn't an active member, from {from}");
                        g.Audit.Write(Record(g, TermGatewayAudit.Refused, member, "", "none", from.ToString(), detail: "member key: not an active member"));
                        return TypedResults.Unauthorized();
                    }
                    subject = member;
                }
                else
                {
                    g.Log.Write($"token refused: wrong owner key from {from}");
                    AuditRefusal(g, "", from.ToString(), "wrong owner key");
                    return TypedResults.Unauthorized();
                }
                g.Throttle.Succeeded(throttleId, attempt);
                if (perKey) g.PeerAddressThrottle.Succeeded(addrId, addrAttempt);
                var scope = forcedScope ?? (request.Scope is null ? GatewayScopes.Interact : request.Scope.ToLowerInvariant());
                if (!GatewayScopes.MayAskFor(scope)) return TypedResults.BadRequest();
                var minutes = Math.Clamp(request.Minutes ?? g.Options.TokenMinutes, 1, GatewayOptions.MaxTokenMinutes);
                var (token, expires) = g.Tokens.Issue(subject, scope, TimeSpan.FromMinutes(minutes), peerName);
                g.Log.Write($"token issued to {subject} ({scope}, {minutes} min) for {from}");
                if (!ReferenceEquals(subject, g.Options.Owner)) g.MemberKeys.Seen(subject);
                return TypedResults.Ok(new TokenResponse(token, subject, scope, expires, superseded));
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "issuing a token failed; contained");
                return TypedResults.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapPost("/mesh/join", async (MeshJoinRequest? request, HttpContext http) =>
        {
            try
            {
                var from = http.Connection.RemoteIpAddress ?? IPAddress.None;
                if (!g.Throttle.TryBegin(from, out var attempt)) return Results.StatusCode(StatusCodes.Status429TooManyRequests);
                if (GatewayMesh.Malformed(request) is { } bad) { g.Log.Write($"mesh join from {from} refused: {bad}"); return Results.BadRequest(); }
                // Two checks (docs/MESH_ARCHITECTURE.md b): Tailscale says the caller is a node of this machine's own Tailscale user,
                // and the nonce is the one on the caller's own mesh_members row, which only that machine's SQL login could write.
                if (GatewayMesh.WhoisRefusal(g.MeshJoin, from) is { } refused)
                {
                    g.Log.Write($"mesh join of {request!.Machine} from {from} refused: {refused}");
                    AuditRefusal(g, "", from.ToString(), "mesh join: " + refused);
                    return Results.Json(new { error = refused }, statusCode: StatusCodes.Status403Forbidden);
                }
                var (exit, output) = await g.MeshJoin.AdmitAsync(request!.Machine!, request.Nonce!, request.PeerKeyForYou!, http.RequestAborted).ConfigureAwait(false);
                if (exit != 0 || GatewayMesh.MintedKey(output) is not { } key)
                {
                    var why = output.Trim() is { Length: > 0 } o ? o.Split('\n')[^1].Trim() : $"exit {exit}";
                    g.Log.Write($"mesh join of {request.Machine} from {from} refused: {why}");
                    AuditRefusal(g, "", from.ToString(), "mesh join: " + why);
                    return Results.Json(new { error = why }, statusCode: StatusCodes.Status403Forbidden);
                }
                g.Throttle.Succeeded(from, attempt);
                g.Log.Write($"mesh peer {request.Machine} admitted from {from}");
                return Results.Json(new MeshJoinResponse(key));
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "a mesh join failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapPost("/mesh/enrol", (Delegate)((HttpContext http) => EnrolAsync(g, http, GatewayMesh.EnrolSubmit)));
        app.MapPost("/mesh/enrol/collect", (Delegate)((HttpContext http) => EnrolAsync(g, http, GatewayMesh.EnrolCollect)));
        app.MapPost("/mesh/rotate", (Delegate)((HttpContext http) => EnrolAsync(g, http, GatewayMesh.EnrolRotate)));
        app.MapGet("/mesh/link", (Delegate)((HttpContext http) => MeshLinkAsync(http, g)));
        // orchestrator mesh doctor and its siblings on this machine read which path each peer's link took (M.ORCH-T3707).
        app.MapGet(MindAttic.SideBar.Mesh.MeshPaths.Route, (HttpContext http) =>
            http.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address) || g.MeshPaths is not { } paths
                ? Results.NotFound()
                : Results.Json(paths()));
        // The doctor's rendezvous check (M.ORCH-T5182).
        app.MapGet(MindAttic.SideBar.Mesh.Transport.RendezvousStatus.Route, (HttpContext http) =>
            http.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address) || g.MeshRendezvous?.Invoke() is not { } status
                ? Results.NotFound()
                : Results.Json(status));

        // The owner's mesh-flow route is mapped with the peer's one, below (M.ORCH-T4117, M.ORCH-T4706).
        app.MapPost(GatewayMeshDeploy.Route, async (MeshDeployRequest? request, HttpContext http) =>
        {
            try
            {
                // orchestrator mesh deploy on this machine (M.ORCH-T3798): only from loopback, and only the owner's own interact
                // token, never a peer's; it names a folder here to send.
                if (http.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address)) return Results.NotFound();
                if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http)); return Results.Unauthorized(); }
                if (!CanProbe(g, who) || who.Peer is not null) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (g.MeshDeploy is not { } deploy) return Results.NotFound();
                if (GatewayMeshDeploy.Malformed(request) is { } bad) return Results.Text(bad, statusCode: StatusCodes.Status400BadRequest);
                var result = await deploy(request!, http.RequestAborted).ConfigureAwait(false);
                g.Log.Write($"mesh deploy of {request!.App} {request.Commit} to {request.Node}: {(result.Ok ? "applied" : result.Reason)}");
                return Results.Json(new MeshDeployResponse(result.Ok, result.Exit, result.Reason, result.OverLink, result.Rid));
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "a mesh deploy failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        // M.ORCH-T5174: this machine's prompt hook appends its rows to the hub's log; loopback only, as /mesh/paths.
        app.MapPost(GatewayHubActivity.Route, async (HttpContext http) =>
        {
            try
            {
                if (http.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address)) return Results.NotFound();
                return await GatewayHubActivity.ServeAsync(g, http.Request, http.RequestAborted).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "a prompt-log append failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        // M.ORCH-T5167: a spoke whose mesh link is down calls the hub's store here; only a peer's token, whose machine is the caller.
        app.MapPost(GatewayHubHttp.Route, async (string op, HttpContext http) =>
        {
            try
            {
                if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http)); return Results.Unauthorized(); }
                if (PeerOf(who) is not { } peer) return Results.StatusCode(StatusCodes.Status403Forbidden);
                return g.HubHttp is { } hub ? await hub.ServeAsync(op, peer, http.Request.Body, http.RequestAborted).ConfigureAwait(false) : Results.NotFound();
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "a hub store call failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapPost(MindAttic.SideBar.Mesh.HubGatewayCall.Route, async (HttpContext http) =>
        {
            try
            {
                // This machine's daemon, UiHost and CLI call the hub's store (M.ORCH-T5603): only from loopback, and since it can
                // write, only the owner's own interact token, never a peer's, as POST /mesh/send.
                if (http.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address)) return Results.NotFound();
                if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http)); return Results.Unauthorized(); }
                if (!CanProbe(g, who) || who.Peer is not null) return Results.StatusCode(StatusCodes.Status403Forbidden);
                return await GatewayHubCall.ServeAsync(g, http.Request, http.RequestAborted).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "a hub call for this machine failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapPost(GatewayPeerFile.Route, async (MeshSendRequest? request, HttpContext http) =>
        {
            try
            {
                // orchestrator mesh send on this machine (M.ORCH-T5189): only from loopback, and only the owner's own interact
                // token, never a peer's; it names a file here to send.
                if (http.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address)) return Results.NotFound();
                if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http)); return Results.Unauthorized(); }
                if (!CanProbe(g, who) || who.Peer is not null) return Results.StatusCode(StatusCodes.Status403Forbidden);
                return await GatewayPeerFile.ServeAsync(g, request, http.RequestAborted).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "a mesh send failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        // This machine's dashboard attaches to a peer's session over the peer's mesh link (M.ORCH-T3880): only from loopback, and
        // only the owner's own interact token, never a peer's, as POST /mesh/deploy.
        app.Map(GatewayPeerStream.Route, async (HttpContext http, string machine, string id) =>
        {
            try
            {
                if (http.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address)) { http.Response.StatusCode = StatusCodes.Status404NotFound; return; }
                if (Authenticate(http, g) is not { } who)
                {
                    AuditRefusal(g, id, RemoteOf(http), TokenRefusal(http));
                    http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }
                if (!CanProbe(g, who) || who.Peer is not null) { http.Response.StatusCode = StatusCodes.Status403Forbidden; return; }
                var watch = string.Equals(http.Request.Query["mode"], "watch", StringComparison.OrdinalIgnoreCase);
                await GatewayPeerStream.ServeAsync(http, g, machine, id, watch).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, $"streaming {TermProtocol.Sanitize(machine)}'s session {TermProtocol.Sanitize(id)} failed; contained");
                if (!http.Response.HasStarted) http.Response.StatusCode = StatusCodes.Status500InternalServerError;
            }
        });

        // And to a peer's chat over its mesh link (M.ORCH-T4732): the same rules, only from loopback and only the owner's own token.
        app.Map(GatewayPeerChatStream.Route, async (HttpContext http, string machine, string id) =>
        {
            try
            {
                if (http.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address)) { http.Response.StatusCode = StatusCodes.Status404NotFound; return; }
                if (Authenticate(http, g) is not { } who)
                {
                    AuditRefusal(g, id, RemoteOf(http), TokenRefusal(http));
                    http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }
                if (!CanProbe(g, who) || who.Peer is not null) { http.Response.StatusCode = StatusCodes.Status403Forbidden; return; }
                await GatewayPeerChatStream.ServeAsync(http, g, machine, id).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, $"relaying {TermProtocol.Sanitize(machine)}'s chat {TermProtocol.Sanitize(id)} failed; contained");
                if (!http.Response.HasStarted) http.Response.StatusCode = StatusCodes.Status500InternalServerError;
            }
        });

        // orchestrator mesh handshake and doctor on this machine ask a peer's gateway health over its mesh link (M.ORCH-T4084):
        // only from loopback, and only the owner's own interact token, never a peer's, as POST /mesh/deploy. mesh compare asks its
        // capture, ui-dump and ui-live the same way (M.ORCH-T4242).
        foreach (var (route, method) in GatewayPeerRpc.Routes)
            app.MapGet(route, async (HttpContext http, string machine) =>
            {
                try
                {
                    if (http.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address)) return Results.NotFound();
                    if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http)); return Results.Unauthorized(); }
                    if (!CanProbe(g, who) || who.Peer is not null) return Results.StatusCode(StatusCodes.Status403Forbidden);
                    return await GatewayPeerRpc.ServeAsync(g, machine, method, http.RequestAborted).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    g.Log.Error(ex, $"asking {TermProtocol.Sanitize(machine)}'s {method} over its link failed; contained");
                    return Results.StatusCode(StatusCodes.Status500InternalServerError);
                }
            });

        // This machine's sidebar peeks at a peer's CLI, answers its question or replies to it (M.ORCH-T5480), under the same checks.
        // What is typed is never logged.
        app.MapPost(GatewayPeerCli.Route, async (System.Text.Json.Nodes.JsonObject? args, HttpContext http, string machine, string call) =>
        {
            try
            {
                if (http.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address)) return Results.NotFound();
                if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http)); return Results.Unauthorized(); }
                if (!CanProbe(g, who) || who.Peer is not null) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (GatewayPeerCli.Method(call) is not { } method) return Results.NotFound();
                if (args is null) return Results.BadRequest();
                return await GatewayPeerRpc.ServeCliAsync(g, machine, method, args, http.RequestAborted).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, $"asking {TermProtocol.Sanitize(machine)} about a CLI over its link failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        // This machine's dashboard and CLIs call a peer's gateway routes over its mesh link (M.ORCH-T4462), under the same checks.
        app.Map(GatewayPeerHttp.Route, async (HttpContext http, string machine, string? path) =>
        {
            try
            {
                if (http.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address)) { http.Response.StatusCode = StatusCodes.Status404NotFound; return; }
                if (Authenticate(http, g) is not { } who)
                {
                    AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http));
                    http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }
                if (!CanProbe(g, who) || who.Peer is not null) { http.Response.StatusCode = StatusCodes.Status403Forbidden; return; }
                await GatewayPeerHttp.ServeAsync(http, g, machine, path).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, $"calling {TermProtocol.Sanitize(machine)}'s gateway over its link failed; contained");
                if (!http.Response.HasStarted) http.Response.StatusCode = StatusCodes.Status500InternalServerError;
            }
        });

        // orchestrator mesh join on this machine asks a peer to admit it over its mesh link (M.ORCH-T4243), under the same checks.
        // The keys in the body and the answer are never logged.
        app.MapPost(GatewayPeerRpc.JoinRoute, async (MeshJoinRequest? request, HttpContext http, string machine) =>
        {
            try
            {
                if (http.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address)) return Results.NotFound();
                if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http)); return Results.Unauthorized(); }
                if (!CanProbe(g, who) || who.Peer is not null) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (GatewayMesh.Malformed(request) is not null) return Results.BadRequest();
                return await GatewayPeerRpc.ServeJoinAsync(g, machine, request!, http.RequestAborted).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, $"asking {TermProtocol.Sanitize(machine)} to admit this machine over its link failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapPost("/mesh/remove", async (MeshRemoveRequest? request, HttpContext http) =>
        {
            try
            {
                var from = RemoteOf(http);
                if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", from, TokenRefusal(http)); return Results.Unauthorized(); }
                // orchestrator mesh remove on any of the owner's machines (M.ORCH-T2591): only the owner's own tokens, a peer's included.
                if (!IsOwner(g, who.Subject) || !GatewayScopes.CanInteract(who.Scope)) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (request?.Machine is not { Length: > 0 and <= 40 } machine || !machine.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
                    return Results.BadRequest();
                var revoked = await g.MeshJoin.RemoveAsync(machine, http.RequestAborted).ConfigureAwait(false);
                g.Log.Write($"mesh peer {machine} removed at the request of {who.Peer ?? who.Subject} from {from}{(revoked ? "" : " (it held no live key here)")}");
                return Results.Json(new { revoked });
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "a mesh remove failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapPost("/mesh/poke", (MeshPokeRequest? request, HttpContext http) =>
        {
            try
            {
                if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http)); return Results.Unauthorized(); }
                // Another of the owner's mesh machines says something changed there (M.ORCH-T2693): only a peer's token.
                if (PeerOf(who) is not { } peer) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (MeshPokeBus.Parse(request?.What, request?.Rev, request?.Epoch, peer) is not { } poke) return Results.BadRequest();
                g.MeshPoked(poke);
                return Results.Json(new { ok = true });
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "a mesh poke failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapGet(MindAttic.SideBar.Sessions.GatewayClient.AllocateRoute, (HttpContext http) =>
        {
            try
            {
                if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http)); return Results.Unauthorized(); }
                // This machine's open CLIs for another of the owner's mesh machines' pacing panel (M.ORCH-T4306): only a peer's token.
                if (PeerOf(who) is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
                return Results.Json(new { clis = MindAttic.SideBar.Ui.Dashboard.Unattended.UnattendedCommands.ClisHere() });
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "listing the CLIs for a peer failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapPost(MindAttic.SideBar.Sessions.GatewayClient.AllocateRoute, (MeshAllocateRequest? request, HttpContext http) =>
        {
            try
            {
                if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http)); return Results.Unauthorized(); }
                // A person's click on another of the owner's mesh machines turns /allocate on or off in this one's CLIs (M.ORCH-T4293): only a peer's token.
                if (PeerOf(who) is not { } peer) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (request?.On is not { } on) return Results.BadRequest();
                var command = new MindAttic.SideBar.Ui.Dashboard.Unattended.SetAllocateCommand(request.SessionIds, request.Target, on);
                if (MindAttic.SideBar.Ui.Dashboard.Unattended.UnattendedCommands.AllocateProblems(command).Any()) return Results.BadRequest();
                var changed = MindAttic.SideBar.Ui.Dashboard.Unattended.UnattendedCommands.SetAllocateHere(command);
                var from = RemoteOf(http);
                var what = $"/allocate {(on ? "on" : "off")} in {command.Target ?? $"{command.SessionIds!.Count} named"}: {changed} changed";
                g.Log.Write($"{what} for {who.Subject} peer {peer} from {from}");
                g.Audit.Write(Record(g, TermGatewayAudit.Allocate, who.Subject, "", GatewayScopes.Interact, from, detail: $"peer {peer}: {what}"));
                return Results.Json(new { changed });
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "setting /allocate for a peer failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapPost(MeshRepoPushWire.Route, (System.Text.Json.JsonElement? body, HttpContext http) =>
        {
            try
            {
                if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http)); return Results.Unauthorized(); }
                // Another of the owner's mesh machines pushed a branch (M.ORCH-T3355): only a peer's token; the daemon validates it.
                if (PeerOf(who) is not { } peer) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (body is not { } e || !MeshRepoPushWire.LooksLikeEvent(e)) return Results.BadRequest();
                var id = e.GetProperty("eventId").GetString()!;
                if (!g.RepoPushed(new MeshRepoPushedMessage { Event = e.GetRawText(), From = peer }, id))
                    g.Log.Write($"repo push {id} from {peer}: the daemon's inbox didn't take it at once; retrying");
                return Results.Json(new { ok = true });
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "a repo push from a peer failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapPost(GitHubPushWebhook.Route, (HttpContext http, CancellationToken _) => GitHubPushAsync(g, http));

        app.MapGet(MeshRepoPushWire.HeadsRoute, (HttpContext http) =>
        {
            try
            {
                if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http)); return Results.Unauthorized(); }
                if (PeerOf(who) is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
                return Results.Text(g.RepoHeads(), "application/json");
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "reading the last repo pushes failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.Map(MeshUiStreamWire.Path, async (HttpContext http) =>
        {
            try { await UiStreamAsync(http, g).ConfigureAwait(false); }
            catch (Exception ex)
            {
                g.Log.Error(ex, "a UI stream failed; contained");
                if (!http.Response.HasStarted) http.Response.StatusCode = StatusCodes.Status500InternalServerError;
            }
        });

        app.MapGet("/mesh/capture", async (HttpContext http) =>
        {
            var file = Path.Combine(Path.GetTempPath(), "MindAttic", "MeshCapture", Guid.NewGuid().ToString("N") + ".png");
            try
            {
                if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http)); return Results.Unauthorized(); }
                // orchestrator mesh compare on another of the owner's machines (M.ORCH-T2792): only a peer's token. The dashboard renders
                // itself, asked down its pipe by orchestrator mesh capture: this gateway may run in session 0, with no screen to scrape.
                if (PeerOf(who) is not { } peer) return Results.StatusCode(StatusCodes.Status403Forbidden);
                var (code, output) = await TicketsRunner.RunMeshCaptureAsync(file, http.RequestAborted).ConfigureAwait(false);
                g.Log.Write($"dashboard capture for peer {peer}: {(code == 0 ? "sent" : $"exit {code}")}");
                if (code != 0 || !File.Exists(file)) return Results.Text(output.Trim(), statusCode: StatusCodes.Status503ServiceUnavailable);
                if (output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("sidebar ", StringComparison.Ordinal)) is { } sidebar)
                    http.Response.Headers["X-Sidebar"] = sidebar["sidebar ".Length..];
                return Results.Bytes(await File.ReadAllBytesAsync(file, http.RequestAborted).ConfigureAwait(false), "image/png");
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "a dashboard capture failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
            finally
            {
                try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        });

        app.MapGet("/mesh/ui-dump", async (HttpContext http) =>
        {
            try
            {
                if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http)); return Results.Unauthorized(); }
                if (PeerOf(who) is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
                var (code, output) = await TicketsRunner.RunUiDumpAsync(http.RequestAborted).ConfigureAwait(false);
                return code == 0 ? Results.Text(output.Trim(), "application/json") : Results.Text(output.Trim(), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "a UI state dump failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapGet("/mesh/ui-live", async (HttpContext http) =>
        {
            try
            {
                if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http)); return Results.Unauthorized(); }
                if (PeerOf(who) is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
                var (code, output) = await TicketsRunner.RunUiReplicaAsync(http.RequestAborted).ConfigureAwait(false);
                return code == 0 ? Results.Text(output.Trim(), "application/json") : Results.Text(output.Trim(), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "reading the dashboard's UI replica failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        // GET /mesh/flow answers two callers (M.ORCH-T4117 and M.ORCH-T4706): the owner's own token from loopback reads this machine's
        // links (above), a peer's token from off the machine reads this node's Flow summary. One route, so one handler decides.
        static bool IsLoopback(HttpContext http) => http.Connection.RemoteIpAddress is { } a && IPAddress.IsLoopback(a);
        app.MapGet(MindAttic.SideBar.Flow.MeshFlow.Route, (HttpContext http) =>
        {
            try
            {
                if (!IsLoopback(http))
                {
                    if (http.Connection.RemoteIpAddress is null) return Results.NotFound();
                    if (Authenticate(http, g) is not { } peerWho) { AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http)); return Results.Unauthorized(); }
                    if (PeerOf(peerWho) is null) return Results.NotFound();
                    var answer = Mesh.Transport.FlowExchange.Answer(Mesh.Transport.FlowBook.Default, DateTime.UtcNow, http.Request.Query["watch"] == "1");
                    return answer is null ? Results.NoContent() : Results.Text(answer.ToJsonString(), "application/json");
                }
                if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http)); return Results.Unauthorized(); }
                if (!CanProbe(g, who) || who.Peer is not null) return Results.StatusCode(StatusCodes.Status403Forbidden);
                return g.MeshFlow is { } flow ? Results.Json(flow()) : Results.NotFound();
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "answering a Flow request failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapPost("/mesh/mirror-probe", async (HttpContext http) =>
        {
            try
            {
                if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http)); return Results.Unauthorized(); }
                // orchestrator mesh mirror-check (M.ORCH-T2832): only the owner's own interact tokens, a peer's included; a member's is 403.
                if (!CanProbe(g, who)) return Results.StatusCode(StatusCodes.Status403Forbidden);
                var started = await g.MirrorProbes.StartAsync(who.Peer ?? who.Subject, http.RequestAborted).ConfigureAwait(false);
                if (started.Ok) return Results.Json(new { session = started.Session });
                return Results.Text(started.Output, statusCode: started.NotSupported ? StatusCodes.Status501NotImplemented : StatusCodes.Status503ServiceUnavailable);
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "starting a mirror probe failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapDelete("/mesh/mirror-probe/{id}", (string id, HttpContext http) =>
        {
            try
            {
                if (Authenticate(http, g) is not { } who) { AuditRefusal(g, TermProtocol.Sanitize(id), RemoteOf(http), TokenRefusal(http)); return Results.Unauthorized(); }
                if (!CanProbe(g, who)) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (id.Length is 0 or > 64) return Results.BadRequest();
                return g.MirrorProbes.End(id) ? Results.Json(new { ended = true }) : Results.NotFound();
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "ending a mirror probe failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapPost("/mesh/mirror-check", async (HttpContext http) =>
        {
            try
            {
                if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http)); return Results.Unauthorized(); }
                // mesh mirror-check --both (M.ORCH-T3106): only a peer's token; the check runs back against that peer's gateway.
                if (PeerOf(who) is not { } peer) return Results.StatusCode(StatusCodes.Status403Forbidden);
                var (code, output) = await g.MirrorCheck(peer, http.RequestAborted).ConfigureAwait(false);
                g.Log.Write($"mirror check back against peer {peer}: exit {code}");
                // Exit 2 is a check that ran and failed: its result is the answer, as a pass's is.
                return code is 0 or 2 ? Results.Text(output.Trim(), "application/json") : Results.Text(output.Trim(), statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "a mirror check back against a peer failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapPost("/mesh/store-cutover", (HttpContext http, int? timeout) => StoreAsync(g, http, timeout ?? 900));
        app.MapGet("/mesh/store-status", (HttpContext http, CancellationToken _) => StoreAsync(g, http, null));

        app.MapPost("/mesh/db-credential",async (MeshDbCredentialRequest? request, HttpContext http) =>
        {
            try
            {
                var from = RemoteOf(http);
                if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", from, TokenRefusal(http)); return Results.Unauthorized(); }
                // A database login another of the owner's machines granted this one (M.ORCH-T2718): only a peer's token, and the CLI
                // keeps it only when mesh_databases names that peer as the database's host. Logged by name only, never the password.
                if (PeerOf(who) is not { } peer) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (request is not { Name.Length: > 0 and <= 128, Host.Length: > 0 and <= 64, Database.Length: > 0 and <= 128, Login.Length: > 0 and <= 128, Password.Length: > 0 and <= 128 })
                    return Results.BadRequest();
                var json = System.Text.Json.JsonSerializer.Serialize(new { name = request.Name, host = request.Host, database = request.Database, login = request.Login, password = request.Password });
                var (code, output) = await TicketsRunner.RunMeshDbReceiveAsync(peer, json, http.RequestAborted).ConfigureAwait(false);
                g.Log.Write($"database credential {request.Name} from peer {peer} ({from}): {(code == 0 ? "kept" : $"exit {code}")}");
                return code switch
                {
                    0 => Results.Json(new { ok = true }),
                    2 => Results.Text(output.Trim(), statusCode: StatusCodes.Status403Forbidden),
                    _ => Results.Text(output.Trim(), statusCode: StatusCodes.Status503ServiceUnavailable),
                };
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "keeping a database credential failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapPost("/tickets", async (TicketsRequest? request, HttpContext http) =>
        {
            try
            {
                // The owner's own client (M.ORCH-T1479): its tickets commands run here, on the host, which owns the ticket database.
                // Only an interact token: the owner's runs anything here, an active member's only the allowlisted verbs below.
                if (Authenticate(http, g) is not { } who)
                {
                    AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http));
                    return Results.Unauthorized();
                }
                var isOwner = string.Equals(who.Subject.Trim(), g.Options.Owner.Trim(), StringComparison.OrdinalIgnoreCase);
                // An org member's interact token (hub phase 1, M.ORCH-T1640) may run the allowlisted verbs as themselves.
                if (who.Scope != GatewayScopes.Interact || (!isOwner && !g.Grants.IsActiveMember(who.Subject)))
                {
                    AuditRefusal(g, who.Subject, RemoteOf(http), "tickets: not the owner's interact token");
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                }
                if (request?.Args is not { Count: > 0 and <= 64 } args || args.Any(a => a is null || a.Length > 32_000)) return Results.BadRequest();
                if (!isOwner) return await MemberTicketsAsync(http, g, who.Subject, args, request.Directory).ConfigureAwait(false);
                g.Log.Write($"tickets {args[0]} {(args.Count > 1 ? args[1] : "")} for {who.Subject} from {RemoteOf(http)}");
                var result = await TicketsRunner.RunAsync(args, request.Directory, http.RequestAborted);
                return Results.Json(new TicketsResponse(result.ExitCode, result.Output));
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "running a tickets command failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapPost("/branches", async (TicketsRequest? request, HttpContext http) =>
        {
            try
            {
                // The owner's own client (M.ORCH-T1635): the host's work-branch queue, and its local test runs' reports, both
                // through orchestrator branches here, which owns the branch builds' record. The owner's interact token only.
                if (Authenticate(http, g) is not { } who)
                {
                    AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http));
                    return Results.Unauthorized();
                }
                if (!string.Equals(who.Subject.Trim(), g.Options.Owner.Trim(), StringComparison.OrdinalIgnoreCase) || who.Scope != GatewayScopes.Interact)
                {
                    AuditRefusal(g, who.Subject, RemoteOf(http), "branches: not the owner's interact token");
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                }
                if (request?.Args is not { Count: > 0 and <= 64 } args || args.Any(a => a is null || a.Length > 32_000) || !TicketsRunner.BranchesAllowed(args))
                    return Results.BadRequest();
                g.Log.Write($"orchestrator {args[0]} {(args.Count > 1 ? args[1] : "")} for {who.Subject} from {RemoteOf(http)}");
                var result = await TicketsRunner.RunBranchesAsync(args, http.RequestAborted);
                return Results.Json(new TicketsResponse(result.ExitCode, result.Output));
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "running an orchestrator branches command failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapGet("/sessions", (HttpContext http) =>
        {
            try
            {
                if (Authenticate(http, g) is not { } who)
                {
                    AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http));
                    return Results.Unauthorized();
                }
                if (!string.Equals(who.Subject.Trim(), g.Options.Owner.Trim(), StringComparison.OrdinalIgnoreCase) && who.Scope != GatewayScopes.MemberNode) g.MemberKeys.Seen(who.Subject);
                var list = new List<GatewaySession>();
                var broadcast = g.Broadcast.Current;
                var sessions = g.Sessions.Enumerate();
                var activity = g.ReadActivity();
                var meshPeer = PeerOf(who) is not null;
                foreach (var s in sessions)
                {
                    // Only what the owner shares (M.ORCH-T935): remote watching is opt-in, per session or for all of them; a paired
                    // mesh peer sees every session the owner didn't unshare by itself (M.ORCH-T3547).
                    if (!broadcast.IsSharedWith(s.Id, meshPeer)) continue;
                    var (access, decision, consent) = AccessOf(g, who, s, null);
                    if (access == GatewayAccess.None) continue;
                    var paused = broadcast.IsPaused(s.Id);
                    var badge = paused || s.IsMenu || s.Exited ? null : activity.GetValueOrDefault(s.Id);
                    var tab = TermTab.Read(s.Id, g.TabDirectory);
                    list.Add(new GatewaySession(s.Id, ListedTitle(g, s, broadcast), g.MemberNodes is { } nodes ? nodes.ListedLogin(who, s) : s.Login, s.Repo, s.Cols, s.Rows, s.State, s.ExitCode, s.StartedUtc, s.Protocol,
                        access == GatewayAccess.Interact ? GatewayScopes.Interact : GatewayScopes.Watch, paused, s.IsMenu,
                        decision.SessionOwner, ConsentText(decision, consent), TermActivity.OnWire(badge?.Activity), badge?.Subagents,
                        badge?.Agent, badge?.CliPid, badge?.Model, ListedText(g, s, broadcast, badge?.Ticket), badge?.ContextPercent,
                        ListedText(g, s, broadcast, tab.Name), tab.Color,
                        badge?.Activity == TermActivity.Paced ? true : null, badge?.Activity == TermActivity.Paced ? badge.PacedUntilUtc : null,
                        badge?.Activity == TermActivity.Asking ? ListedText(g, s, broadcast, badge.AskingText) : null,
                        TermTab.Provider(s.Id, g.TabDirectory), badge?.Activity == TermActivity.Asking ? badge.AskingId : null));
                }
                // Titles kept for sessions that ended are let go.
                if (g.ListedTitles.Count > sessions.Count)
                {
                    var live = sessions.Select(s => TitleKey(s.Id)).ToHashSet(StringComparer.Ordinal);
                    foreach (var key in g.ListedTitles.Keys) if (!live.Contains(key)) g.ListedTitles.TryRemove(key, out _);
                }
                return Results.Json(list);
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "listing sessions failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        // A session's tab name and colour (M.ORCH-T2795), kept in its tab file here so every dashboard showing it agrees: a shared
        // session the caller may type into (a watcher gets 403, anyone who can't see it 404); then a sessions poke so they refresh.
        app.MapPut("/sessions/{id}/tab", (string id, TabRequest? request, HttpContext http) =>
        {
            try
            {
                if (Authenticate(http, g) is not { } who)
                {
                    AuditRefusal(g, TermProtocol.Sanitize(id), RemoteOf(http), TokenRefusal(http));
                    return Results.Unauthorized();
                }
                var from = RemoteOf(http);
                var session = g.Sessions.Get(id);
                var access = session is not null && g.Broadcast.Current.IsSharedWith(session.Id, PeerOf(who) is not null) ? Access(g, who.Subject, who.Scope, session, null).Access : GatewayAccess.None;
                if (access != GatewayAccess.Interact)
                {
                    g.Audit.Write(Record(g, TermGatewayAudit.Refused, who.Subject, TermProtocol.Sanitize(id), "none", from,
                        detail: access == GatewayAccess.None ? "tab: no such session" : "tab: watch only"));
                    return access == GatewayAccess.None ? Results.NotFound() : Results.StatusCode(StatusCodes.Status403Forbidden);
                }
                if (request is null || (request.Name is null && request.Color is null)) return Results.BadRequest();
                var result = TermTab.Write(session!.Id, request.Name, request.Color, g.TabDirectory);
                if (result != TermTabResult.Saved)
                    return result switch
                    {
                        TermTabResult.Invalid => Results.BadRequest(),
                        TermTabResult.NoTab => Results.Conflict(),
                        _ => Results.StatusCode(StatusCodes.Status500InternalServerError),
                    };
                g.Audit.Write(Record(g, TermGatewayAudit.Tab, who.Subject, session.Id, GatewayScopes.Interact, from,
                    detail: "tab:" + (request.Name is null ? "" : " name") + (request.Color is null ? "" : " colour")));
                g.MeshPoked(new MeshPokeEvent { What = MeshPokeBus.Sessions });
                return Results.Ok();
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, $"setting session {TermProtocol.Sanitize(id)}'s tab failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.Map("/sessions/{id}/stream", async (HttpContext http, string id) =>
        {
            try { await StreamAsync(http, id, g).ConfigureAwait(false); }
            catch (Exception ex)
            {
                g.Log.Error(ex, $"streaming session {TermProtocol.Sanitize(id)} failed; contained");
                if (!http.Response.HasStarted) http.Response.StatusCode = StatusCodes.Status500InternalServerError;
            }
        });

        MapHub(app, g);
        MapChats(app, g);
        MapLogins(app, g);
    }

    /// <summary>
    /// Hub phase 2's endpoints (M.ORCH-T1641), each answering 404 unless the ACL snapshot carries a hub policy (the Vault's
    /// HubMemberSessions, on the host only), so a gateway without it looks exactly as before:
    /// <list type="bullet">
    /// <item><c>POST /sessions</c> <c>{ repo, login?, prompt? }</c>: starts a CLI in a repo on one of the caller's own logins (the machine
    /// owner: any login), as <see cref="TermHubPolicy.PlanLaunch"/> allows; an interact token. A prompt (M.ORCH-T2715) opens the CLI,
    /// up to <see cref="GatewayOptions.MaxStartPromptChars"/> (413 past it); the answer names the session and agent started.</item>
    /// <item><c>DELETE /sessions/{id}</c>: stops a CLI its owner (or the machine owner) no longer wants; anyone else gets 404.</item>
    /// <item><c>GET /consents</c>: the consent requests waiting on the caller, as a session owner.</item>
    /// <item><c>POST /consents/{id}</c> <c>{ allow }</c>: their answer; an interact token.</item>
    /// </list>
    /// Each start, stop and answer is audited by who and what, never content.
    /// </summary>
    private static void MapHub(WebApplication app, GatewayServices g)
    {
        app.MapPost("/sessions", async (StartRequest? request, HttpContext http) =>
        {
            try
            {
                if (Authenticate(http, g) is not { } who)
                {
                    AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http));
                    return Results.Unauthorized();
                }
                // A mesh peer (M.ORCH-T2616) starts CLIs on any machine of the owner's, hub policy or not.
                var peer = PeerOf(who);
                var hub = g.Grants.Hub;
                if (hub is null && peer is null) return Results.NotFound();
                var from = RemoteOf(http);
                var isOwner = IsOwner(g, who.Subject);
                var by = peer is null ? "" : $"peer {peer}: ";
                IResult Refuse(string why, int status = StatusCodes.Status403Forbidden)
                {
                    g.Log.Write($"start for {who.Subject} {by}from {from} refused: {why}");
                    g.Audit.Write(Record(g, TermGatewayAudit.Refused, who.Subject, "", "none", from, detail: $"start: {by}{why}"));
                    return Results.Json(new TicketsResponse(1, $"The host refused it: {why}."), statusCode: status);
                }
                if (!GatewayScopes.CanInteract(who.Scope)) return Refuse("starting a CLI needs an interact token");
                if (!isOwner && !g.Grants.IsActiveMember(who.Subject)) return Refuse("only active org members start CLIs here");
                var repo = request?.Repo?.Trim();
                if (!HubNames.IsRepo(repo)) return Results.BadRequest();
                if (peer is not null && string.IsNullOrWhiteSpace(request!.Login)) return Results.BadRequest();
                var login = TermMemberKeys.Normalize(request!.Login is { Length: > 0 } l ? l : who.Subject);
                if (login.Length is 0 or > 256 || !login.Contains('@', StringComparison.Ordinal)) return Results.BadRequest();
                if (!isOwner && !g.Grants.LoginsOf(who.Subject).Contains(login)) return Refuse("members start CLIs only on their own logins");
                // The opening prompt (M.ORCH-T2715) is bounded, and only ever logged as its length and a hash.
                var prompt = string.IsNullOrWhiteSpace(request.Prompt) ? null : request.Prompt;
                var max = g.Options.MaxStartPromptChars;
                if (prompt is not null && prompt.Length > max)
                    return Refuse($"the opening prompt is {prompt.Length} characters, over this machine's {max}", StatusCodes.Status413PayloadTooLarge);
                var said = prompt is null ? "" : $" with a prompt ({PromptTrace(prompt)})";
                var plan = peer is not null ? TermLaunchPlan.Host with { Peer = peer } : isOwner ? TermLaunchPlan.Host : hub!.PlanLaunch(who.Subject);
                if (plan.Kind == TermLaunchKind.Refused) return Refuse(plan.Why ?? "not allowed");
                g.Log.Write($"start {repo} on {login}{said} for {who.Subject} {by}from {from} ({plan.Kind})");
                var result = await g.Launcher.StartAsync(repo!, login, plan, prompt, http.RequestAborted).ConfigureAwait(false);
                g.Audit.Write(Record(g, TermGatewayAudit.Start, who.Subject, result.Session ?? "", GatewayScopes.Interact, from,
                    detail: $"{by}{repo} on {login}{said}: {(result.Ok ? "started" : result.NotSupported ? "not supported" : result.Unconfirmed ? "unconfirmed (the wait ended; the start may still finish)" : "failed")}"));
                return Results.Json(new StartResponse(result.Ok ? 0 : 1, g.Secrets.MaskText(result.Output), result.Session, result.Agent, result.Pid, result.Ok && prompt is not null),
                    statusCode: result.Ok ? StatusCodes.Status200OK : result.NotSupported ? StatusCodes.Status501NotImplemented : StatusCodes.Status502BadGateway);
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "starting a CLI failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapDelete("/sessions/{id}", (string id, HttpContext http) =>
        {
            try
            {
                if (Authenticate(http, g) is not { } who)
                {
                    AuditRefusal(g, TermProtocol.Sanitize(id), RemoteOf(http), TokenRefusal(http));
                    return Results.Unauthorized();
                }
                var peer = PeerOf(who);
                if (g.Grants.Hub is null && peer is null) return Results.NotFound();
                var from = RemoteOf(http);
                var by = peer is null ? "" : $"peer {peer}: ";
                var session = g.Sessions.Get(id);
                // Only the machine owner or the member who owns the CLI, either with an interact token (M.ORCH-T2304); anyone else can't tell it's there.
                if (!CanControl(g, who, session))
                {
                    g.Audit.Write(Record(g, TermGatewayAudit.Refused, who.Subject, TermProtocol.Sanitize(id), "none", from,
                        detail: by + (session is null ? "stop: no such session" : "stop: not their CLI")));
                    return Results.NotFound();
                }
                var result = g.Launcher.Stop(session!);
                var output = g.Secrets.MaskText(result.Output);
                g.Log.Write($"stop {session!.Id} for {who.Subject} {by}from {from}: {(result.Ok ? "stopped" : output)}");
                g.Audit.Write(Record(g, TermGatewayAudit.Stop, who.Subject, session.Id, GatewayScopes.Interact, from,
                    detail: by + (result.Ok ? "stopped" : result.NotSupported ? "not supported" : "failed")));
                return Results.Json(new TicketsResponse(result.Ok ? 0 : 1, output),
                    statusCode: result.Ok ? StatusCodes.Status200OK : result.NotSupported ? StatusCodes.Status501NotImplemented : StatusCodes.Status409Conflict);
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "stopping a CLI failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        // Restart and Move to (M.ORCH-T2798): the host's own orchestrator restart / orchestrator move on the CLI, with stop's rules
        // (a mesh peer or the machine owner, or the member who owns the CLI, each with an interact token; anyone else gets 404).
        app.MapPost("/sessions/{id}/restart", (string id, HttpContext http) =>
            ControlAsync(g, id, http, TermGatewayAudit.Restart, null, (s, _, ct) => g.Launcher.RestartAsync(s, ct)));

        app.MapPost("/sessions/{id}/move", (string id, MoveRequest? request, HttpContext http) =>
            ControlAsync(g, id, http, TermGatewayAudit.Move, request?.Login ?? "", (s, login, ct) => g.Launcher.MoveAsync(s, login!, ct)));

        app.MapGet("/consents", (HttpContext http) =>
        {
            try
            {
                if (Authenticate(http, g) is not { } who)
                {
                    AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http));
                    return Results.Unauthorized();
                }
                if (g.Grants.Hub is null) return Results.NotFound();
                return Results.Json(g.Consents.PendingFor(who.Subject));
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "listing consents failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapPost("/consents/{id}", (string id, ConsentAnswer? answer, HttpContext http) =>
        {
            try
            {
                if (Authenticate(http, g) is not { } who)
                {
                    AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http));
                    return Results.Unauthorized();
                }
                if (g.Grants.Hub is null) return Results.NotFound();
                if (!GatewayScopes.CanInteract(who.Scope)) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (answer?.Allow is not { } allow || id.Length is 0 or > 64) return Results.BadRequest();
                // Only the session's owner answers, and only while the request waits: an unknown, lapsed or someone else's is 404.
                if (g.Consents.Answer(id, who.Subject, allow) is not { } answered) return Results.NotFound();
                var from = RemoteOf(http);
                g.Log.Write($"consent {answered.Id}: {who.Subject} {(allow ? "allowed" : "refused")} {answered.Viewer} typing into {answered.Session}");
                g.Audit.Write(Record(g, TermGatewayAudit.Consent, who.Subject, answered.Session, allow ? GatewayScopes.Interact : GatewayScopes.Watch, from,
                    detail: $"{(allow ? "allowed" : "refused")} {answered.Viewer}"));
                return Results.Json(answered);
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "answering a consent failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });
    }

    /// <summary>Whether <paramref name="subject"/> is the machine owner.</summary>
    private static bool IsOwner(GatewayServices g, string subject) =>
        string.Equals(subject.Trim(), g.Options.Owner.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="who"/> may stop, restart or move <paramref name="session"/> (M.ORCH-T2304, M.ORCH-T2798): the
    /// machine owner (a mesh peer acts as the owner) or the active member who owns the CLI, either with an interact token.</summary>
    private static bool CanControl(GatewayServices g, GatewayPrincipal who, TermSessionRecord? session) =>
        session is not null && GatewayScopes.CanInteract(who.Scope) && (IsOwner(g, who.Subject)
            || (g.Grants.IsActiveMember(who.Subject)
                && g.Grants.Decide(who.Subject, session, g.SessionAccounts.AccountOf(session)).SessionOwner == TermMemberKeys.Normalize(who.Subject)));

    /// <summary>
    /// <c>POST /sessions/{id}/restart</c> and <c>POST /sessions/{id}/move</c> (M.ORCH-T2798): who may is <see cref="CanControl"/>
    /// (anyone else gets 404, as <c>DELETE /sessions/{id}</c>); a move (<paramref name="login"/> not null) names a login like
    /// <c>POST /sessions</c> does (400 otherwise) and a member may move only to their own logins (403). The host's own restart or
    /// Move-to path runs, audited by who and what, and the answer is its exit code and output: 200, 501 when this gateway can't,
    /// 409 when it failed.
    /// </summary>
    private static async Task<IResult> ControlAsync(GatewayServices g, string id, HttpContext http, string what, string? login,
        Func<TermSessionRecord, string?, CancellationToken, Task<LaunchResult>> run)
    {
        try
        {
            if (Authenticate(http, g) is not { } who)
            {
                AuditRefusal(g, TermProtocol.Sanitize(id), RemoteOf(http), TokenRefusal(http));
                return Results.Unauthorized();
            }
            var peer = PeerOf(who);
            if (g.Grants.Hub is null && peer is null) return Results.NotFound();
            var from = RemoteOf(http);
            var by = peer is null ? "" : $"peer {peer}: ";
            var session = g.Sessions.Get(id);
            if (!CanControl(g, who, session))
            {
                g.Audit.Write(Record(g, TermGatewayAudit.Refused, who.Subject, TermProtocol.Sanitize(id), "none", from,
                    detail: by + (session is null ? $"{what}: no such session" : $"{what}: not their CLI")));
                return Results.NotFound();
            }
            var onto = "";
            if (login is not null)
            {
                login = TermMemberKeys.Normalize(login);
                if (login.Length is 0 or > 256 || !login.Contains('@', StringComparison.Ordinal)) return Results.BadRequest();
                if (peer is null && !IsOwner(g, who.Subject) && !g.Grants.LoginsOf(who.Subject).Contains(login))
                {
                    const string why = "members move CLIs only to their own logins";
                    g.Log.Write($"{what} {session!.Id} for {who.Subject} from {from} refused: {why}");
                    g.Audit.Write(Record(g, TermGatewayAudit.Refused, who.Subject, session.Id, "none", from, detail: $"{what}: {why}"));
                    return Results.Json(new TicketsResponse(1, $"The host refused it: {why}."), statusCode: StatusCodes.Status403Forbidden);
                }
                onto = $" to {login}";
            }
            var result = await run(session!, login, http.RequestAborted).ConfigureAwait(false);
            var output = g.Secrets.MaskText(result.Output);
            g.Log.Write($"{what} {session!.Id}{onto} for {who.Subject} {by}from {from}: {(result.Ok ? "done" : output)}");
            g.Audit.Write(Record(g, what, who.Subject, session.Id, GatewayScopes.Interact, from,
                detail: by + what + onto + ": " + (result.Ok ? "done" : result.NotSupported ? "not supported" : "failed")));
            return Results.Json(new TicketsResponse(result.Ok ? 0 : 1, output),
                statusCode: result.Ok ? StatusCodes.Status200OK : result.NotSupported ? StatusCodes.Status501NotImplemented : StatusCodes.Status409Conflict);
        }
        catch (Exception ex)
        {
            g.Log.Error(ex, $"a CLI {what} failed; contained");
            return Results.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>The mesh machine behind a peer-scoped token (M.ORCH-T2616), its name as its peer key was minted for; null for any other token.</summary>
    private static string? PeerOf(GatewayPrincipal who) =>
        who.Scope == GatewayScopes.Peer && !string.IsNullOrWhiteSpace(who.Peer) ? who.Peer.Trim() : null;

    /// <summary>Whether <paramref name="who"/> may start, end or attach to a mirror probe (M.ORCH-T2832): the owner's own interact
    /// token or a peer's; never a member's.</summary>
    /// <summary>The fewest and most seconds a peer's store cutover may be allowed here (M.ORCH-T3299).</summary>
    internal const int StoreCutoverLeast = 60, StoreCutoverMost = 7200;

    /// <summary><c>POST /mesh/store-cutover</c> and <c>GET /mesh/store-status</c> (M.ORCH-T3299): a mesh peer's token, or the owner's
    /// own interact token, runs <c>orchestrator db cutover --yes</c> or bare <c>orchestrator db</c> here, nothing else; the answer is
    /// its exit code and output. A cutover runs for the caller's <c>?timeout=</c> seconds (its MeshStoreCutoverTimeoutSeconds), held to
    /// <see cref="StoreCutoverLeast"/>..<see cref="StoreCutoverMost"/>, and isn't cut short by the caller going away: stopping a migrate
    /// halfway is worse.</summary>
    private static async Task<IResult> StoreAsync(GatewayServices g, HttpContext http, int? timeoutSeconds)
    {
        var cutover = timeoutSeconds is not null;
        var what = cutover ? "store cutover" : "store status";
        try
        {
            var from = RemoteOf(http);
            if (Authenticate(http, g) is not { } who) { AuditRefusal(g, "", from, TokenRefusal(http)); return Results.Unauthorized(); }
            if (!CanProbe(g, who))
            {
                AuditRefusal(g, who.Subject, from, what + ": not a mesh peer's or the owner's interact token");
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }
            if (cutover) g.Log.Write($"store cutover for {who.Peer ?? who.Subject} from {from}: starting");
            var (code, output) = cutover ? await g.StoreCutover(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds!.Value, StoreCutoverLeast, StoreCutoverMost)), CancellationToken.None).ConfigureAwait(false) : await g.StoreStatus(http.RequestAborted).ConfigureAwait(false);
            if (cutover) g.Log.Write($"store cutover for {who.Peer ?? who.Subject} from {from}: exit {code}");
            return Results.Json(new TicketsResponse(code, output));
        }
        catch (Exception ex)
        {
            g.Log.Error(ex, $"a {what} failed; contained");
            return Results.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    private static bool CanProbe(GatewayServices g, GatewayPrincipal who) => IsOwner(g, who.Subject) && GatewayScopes.CanInteract(who.Scope);

    /// <summary>
    /// What <paramref name="subject"/> holding a <paramref name="scope"/> token may do with <paramref name="s"/> as asked
    /// (<paramref name="requestedMode"/>): the grants' decision (<see cref="IGatewayGrants.Decide"/>), held at watch while an interact
    /// grant waits on its session owner's consent (hub phase 2, M.ORCH-T1641), then the least of that, the token's scope and the
    /// request. Without a hub policy this is exactly the grant, scope and request as before.
    /// </summary>
    internal static (GatewayAccess Access, GatewayDecision Decision, ConsentState Consent) Access(GatewayServices g, string subject, string scope,
        TermSessionRecord s, string? requestedMode) => Access(g, g.Grants.Decide(subject, s, g.SessionAccounts.AccountOf(s)), scope, requestedMode);

    /// <summary>What <paramref name="who"/> may do with <paramref name="s"/> as asked: by their token's scope, or for scope
    /// <c>member-node</c> (M.ORCH-T5004) what <see cref="MemberNodes.Decide"/> gives the link it came over, asked again each time and
    /// held at watch by a consent like any member's.</summary>
    internal static (GatewayAccess Access, GatewayDecision Decision, ConsentState Consent) AccessOf(GatewayServices g, GatewayPrincipal who,
        TermSessionRecord s, string? requestedMode)
    {
        if (who.Scope != GatewayScopes.MemberNode) return Access(g, who.Subject, who.Scope, s, requestedMode);
        if (g.MemberNodes is not { } nodes || IsRevokedMember(g, who.Subject)) return (GatewayAccess.None, new GatewayDecision(GatewayAccess.None), ConsentState.None);
        // The scope gives nothing by itself (GatewayScopes.ToAccess), so Decide's answer is held to interact, the most there is.
        return Access(g, nodes.Decide(g.Grants, g.Options.Owner, who, s, g.SessionAccounts.AccountOf(s)), GatewayScopes.Interact, requestedMode);
    }

    private static (GatewayAccess Access, GatewayDecision Decision, ConsentState Consent) Access(GatewayServices g, GatewayDecision decision, string scope,
        string? requestedMode)
    {
        var granted = decision.Access;
        var consent = ConsentState.None;
        if (granted == GatewayAccess.Interact && decision.ConsentKey is { } key)
        {
            consent = g.Consents.State(key);
            if (consent != ConsentState.Allowed) granted = GatewayAccess.Watch;
        }
        return (OwnerOnlyGrants.Effective(granted, scope, requestedMode), decision, consent);
    }

    /// <summary>How <c>GET /sessions</c> lists a consent that holds the caller at watch: ask (not asked yet, or it lapsed), pending
    /// or denied; null when no consent is involved or it was given.</summary>
    private static string? ConsentText(GatewayDecision decision, ConsentState consent) =>
        decision.ConsentKey is null ? null : consent switch
        {
            ConsentState.Allowed => null,
            ConsentState.Pending => "pending",
            ConsentState.Denied => "denied",
            _ => "ask",
        };

    /// <summary><c>GET /mesh/ui/stream</c> (M.ORCH-T3030): only a peer's token, like <c>POST /mesh/poke</c>; refused again, and closed
    /// with 1008, once its token no longer validates or its peer key is revoked.</summary>
    private static async Task MeshLinkAsync(HttpContext http, GatewayServices g)
    {
        if (g.MeshLink is not { } links) { http.Response.StatusCode = StatusCodes.Status404NotFound; return; }
        if (!http.WebSockets.IsWebSocketRequest) { http.Response.StatusCode = StatusCodes.Status400BadRequest; return; }
        var from = http.Connection.RemoteIpAddress ?? IPAddress.None;
        // M.ORCH-T4548: as PeerConnectionManager.Adopt does for a QUIC link (M.ORCH-T4440); Core's WssPeerLink has no remote address.
        if (MeshOverlayChoice.ForbidTailscale && MeshOverlayChoice.IsTailscale(from))
        {
            g.Log.Write($"mesh link from {from} refused: it is a Tailscale address, and this node forbids Tailscale (MeshForbidTailscale)");
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (!g.Throttle.TryBegin(from, out var attempt)) { http.Response.StatusCode = StatusCodes.Status429TooManyRequests; return; }
        var socket = await http.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext
        {
            KeepAliveInterval = links.KeepAlive,
            KeepAliveTimeout = links.IdleTimeout,
        }).ConfigureAwait(false);
        await links.Accept(WebSocketStream.Create(socket, WebSocketMessageType.Binary, ownsWebSocket: true), () => g.Throttle.Succeeded(from, attempt),
            http.RequestAborted).ConfigureAwait(false);
    }

    private static async Task UiStreamAsync(HttpContext http, GatewayServices g)
    {
        if (Authenticate(http, g) is not { } who)
        {
            AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http));
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        if (PeerOf(who) is not { } peer) { http.Response.StatusCode = StatusCodes.Status403Forbidden; return; }
        if (!http.WebSockets.IsWebSocketRequest) { http.Response.StatusCode = StatusCodes.Status400BadRequest; return; }
        if (g.MeshUi is not { Ready: true } mirror) { http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable; return; }
        var token = BearerToken(http)!;
        using var socket = await http.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext
        {
            KeepAliveInterval = TimeSpan.FromSeconds(g.Options.UiStreamPingSeconds),
            KeepAliveTimeout = TimeSpan.FromSeconds(g.Options.UiStreamTimeoutSeconds),
        }).ConfigureAwait(false);
        g.Log.Write($"UI stream to peer {peer} from {RemoteOf(http)}");
        string? Refused() => g.Tokens.Validate(token) is not { } p ? "token expired or revoked" : IsRevokedPeer(g, p) ? "its mesh peer key was revoked" : null;
        await GatewayUiStream.ServeAsync(socket, mirror, Refused, g.AuditInterval, http.RequestAborted, g.Topics,
            notices => g.TopicsTaken(MindAttic.SideBar.Mesh.PeerTopics.From(peer, notices))).ConfigureAwait(false);
        g.Log.Write($"UI stream to peer {peer} ended");
    }

    private static async Task StreamAsync(HttpContext http, string id, GatewayServices g)
    {
        var token = BearerToken(http);
        if (Authenticate(http, g) is not { } who)
        {
            AuditRefusal(g, TermProtocol.Sanitize(id), RemoteOf(http), TokenRefusal(http));
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        if (!http.WebSockets.IsWebSocketRequest) { http.Response.StatusCode = StatusCodes.Status400BadRequest; return; }
        await ServeStreamAsync(g, who, new StreamCredential(token!, who), null, id, http.Request.Query["mode"],
            http.Connection.RemoteIpAddress?.ToString() ?? "?",
            access => http.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext
            {
                // permessage-deflate: VT compresses 5 to 10x (spike section 5). Offered; used when the viewer asks for it. Not on
                // an interactive stream while hub member sessions are on (M.ORCH-T1641): typed input beside secrets on one
                // compressed stream is the CRIME/BREACH shape (T934/T935).
                DangerousEnableCompression = !(access == GatewayAccess.Interact && g.Grants.Hub is not null),
                DisableServerContextTakeover = false,
                ServerMaxWindowBits = 15,
            }),
            status =>
            {
                http.Response.StatusCode = status;
                return Task.CompletedTask;
            }, http.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>
    /// A session's stream, after its viewer was authenticated (as <paramref name="who"/>): over <c>/sessions/{id}/stream</c> with a
    /// token (<paramref name="credential"/>, checked again every interval and refreshable in band), or over a mesh link's term-stream
    /// channel (M.ORCH-T3705) as the peer it authenticated, with <paramref name="nodeRefused"/> saying why it no longer may (the roster
    /// refusing its node). The same ACL, sharing, consent, audit and bridge either way. <paramref name="accept"/> takes the WebSocket
    /// for the access granted; <paramref name="refuse"/> answers with the HTTP status the route would.
    /// </summary>
    internal static async Task ServeStreamAsync(GatewayServices g, GatewayPrincipal who, StreamCredential? credential, Func<string?>? nodeRefused,
        string id, string? requestedMode, string from, Func<GatewayAccess, Task<WebSocket>> accept, Func<int, Task> refuse, CancellationToken cancel)
    {
        var session = g.Sessions.Get(id);
        // A mirror probe (M.ORCH-T2832) is in no registry: only the owner's or a peer's interact token reaches it, by id, past the
        // broadcast and grants (which never list it), and a member's token finds nothing, as for any id it may not see.
        var probe = session is null && CanProbe(g, who) ? g.MirrorProbes.Get(id) : null;
        if (probe is not null) session = probe;
        var meshPeer = PeerOf(who) is not null;
        var shared = probe is not null || (session is not null && g.Broadcast.Current.IsSharedWith(session.Id, meshPeer));
        GatewayAccess ProbeAccess(string subject, string scope) =>
            IsOwner(g, subject) && GatewayScopes.CanInteract(scope) && g.MirrorProbes.Get(id) is not null
                ? OwnerOnlyGrants.Effective(GatewayAccess.Interact, scope, requestedMode) : GatewayAccess.None;
        var (access, decision, consent) = probe is not null ? (ProbeAccess(who.Subject, who.Scope), new GatewayDecision(GatewayAccess.Interact), ConsentState.None)
            : session is null || !shared ? (GatewayAccess.None, new GatewayDecision(GatewayAccess.None), ConsentState.None)
            : AccessOf(g, who, session, requestedMode);
        // On a member's own machine the member is this gateway's owner, but one of the owner's machines calling isn't them (M.ORCH-T5004).
        var asOwner = who.Scope != GatewayScopes.MemberNode && IsOwner(g, who.Subject);
        // Hub phase 2 (M.ORCH-T1641): another member's interact grant on a member's CLI, first used: its owner is asked, and the
        // viewer watches meanwhile; once they allow it, the viewer's next attach types.
        if (session is not null && access == GatewayAccess.Watch && decision is { ConsentKey: { } key, SessionOwner: { } sessionOwner }
            && consent == ConsentState.None && who.Scope is GatewayScopes.Interact or GatewayScopes.MemberNode
            && !string.Equals(requestedMode, GatewayScopes.Watch, StringComparison.OrdinalIgnoreCase)
            && g.Consents.Ask(key, sessionOwner, TermMemberKeys.Normalize(who.Subject), session.Id, g.Grants.Hub?.ConsentWindow ?? TimeSpan.FromSeconds(TermHubPolicy.DefaultConsentSeconds)) is { } asked)
        {
            g.Log.Write($"consent {asked.Id}: asked {sessionOwner} whether {who.Subject} may type into {session.Id}; watching until they answer");
            g.Audit.Write(Record(g, TermGatewayAudit.Consent, who.Subject, session.Id, GatewayScopes.Watch, from, detail: $"asked {sessionOwner}"));
        }
        // Not found, not shared (M.ORCH-T935) and not allowed look the same, so a token can't probe for session ids.
        if (session is null || access == GatewayAccess.None)
        {
            g.Audit.Write(Record(g, TermGatewayAudit.Refused, who.Subject, TermProtocol.Sanitize(id), "none", from,
                detail: session is null ? "no such session" : !shared ? "not shared" : "no grant"));
            await refuse(StatusCodes.Status404NotFound).ConfigureAwait(false);
            return;
        }
        // A protocol 1 host serves one viewer at a time: attaching would take the session from its owner's own tab
        // (M.ORCH-T985). Only the owner may do that to themselves; the wall's client-side check is not the guard.
        if (session.Protocol < TermProtocol.MultiViewer && !asOwner)
        {
            g.Audit.Write(Record(g, TermGatewayAudit.Refused, who.Subject, session.Id, "none", from, detail: "single-viewer host (protocol 1)"));
            await refuse(StatusCodes.Status409Conflict).ConfigureAwait(false);
            return;
        }

        Stream pipe;
        try { pipe = await g.Pipes.ConnectAsync(session, cancel).ConfigureAwait(false); }
        catch (Exception ex)
        {
            g.Log.Error(ex, $"couldn't open session {session.Id}'s pipe");
            await refuse(StatusCodes.Status502BadGateway).ConfigureAwait(false);
            return;
        }

        WebSocket accepted;
        try
        {
            accepted = await accept(access).ConfigureAwait(false);
        }
        catch
        {
            // The upgrade failed (M.ORCH-T1016): TermBridge, which owns the pipe from here on, never runs, so the pipe is closed
            // here; otherwise each failed upgrade leaks a handle and leaves a half-open viewer on the host.
            await DisposeQuietly(pipe, g).ConfigureAwait(false);
            throw;
        }
        using var socket = accepted;
        var mode = access == GatewayAccess.Interact ? GatewayScopes.Interact : GatewayScopes.Watch;
        var masked = probe is null && g.Broadcast.Current.IsMasked(session.Id);
        g.Log.Write($"attach {session.Id} by {who.Subject} from {from} ({mode}, {(masked ? "masked" : "unmasked")})");
        g.Audit.Write(Record(g, TermGatewayAudit.Attach, who.Subject, session.Id, mode, from));
        // The owner's dashboard shows a "being watched" banner while this lasts (M.ORCH-T935).
        var watcher = g.Watchers.Attach(session.Id, who.Subject, access, from);

        // Every interval: the input typed since (counts and sizes only), and the token and access checked again, so an expired
        // token, a replaced signing key, or a revoked or expired grant closes the stream rather than lasting as long as the
        // connection does. The viewer may send a fresh token in band before its own expires (M.ORCH-T1041), which then counts.
        var input = new GatewayInputMeter();
        using var revoke = new CancellationTokenSource();
        using var stopWatch = new CancellationTokenSource();
        var revoked = false;
        var endedWhy = "access revoked";
        var refusedRefreshes = 0;
        void Refresh(string fresh)
        {
            var p = g.Tokens.Validate(fresh.Trim());
            var refused = p is null ? "bad or expired token"
                : !string.Equals(p.Subject.Trim(), who.Subject.Trim(), StringComparison.OrdinalIgnoreCase) ? "another member's token"
                : IsRevokedMember(g, p.Subject) ? "their member key was revoked"
                : IsRevokedPeer(g, p) ? "its mesh peer key was revoked"
                : (probe is not null ? ProbeAccess(p.Subject, p.Scope) : AccessOf(g, p, session, requestedMode).Access) < access ? "less access than the stream has"
                : null;
            if (refused is not null)
            {
                // A viewer that keeps sending bad tokens isn't let flood the log and the audit.
                if (Interlocked.Increment(ref refusedRefreshes) > MaxRefusedRefreshes) return;
                g.Log.Write($"token refresh for {session.Id} by {who.Subject} refused: {refused}");
                g.Audit.Write(Record(g, TermGatewayAudit.Refused, who.Subject, session.Id, mode, from, detail: "token refresh refused: " + refused));
                return;
            }
            if (credential?.Extend(fresh.Trim(), p!) == true)
                g.Log.Write($"token for {session.Id} by {who.Subject} refreshed: good until {p!.ExpiresUtc:HH:mm:ss}Z");
        }
        // A check that throws is contained inside the loop, so the checks go on (M.ORCH-T984); one that fails
        // MaxWatchFailures times running closes the stream: access that can't be checked isn't assumed (fails closed).
        var watch = Task.Run(async () =>
        {
            var failures = 0;
            while (!stopWatch.IsCancellationRequested)
            {
                try { await Task.Delay(g.AuditInterval, stopWatch.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                string? why = null;
                try
                {
                    WriteInput(g, input, who.Subject, session.Id, mode, from);
                    // The token as well as the grant (M.ORCH-T983): the latest one the viewer sent expired, or signing.key was
                    // replaced, so it no longer validates, and the stream ends with it. Expiry is told apart from a replaced
                    // key (M.ORCH-T1041): the one is the viewer not refreshing in time, the other the owner revoking everyone.
                    var (current, holder) = credential?.Now ?? ("", who);
                    if (credential is not null && g.Tokens.Validate(current) is null)
                    {
                        var expired = g.Tokens.Expired(holder);
                        endedWhy = expired ? "token expired" : "access revoked";
                        why = expired ? "lapsed: its token expired and no fresh one came" : "revoked: the signing key changed";
                    }
                    else if (nodeRefused?.Invoke() is { } gone)
                    {
                        // A mesh link's channel (M.ORCH-T3705): the roster refuses its node now.
                        endedWhy = "access revoked";
                        why = "revoked: " + gone;
                    }
                    else if (IsRevokedMember(g, who.Subject))
                    {
                        // machine revoke (hub phase 1, M.ORCH-T1640): closed with 1008 like any revoked access.
                        endedWhy = "access revoked";
                        why = "revoked: their member key was revoked";
                    }
                    else if (credential is not null && IsRevokedPeer(g, holder))
                    {
                        endedWhy = "access revoked";
                        why = "revoked: its mesh peer key was revoked";
                    }
                    else
                    {
                        var now = probe is not null ? ProbeAccess(who.Subject, holder.Scope) : AccessOf(g, who with { Scope = holder.Scope }, session, requestedMode).Access;
                        if (now < access) why = $"dropped to {now}";
                    }
                    failures = 0;
                }
                catch (Exception ex)
                {
                    g.Log.Error(ex, "checking a stream's access failed; contained");
                    if (++failures >= MaxWatchFailures) why = $"couldn't be checked {failures} times running";
                }
                if (why is null) continue;
                revoked = true;
                g.Log.Write($"access to {session.Id} by {who.Subject} {why}; closing the stream");
                try { await revoke.CancelAsync().ConfigureAwait(false); }
                catch (Exception ex) { g.Log.Error(ex, "closing a revoked stream failed; contained"); }
                return;
            }
        });

        BridgeResult result;
        try
        {
            result = await TermBridge.RunAsync(socket, pipe, access, g.Log, cancel, input, revoke.Token,
                // A probe's echo shell holds no secrets and no broadcast setting: its frames pass as they are.
                probe is not null ? null : new BroadcastStream(session.Id, session.StartedUtc, g.Broadcast, g.Secrets, meshPeer), credential is null ? null : Refresh, () => endedWhy,
                owner: asOwner).ConfigureAwait(false);
        }
        finally { g.Watchers.Detach(watcher); }
        await stopWatch.CancelAsync().ConfigureAwait(false);
        try { await watch.ConfigureAwait(false); } catch (Exception) { }
        WriteInput(g, input, who.Subject, session.Id, mode, from);
        var ended = revoked ? endedWhy : result.EndedBy;
        g.Log.Write($"detach {session.Id} by {who.Subject}: ended by {ended}, {result.FramesUp} frames up, " +
                    $"{result.FramesDown} down ({result.BytesDown} bytes), {result.Dropped} dropped, {result.Withheld} withheld while paused");
        g.Audit.Write(Record(g, TermGatewayAudit.Detach, who.Subject, session.Id, mode, from, result.FramesUp, result.BytesDown,
            $"ended by {ended}; {result.FramesDown} frames down, {result.Dropped} dropped"));
    }

    private static async Task DisposeQuietly(Stream pipe, GatewayServices g)
    {
        try { await pipe.DisposeAsync().ConfigureAwait(false); }
        catch (Exception ex) { g.Log.Error(ex, "closing a session pipe failed; contained"); }
    }

    /// <summary>An input record for what <paramref name="input"/> counted since it was last taken; none when nothing was typed.</summary>
    private static void WriteInput(GatewayServices g, GatewayInputMeter input, string viewer, string session, string level, string from)
    {
        var (frames, bytes) = input.Take();
        if (frames > 0) g.Audit.Write(Record(g, TermGatewayAudit.Input, viewer, session, level, from, frames, bytes));
    }

    /// <summary>Audits what a mesh peer typed into <paramref name="session"/> over its link's rpc channel (M.ORCH-T5480): its size, never it.</summary>
    internal static void AuditPeerInput(GatewayServices g, string session, string from, long bytes, string what) =>
        g.Audit.Write(Record(g, TermGatewayAudit.Input, g.Options.Owner, session, GatewayScopes.Interact, from, 1, bytes, what));

    private static TermGatewayAuditRecord Record(GatewayServices g, string what, string viewer, string session, string level, string remote,
        long frames = 0, long bytes = 0, string? detail = null) => new()
    {
        AtUtc = g.Clock(), Event = what, Viewer = viewer, Owner = g.Options.Owner, Session = session, Level = level, Remote = remote,
        Frames = frames, Bytes = bytes, Detail = detail,
    };

    /// <summary>How the log and audit name an opening prompt (M.ORCH-T2715): its length and the start of its SHA-256, never its text.</summary>
    internal static string PromptTrace(string prompt) =>
        $"{prompt.Length} chars, sha256 {Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(prompt)))[..12]}";

    /// <summary>The title <c>GET /sessions</c> lists for <paramref name="s"/> (M.ORCH-T981): masked as its stream is, unless the
    /// owner turned masking off for it; while it is paused, the one listed before the pause (none if it never was), so a title
    /// set during the pause never reaches a viewer, as on the stream.</summary>
    private static string? ListedTitle(GatewayServices g, TermSessionRecord s, TermBroadcastSettings broadcast)
    {
        var key = TitleKey(s.Id);
        string? raw;
        if (broadcast.IsPaused(s.Id)) raw = g.ListedTitles.GetValueOrDefault(key);
        else g.ListedTitles[key] = raw = s.Title;
        return raw is null || !broadcast.IsMasked(s.Id) ? raw : g.Secrets.MaskText(raw);
    }

    /// <summary>Free text <c>GET /sessions</c> lists beside the title (M.ORCH-T2833, a badge's ticket): masked by the same rule as
    /// <see cref="ListedTitle"/>, unless the owner turned masking off for <paramref name="s"/>; null stays null.</summary>
    private static string? ListedText(GatewayServices g, TermSessionRecord s, TermBroadcastSettings broadcast, string? text) =>
        text is null || !broadcast.IsMasked(s.Id) ? text : g.Secrets.MaskText(text);

    private static string TitleKey(string id) => id.Trim().ToLowerInvariant();

    /// <summary>
    /// <c>POST /github/push</c> (M.ORCH-T3360): one GitHub webhook delivery. No bearer token: the body's HMAC-SHA256 under the
    /// Vault-held secret must match <c>X-Hub-Signature-256</c>, or it is 401 and audited as a refusal. 404 while no secret is stored
    /// (the receiver is off), 413 past <see cref="GitHubPushWebhook.MaxBodyBytes"/>. A signed branch push goes on the daemon's inbox
    /// (202); a ping, a tag push, a deletion or another event is answered 200 and dropped; a signed push missing a field is 400.
    /// Neither the secret nor the signature is ever logged.
    /// </summary>
    private static async Task<IResult> GitHubPushAsync(GatewayServices g, HttpContext http)
    {
        try
        {
            if (g.GitHubWebhookSecret() is not { Length: > 0 } secret) return Results.NotFound();
            if (http.Request.ContentLength > GitHubPushWebhook.MaxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await http.Request.Body.ReadAsync(chunk, http.RequestAborted).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > GitHubPushWebhook.MaxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                buffer.Write(chunk, 0, read);
            }
            var body = buffer.GetBuffer().AsSpan(0, (int)buffer.Length).ToArray();
            if (!GitHubPushWebhook.SignatureMatches(secret, body, http.Request.Headers[GitHubPushWebhook.SignatureHeader].ToString()))
            {
                AuditRefusal(g, "", RemoteOf(http), "github push: missing or wrong signature");
                return Results.Unauthorized();
            }
            var delivery = http.Request.Headers[GitHubPushWebhook.DeliveryHeader].ToString();
            var (push, outcome) = GitHubPushWebhook.Read(http.Request.Headers[GitHubPushWebhook.EventHeader].ToString(), delivery, body);
            switch (outcome)
            {
                case GitHubPushWebhook.Outcome.Push:
                    if (!g.GitHubPushed(push!))
                        g.Log.Write($"github push {push!.Repo} {push.Branch} ({push.Delivery}): the daemon's inbox didn't take it at once; retrying");
                    else g.Log.Write($"github push {push!.Repo} {push.Branch} ({push.Delivery}) handed to the daemon");
                    return Results.Json(new { ok = true, outcome = "push" }, statusCode: StatusCodes.Status202Accepted);
                case GitHubPushWebhook.Outcome.Malformed:
                    g.Log.Write($"github delivery {TermProtocol.Sanitize(delivery)}: a signed push missing a field; dropped");
                    return Results.BadRequest();
                default:
                    return Results.Json(new { ok = true, outcome = outcome.ToString().ToLowerInvariant() });
            }
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested) { return Results.StatusCode(StatusCodes.Status400BadRequest); }
        catch (Exception ex)
        {
            g.Log.Error(ex, "a github push failed; contained");
            return Results.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>A refusal of an unauthenticated request in the audit (M.ORCH-T988), within <see cref="GatewayServices.Refusals"/>:
    /// who it was can't be known, so the viewer is "?"; never the token, the key or a header.</summary>
    /// <summary>One join-code enrolment step (M.ORCH-T3780), its body handed to <see cref="GatewayServices.MeshEnrol"/> and never logged.</summary>
    private static async Task<IResult> EnrolAsync(GatewayServices g, HttpContext http, string step)
    {
        try
        {
            if (g.MeshEnrol is not { } enrol) return Results.NotFound();
            var from = http.Connection.RemoteIpAddress ?? IPAddress.None;
            if (!g.Throttle.TryBegin(from, out var attempt)) return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            if (await GatewayMesh.ReadEnrolBodyAsync(http.Request, http.RequestAborted).ConfigureAwait(false) is not { } body)
            {
                g.Log.Write($"mesh enrol {step} from {from} refused: malformed body");
                return Results.BadRequest();
            }
            var address = from.IsIPv4MappedToIPv6 ? from.MapToIPv4() : from;
            var (exit, output) = await enrol(step, address.ToString(), body, http.RequestAborted).ConfigureAwait(false);
            var answer = GatewayMesh.LastJson(output);
            if (exit == GatewayMesh.EnrolOk || exit == GatewayMesh.EnrolWaiting && step == GatewayMesh.EnrolCollect) g.Throttle.Succeeded(from, attempt);
            if (exit == GatewayMesh.EnrolOk) g.Log.Write($"mesh enrol {step} from {from} answered");
            else if (exit != GatewayMesh.EnrolWaiting)
            {
                g.Log.Write($"mesh enrol {step} from {from} refused (exit {exit})");
                AuditRefusal(g, "", from.ToString(), $"mesh enrol {step} refused");
            }
            return exit switch
            {
                GatewayMesh.EnrolOk when answer is not null => Results.Text(answer, "application/json", statusCode: StatusCodes.Status200OK),
                GatewayMesh.EnrolWaiting when answer is not null => Results.Text(answer, "application/json", statusCode: StatusCodes.Status202Accepted),
                GatewayMesh.EnrolRefused => Results.Text(answer ?? """{"error":"refused"}""", "application/json", statusCode: StatusCodes.Status403Forbidden),
                _ => Results.StatusCode(StatusCodes.Status503ServiceUnavailable),
            };
        }
        catch (Exception ex)
        {
            g.Log.Error(ex, $"a mesh enrol {step} failed; contained");
            return Results.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    internal static void AuditRefusal(GatewayServices g, string session, string remote, string why)
    {
        if (!g.Refusals.TryTake(out var skipped)) return;
        g.Audit.Write(Record(g, TermGatewayAudit.Refused, "?", session, "none", remote,
            detail: skipped > 0 ? $"{why} ({skipped} more refusals not recorded before this)" : why));
    }

    /// <summary>Why a request's token was refused, in words that never hold the token.</summary>
    private static string TokenRefusal(HttpContext http) =>
        string.IsNullOrWhiteSpace(http.Request.Headers.Authorization.ToString()) ? "no token" : "bad or expired token";

    private static string RemoteOf(HttpContext http) => http.Connection.RemoteIpAddress?.ToString() ?? "?";

    /// <summary>The bearer token's holder, or null. Only the Authorization header is read: a token in a URL would land in logs. A
    /// member whose key was revoked (hub phase 1, M.ORCH-T1640) is refused, whatever token they hold.</summary>
    internal static GatewayPrincipal? Authenticate(HttpContext http, GatewayServices g)
    {
        if (BearerToken(http) is not { } token || g.Tokens.Validate(token) is not { } p || IsRevokedMember(g, p.Subject)) return null;
        var onRoster = http.Connection.RemoteIpAddress is { } from && IPAddress.IsLoopback(from) ? g.LinkTokens.OnRoster(token) : null;
        // M.ORCH-T5004: good for the one call its link is making, and only on a route such a link may call; a route added later isn't one.
        if (p.Scope == GatewayScopes.MemberNode)
            return onRoster == true && Mesh.Transport.MemberNodeScope.AllowsRoute(http.Request.Method, http.Request.Path.Value ?? "") ? p : null;
        return IsRevokedPeer(g, p, onRoster) ? null : p;
    }

    /// <summary>Whether <paramref name="principal"/> is a mesh peer's token whose key was revoked (<c>orchestrator mesh remove</c>,
    /// M.ORCH-T2591): cut off at once, not when its 60-minute token runs out. A token minted for a call over a mesh link and still
    /// held (<see cref="LinkPeerTokens"/>, only on loopback) is decided by <paramref name="onRoster"/>, the roster, instead of
    /// <c>peers.json</c> (M.ORCH-T4462). To or from a member's own machine it is none at all (M.ORCH-T5004), whenever it was minted.</summary>
    private static bool IsRevokedPeer(GatewayServices g, GatewayPrincipal principal, bool? onRoster = null) =>
        principal.Peer is { } peer && (!(onRoster ?? g.PeerKeys.IsLive(peer)) || g.MemberNodes?.PeerRefusal(peer) is not null);

    /// <summary>Whether <paramref name="subject"/> is a member <c>orchestrator machine revoke</c> cut off; never the owner.</summary>
    private static bool IsRevokedMember(GatewayServices g, string subject) =>
        !string.Equals(subject.Trim(), g.Options.Owner.Trim(), StringComparison.OrdinalIgnoreCase) && g.MemberKeys.IsRevoked(subject);

    /// <summary>
    /// A tickets command from an org member's token (hub phase 1, M.ORCH-T1640): only <see cref="MemberTickets.Verbs"/>, never an
    /// option that reaches a host file or names another author, and <c>close</c> only on a ticket one of their logins works or is
    /// assigned. It runs as them (a note's author is their email) and is audited per member: the verb, never the text. A refusal
    /// answers 403 with why in the usual <c>{ exitCode, output }</c>.
    /// </summary>
    private static async Task<IResult> MemberTicketsAsync(HttpContext http, GatewayServices g, string member, List<string> args, string? directory)
    {
        var from = RemoteOf(http);
        var verb = MemberTickets.Verb(args);
        IResult Refuse(string why)
        {
            g.Log.Write($"tickets {verb} for {member} from {from} refused: {why}");
            g.Audit.Write(Record(g, TermGatewayAudit.Refused, member, "", "none", from, detail: $"tickets {verb}: {why}"));
            return Results.Json(new TicketsResponse(1, $"The host refused it: {why}."), statusCode: StatusCodes.Status403Forbidden);
        }
        if (MemberTickets.Refusal(args) is { } refused) return Refuse(refused);
        if (args[1] == "close")
        {
            if (MemberTickets.TicketId(args) is not { } id) return Refuse("close names one ticket id");
            var show = await TicketsRunner.RunAsync(["ticket", "show", id, "--json"], directory, http.RequestAborted).ConfigureAwait(false);
            if (show.ExitCode != 0) return Refuse($"no ticket {id} to close");
            if (!MemberTickets.WorkedBy(show.Output, g.Grants.LoginsOf(member)))
                return Refuse($"members close only tickets their own logins work or are assigned, and {id} isn't one");
        }
        // A note is theirs: its author is the member, never the host's user (--author from them was refused above).
        List<string> run = args[1] == "note" ? [.. args, "--author", member] : args;
        g.MemberKeys.Seen(member);
        g.Log.Write($"tickets {verb} for {member} from {from}");
        var result = await TicketsRunner.RunAsync(run, directory, http.RequestAborted).ConfigureAwait(false);
        g.Audit.Write(Record(g, TermGatewayAudit.Tickets, member, "", GatewayScopes.Interact, from, detail: $"{verb}: exit {result.ExitCode}"));
        return Results.Json(new TicketsResponse(result.ExitCode, result.Output));
    }

    /// <summary>The bearer token in the Authorization header, unchecked; held only in memory, never logged.</summary>
    private static string? BearerToken(HttpContext http)
    {
        var header = http.Request.Headers.Authorization.ToString();
        const string scheme = "Bearer ";
        return header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) ? header[scheme.Length..].Trim() : null;
    }
}

/// <summary>
/// The token a stream lasts on (M.ORCH-T1041): the one it was opened with, then the latest fresh one the viewer sent in band
/// that validated for the same member. Held in memory only, never logged.
/// </summary>
internal sealed class StreamCredential(string token, GatewayPrincipal holder)
{
    private readonly System.Threading.Lock gate = new();
    private string token = token;
    private GatewayPrincipal holder = holder;

    /// <summary>The token now, and who it validated as.</summary>
    public (string Token, GatewayPrincipal Holder) Now
    {
        get { lock (gate) return (token, holder); }
    }

    /// <summary>Takes <paramref name="fresh"/> (validated as <paramref name="by"/>) when it lasts longer than the token held; false
    /// when it doesn't, so a replayed older token never shortens the stream.</summary>
    public bool Extend(string fresh, GatewayPrincipal by)
    {
        lock (gate)
        {
            if (by.ExpiresUtc <= holder.ExpiresUtc) return false;
            (token, holder) = (fresh, by);
            return true;
        }
    }
}

/// <summary>
/// Wrong owner keys per address: <see cref="MaxFailures"/> within <see cref="Window"/> blocks that address until they age out
/// (M.ORCH-T987). Every operation is O(1) under one short lock: each address keeps only its last <see cref="MaxFailures"/>
/// failure times, and at most <see cref="Capacity"/> addresses are kept, the one that failed longest ago forgotten first, so a
/// flood of addresses can't grow memory or make a request scan the table. An IPv6 address counts by its /64, the block one
/// client is usually given. <see cref="TryBegin"/> counts an attempt before its key is checked and <see cref="Succeeded"/> takes
/// it back, so concurrent guesses can't slip past the limit.
/// </summary>
internal sealed class LoginThrottle(Func<DateTime>? clock = null, int capacity = LoginThrottle.Capacity, int maxFailures = LoginThrottle.MaxFailures)
{
    public const int MaxFailures = 5;
    public const int Capacity = 4096;
    /// <summary>Failed peer-key presentations one address may make (M.ORCH-T2860), above the per-key ceiling so a machine's stale keys don't lock it out.</summary>
    public const int MaxPeerKeyFailuresPerAddress = 30;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
    private readonly Func<DateTime> now = clock ?? (() => DateTime.UtcNow);
    private readonly int capacity = Math.Max(1, capacity);
    private readonly int max = Math.Max(1, maxFailures);
    private readonly System.Threading.Lock gate = new();
    private readonly Dictionary<string, Entry> entries = [];
    // Least recently failed first.
    private readonly LinkedList<string> order = new();

    private sealed class Entry(LinkedListNode<string> node, int size)
    {
        public readonly DateTime[] Times = new DateTime[size];
        public int Next;
        public readonly LinkedListNode<string> Node = node;
    }

    /// <summary>How many addresses are tracked (for tests).</summary>
    internal int Count
    {
        get { lock (gate) return entries.Count; }
    }

    public bool Blocked(IPAddress from) => Blocked(Key(from).ToString());

    /// <summary>Counted per presented key rather than per address (M.ORCH-T2850): a peer's stale key locks out only itself, never
    /// the other clients of the same machine. <paramref name="key"/> is the key's hash, never the key.</summary>
    public static string KeyId(string presentedKey) => "key:" + MindAttic.SideBar.Term.TermMemberKeys.Hash(presentedKey);

    public bool Blocked(string id)
    {
        lock (gate) return entries.TryGetValue(id, out var e) && Recent(e) >= max;
    }

    /// <summary>An owner key is about to be checked: false when the address is blocked; otherwise the attempt counts as a failure
    /// until <see cref="Succeeded"/> takes it back, atomically with the check.</summary>
    public bool TryBegin(IPAddress from) => TryBegin(from, out _);

    /// <summary>As <see cref="TryBegin(IPAddress)"/>, also giving back the counted attempt so <see cref="Succeeded(IPAddress, Attempt)"/>
    /// takes back this caller's own slot, never another concurrent caller's.</summary>
    public bool TryBegin(IPAddress from, out Attempt attempt) => TryBegin(Key(from).ToString(), out attempt);

    /// <summary>As <see cref="TryBegin(IPAddress, out Attempt)"/> for an id such as <see cref="KeyId"/>'s.</summary>
    public bool TryBegin(string id, out Attempt attempt)
    {
        lock (gate)
        {
            var key = id;
            attempt = default;
            if (entries.TryGetValue(key, out var e) && Recent(e) >= max) return false;
            attempt = Record(key, e);
            return true;
        }
    }

    /// <summary>One counted attempt: the slot it took and the time written there.</summary>
    public readonly record struct Attempt(int Slot, DateTime At);

    public void Failed(IPAddress from) => Failed(Key(from).ToString());

    public void Failed(string id)
    {
        lock (gate)
        {
            var key = id;
            Record(key, entries.GetValueOrDefault(key));
        }
    }

    public void Succeeded(IPAddress from, Attempt attempt) => Succeeded(Key(from).ToString(), attempt);

    public void Succeeded(string id, Attempt attempt)
    {
        lock (gate)
        {
            var key = id;
            if (!entries.TryGetValue(key, out var e)) return;
            if (e.Times[attempt.Slot] == attempt.At)
            {
                e.Times[attempt.Slot] = default;
                if (attempt.Slot == (e.Next + max - 1) % max) e.Next = attempt.Slot;
            }
            if (Array.TrueForAll(e.Times, t => t == default) && entries.Remove(key)) order.Remove(e.Node);
        }
    }

    public void Succeeded(IPAddress from) => Succeeded(Key(from).ToString());

    public void Succeeded(string id)
    {
        lock (gate)
        {
            // Takes back only the attempt TryBegin just counted, not the address's other failures (M.ORCH-T1966): a right key
            // from a shared address must not wipe a guesser's count. Records go in order, so the newest is at Next - 1.
            var key = id;
            if (!entries.TryGetValue(key, out var e)) return;
            var last = (e.Next + max - 1) % max;
            if (e.Times[last] != default)
            {
                e.Times[last] = default;
                e.Next = last;
            }
            if (Array.TrueForAll(e.Times, t => t == default) && entries.Remove(key)) order.Remove(e.Node);
        }
    }

    private Attempt Record(string key, Entry? e)
    {
        if (e is null)
        {
            if (entries.Count >= capacity && order.First is { } oldest)
            {
                entries.Remove(oldest.Value);
                order.RemoveFirst();
            }
            e = new Entry(order.AddLast(key), max);
            entries[key] = e;
        }
        else
        {
            order.Remove(e.Node);
            order.AddLast(e.Node);
        }
        var attempt = new Attempt(e.Next, now());
        e.Times[attempt.Slot] = attempt.At;
        e.Next = (e.Next + 1) % max;
        return attempt;
    }

    private int Recent(Entry e)
    {
        var cutoff = now() - Window;
        var n = 0;
        foreach (var t in e.Times) if (t >= cutoff && t != default) n++;
        return n;
    }

    /// <summary>The address as counted: an IPv4-mapped one as IPv4, an IPv6 one by its /64.</summary>
    internal static IPAddress Key(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) return address.MapToIPv4();
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6) return address;
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes);
    }
}
