using System.Globalization;
using System.Security.Cryptography;
using MindAttic.SideBar.Platform.Secrets;

namespace MindAttic.SideBar.Rendezvous;

/// <summary>The rendezvous's command line (M.ORCH-T3697). It is never given a secret: its key is a DPAPI-sealed file, or on Linux an owner-only PEM file (M.ORCH-T5157).</summary>
internal sealed record RendezvousOptions
{
    /// <summary>Where a Linux box keeps the root, certificate and key when the command line doesn't say (M.ORCH-T5180): root's
    /// own folder, whose files deploy/rendezvous/mindattic-rendezvous.service hands to the service.</summary>
    public const string LinuxDir = "/etc/mindattic/rendezvous";

    public const string Usage = """
        MindAttic.Orchestrator.Rendezvous [options]   run the mesh rendezvous
        MindAttic.Orchestrator.Rendezvous keygen --key <file> --csr <file> [--key-scope user|machine]
                                                      make its key (sealed on Windows, an owner-only PEM
                                                      on Linux or for a .pem path) and a certificate request for an issuer's
                                                      orchestrator mesh rendezvous issue

        On Linux --root, --cert, --key and --csr default to root.cer, rendezvous.cer, rendezvous.key and
        rendezvous.csr in /etc/mindattic/rendezvous. Run keygen there as root: the key is readable by root alone,
        and the systemd unit passes it to the service.

        Options:
          --root <file.cer>           a mesh root certificate it serves (repeatable; required)
          --cert <file.cer>           its own mesh certificate, then its issuer's when the file holds both (required)
          --key <file>                that certificate's private key: DPAPI-sealed, or PEM (required)
          --key-scope user|machine    the DPAPI scope the key was sealed with (default machine, for a service);
                                      a PEM key has no scope, its file mode is what guards it
          --bind <address>            listen address (default 0.0.0.0)
          --port <n>                  HTTPS port, mutual TLS (default 7446)
          --echo-port <n>             UDP observed-address echo port (default 7446)
          --presence-seconds <n>      how long a registration lives without a refresh, 10 to 3600 (default 75)
          --punch-lead-ms <n>         how far ahead a punch's shared start time is set, 0 to 10000 (default 500)
          --signal-wait-seconds <n>   longest GET /signals holds a request open, 0 to 120 (default 25)
          --snapshot <file>           keep registrations across restarts in this file (default none)
          --rosters <dir>             where each mesh's signed roster is kept (default a rosters folder beside --key)
          --relay-mbps <n>            relay rate per node in megabits a second, 1 to 10000 (default 20)
          --relay-gb-per-day <n>      relayed gigabytes per node per UTC day, 1 to 100000 (default 50)
          --relay-sessions <n>        live or waiting relay sessions per node, 1 to 256 (default 8)
          --relay-pair-seconds <n>    how long a relay session waits for its peer, 1 to 120 (default 15)
          --relay-metrics-seconds <n> how often relay metrics go to the log, 10 to 3600 (default 60)
          --join-minutes <n>          how long the join mailbox holds a handle's letters, 1 to 60 (default 10)
          --join-attempts <n>         join attempts a source address may make an hour, 1 to 1000 (default 10)
          --max-connections <n>       open connections in all, 10 to 100000, and as many WebSockets (default 1000)
          --connections-per-source <n> open connections from one source, 1 to 10000 (default 64); a source is an IPv4
                                      address or an IPv6 /64
          --max-header-kb <n>         largest request headers in KB, 4 to 1024 (default 16)
          --max-body-kb <n>           largest request body in KB, 64 to 30000 (default 1024); the join mailbox takes 16
          --header-timeout-seconds <n> longest a TLS handshake, then a request's headers, may take, 1 to 120 (default 10)
          --request-timeout-seconds <n> longest a request may run beyond the signal wait, 5 to 600 (default 30)
          --backoff-failures <n>      TLS or gate failures that make a source back off, 1 to 1000 (default 10)
          --backoff-window-seconds <n> the time those failures must fall within, 1 to 3600 (default 60)
          --backoff-seconds <n>       how long that source is refused, 1 to 86400 (default 300)
          --echo-per-minute <n>       UDP echo answers one source gets a minute, 1 to 100000 (default 300)
          --tracked-sources <n>       sources the back-off and the echo each keep count of, 100 to 1000000 (default 10000)
          --db-tunnel-target <n>      serve the db tunnel to this mesh's members at /mesh/link, connected to SQL on
                                      127.0.0.1:<n> (default off)
        """;

