using System.Net;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// The gateway's command line (M.ORCH-T933). The daemon builds it from <c>OrchestratorSettings.Gateway</c>; it is never given a
/// secret (a PFX password comes from <see cref="TermGateway.CertPasswordVariable"/>).
/// </summary>
internal sealed record GatewayOptions
{
    public const string Usage = """
        MindAttic.Orchestrator.Gateway [serve] [options]   run the gateway
        MindAttic.Orchestrator.Gateway token [--scope watch|interact] [--minutes N]
                                                            print a bearer token for the machine owner
        MindAttic.Orchestrator.Gateway owner-key           print the owner key POST /auth/token takes
        MindAttic.Orchestrator.Gateway fingerprint         print the SHA-256 pin of the certificate it serves

        Options:
          --bind <address>[,<address>] listen address(es) (default 127.0.0.1; 0.0.0.0, or each mesh overlay's address for a team)
          --port <n>                  HTTPS port (default 7443)
          --cert-path <file.pfx>      a PFX certificate (its password, if any, from MINDATTIC_GATEWAY_CERT_PASSWORD)
          --cert-thumbprint <hex>     a certificate in CurrentUser\My or LocalMachine\My
          --dev-cert-name <name>      an extra DNS name or IP for the self-signed dev certificate (repeatable)
          --owner <identity>          the machine owner's identity, the subject of its tokens (default the Windows user)
          --token-minutes <n>         token lifetime, 1 to 60 (default 15)
          --data-dir <dir>            keys, status, dev certificate and log (default %LOCALAPPDATA%\MindAttic\MindAttic.SideBar\gateway)
          --max-start-prompt <n>      the longest opening prompt POST /sessions takes, in characters (default 8000)
          --mirror-probe-max-minutes <n>  how long a mirror probe's echo shell may live before it is reaped, 1 to 120 (default 10)
          --ui-stream-ping-seconds <n>    how often GET /mesh/ui/stream pings its peer, 1 to 300 (default 15)
          --ui-stream-timeout-seconds <n> how long a ping may go unanswered before the stream is dropped, 1 to 600 (default 30)
          --ui-follow-poll-ms <n>         how often the UI stream's feed reads newer rows, 100 to 60000 (default 1000)
          --mesh-quic-port <n>            UDP port of this node's mesh peer links, 1024 to 65535 (default 7445)
          --mesh-link-idle-seconds <n>    a quiet mesh link is dropped after, 5 to 600 (default 30)
          --mesh-link-keepalive-seconds <n>  keep-alive on a quiet mesh link, 1 to 300 (default 10)
          --mesh-link-handshake-seconds <n>  a mesh link's handshake may take, 2 to 120 (default 10)
          --mesh-link-retry-min-ms <n>    first redial of a dropped mesh link, 50 to 60000 (default 500)
          --mesh-link-retry-max-seconds <n>  longest wait between redials, 1 to 3600 (default 30)
          --mesh-channel-window-kb <n>    credit each mesh channel grants its sender, in KB, 16 to 16384 (default 256)
          --mesh-channel-message-kb <n>   largest message a mesh channel carries, in KB, 64 to 65536 (default 2048)
          --mesh-channel-open-seconds <n> a mesh channel's open and its answer may take, 1 to 120 (default 10)
          --mesh-channels-per-link <n>    channels a peer may hold open on one link, 4 to 4096 (default 256)
          --mesh-store-access sql|hub     the shared mesh data over this node's own SQL, or through the hub's gateway (default sql)
          --mesh-hub-machine <machine>    the hub's roster machine; the node it names keeps sql (default none)
          --mesh-hub-max-request-kb <n>   one hub store call's params, in KB, 16 to 65536 (default 256)
          --mesh-hub-max-batch-rows <n>   rows in one hub store batch, 1 to 5000 (default 500)
          --mesh-hub-calls-per-minute <n> hub store calls taken from each node a minute, 10 to 10000 (default 600)
          --mesh-hub-call-timeout-seconds <n>  one hub store answer may take, 2 to 120 (default 15)
          --mesh-hub-request-keep-minutes <n>  a hub store write's answer is kept, 5 to 1440 (default 60)
          --mesh-ui-peer-batch-rows <n>   most shared-UI rows one ui-sync message carries to a peer, 1 to 5000 (default 500)
          --mesh-ui-peer-sync-ms <n>      how often the peer UI sync reads this machine's kept rows, 100 to 60000 (default 1000)
          --mesh-ui-sync <mode>           how shared-UI rows travel: sql (no peer sync), peer or both (default both)
          --mesh-file-chunk-kb <n>        each chunk of a mesh file transfer, in KB, 16 to 1536 (default 1024)
          --mesh-file-max-mb <n>          largest file a mesh file transfer brings here, in MB, 1 to 65536 (default 4096)
          --mesh-file-stall-seconds <n>   a mesh file transfer waits on its next message, 5 to 3600 (default 60)
          --mesh-deploy-max-mb <n>        largest build the deploy channel brings here, in MB, 16 to 65536 (default 4096)
          --mesh-deploy-timeout-minutes <n>  a build's install here may take, 5 to 240 (default 30)
          --mesh-forbid-tailscale on|off  this node uses no Tailscale address or name for the mesh (default off)
          --mesh-db-tunnel-port <n>       the 127.0.0.1 port this node's SQL clients connect to, 0 for off (default 0)
          --mesh-db-tunnel-host <machine> the machine that serves the db tunnel (default none)
          --mesh-db-tunnel-target <n>     on that machine, its 127.0.0.1 SQL port, 0 for off (default 0)
          Mesh links run only on a node enrolled in the mesh (orchestrator mesh join).
        With neither --cert-path nor --cert-thumbprint it serves a self-signed dev certificate: clients pin its SHA-256.
        """;

