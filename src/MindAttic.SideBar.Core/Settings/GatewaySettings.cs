namespace MindAttic.SideBar.Settings;

/// <summary>
/// The team gateway's settings (M.ORCH-T933), <see cref="OrchestratorSettings.Gateway"/>. Nothing secret lives here: a PFX
/// password comes from the <c>MINDATTIC_GATEWAY_CERT_PASSWORD</c> environment variable, and the keys are the gateway's own files.
/// </summary>
public sealed record GatewaySettings
{
    /// <summary>Off by default. On, the daemon starts the gateway and keeps it running; off, it stops the one it started.</summary>
    public bool Enabled { get; init; }

    /// <summary>The address it listens on: 127.0.0.1 by default, so turning it on exposes nothing until this is a Tailscale or VPN
    /// address (or 0.0.0.0). Several, comma-separated, when the node runs on more than one overlay (M.ORCH-T3388): one per
    /// overlay <see cref="MeshOverlay"/> selects.</summary>
    public string Bind { get; init; } = "127.0.0.1";

    /// <summary>Which overlays this node runs on (M.ORCH-T3388): <c>tailscale</c> (the default), <c>mindattic-mesh</c> or
    /// <c>both</c> (<see cref="Term.MeshOverlayChoice"/>). <c>orchestrator mesh serve</c> binds the gateway on each one's address.</summary>
    public string MeshOverlay { get; init; } = Term.MeshOverlayChoice.Default;

    /// <summary>How this node reaches its peers, the <c>mesh.transport</c> setting (M.ORCH-T3706): <c>tailscale</c> (the default),
    /// <c>mindattic</c> or <c>both</c> (<see cref="Term.MeshTransportChoice"/>).</summary>
    public string MeshTransport { get; init; } = Term.MeshTransportChoice.Default;

    /// <summary>Whether this node forbids Tailscale (M.ORCH-T4439), off by default: the gateway gets it as
    /// <c>--mesh-forbid-tailscale on</c> and holds it in <see cref="Term.MeshOverlayChoice.ForbidTailscale"/>.</summary>
    public bool MeshForbidTailscale { get; init; }

    /// <summary>The loopback port this machine's SQL clients connect to for the db tunnel (M.ORCH-T4512), 0 for off.</summary>
    public int MeshDbTunnelPort { get; init; }

    /// <summary>The machine that serves the db tunnel, the one whose SQL Server listens on loopback; blank for none.</summary>
    public string? MeshDbTunnelHost { get; init; }

    /// <summary>On <see cref="MeshDbTunnelHost"/>, its loopback SQL port, the only one the tunnel reaches; 0 for off.</summary>
    public int MeshDbTunnelTarget { get; init; }