    public List<string> Roots { get; } = [];
    public string? Cert { get; init; }
    public string? Key { get; init; }
    public string? Csr { get; init; }
    public SecretScope KeyScope { get; init; } = SecretScope.Machine;
    public string Bind { get; init; } = "0.0.0.0";
    public int Port { get; init; } = 7446;
    public int EchoPort { get; init; } = 7446;
    public int PresenceSeconds { get; init; } = 75;
    public int PunchLeadMs { get; init; } = 500;
    public int SignalWaitSeconds { get; init; } = 25;
    public string? Snapshot { get; init; }
    public string? Rosters { get; init; }
    public int RelayMbps { get; init; } = 20;
    public int RelayGbPerDay { get; init; } = 50;
    public int RelaySessions { get; init; } = 8;
    public int RelayPairSeconds { get; init; } = 15;
    public int RelayMetricsSeconds { get; init; } = 60;
    public int JoinMinutes { get; init; } = 10;
    public int JoinAttempts { get; init; } = 10;
    public int MaxConnections { get; init; } = 1000;
    public int ConnectionsPerSource { get; init; } = 64;
    public int MaxHeaderKb { get; init; } = 16;
    public int MaxBodyKb { get; init; } = 1024;
    public int HeaderTimeoutSeconds { get; init; } = 10;
    public int RequestTimeoutSeconds { get; init; } = 30;
    public int BackoffFailures { get; init; } = 10;
    public int BackoffWindowSeconds { get; init; } = 60;
    public int BackoffSeconds { get; init; } = 300;
    public int EchoPerMinute { get; init; } = 300;
    public int TrackedSources { get; init; } = 10000;
    public int DbTunnelTarget { get; init; }