    public const int MaxTokenMinutes = 60;

    public string Command { get; init; } = "serve";
    public string Bind { get; init; } = "127.0.0.1";
    public int Port { get; init; } = TermGateway.DefaultPort;
    public string? CertPath { get; init; }
    public string? CertThumbprint { get; init; }
    public IReadOnlyList<string> DevCertNames { get; init; } = [];
    public string Owner { get; init; } = Environment.UserName;
    public int TokenMinutes { get; init; } = 15;
    public string DataDir { get; init; } = TermGateway.DefaultDirectory;
    public int MaxStartPromptChars { get; init; } = TermGateway.DefaultMaxStartPromptChars;

    /// <summary>The default and the bounds of <see cref="MirrorProbeMaxMinutes"/> (M.ORCH-T2784).</summary>
    public const int DefaultMirrorProbeMaxMinutes = 10, MaxMirrorProbeMinutes = 120;

    /// <summary>How long a mirror probe (<see cref="IMirrorProbes"/>) lives before it is reaped, in minutes.</summary>
    public int MirrorProbeMaxMinutes { get; init; } = DefaultMirrorProbeMaxMinutes;

    /// <summary>The defaults and the bounds of <see cref="UiStreamPingSeconds"/> and <see cref="UiStreamTimeoutSeconds"/> (M.ORCH-T3030).</summary>
    public const int DefaultUiStreamPingSeconds = 15, MaxUiStreamPingSeconds = 300, DefaultUiStreamTimeoutSeconds = 30, MaxUiStreamTimeoutSeconds = 600;

    /// <summary>How often <c>GET /mesh/ui/stream</c> sends a WebSocket ping, in seconds.</summary>
    public int UiStreamPingSeconds { get; init; } = DefaultUiStreamPingSeconds;

    /// <summary>How long a ping may go unanswered before the UI stream is dropped as dead, in seconds.</summary>
    public int UiStreamTimeoutSeconds { get; init; } = DefaultUiStreamTimeoutSeconds;

