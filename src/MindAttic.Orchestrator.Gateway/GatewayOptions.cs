using System.Net;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Gateway;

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
          --data-dir <dir>            keys, status, dev certificate and log (default %LOCALAPPDATA%\MindAttic\MindAttic.Orchestrator\gateway)
          --max-start-prompt <n>      the longest opening prompt POST /sessions takes, in characters (default 8000)
          --mirror-probe-max-minutes <n>  how long a mirror probe's echo shell may live before it is reaped, 1 to 120 (default 10)
          --ui-stream-ping-seconds <n>    how often GET /mesh/ui/stream pings its peer, 1 to 300 (default 15)
          --ui-stream-timeout-seconds <n> how long a ping may go unanswered before the stream is dropped, 1 to 600 (default 30)
          --ui-follow-poll-ms <n>         how often the UI stream's feed reads newer rows, 100 to 60000 (default 1000)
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
    /// so the local dashboard and CLIs still reach a gateway bound to overlay addresses (M.ORCH-T2559).</summary>
    public IReadOnlyList<IPAddress> ListenAddresses()
    {
        var list = BindAddresses.ToList();
        if (list.Count > 0 && !list.Any(a => IPAddress.IsLoopback(a) || a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any)))
            list.Add(IPAddress.Loopback);
        return list;
    }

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
                case "--scope" when GatewayScopes.IsValid(value): o = o with { Scope = value.ToLowerInvariant() }; break;
                case "--minutes" when int.TryParse(value, out var m) && m is >= 1 and <= MaxTokenMinutes: o = o with { Minutes = m }; break;
                default: error = $"Bad option or value: {name} {value}"; return null;
            }
        }
        o = o with { DevCertNames = names };
        if (o.BindAddress is null) { error = $"--bind {o.Bind} isn't an IP address."; return null; }
        return o;
    }
}