    /// <summary>Parses <paramref name="args"/>; null with <paramref name="error"/> set when they are wrong, or for --help.</summary>
    public static RendezvousOptions? Parse(string[] args, out string error)
    {
        error = "";
        var o = new RendezvousOptions();
        for (var i = 0; i < args.Length; i++)
        {
            var name = args[i];
            if (name is "--help" or "-h" or "help") return null;
            if (i + 1 >= args.Length) { error = $"{name} needs a value"; return null; }
            var value = args[++i];
            int Number(int min, int max)
            {
                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= min && n <= max) return n;
                throw new FormatException($"{name} must be a whole number from {min} to {max}");
            }
            try
            {
                switch (name)
                {
                    case "--root": o.Roots.Add(value); break;
                    case "--cert": o = o with { Cert = value }; break;
                    case "--key": o = o with { Key = value }; break;
                    case "--key-scope": o = o with { KeyScope = Scope(value) }; break;
                    case "--bind": o = o with { Bind = value }; break;
                    case "--port": o = o with { Port = Number(1, 65535) }; break;
                    case "--echo-port": o = o with { EchoPort = Number(1, 65535) }; break;
                    case "--presence-seconds": o = o with { PresenceSeconds = Number(10, 3600) }; break;
                    case "--punch-lead-ms": o = o with { PunchLeadMs = Number(0, 10000) }; break;
                    case "--signal-wait-seconds": o = o with { SignalWaitSeconds = Number(0, 120) }; break;
                    case "--snapshot": o = o with { Snapshot = value }; break;
                    case "--rosters": o = o with { Rosters = value }; break;
                    case "--relay-mbps": o = o with { RelayMbps = Number(1, 10000) }; break;
                    case "--relay-gb-per-day": o = o with { RelayGbPerDay = Number(1, 100000) }; break;
                    case "--relay-sessions": o = o with { RelaySessions = Number(1, 256) }; break;
                    case "--relay-pair-seconds": o = o with { RelayPairSeconds = Number(1, 120) }; break;
                    case "--relay-metrics-seconds": o = o with { RelayMetricsSeconds = Number(10, 3600) }; break;
                    case "--join-minutes": o = o with { JoinMinutes = Number(1, 60) }; break;
                    case "--join-attempts": o = o with { JoinAttempts = Number(1, 1000) }; break;
                    case "--max-connections": o = o with { MaxConnections = Number(10, 100000) }; break;
                    case "--connections-per-source": o = o with { ConnectionsPerSource = Number(1, 10000) }; break;
                    case "--max-header-kb": o = o with { MaxHeaderKb = Number(4, 1024) }; break;
                    case "--max-body-kb": o = o with { MaxBodyKb = Number(64, 30000) }; break;
                    case "--header-timeout-seconds": o = o with { HeaderTimeoutSeconds = Number(1, 120) }; break;
                    case "--request-timeout-seconds": o = o with { RequestTimeoutSeconds = Number(5, 600) }; break;
                    case "--backoff-failures": o = o with { BackoffFailures = Number(1, 1000) }; break;
                    case "--backoff-window-seconds": o = o with { BackoffWindowSeconds = Number(1, 3600) }; break;
                    case "--backoff-seconds": o = o with { BackoffSeconds = Number(1, 86400) }; break;
                    case "--echo-per-minute": o = o with { EchoPerMinute = Number(1, 100000) }; break;
                    case "--tracked-sources": o = o with { TrackedSources = Number(100, 1000000) }; break;
                    case "--db-tunnel-target": o = o with { DbTunnelTarget = Number(1, 65535) }; break;
                    default: error = $"unknown option {name}"; return null;
                }
            }
            catch (FormatException e) { error = e.Message; return null; }
        }
        if (o.Roots.Count == 0 && LinuxDefault("root.cer") is { } root && File.Exists(root)) o.Roots.Add(root);
        if (o.Cert is null && LinuxDefault("rendezvous.cer") is { } cert && File.Exists(cert)) o = o with { Cert = cert };
        if (o.Key is null && LinuxDefault("rendezvous.key") is { } key && File.Exists(key)) o = o with { Key = key };
        if (o.Roots.Count == 0 || o.Cert is null || o.Key is null) { error = "--root, --cert and --key are required"; return null; }
        return o;
    }

    /// <summary>Parses keygen's <paramref name="args"/> (after the word keygen) into <see cref="Key"/>, <see cref="Csr"/> and
    /// <see cref="KeyScope"/>; null with <paramref name="error"/> set when they are wrong, or for --help.</summary>
    public static RendezvousOptions? ParseKeygen(string[] args, out string error)
    {
        error = "";
        var o = new RendezvousOptions();
        for (var i = 0; i < args.Length; i++)
        {
            var name = args[i];
            if (name is "--help" or "-h" or "help") return null;
            if (i + 1 >= args.Length) { error = $"{name} needs a value"; return null; }
            var value = args[++i];
            try
            {
                switch (name)
                {
                    case "--key": o = o with { Key = value }; break;
                    case "--csr": o = o with { Csr = value }; break;
                    case "--key-scope": o = o with { KeyScope = Scope(value) }; break;
                    default: error = $"unknown keygen option {name}"; return null;
                }
            }
            catch (FormatException e) { error = e.Message; return null; }
        }
        o = o with { Key = o.Key ?? LinuxDefault("rendezvous.key"), Csr = o.Csr ?? LinuxDefault("rendezvous.csr") };
        if (o.Key is null || o.Csr is null) { error = "keygen needs --key and --csr"; return null; }
        return o;
    }

    /// <summary><paramref name="name"/> in <see cref="LinuxDir"/>; null off Linux, where there is no default.</summary>
    private static string? LinuxDefault(string name) => OperatingSystem.IsLinux() ? $"{LinuxDir}/{name}" : null;

    private static SecretScope Scope(string value) => value switch
    {
        "user" => SecretScope.CurrentUser,
        "machine" => SecretScope.Machine,
        _ => throw new FormatException("--key-scope is user or machine"),
    };
}