    /// <summary>The default and the bounds of <see cref="UiFollowPollMs"/> (M.ORCH-T3044).</summary>
    public const int DefaultUiFollowPollMs = 1000, MinUiFollowPollMs = 100, MaxUiFollowPollMs = 60000;

    /// <summary>How often <c>orchestrator ui follow</c>, which feeds <see cref="MeshUiMirror"/>, reads the newer rows, in milliseconds.</summary>
    public int UiFollowPollMs { get; init; } = DefaultUiFollowPollMs;

    /// <summary>The mesh link manager's numbers (M.ORCH-T3787), the daemon's <c>MeshQuicPort</c> and <c>MeshLink*</c> settings.</summary>
    public int MeshQuicPort { get; init; } = 7445;
    public int MeshLinkIdleSeconds { get; init; } = 30;
    public int MeshLinkKeepAliveSeconds { get; init; } = 10;
    public int MeshLinkHandshakeSeconds { get; init; } = 10;
    public int MeshLinkRetryMinMs { get; init; } = 500;
    public int MeshLinkRetryMaxSeconds { get; init; } = 30;
    public int MeshLinkDialRetryMinSeconds { get; init; } = 8;
    public int MeshLinkDialRetryMaxMinutes { get; init; } = 10;
    public bool MeshCloseRetiredKeys { get; init; } = true;

    /// <summary>The link options these make.</summary>
    public MindAttic.SideBar.Mesh.Transport.PeerLinkOptions MeshLinks => new(MeshQuicPort, TimeSpan.FromSeconds(MeshLinkIdleSeconds),
        TimeSpan.FromSeconds(MeshLinkKeepAliveSeconds), TimeSpan.FromSeconds(MeshLinkHandshakeSeconds), TimeSpan.FromMilliseconds(MeshLinkRetryMinMs),
        TimeSpan.FromSeconds(Math.Max(MeshLinkRetryMaxSeconds, MeshLinkRetryMinMs / 1000.0)))
    {
        ChannelWindow = MeshChannels.Window,
        DialRetryMin = TimeSpan.FromSeconds(MeshLinkDialRetryMinSeconds),
        DialRetryMax = TimeSpan.FromMinutes(Math.Max(MeshLinkDialRetryMaxMinutes, MeshLinkDialRetryMinSeconds / 60.0)),
        CloseRetiredKeys = MeshCloseRetiredKeys,
    };

    /// <summary>The channel numbers of the link manager's registry (M.ORCH-T3796), the daemon's <c>MeshChannel*</c> settings.</summary>
    public int MeshChannelWindowKb { get; init; } = 256;
    public int MeshChannelMessageKb { get; init; } = 2048;
    public int MeshChannelOpenSeconds { get; init; } = 10;
    public int MeshChannelsPerLink { get; init; } = 256;

    /// <summary>The channel options these make.</summary>
    public MindAttic.SideBar.Mesh.Transport.ChannelOptions MeshChannels => new(MeshChannelWindowKb * 1024, MeshChannelMessageKb * 1024,
        TimeSpan.FromSeconds(MeshChannelOpenSeconds), MeshChannelsPerLink);

    /// <summary>The hub store's settings (M.ORCH-T5165, docs/contracts/HUB_STORE.md), the daemon's <c>MeshStoreAccess</c> and
    /// <c>MeshHub*</c>.</summary>
    public MindAttic.SideBar.Mesh.MeshHubOptions MeshHub { get; init; } = MindAttic.SideBar.Mesh.MeshHubOptions.Default;

    /// <summary>The peer UI sync's numbers (M.ORCH-T3802), the daemon's <c>MeshUiPeerBatchRows</c> and <c>MeshUiPeerSyncMs</c>.</summary>
    public int MeshUiPeerBatchRows { get; init; } = 500;
    public int MeshUiPeerSyncMs { get; init; } = 1000;

    /// <summary>The daemon's <c>replica.sync</c> (M.ORCH-T3803): sql, peer or both.</summary>
    public string MeshUiReplicaSync { get; init; } = MindAttic.SideBar.Mesh.Transport.ReplicaSyncChoice.Default;

