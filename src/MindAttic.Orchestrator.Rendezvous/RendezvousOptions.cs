using System.Globalization;
using System.Security.Cryptography;

namespace MindAttic.Orchestrator.Rendezvous;

/// <summary>The rendezvous's command line (M.ORCH-T3697). It is never given a secret: its key is a DPAPI-sealed file.</summary>
internal sealed record RendezvousOptions
{
    public const string Usage = """
        MindAttic.Orchestrator.Rendezvous [options]   run the mesh rendezvous

        Options:
          --root <file.cer>           a mesh root certificate it serves (repeatable; required)
          --cert <file.cer>           its own mesh certificate (required)
          --key <file>                that certificate's DPAPI-sealed private key (required)
          --key-scope user|machine    the DPAPI scope the key was sealed with (default machine, for a service)
          --bind <address>            listen address (default 0.0.0.0)
          --port <n>                  HTTPS port, mutual TLS (default 7446)
          --echo-port <n>             UDP observed-address echo port (default 7446)
          --presence-seconds <n>      how long a registration lives without a refresh, 10 to 3600 (default 75)
          --punch-lead-ms <n>         how far ahead a punch's shared start time is set, 0 to 10000 (default 500)
          --signal-wait-seconds <n>   longest GET /signals holds a request open, 0 to 120 (default 25)
          --snapshot <file>           keep registrations across restarts in this file (default none)
        """;

    public List<string> Roots { get; } = [];
    public string? Cert { get; init; }
    public string? Key { get; init; }
    public DataProtectionScope KeyScope { get; init; } = DataProtectionScope.LocalMachine;
    public string Bind { get; init; } = "0.0.0.0";
    public int Port { get; init; } = 7446;
    public int EchoPort { get; init; } = 7446;
    public int PresenceSeconds { get; init; } = 75;
    public int PunchLeadMs { get; init; } = 500;
    public int SignalWaitSeconds { get; init; } = 25;
    public string? Snapshot { get; init; }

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
                    case "--key-scope":
                        o = o with
                        {
                            KeyScope = value switch
                            {
                                "user" => DataProtectionScope.CurrentUser,
                                "machine" => DataProtectionScope.LocalMachine,
                                _ => throw new FormatException("--key-scope is user or machine"),
                            },
                        };
                        break;
                    case "--bind": o = o with { Bind = value }; break;
                    case "--port": o = o with { Port = Number(1, 65535) }; break;
                    case "--echo-port": o = o with { EchoPort = Number(1, 65535) }; break;
                    case "--presence-seconds": o = o with { PresenceSeconds = Number(10, 3600) }; break;
                    case "--punch-lead-ms": o = o with { PunchLeadMs = Number(0, 10000) }; break;
                    case "--signal-wait-seconds": o = o with { SignalWaitSeconds = Number(0, 120) }; break;
                    case "--snapshot": o = o with { Snapshot = value }; break;
                    default: error = $"unknown option {name}"; return null;
                }
            }
            catch (FormatException e) { error = e.Message; return null; }
        }
        if (o.Roots.Count == 0 || o.Cert is null || o.Key is null) { error = "--root, --cert and --key are required"; return null; }
        return o;
    }
}