    /// <summary>The addresses in <see cref="Bind"/>, trimmed, without blanks.</summary>
    public static IReadOnlyList<string> BindList(string? bind) =>
        (bind ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The TCP port the gateway listens on.</summary>
    public int Port { get; init; } = Term.TermGateway.DefaultPort;

    /// <summary>A PFX certificate file to serve; its password comes from MINDATTIC_GATEWAY_CERT_PASSWORD.</summary>
    public string? CertPath { get; init; }

    /// <summary>Or a certificate's thumbprint, in CurrentUser\My or LocalMachine\My. With neither, a self-signed dev certificate
    /// that clients pin.</summary>
    public string? CertThumbprint { get; init; }

    /// <summary>Extra DNS names or IPs the dev certificate covers (a Tailscale MagicDNS name or 100.x address).</summary>
    public List<string> DevCertNames { get; init; } = [];

    /// <summary>The machine owner's identity, its tokens' subject; null is the Windows user name.</summary>
    public string? Owner { get; init; }

    /// <summary>How long a token lives, 1 to 60 minutes.</summary>
    public int TokenMinutes { get; init; } = 15;

    /// <summary>The longest opening prompt a remote start (<c>orchestrator mesh start</c>, M.ORCH-T2715) carries, in characters: what
    /// this machine's gateway takes, and what this machine sends.</summary>
    public int MaxStartPromptChars { get; init; } = Term.TermGateway.DefaultMaxStartPromptChars;

    /// <summary>The default and the bounds of <see cref="MirrorProbeMaxMinutes"/>, matching the gateway's own
    /// <c>--mirror-probe-max-minutes</c> (M.ORCH-T2784).</summary>
    public const int DefaultMirrorProbeMaxMinutes = 10, MaxMirrorProbeMaxMinutes = 120;

    /// <summary>How long a mirror probe's echo shell may live before the gateway reaps it, 1 to 120 minutes (M.ORCH-T2834).</summary>
    public int MirrorProbeMaxMinutes { get; init; } = DefaultMirrorProbeMaxMinutes;

    /// <summary>The defaults and the bounds of <see cref="UiStreamPingSeconds"/> and <see cref="UiStreamTimeoutSeconds"/>, matching the
    /// gateway's own <c>--ui-stream-ping-seconds</c> and <c>--ui-stream-timeout-seconds</c> (M.ORCH-T3030).</summary>
    public const int DefaultUiStreamPingSeconds = 15, MaxUiStreamPingSeconds = 300, DefaultUiStreamTimeoutSeconds = 30, MaxUiStreamTimeoutSeconds = 600;

    /// <summary>How often the gateway's <c>GET /mesh/ui/stream</c> pings each peer, 1 to 300 seconds.</summary>
    public int UiStreamPingSeconds { get; init; } = DefaultUiStreamPingSeconds;

    /// <summary>How long a UI stream's ping may go unanswered before the gateway drops it as dead, 1 to 600 seconds.</summary>
    public int UiStreamTimeoutSeconds { get; init; } = DefaultUiStreamTimeoutSeconds;

    /// <summary>The default and the bounds of <see cref="UiFollowPollMs"/>, matching the gateway's own <c>--ui-follow-poll-ms</c>
    /// (M.ORCH-T3044).</summary>
    public const int DefaultUiFollowPollMs = 1000, MinUiFollowPollMs = 100, MaxUiFollowPollMs = 60000;

    /// <summary>How often the gateway's <c>orchestrator ui follow</c> reads the shared UI state's newer rows for its UI stream, 100 to
    /// 60000 milliseconds; a peer's <c>mesh-ui</c> poke reads at once.</summary>
    public int UiFollowPollMs { get; init; } = DefaultUiFollowPollMs;

    /// <summary>Teammates' gateways this machine's Team Wall watches (M.ORCH-T936), changed with <c>orchestrator gateway remote
    /// add|remove|list</c>. Not part of <see cref="Arguments"/>: they never restart this machine's gateway. Each token is sealed
    /// with DPAPI for this Windows user (<see cref="GatewayRemote.SealedToken"/>), so this list still holds no plain secret.</summary>
    public List<GatewayRemote> Remotes { get; init; } = [];

    /// <summary>The mesh link settings the gateway's link manager runs with (M.ORCH-T3787): the daemon sets them from
    /// <see cref="Mesh.Transport.PeerLinkOptions.From"/> on each tick; null, or the defaults, adds no arguments.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Mesh.Transport.PeerLinkOptions? MeshLinks { get; init; }

    /// <summary>NAT traversal's settings for the same link manager (M.ORCH-T3793): the daemon sets them from
    /// <see cref="Mesh.Transport.MeshTraversalOptions.From"/> on each tick; null, or the defaults, adds no arguments.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Mesh.Transport.MeshTraversalOptions? MeshTraversal { get; init; }

    /// <summary>The channel settings of the link manager's registry (M.ORCH-T3796): the daemon sets them from
    /// <see cref="Mesh.Transport.ChannelOptions.From"/> on each tick; null, or the defaults, adds no arguments.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Mesh.Transport.ChannelOptions? MeshChannels { get; init; }

    /// <summary>How the link manager's peer UI sync batches and re-reads the kept replica (M.ORCH-T3802) and the <c>replica.sync</c>
    /// mode (M.ORCH-T3803): the daemon sets it from
    /// <see cref="Mesh.Transport.UiSyncOptions.From"/> on each tick; null, or the defaults, adds no arguments.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Mesh.Transport.UiSyncOptions? MeshUiSync { get; init; }

    /// <summary>The file-transfer and deploy channels' numbers (M.ORCH-T3814): the daemon sets it from
    /// <see cref="Mesh.Transport.DeployOptions.From"/> on each tick; null, or the defaults, adds no arguments.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Mesh.Transport.DeployOptions? MeshDeploy { get; init; }

    /// <summary>The hub store's settings (M.ORCH-T5165): the daemon sets them from <see cref="Mesh.MeshHubOptions.From"/> on each tick;
    /// null, or the defaults, adds no arguments.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Mesh.MeshHubOptions? MeshHub { get; init; }

    /// <summary>The gateway's arguments for these settings (never a secret): what it runs with, and how the daemon tells a change.</summary>
    public IReadOnlyList<string> Arguments()
    {
        var args = new List<string> { "serve", "--bind", Bind, "--port", Port.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        if (!string.IsNullOrWhiteSpace(CertThumbprint)) args.AddRange(["--cert-thumbprint", CertThumbprint.Trim()]);
        else if (!string.IsNullOrWhiteSpace(CertPath)) args.AddRange(["--cert-path", CertPath.Trim()]);
        foreach (var name in DevCertNames.Where(n => !string.IsNullOrWhiteSpace(n))) args.AddRange(["--dev-cert-name", name.Trim()]);
        if (!string.IsNullOrWhiteSpace(Owner)) args.AddRange(["--owner", Owner.Trim()]);
        args.AddRange(["--token-minutes", Math.Clamp(TokenMinutes, 1, 60).ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        if (MaxStartPromptChars != Term.TermGateway.DefaultMaxStartPromptChars)
            args.AddRange(["--max-start-prompt", Math.Clamp(MaxStartPromptChars, 1, Term.TermGateway.MaxStartPromptChars).ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        if (MirrorProbeMaxMinutes != DefaultMirrorProbeMaxMinutes)
            args.AddRange(["--mirror-probe-max-minutes", Math.Clamp(MirrorProbeMaxMinutes, 1, MaxMirrorProbeMaxMinutes).ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        if (UiStreamPingSeconds != DefaultUiStreamPingSeconds)
            args.AddRange(["--ui-stream-ping-seconds", Math.Clamp(UiStreamPingSeconds, 1, MaxUiStreamPingSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        if (UiStreamTimeoutSeconds != DefaultUiStreamTimeoutSeconds)
            args.AddRange(["--ui-stream-timeout-seconds", Math.Clamp(UiStreamTimeoutSeconds, 1, MaxUiStreamTimeoutSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        if (UiFollowPollMs != DefaultUiFollowPollMs)
            args.AddRange(["--ui-follow-poll-ms", Math.Clamp(UiFollowPollMs, MinUiFollowPollMs, MaxUiFollowPollMs).ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        if (MeshForbidTailscale) args.AddRange(["--mesh-forbid-tailscale", "on"]);
        if (!string.IsNullOrWhiteSpace(MeshDbTunnelHost))
            args.AddRange(["--mesh-db-tunnel-host", MeshDbTunnelHost.Trim(),
                "--mesh-db-tunnel-port", Math.Clamp(MeshDbTunnelPort, 0, 65535).ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--mesh-db-tunnel-target", Math.Clamp(MeshDbTunnelTarget, 0, 65535).ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        if (MeshLinks is { } l && l != Mesh.Transport.PeerLinkOptions.Default)
        {
            static string N(double n) => ((long)n).ToString(System.Globalization.CultureInfo.InvariantCulture);
            args.AddRange(["--mesh-quic-port", N(l.QuicPort), "--mesh-link-idle-seconds", N(l.IdleTimeout.TotalSeconds),
                "--mesh-link-keepalive-seconds", N(l.KeepAlive.TotalSeconds), "--mesh-link-handshake-seconds", N(l.Handshake.TotalSeconds),
                "--mesh-link-retry-min-ms", N(l.RetryMin.TotalMilliseconds), "--mesh-link-retry-max-seconds", N(l.RetryMax.TotalSeconds),
                "--mesh-link-dial-retry-min-seconds", N(l.DialRetryMin.TotalSeconds), "--mesh-link-dial-retry-max-minutes", N(l.DialRetryMax.TotalMinutes),
                "--mesh-close-retired-keys", l.CloseRetiredKeys ? "on" : "off"]);
        }
        if (MeshTraversal is { } t && t != Mesh.Transport.MeshTraversalOptions.Default)
        {
            static string N(double n) => ((long)n).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(t.Rendezvous)) args.AddRange(["--mesh-rendezvous", t.Rendezvous.Trim()]);
            args.AddRange(["--mesh-rendezvous-port", N(t.RendezvousPort), "--mesh-rendezvous-register-seconds", N(t.Register.TotalSeconds),
                "--mesh-rendezvous-answer-seconds", N(t.RendezvousAnswer.TotalSeconds), "--mesh-rendezvous-return-seconds", N(t.RendezvousReturn.TotalSeconds),
                "--mesh-lan-discovery", t.LanDiscovery ? "on" : "off", "--mesh-lan-announce-seconds", N(t.LanAnnounce.TotalSeconds),
                "--mesh-punch-timeout-seconds", N(t.Paths.PunchTimeout.TotalSeconds), "--mesh-direct-retry-seconds", N(t.Paths.DirectRetry.TotalSeconds),
                "--mesh-punch-port", N(t.Paths.PunchPort), "--mesh-punch-probe-ms", N(t.Paths.Probe.TotalMilliseconds)]);
        }
        if (MeshChannels is { } c && c != Mesh.Transport.ChannelOptions.Default)
        {
            static string N(double n) => ((long)n).ToString(System.Globalization.CultureInfo.InvariantCulture);
            args.AddRange(["--mesh-channel-window-kb", N(c.Window / 1024), "--mesh-channel-message-kb", N(c.MaxMessage / 1024),
                "--mesh-channel-open-seconds", N(c.OpenTimeout.TotalSeconds), "--mesh-channels-per-link", N(c.MaxPerLink)]);
        }
        if (MeshUiSync is { } u && u != Mesh.Transport.UiSyncOptions.Default)
            args.AddRange(["--mesh-ui-peer-batch-rows", u.BatchRows.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--mesh-ui-peer-sync-ms", ((long)u.SyncEvery.TotalMilliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--mesh-ui-sync", u.Mode, "--mesh-ui-digest-fanout", u.Fanout.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--mesh-ui-digest-leaf-keys", u.LeafKeys.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        if (MeshDeploy is { } d && d != Mesh.Transport.DeployOptions.Default)
        {
            static string N(double n) => ((long)n).ToString(System.Globalization.CultureInfo.InvariantCulture);
            args.AddRange(["--mesh-file-chunk-kb", N(d.Files.ChunkBytes / 1024), "--mesh-file-max-mb", N(d.Files.MaxFileBytes / (1024 * 1024)),
                "--mesh-file-stall-seconds", N(d.Files.Stall.TotalSeconds), "--mesh-deploy-max-mb", N(d.MaxBuildBytes / (1024 * 1024)),
                "--mesh-deploy-timeout-minutes", N(d.ApplyTimeout.TotalMinutes)]);
        }
        if (MeshHub is { } h && h != Mesh.MeshHubOptions.Default)
        {
            static string N(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            args.AddRange(["--mesh-store-access", h.Access]);
            if (h.HubMachine is { } hub) args.AddRange(["--mesh-hub-machine", hub]);
            args.AddRange(["--mesh-hub-max-request-kb", N(h.MaxRequestKb), "--mesh-hub-max-batch-rows", N(h.MaxBatchRows),
                "--mesh-hub-calls-per-minute", N(h.CallsPerMinute), "--mesh-hub-call-timeout-seconds", N(h.CallTimeoutSeconds),
                "--mesh-hub-request-keep-minutes", N(h.RequestKeepMinutes)]);
        }
        return args;
    }
}