    /// <summary>The daemon's <c>MeshUiDigestFanout</c> and <c>MeshUiDigestLeafKeys</c> (M.ORCH-T3915).</summary>
    public int MeshUiDigestFanout { get; init; } = 16;
    public int MeshUiDigestLeafKeys { get; init; } = 64;

    /// <summary>The ui-sync options these make.</summary>
    public MindAttic.SideBar.Mesh.Transport.UiSyncOptions MeshUiSync => new(MeshUiPeerBatchRows, TimeSpan.FromMilliseconds(MeshUiPeerSyncMs), MeshUiReplicaSync, MeshUiDigestFanout, MeshUiDigestLeafKeys);

    /// <summary>The file-transfer and deploy channels' numbers (M.ORCH-T3814), the daemon's <c>MeshFile*</c>, <c>MeshDeployMaxMb</c>
    /// and <c>MeshDeployTimeoutMinutes</c> settings.</summary>
    public int MeshFileChunkKb { get; init; } = 1024;
    public int MeshFileMaxMb { get; init; } = 4096;
    public int MeshFileStallSeconds { get; init; } = 60;
    public int MeshDeployMaxMb { get; init; } = 4096;
    public int MeshDeployTimeoutMinutes { get; init; } = 30;

    /// <summary>The deploy options these make.</summary>
    public MindAttic.SideBar.Mesh.Transport.DeployOptions MeshDeploy => new(MeshDeployMaxMb * 1024L * 1024, TimeSpan.FromMinutes(MeshDeployTimeoutMinutes),
        new(MeshFileChunkKb * 1024, MeshFileMaxMb * 1024L * 1024, TimeSpan.FromSeconds(MeshFileStallSeconds)));

    /// <summary>NAT traversal's numbers (M.ORCH-T3793), the daemon's <c>MeshRendezvous*</c>, <c>MeshLan*</c> and path settings;
    /// no rendezvous leaves peers dialled on the overlay.</summary>
    public string MeshRendezvous { get; init; } = "";
    public int MeshRendezvousPort { get; init; } = 7446;
    public int MeshRendezvousRegisterSeconds { get; init; } = 25;
    public int MeshRendezvousAnswerSeconds { get; init; } = 10;
    public int MeshRendezvousReturnSeconds { get; init; } = 300;
    public bool MeshLanDiscovery { get; init; } = true;
    public int MeshLanAnnounceSeconds { get; init; } = 5;
    public int MeshPunchTimeoutSeconds { get; init; } = 8;
    public int MeshDirectRetrySeconds { get; init; } = 60;
    public int MeshPunchPort { get; init; } = 7448;
    public int MeshPunchProbeMs { get; init; } = 200;

    /// <summary>The traversal options these make.</summary>
    public MindAttic.SideBar.Mesh.Transport.MeshTraversalOptions MeshTraversal => new(MeshRendezvous, MeshRendezvousPort,
        TimeSpan.FromSeconds(MeshRendezvousRegisterSeconds), TimeSpan.FromSeconds(MeshRendezvousAnswerSeconds),
        TimeSpan.FromSeconds(MeshRendezvousReturnSeconds), MeshLanDiscovery, TimeSpan.FromSeconds(MeshLanAnnounceSeconds),
        new(TimeSpan.FromSeconds(MeshPunchTimeoutSeconds), TimeSpan.FromSeconds(MeshDirectRetrySeconds), TimeSpan.FromMilliseconds(MeshPunchProbeMs),
            MeshPunchPort, MindAttic.SideBar.Mesh.Transport.RendezvousRegistry.MaxCandidates));

    /// <summary>The daemon's <c>MeshForbidTailscale</c> (M.ORCH-T4439); the process holds it in <see cref="MeshOverlayChoice.ForbidTailscale"/>.</summary>
    public bool MeshForbidTailscale { get; init; }

    /// <summary>The db tunnel (M.ORCH-T4512), the daemon's <c>MeshDbTunnel*</c> settings: the loopback port SQL clients here connect to,
    /// the machine that serves it, and that machine's loopback SQL port; 0 or blank is off.</summary>
    public int MeshDbTunnelPort { get; init; }
    public string MeshDbTunnelHost { get; init; } = "";
    public int MeshDbTunnelTarget { get; init; }

    // token's own.
    public string Scope { get; init; } = GatewayScopes.Interact;
    public int? Minutes { get; init; }

    /// <summary>The arguments as given, minus the executable: what the status file records so the daemon can tell a settings change.</summary>
    public string Config { get; init; } = "";

    public bool UsesDevCert => string.IsNullOrWhiteSpace(CertPath) && string.IsNullOrWhiteSpace(CertThumbprint);

    /// <summary>The (first) listen address; null when <see cref="Bind"/> isn't one.</summary>
    public IPAddress? BindAddress => BindAddresses is [var first, ..] ? first : null;

    /// <summary>Every listen address in <see cref="Bind"/> (comma-separated: one per overlay the node runs on, M.ORCH-T3388);
    /// empty when any of them isn't an address.</summary>
    public IReadOnlyList<IPAddress> BindAddresses
    {
        get
        {
            var list = new List<IPAddress>();
            foreach (var part in Bind.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (ParseAddress(part) is not { } ip) return [];
                if (!list.Contains(ip)) list.Add(ip);
            }
            return list;
        }
    }

    private static IPAddress? ParseAddress(string text) => text.Trim().ToLowerInvariant() switch
    {
        "*" or "0.0.0.0" or "any" => IPAddress.Any,
        "::" => IPAddress.IPv6Any,
        "localhost" or "loopback" => IPAddress.Loopback,
        var t => IPAddress.TryParse(t, out var ip) ? ip : null,
    };

    /// <summary>The addresses Kestrel listens on: <see cref="BindAddresses"/>, plus loopback when none of them already covers it,
    /// so the local dashboard and CLIs still reach a gateway bound to overlay addresses (M.ORCH-T2559). While
    /// <see cref="MeshForbidTailscale"/> is on a Tailscale address is dropped (M.ORCH-T4441), so a gateway bound to its Tailscale
    /// address and loopback listens on loopback only. A wildcard (0.0.0.0 or ::) would still take connections on the Tailscale
    /// interface, so while it is on a wildcard becomes each address this machine has now (0.0.0.0 its IPv4 ones, :: which Kestrel
    /// listens on dual-mode, its IPv4 and IPv6 ones), minus Tailscale's and IPv6 link-local ones (M.ORCH-T4548); an interface that
    /// comes up later isn't listened on until the gateway restarts.</summary>
    public IReadOnlyList<IPAddress> ListenAddresses()
    {
        var bound = BindAddresses;
        var list = new List<IPAddress>();
        foreach (var a in bound)
        {
            IReadOnlyList<IPAddress> expanded = !MeshForbidTailscale ? [a] : a.Equals(IPAddress.Any) ? LocalAddresses(ipv6: false)
                : a.Equals(IPAddress.IPv6Any) ? LocalAddresses(ipv6: true) : [a];
            foreach (var e in expanded)
                if (!(MeshForbidTailscale && MeshOverlayChoice.IsTailscale(e)) && !list.Contains(e)) list.Add(e);
        }
        if (bound.Count > 0 && !list.Any(a => IPAddress.IsLoopback(a) || a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any)))
            list.Add(IPAddress.Loopback);
        return list;
    }

    /// <summary>The IPv4 (and with <paramref name="ipv6"/> the IPv6) unicast addresses on this machine's interfaces that are up, IPv6
    /// link-local left out.</summary>
    private static IReadOnlyList<IPAddress> LocalAddresses(bool ipv6) =>
        [.. System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(u => u.Address))
            .Where(ip => ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                         || ipv6 && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && !ip.IsIPv6LinkLocal)];

    public static GatewayOptions? Parse(IReadOnlyList<string> args, out string error)
    {
        error = "";
        var o = new GatewayOptions { Config = string.Join(' ', args) };
        var names = new List<string>();
        var i = 0;
        if (args.Count > 0 && !args[0].StartsWith('-'))
        {
            var command = args[0].ToLowerInvariant();
            if (command is not ("serve" or "token" or "owner-key" or "fingerprint")) { error = $"Unknown command \"{args[0]}\"."; return null; }
            o = o with { Command = command };
            i = 1;
        }
        for (; i < args.Count; i++)
        {
            var name = args[i];
            if (name is "-h" or "--help" or "/?") { error = ""; return o with { Command = "help" }; }
            if (i + 1 >= args.Count) { error = $"{name} needs a value."; return null; }
            var value = args[++i];
            switch (name)
            {
                case "--bind": o = o with { Bind = value }; break;
                case "--port" when int.TryParse(value, out var port) && port is > 0 and < 65536: o = o with { Port = port }; break;
                case "--cert-path": o = o with { CertPath = value }; break;
                case "--cert-thumbprint": o = o with { CertThumbprint = value.Replace(" ", "").Replace(":", "") }; break;
                case "--dev-cert-name": names.Add(value); break;
                case "--owner" when value.Trim().Length > 0: o = o with { Owner = value.Trim() }; break;
                case "--token-minutes" when int.TryParse(value, out var tm) && tm is >= 1 and <= MaxTokenMinutes: o = o with { TokenMinutes = tm }; break;
                case "--data-dir": o = o with { DataDir = value }; break;
                case "--max-start-prompt" when int.TryParse(value, out var mp) && mp is >= 1 and <= TermGateway.MaxStartPromptChars: o = o with { MaxStartPromptChars = mp }; break;
                case "--mirror-probe-max-minutes" when int.TryParse(value, out var pm) && pm is >= 1 and <= MaxMirrorProbeMinutes: o = o with { MirrorProbeMaxMinutes = pm }; break;
                case "--ui-stream-ping-seconds" when int.TryParse(value, out var ps) && ps is >= 1 and <= MaxUiStreamPingSeconds: o = o with { UiStreamPingSeconds = ps }; break;
                case "--ui-stream-timeout-seconds" when int.TryParse(value, out var ts) && ts is >= 1 and <= MaxUiStreamTimeoutSeconds: o = o with { UiStreamTimeoutSeconds = ts }; break;
                case "--ui-follow-poll-ms" when int.TryParse(value, out var fp) && fp is >= MinUiFollowPollMs and <= MaxUiFollowPollMs: o = o with { UiFollowPollMs = fp }; break;
                case "--mesh-quic-port" when int.TryParse(value, out var qp) && qp is >= 1024 and <= 65535: o = o with { MeshQuicPort = qp }; break;
                case "--mesh-link-idle-seconds" when int.TryParse(value, out var li) && li is >= 5 and <= 600: o = o with { MeshLinkIdleSeconds = li }; break;
                case "--mesh-link-keepalive-seconds" when int.TryParse(value, out var lk) && lk is >= 1 and <= 300: o = o with { MeshLinkKeepAliveSeconds = lk }; break;
                case "--mesh-link-handshake-seconds" when int.TryParse(value, out var lh) && lh is >= 2 and <= 120: o = o with { MeshLinkHandshakeSeconds = lh }; break;
                case "--mesh-link-retry-min-ms" when int.TryParse(value, out var rn) && rn is >= 50 and <= 60000: o = o with { MeshLinkRetryMinMs = rn }; break;
                case "--mesh-link-retry-max-seconds" when int.TryParse(value, out var rx) && rx is >= 1 and <= 3600: o = o with { MeshLinkRetryMaxSeconds = rx }; break;
                case "--mesh-link-dial-retry-min-seconds" when int.TryParse(value, out var dn) && dn is >= 1 and <= 3600: o = o with { MeshLinkDialRetryMinSeconds = dn }; break;
                case "--mesh-close-retired-keys" when value is "on" or "off": o = o with { MeshCloseRetiredKeys = value == "on" }; break;
                case "--mesh-link-dial-retry-max-minutes" when int.TryParse(value, out var dx) && dx is >= 1 and <= 1440: o = o with { MeshLinkDialRetryMaxMinutes = dx }; break;
                case "--mesh-channel-window-kb" when int.TryParse(value, out var cw) && cw is >= 16 and <= 16384: o = o with { MeshChannelWindowKb = cw }; break;
                case "--mesh-channel-message-kb" when int.TryParse(value, out var cm) && cm is >= 64 and <= 65536: o = o with { MeshChannelMessageKb = cm }; break;
                case "--mesh-channel-open-seconds" when int.TryParse(value, out var co) && co is >= 1 and <= 120: o = o with { MeshChannelOpenSeconds = co }; break;
                case "--mesh-channels-per-link" when int.TryParse(value, out var cp) && cp is >= 4 and <= 4096: o = o with { MeshChannelsPerLink = cp }; break;
                case "--mesh-store-access" when MindAttic.SideBar.Mesh.MeshHubOptions.NormalizeAccess(value) is { } sa: o = o with { MeshHub = o.MeshHub with { Access = sa } }; break;
                case "--mesh-hub-machine" when value.Trim().Length > 0: o = o with { MeshHub = o.MeshHub with { HubMachine = value.Trim() } }; break;
                case "--mesh-hub-max-request-kb" when int.TryParse(value, out var hk) && hk is >= 16 and <= 65536: o = o with { MeshHub = o.MeshHub with { MaxRequestKb = hk } }; break;
                case "--mesh-hub-max-batch-rows" when int.TryParse(value, out var hr) && hr is >= 1 and <= 5000: o = o with { MeshHub = o.MeshHub with { MaxBatchRows = hr } }; break;
                case "--mesh-hub-calls-per-minute" when int.TryParse(value, out var hc) && hc is >= 10 and <= 10000: o = o with { MeshHub = o.MeshHub with { CallsPerMinute = hc } }; break;
                case "--mesh-hub-call-timeout-seconds" when int.TryParse(value, out var ht) && ht is >= 2 and <= 120: o = o with { MeshHub = o.MeshHub with { CallTimeoutSeconds = ht } }; break;
                case "--mesh-hub-request-keep-minutes" when int.TryParse(value, out var hm) && hm is >= 5 and <= 1440: o = o with { MeshHub = o.MeshHub with { RequestKeepMinutes = hm } }; break;
                case "--mesh-ui-peer-batch-rows" when int.TryParse(value, out var ub) && ub is >= 1 and <= 5000: o = o with { MeshUiPeerBatchRows = ub }; break;
                case "--mesh-file-chunk-kb" when int.TryParse(value, out var fc) && fc is >= 16 and <= 1536: o = o with { MeshFileChunkKb = fc }; break;
                case "--mesh-file-max-mb" when int.TryParse(value, out var fm) && fm is >= 1 and <= 65536: o = o with { MeshFileMaxMb = fm }; break;
                case "--mesh-file-stall-seconds" when int.TryParse(value, out var fs) && fs is >= 5 and <= 3600: o = o with { MeshFileStallSeconds = fs }; break;
                case "--mesh-deploy-max-mb" when int.TryParse(value, out var dm) && dm is >= 16 and <= 65536: o = o with { MeshDeployMaxMb = dm }; break;
                case "--mesh-deploy-timeout-minutes" when int.TryParse(value, out var dt) && dt is >= 5 and <= 240: o = o with { MeshDeployTimeoutMinutes = dt }; break;
                case "--mesh-ui-peer-sync-ms" when int.TryParse(value, out var us) && us is >= 100 and <= 60000: o = o with { MeshUiPeerSyncMs = us }; break;
                case "--mesh-ui-digest-fanout" when int.TryParse(value, out var df) && df is >= 2 and <= 256: o = o with { MeshUiDigestFanout = df }; break;
                case "--mesh-ui-digest-leaf-keys" when int.TryParse(value, out var dl) && dl is >= 1 and <= 5000: o = o with { MeshUiDigestLeafKeys = dl }; break;
                case "--mesh-ui-sync" when MindAttic.SideBar.Mesh.Transport.ReplicaSyncChoice.Normalize(value) is { } um: o = o with { MeshUiReplicaSync = um }; break;
                case "--mesh-rendezvous" when MindAttic.SideBar.Mesh.Transport.MeshTraversalOptions.RendezvousAddresses(value, 7446).Count > 0: o = o with { MeshRendezvous = value.Trim() }; break;
                case "--mesh-rendezvous-port" when int.TryParse(value, out var rp) && rp is >= 1 and <= 65535: o = o with { MeshRendezvousPort = rp }; break;
                case "--mesh-rendezvous-register-seconds" when int.TryParse(value, out var rr) && rr is >= 5 and <= 300: o = o with { MeshRendezvousRegisterSeconds = rr }; break;
                case "--mesh-rendezvous-answer-seconds" when int.TryParse(value, out var ra) && ra is >= 1 and <= 120: o = o with { MeshRendezvousAnswerSeconds = ra }; break;
                case "--mesh-rendezvous-return-seconds" when int.TryParse(value, out var rb) && rb is >= 10 and <= 86400: o = o with { MeshRendezvousReturnSeconds = rb }; break;
                case "--mesh-lan-discovery" when value is "on" or "off": o = o with { MeshLanDiscovery = value == "on" }; break;
                case "--mesh-forbid-tailscale" when value is "on" or "off": o = o with { MeshForbidTailscale = value == "on" }; break;
                case "--mesh-db-tunnel-port" when int.TryParse(value, out var tp) && tp is >= 0 and <= 65535: o = o with { MeshDbTunnelPort = tp }; break;
                case "--mesh-db-tunnel-host": o = o with { MeshDbTunnelHost = value.Trim() }; break;
                case "--mesh-db-tunnel-target" when int.TryParse(value, out var tt) && tt is >= 0 and <= 65535: o = o with { MeshDbTunnelTarget = tt }; break;
                case "--mesh-lan-announce-seconds" when int.TryParse(value, out var la) && la is >= 1 and <= 3600: o = o with { MeshLanAnnounceSeconds = la }; break;
                case "--mesh-punch-timeout-seconds" when int.TryParse(value, out var pt) && pt is >= 1 and <= 120: o = o with { MeshPunchTimeoutSeconds = pt }; break;
                case "--mesh-direct-retry-seconds" when int.TryParse(value, out var dr) && dr is >= 5 and <= 3600: o = o with { MeshDirectRetrySeconds = dr }; break;
                case "--mesh-punch-port" when int.TryParse(value, out var pp) && pp is >= 1024 and <= 65535: o = o with { MeshPunchPort = pp }; break;
                case "--mesh-punch-probe-ms" when int.TryParse(value, out var pb) && pb is >= 20 and <= 5000: o = o with { MeshPunchProbeMs = pb }; break;
                case "--scope" when GatewayScopes.MayAskFor(value): o = o with { Scope = value.ToLowerInvariant() }; break;
                case "--minutes" when int.TryParse(value, out var m) && m is >= 1 and <= MaxTokenMinutes: o = o with { Minutes = m }; break;
                default: error = $"Bad option or value: {name} {value}"; return null;
            }
        }
        o = o with { DevCertNames = o.MeshForbidTailscale ? [.. names.Where(n => !MeshOverlayChoice.IsTailscale(n))] : names };
        if (o.BindAddress is null) { error = $"--bind {o.Bind} isn't an IP address."; return null; }
        return o;
    }
}
