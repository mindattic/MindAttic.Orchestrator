using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;
using MindAttic.Tickets.Data;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// <c>orchestrator mesh doctor</c> (M.ORCH-T2709, docs/MESH_OPERATIONS.md): checks the links the mesh runs over from this machine,
/// each judged ok, warn or fail with a one-line detail and a fix. Tailscale up with a tailnet address; every other member answering
/// <c>tailscale ping</c> (a DERP relay is a warning: it works, slower) and its gateway's <c>/health</c> over its pinned certificate;
/// how long the mesh and Tickets databases take to open; both naming the same SQL instance (the fenced close needs one); the OS
/// resolver agreeing with Tailscale on each member's name (a VPN's DNS can override MagicDNS); on Windows the tailnet-only SQL
/// firewall rule and no broad inbound 1433 rule; this machine's clock against the database's; and, per peer, how long the rows
/// it wrote to the shared UI state took to show here (p50/p95, M.ORCH-T3022). Every probe is a seam in
/// <see cref="Probes"/>, so the judgements are tested on fakes.
/// </summary>
public static partial class MeshDoctor
{
    public enum Verdict { Ok, Warn, Fail }

    /// <summary>One check's result: what was checked, its verdict, what was found and (when not ok) what to do; <see cref="Figures"/>
    /// carries the numbers behind it for <c>--json</c> when the check has any.</summary>
    public sealed record Check(string Name, Verdict Verdict, string Detail, string? Fix = null, object? Figures = null);

    /// <summary>The smallest IPv4 MTU QUIC runs over: a 1200-byte datagram, sent with Don't Fragment, plus its IP and UDP headers.</summary>
    public const int QuicMinMtu = 1228;

    /// <summary>Whether QUIC links can cross the Tailscale adapter (M.ORCH-T4838): under <see cref="QuicMinMtu"/> every QUIC packet
    /// is refused before it leaves, and links fall back to the gateway's TCP WebSocket.</summary>
    internal static Check Mtu(int? mtu) => mtu switch
    {
        null => new("mtu", Verdict.Ok, $"No {TailscaleAdapter} adapter; skipped."),
        < QuicMinMtu => new("mtu", Verdict.Fail, $"The {TailscaleAdapter} adapter's MTU is {mtu}, under the {QuicMinMtu} QUIC needs: mesh links can't use QUIC over it and fall back to the gateway's WebSocket.",
            $"As administrator: netsh interface ipv4 set subinterface {TailscaleAdapter} mtu=1280 store=persistent (1280 is Tailscale's default)."),
        _ => new("mtu", Verdict.Ok, $"The {TailscaleAdapter} adapter's MTU is {mtu}; QUIC fits."),
    };

    /// <summary>The UI sync latency targets (docs/research/MESH_UI_SYNC.md section 7): p50 under 250 ms, p95 under 1 s even on a
    /// relayed path, and never worse than the 30 s poll.</summary>
    public const double UiLatencyP50Ms = 250, UiLatencyP95Ms = 1000, UiLatencyPollMs = 30_000;

    /// <summary><c>tailscale ping</c>'s pong: the address it came from, the path ("DERP(nyc)" or an ip:port) and its round trip.</summary>
    public sealed record Pong(string Address, string Via, double Ms)
    {
        public bool Relayed => Via.StartsWith("DERP", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A gateway's <c>/health</c> answer: whether it answered ok, whether its certificate failed the pin, and what it said.</summary>
    public sealed record Health(bool Ok, bool PinRefused, string Detail, bool? Dashboard = null, string? Via = null);

    /// <summary><see cref="Health.Via"/> of an answer the peer's MindAttic link carried; <see cref="MeshPaths.Tailscale"/> names the other.</summary>
    public const string ViaLink = "link";

    /// <summary>One inbound allow rule of Windows Firewall with explicit TCP local ports.</summary>
    public sealed record FirewallRule(string Name, string DisplayName, bool Enabled, string LocalPorts, string Interfaces);

    /// <summary>The firewall rule enable-sql-tailnet.ps1 makes, and the adapter it is scoped to.</summary>
    public const string SqlRuleName = "MindAttic-SQL-Tailnet";
    public const string TailscaleAdapter = "Tailscale";

    /// <summary>Everything the doctor asks the machine, each replaceable in tests.</summary>
    public sealed class Probes
    {
        public Func<MeshConfig?> Config { get; init; } = () => MeshConfig.Load();
        public Func<string?> TicketsConnection { get; init; } = ReadTicketsConnection;
        /// <summary><c>tailscale status</c>'s BackendState ("Running"), null when the CLI or tailscaled doesn't answer.</summary>
        public Func<string?> TailscaleState { get; init; } = BackendState;
        public Func<string?> SelfIpv4 { get; init; } = () => TermTailscale.Overlay.SelfAddresses
            .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)?.ToString();
        public Func<MeshConfig, IReadOnlyList<MeshMembers.Member>> Members { get; init; } = c => new MeshMembers(c, MeshOrgTables.ConnectTimeoutSeconds).List();
        /// <summary>The hub's store on a spoke, which reads the members, the clock and the schema there instead of SQL (M.ORCH-T5172).</summary>
        public Func<MeshConfig, OrchestratorSettings, IMeshStore> HubStore { get; init; } = (c, s) => c.Store(s);
        /// <summary><c>tailscale ping -c 1</c>'s output for a target.</summary>
        public Func<string, string?> Ping { get; init; } = TermTailscale.Ping;
        public Func<MeshMembers.Member, Health> Health { get; init; } = HttpHealth(TimeSpan.FromSeconds(10));
        /// <summary>The member's gateway health over its MindAttic link, through this machine's own gateway (M.ORCH-T4084).</summary>
        public Func<MeshMembers.Member, Health> LinkHealth { get; init; } = MeshDoctor.LinkHealth(TimeSpan.FromSeconds(10));
        /// <summary>Opens a connection and returns how long that took; throws when it can't.</summary>
        public Func<string, TimeSpan> Open { get; init; } = OpenTimed;
        /// <summary><c>tailscale ip -4 &lt;name&gt;</c>.</summary>
        public Func<string, string?> TailscaleIp { get; init; } = name => TermTailscale.Overlay.ResolveAsync(name).GetAwaiter().GetResult()?.ToString();
        /// <summary>The OS resolver's IPv4 addresses for a name (none when it can't resolve it).</summary>
        public Func<string, IReadOnlyList<string>> Resolve { get; init; } = ResolveIpv4;
        public bool IsWindows { get; init; } = OperatingSystem.IsWindows();
        public bool IsLinux { get; init; } = OperatingSystem.IsLinux();
        /// <summary>Whether this user's systemd units run with nobody logged in (M.ORCH-T3972); null when loginctl can't say.</summary>
        public Func<bool?> Linger { get; init; } = () => new MindAttic.SideBar.Platform.Services.LinuxSystemd().LingerEnabled();
        public Func<bool> SqlListens1433 { get; init; } = Listens1433;
        public Func<bool> TailscaleAdapterExists { get; init; } = () =>
            NetworkInterface.GetAllNetworkInterfaces().Any(n => string.Equals(n.Name, TailscaleAdapter, StringComparison.OrdinalIgnoreCase));
        /// <summary>The Tailscale adapter's IPv4 MTU; null when there's no such adapter.</summary>
        public Func<int?> TailscaleMtu { get; init; } = MeshLinkWarning.TailscaleMtu;
        /// <summary>Inbound allow rules with explicit TCP ports; null when the firewall can't be read.</summary>
        public Func<IReadOnlyList<FirewallRule>?> FirewallRules { get; init; } = ReadFirewallRules;
        /// <summary>This machine's listening sockets and mesh firewall rules, for the <c>exposure</c> check (M.ORCH-T5195).</summary>
        public Func<MeshExposure.Snapshot> Exposure { get; init; } = MeshExposure.Read;
        /// <summary>The database clock minus this machine's.</summary>
        public Func<MeshConfig, TimeSpan> ClockSkew { get; init; } = c =>
        {
            var members = new MeshMembers(c, MeshOrgTables.ConnectTimeoutSeconds);
            var sent = DateTime.UtcNow;
            var db = members.DbNow();
            return MeshClock.Skew(db, sent, DateTime.UtcNow);
        };
        /// <summary>The UI sync latency samples this machine kept (<see cref="MeshUiLatency.Load"/>); none by default, so the check
        /// only shows where a caller hands them over.</summary>
        public Func<IReadOnlyList<MeshUiLatency.Sample>> UiLatency { get; init; } = () => [];
        /// <summary>This machine's MindAttic transport links, from its gateway (<see cref="MeshPaths.Fetch"/>); null when it doesn't
        /// answer.</summary>
        public Func<OrchestratorSettings, IReadOnlyList<MeshPaths.Link>?> Links { get; init; } = s => MeshPaths.Fetch(s.Gateway.Port, TimeSpan.FromSeconds(5));
        /// <summary>How this machine's last registration with its rendezvous went, from its gateway; null when it doesn't answer or uses
        /// none.</summary>
        public Func<OrchestratorSettings, Transport.RendezvousStatus?> Rendezvous { get; init; } = s => Transport.RendezvousStatus.Fetch(s.Gateway.Port, TimeSpan.FromSeconds(5));
        /// <summary>This machine's Flow mesh edges, from its gateway's <see cref="MindAttic.SideBar.Flow.MeshFlow.Route"/>; null when it doesn't answer.</summary>
        public Func<OrchestratorSettings, IReadOnlyList<MindAttic.SideBar.Flow.MeshFlow.Link>?> Flow { get; init; } = s => FetchFlow(s.Gateway.Port, TimeSpan.FromSeconds(5));
    }

    /// <summary>Runs every check. A probe that throws is that check's failure; nothing stops the rest. The <c>no-tailscale</c> check
    /// runs when <paramref name="noTailscale"/> or the node forbids Tailscale (M.ORCH-T4445).</summary>
    public static IReadOnlyList<Check> Run(Probes p, OrchestratorSettings settings, bool noTailscale = false)
    {
        var checks = RunChecks(p, settings);
        if (noTailscale || settings.Gateway.MeshForbidTailscale) checks.Add(Guard("no-tailscale", () => NoTailscaleOf(p, settings)));
        return checks;
    }

    private static List<Check> RunChecks(Probes p, OrchestratorSettings settings)
    {
        var transport = settings.Gateway.MeshTransport;
        var tailnet = MeshPaths.UsesTailscale(transport);
        var checks = new List<Check>();
        if (tailnet) checks.Add(Guard("tailscale", () => Tailscale(p.TailscaleState(), p.SelfIpv4())));
        var config = p.Config();
        if (config is null)
        {
            checks.Add(new("mesh", Verdict.Fail, $"This machine isn't in a mesh: no {MeshConfig.FilePath}.", "Run setup-node.ps1 (docs/MESH_OPERATIONS.md)."));
            return checks;
        }

        var hub = MeshHubOptions.From(settings);
        var spoke = hub.IsSpoke(config.Machine);
        IReadOnlyList<MeshMembers.Member> others = [];
        try
        {
            others = MembersOf(p, config, settings).Where(m => !string.Equals(m.Machine, config.Machine, StringComparison.OrdinalIgnoreCase)).ToList();
            if (others.Count == 0) checks.Add(new("members", Verdict.Warn, "No other machine is in mesh_members.", "Run orchestrator node invite <its name> here, double-click Add-This-PC-As-Mesh-Node.cmd that it sends on that PC, then orchestrator node install <its name>."));
        }
        catch (Exception ex) when (ex is SqlException or MeshSchemaException or MeshStoreException or InvalidOperationException)
        {
            checks.Add(new("members", Verdict.Fail, "Couldn't read mesh_members: " + OneLine(ex), $"See the {(spoke ? "hub" : "db mesh")} check."));
        }

        var pongs = new Dictionary<string, Pong?>(StringComparer.OrdinalIgnoreCase);
        Pong? PongOf(MeshMembers.Member m)
        {
            if (!pongs.TryGetValue(m.Machine, out var pong)) pongs[m.Machine] = pong = ParsePing(p.Ping(PingTarget(m)));
            return pong;
        }
        if (tailnet) foreach (var m in others) checks.Add(Guard($"ping {m.Machine}", () => Ping(m.Machine, PongOf(m))));
        IReadOnlyList<MeshPaths.Link>? links = null;
        if ((others.Count > 0 || spoke) && MeshPaths.UsesTransport(transport))
        {
            try { links = p.Links(settings); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { checks.Add(new("links", Verdict.Fail, "Couldn't read the gateway's links: " + OneLine(ex), "Check the gateway runs here (orchestrator gateway).")); }
        }
        if (MeshPaths.UsesTransport(transport) && !string.IsNullOrWhiteSpace(settings.MeshRendezvous))
            checks.Add(Guard("rendezvous", () => Rendezvous(settings.MeshRendezvous, p.Rendezvous(settings), links)));
        foreach (var m in others) checks.Add(Guard($"path {m.Machine}", () => PathCheck(MeshPaths.For(transport, m.Machine, links, () => PongOf(m)), transport)));
        foreach (var m in others) checks.Add(Guard($"health {m.Machine}", () => GatewayHealth(m, HealthOver(transport, m, p.LinkHealth, p.Health))));

        var slow = settings.MeshDoctorSlowConnectMilliseconds;
        var hubDown = false;
        if (spoke)
        {
            try
            {
                var asked = Hub(hub, RouteToHub(settings, hub.HubMachine, links), () => MeshDatabases.AskHub(() => p.HubStore(config, settings).SchemaVersionAsync()), slow);
                hubDown = asked.Any(c => c.Name == "hub" && c.Verdict == Verdict.Fail);
                checks.AddRange(asked);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                hubDown = true;
                checks.Add(new("hub", Verdict.Fail, "The check itself failed: " + OneLine(ex), "Run it again; report the message if it repeats."));
            }
        }
        else
        {
            checks.Add(Database("db mesh", config.ConnectionString, p.Open, slow));
            var tickets = p.TicketsConnection();
            checks.Add(tickets is null
                ? new("db tickets", Verdict.Warn, $"No Tickets connection at {MeshTls.TicketsFile}.", "Run setup-node.ps1 so Tickets uses the shared server.")
                : Database("db tickets", tickets, p.Open, slow));
            checks.Add(Guard("same instance", () => SameInstance(config.ConnectionString, tickets)));
        }

        if (tailnet) foreach (var m in others) checks.Add(Guard($"dns {m.Machine}", () => Dns(m.Machine, p.TailscaleIp(m.Machine), p.Resolve(m.Machine))));

        if (tailnet) checks.Add(Guard("firewall", () => !p.IsWindows
            ? new("firewall", Verdict.Ok, "Not Windows; skipped.")
            : Firewall(p.SqlListens1433(), p.TailscaleAdapterExists(), p.FirewallRules())));

        checks.Add(Guard("exposure", () => MeshExposure.Judge(p.Exposure(), settings)));

        if (tailnet && MeshPaths.UsesTransport(transport)) checks.Add(Guard("mtu", () => Mtu(p.TailscaleMtu())));

        // With the hub down there is no clock to compare with, and the hub check has said so.
        if (!hubDown) checks.Add(Guard("clock", () => Clock(spoke ? HubClockSkew(p.HubStore(config, settings)) : p.ClockSkew(config), settings.MeshClockOffsetAlertSeconds)));
        if (p.IsLinux) checks.Add(Guard("linger", () => Linger(p.Linger())));
        try
        {
            checks.AddRange(MeshUiLatency.Summarize(p.UiLatency()).Select(UiLatency));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            checks.Add(new("ui-latency", Verdict.Fail, "The check itself failed: " + OneLine(ex), "Run it again; report the message if it repeats."));
        }
        return checks;
    }

    /// <summary>The member rows, from the hub on a spoke.</summary>
    private static IReadOnlyList<MeshMembers.Member> MembersOf(Probes p, MeshConfig config, OrchestratorSettings settings) =>
        MeshHubOptions.From(settings).IsSpoke(config.Machine) ? MeshDatabases.AskHub(() => p.HubStore(config, settings).MembersAsync()) : p.Members(config);

    private static TimeSpan HubClockSkew(IMeshStore hub)
    {
        var sent = DateTime.UtcNow;
        var now = MeshDatabases.AskHub(() => hub.NowAsync());
        return MeshClock.Skew(now, sent, DateTime.UtcNow);
    }

    /// <summary>0 when every check is ok, 1 when any warns, 2 when any fails.</summary>
    /// <summary>A headless Linux node runs the Daemon and Gateway as systemd user units, which stop at logout unless lingering is on
    /// (M.ORCH-T3972).</summary>
    internal static Check Linger(bool? on) => on switch
    {
        true => new("linger", Verdict.Ok, "Lingering is on: the Daemon and Gateway units run with nobody logged in."),
        false => new("linger", Verdict.Warn, "Lingering is off: the Daemon and Gateway stop when this user logs out.", "Run: sudo loginctl enable-linger $USER"),
        null => new("linger", Verdict.Warn, "Couldn't ask loginctl whether lingering is on.", "Check systemd-logind runs, then: loginctl show-user $USER -p Linger"),
    };

    public static int ExitCode(IEnumerable<Check> checks) => checks.Select(c => (int)c.Verdict).DefaultIfEmpty(0).Max();

    /// <summary>The <c>no-tailscale</c> check from this machine's probes: its gateway's links and Flow edges, its peer remotes and
    /// every mesh_members gateway URL, the mesh database address and its gateway bind addresses.</summary>
    private static Check NoTailscaleOf(Probes p, OrchestratorSettings settings)
    {
        var config = p.Config();
        IReadOnlyList<MeshMembers.Member>? members = null;
        if (config is not null)
            try { members = MembersOf(p, config, settings); }
            catch (Exception ex) when (ex is SqlException or MeshSchemaException or MeshStoreException or InvalidOperationException) { }
        // A spoke opens no SQL, so a leftover connection's address is not in use.
        var connection = config is not null && MeshHubOptions.From(settings).IsSpoke(config.Machine) ? null : config?.ConnectionString;
        return NoTailscale(p.Links(settings), p.Flow(settings), settings.Gateway.Remotes.Select(r => (r.Name, r.Url)),
            members?.Select(m => (m.Machine, m.GatewayUrl)), connection, GatewaySettings.BindList(settings.Gateway.Bind));
    }

    /// <summary>Fails naming each use of a Tailscale address (<see cref="MeshOverlayChoice.IsTailscale(string?)"/>): a mesh link whose
    /// remote address is one, a <see cref="MeshPaths.Tailscale"/> Flow edge that carried bytes, a peer remote or mesh_members gateway
    /// URL on a Tailscale host, the mesh database address, a gateway bind address. Ok when there is none; a warning when the gateway's
    /// links or Flow (null) or mesh_members (null) couldn't be read, since then the absence isn't proven.</summary>
    public static Check NoTailscale(IReadOnlyList<MeshPaths.Link>? links, IReadOnlyList<MindAttic.SideBar.Flow.MeshFlow.Link>? flow,
        IEnumerable<(string Name, string Url)> remotes, IEnumerable<(string Machine, string? GatewayUrl)>? members, string? meshConnection,
        IEnumerable<string> binds)
    {
        var found = new List<string>();
        found.AddRange((links ?? []).Where(l => MeshOverlayChoice.IsTailscale(l.Remote)).Select(l => $"the link to {l.Machine} is from {l.Remote}"));
        found.AddRange((flow ?? []).Where(l => l.Path == MeshPaths.Tailscale && l.Flow.BytesSent + l.Flow.BytesReceived > 0)
            .Select(l => $"the {MeshPaths.Tailscale} edge to {(l.NodeId.Length > 8 ? l.NodeId[..8] : l.NodeId)} carried {l.Flow.BytesSent + l.Flow.BytesReceived} bytes"));
        found.AddRange(remotes.Where(r => MeshOverlayChoice.IsTailscale(r.Url)).Select(r => $"peer remote {r.Name} is at {r.Url}"));
        found.AddRange((members ?? []).Where(m => MeshOverlayChoice.IsTailscale(m.GatewayUrl)).Select(m => $"mesh_members gives {m.Machine}'s gateway as {m.GatewayUrl}"));
        var database = DataSourceHost(meshConnection);
        if (MeshOverlayChoice.IsTailscale(database)) found.Add($"the mesh database is at {database} ({MeshConfig.FilePath})");
        found.AddRange(binds.Where(b => MeshOverlayChoice.IsTailscale(b)).Select(b => $"the gateway binds {b}"));
        var unread = new List<string>();
        if (links is null) unread.Add("links");
        if (flow is null) unread.Add("Flow");
        if (members is null) unread.Add("mesh_members");
        var figures = new { found, unread };
        if (found.Count > 0)
            return new("no-tailscale", Verdict.Fail, "Tailscale is used: " + string.Join("; ", found) + ".",
                "Move each to a non-Tailscale address (the mesh transport, a LAN address or the rendezvous).", figures);
        return unread.Count > 0
            ? new("no-tailscale", Verdict.Warn, $"No Tailscale address found, but the {string.Join(", ", unread)} couldn't be read.",
                "Check the gateway runs here (orchestrator gateway) and the mesh database answers.", figures)
            : new("no-tailscale", Verdict.Ok, "No link, Flow edge, remote, gateway URL, database address or bind uses Tailscale.", Figures: figures);
    }

    /// <summary>The host of a SQL connection string's Data Source (<c>tcp:host\instance,port</c> gives host); null when none.</summary>
    public static string? DataSourceHost(string? connection)
    {
        if (string.IsNullOrWhiteSpace(connection)) return null;
        string source;
        try { source = new SqlConnectionStringBuilder(connection).DataSource; }
        catch (ArgumentException) { return null; }
        source = source.Trim();
        var colon = source.IndexOf(':');
        if (colon >= 0 && colon < 4 && source[..colon].ToLowerInvariant() is "tcp" or "np" or "lpc") source = source[(colon + 1)..];
        var end = source.IndexOfAny([',', '\\']);
        var host = (end >= 0 ? source[..end] : source).Trim();
        return host.Length == 0 ? null : host;
    }

    /// <summary>This machine's Flow mesh edges from its gateway on <paramref name="port"/>; null when it doesn't answer.</summary>
    public static IReadOnlyList<MindAttic.SideBar.Flow.MeshFlow.Link>? FetchFlow(int port, TimeSpan timeout)
    {
        try
        {
            using var http = new HttpClient { Timeout = timeout };
            using var response = http.GetAsync($"http://127.0.0.1:{port}{MindAttic.SideBar.Flow.MeshFlow.Route}").GetAwaiter().GetResult();
            return response.IsSuccessStatusCode
                ? System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<List<MindAttic.SideBar.Flow.MeshFlow.Link>>(response.Content).GetAwaiter().GetResult()
                : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }

    public static Check Tailscale(string? state, string? ipv4) =>
        state is null ? new("tailscale", Verdict.Fail, "The tailscale CLI isn't installed or tailscaled doesn't answer.", "Install Tailscale and start its service (tailscale up).")
        : !string.Equals(state, "Running", StringComparison.OrdinalIgnoreCase) ? new("tailscale", Verdict.Fail, $"Tailscale is {state}, not Running.", "Run tailscale up and sign in.")
        : ipv4 is null ? new("tailscale", Verdict.Fail, "Tailscale runs but this machine has no tailnet IPv4.", "Check tailscale status; the node may need re-authorizing.")
        : new("tailscale", Verdict.Ok, $"Running; this machine is {ipv4} on the tailnet.");

    /// <summary>Where to ping a member: its gateway's host (its tailnet address) when it has one, else its name.</summary>
    public static string PingTarget(MeshMembers.Member m) =>
        Uri.TryCreate(m.GatewayUrl, UriKind.Absolute, out var u) && u.Host.Length > 0 ? u.Host : m.Machine;

    private static readonly Regex PongLine = new(@"pong from \S+ \(([^)]+)\) via (\S+) in ([\d.]+)\s*ms", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The pong in <c>tailscale ping</c>'s output, or null when there was none.</summary>
    public static Pong? ParsePing(string? output)
    {
        if (output is null || PongLine.Match(output) is not { Success: true } match) return null;
        return new(match.Groups[1].Value, match.Groups[2].Value,
            double.Parse(match.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture));
    }

    public static Check Ping(string machine, Pong? pong) =>
        pong is null ? new($"ping {machine}", Verdict.Fail, "No pong over the tailnet.", "Check the machine is on and logged in to Tailscale (tailscale status).")
        : pong.Relayed ? new($"ping {machine}", Verdict.Warn, $"Relayed through {pong.Via} in {pong.Ms:0} ms: works but slower.",
            "A firewall or VPN blocks the direct UDP path; allow Tailscale through it, or split-tunnel Tailscale in the VPN.")
        : new($"ping {machine}", Verdict.Ok, $"Direct via {pong.Via} in {pong.Ms:0} ms.");

    /// <summary>The path a peer was reached over and its latency under <paramref name="transport"/> (M.ORCH-T3707): ok over a
    /// lan, direct, punched or Tailscale path, warn over a relay, fail when no selected transport reaches it. The path and latency
    /// ride along as figures.</summary>
    public static Check PathCheck(MeshPaths.PeerPath path, string? transport)
    {
        var name = $"path {path.Machine}";
        var figures = new { path = path.Path, latencyMs = path.LatencyMs, transport = Term.MeshTransportChoice.Normalize(transport) ?? Term.MeshTransportChoice.Default };
        return path.Path is null
            ? new(name, Verdict.Fail, $"No {figures.transport} path reaches it.", "Check its gateway runs and has a link here (orchestrator gateway), or that it's on Tailscale.", figures)
            : path.Path is Transport.PeerPaths.Relay
                ? new(name, Verdict.Warn, $"Over {path.Label}: works but slower.", "A firewall or NAT blocks a direct path; see the hole-punching notes in docs/electron/mesh-transport.md.", figures)
                : new(name, Verdict.Ok, $"Over {path.Label}.", null, figures);
    }

    /// <summary>Whether this node is registered with the rendezvous <paramref name="setting"/> names (M.ORCH-T5182): fail when it isn't,
    /// warn when only the relay works (its echo gave no public address to punch to, or every open link in <paramref name="links"/> is
    /// relayed), else ok. The registration's figures ride along.</summary>
    public static Check Rendezvous(string setting, Transport.RendezvousStatus? status, IReadOnlyList<MeshPaths.Link>? links)
    {
        const string name = "rendezvous";
        if (status is null)
            return new(name, Verdict.Fail, $"This machine's gateway reports no registration with {setting}.",
                "Restart the gateway (orchestrator gateway) so it takes MeshRendezvous, and check this machine is enrolled in the mesh.");
        var host = status.Host ?? setting;
        if (!status.Registered)
            return new(name, Verdict.Fail, $"Not registered with {host}: {status.Problem ?? "it didn't answer"}.",
                "Check MeshRendezvous names the running host, its TCP port is open, and its certificate has the rendezvous role in the roster (orchestrator mesh rendezvous issue).", status);
        var roster = status.RosterVersion is not { } there ? "it holds no roster"
            : status.HeldRosterVersion is { } here && here != there ? $"roster v{there} there, v{here} here" : $"roster v{there}";
        var answered = $"Registered with {host} in {status.RoundTripMs ?? 0:0} ms, {roster}";
        if (status.Reflexive is null)
            return new(name, Verdict.Warn, $"{answered}, but its echo gave no public address: only the relay works.",
                "Open the rendezvous's UDP port on its host, and outbound UDP here.", status);
        var open = links?.Where(l => l.Open).ToList() ?? [];
        return open.Count > 0 && open.All(l => l.Path == Transport.PeerPaths.Relay)
            ? new(name, Verdict.Warn, $"{answered}, seen as {status.Reflexive}, but every open link is relayed: only the relay works.",
                "A firewall or NAT blocks a direct path; see the hole-punching notes in docs/electron/mesh-transport.md.", status)
            : new(name, Verdict.Ok, $"{answered}, seen as {status.Reflexive}.", null, status);
    }

    public static Check GatewayHealth(MeshMembers.Member m, Health? health)
    {
        var name = $"health {m.Machine}";
        if (health is null) return new(name, Verdict.Warn, "No gateway recorded in mesh_members.", $"Run orchestrator mesh serve on {m.Machine}.");
        if (health.PinRefused)
            return new(name, Verdict.Fail, "The gateway's certificate isn't the one pinned in mesh_members: " + health.Detail,
                $"Run orchestrator mesh serve on {m.Machine} to record its current pin; if it didn't change on purpose, something else answers there.");
        if (!health.Ok) return new(name, Verdict.Fail, "The gateway didn't answer: " + health.Detail, $"Start the dashboard (or orchestrator daemon) on {m.Machine}.");
        if (health.Via == ViaLink) return new(name, Verdict.Ok, health.Detail);
        return string.IsNullOrEmpty(m.GatewayPin)
            ? new(name, Verdict.Warn, health.Detail + "; no pin recorded, so only Windows' certificate checks applied.", $"Run orchestrator mesh serve on {m.Machine}.")
            : new(name, Verdict.Ok, health.Detail + " (pinned)");
    }

    public static Check Database(string name, string connection, Func<string, TimeSpan> open, int slowMilliseconds)
    {
        TimeSpan took;
        try { took = open(connection); }
        catch (SqlException ex) { return new(name, Verdict.Fail, OneLine(MeshTls.Explain(ex, connection)), "Check the server is up and reachable over Tailscale (see the ping checks)."); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException)
        {
            return new(name, Verdict.Fail, "Couldn't open it: " + OneLine(ex), "Check the connection string in its database.json.");
        }
        var ms = took.TotalMilliseconds;
        return ms > slowMilliseconds
            ? new(name, Verdict.Warn, $"Opened in {ms:0} ms (over {slowMilliseconds} ms): slow.", "A relayed path or busy server; see the ping checks. MeshConnectTimeoutSeconds bounds how long it may take.")
            : new(name, Verdict.Ok, $"Opened in {ms:0} ms.");
    }

    /// <summary>Whether the mesh and Tickets databases are on one SQL instance, judged by Tickets' own <see cref="MeshFence"/>
    /// matching (M.TIX-T804), so the doctor agrees with the fenced close.</summary>
    public static Check SameInstance(string meshConnection, string? ticketsConnection)
    {
        if (ticketsConnection is null) return new("same instance", Verdict.Warn, "No Tickets connection to compare.", "Run setup-node.ps1.");
        var mesh = new SqlConnectionStringBuilder(meshConnection).DataSource;
        var tickets = new SqlConnectionStringBuilder(ticketsConnection).DataSource;
        return new MeshFence(mesh, "", "").SameInstance(ticketsConnection)
            ? new("same instance", Verdict.Ok, $"Mesh ({mesh}) and Tickets ({tickets}) use one instance.")
            : new("same instance", Verdict.Fail, $"Mesh uses {mesh} but Tickets uses {tickets}: fenced close is off.",
                "Point both database.json files at the same server name (setup-node.ps1 writes them).");
    }

    public static Check Dns(string name, string? tailscaleIp, IReadOnlyList<string> resolved)
    {
        var check = $"dns {name}";
        if (tailscaleIp is null) return new(check, Verdict.Ok, "Tailscale has no node by that name; skipped.");
        if (resolved.Count == 0)
            return new(check, Verdict.Warn, $"The OS resolver can't find {name}; Tailscale says {tailscaleIp}. A VPN's DNS may be overriding MagicDNS.",
                "Use the 100.x address in connection strings, or let MagicDNS (100.100.100.100) through the VPN.");
        if (!resolved.Contains(tailscaleIp))
            return new(check, Verdict.Warn, $"The OS resolver says {string.Join(", ", resolved)}, Tailscale says {tailscaleIp}: a VPN's DNS is overriding MagicDNS.",
                "Use the 100.x address in connection strings, or let MagicDNS (100.100.100.100) through the VPN.");
        return new(check, Verdict.Ok, $"Resolves to {tailscaleIp}, as Tailscale says.");
    }

    public static Check Firewall(bool sqlListens, bool adapterExists, IReadOnlyList<FirewallRule>? rules)
    {
        if (rules is null) return new("firewall", Verdict.Warn, "Couldn't read Windows Firewall's rules.", "Run Get-NetFirewallRule by hand to check.");
        var broad = rules.Where(r => r.Enabled && Covers1433(r.LocalPorts) && !string.Equals(r.Name, SqlRuleName, StringComparison.OrdinalIgnoreCase)
                                     && Interfaces(r.Interfaces).Any(i => i.Equals("Any", StringComparison.OrdinalIgnoreCase))).ToList();
        if (broad.Count > 0)
            return new("firewall", Verdict.Fail, $"Inbound rule {string.Join(", ", broad.Select(r => $"'{r.DisplayName}'"))} lets every network reach TCP 1433.",
                $"Disable it (Disable-NetFirewallRule -Name '{broad[0].Name}'); {SqlRuleName} admits the tailnet only.");
        if (!sqlListens) return new("firewall", Verdict.Ok, "No local SQL Server on 1433, and no broad inbound 1433 rule.");
        var rule = rules.FirstOrDefault(r => string.Equals(r.Name, SqlRuleName, StringComparison.OrdinalIgnoreCase));
        const string fix = "Run MindAttic.Agency\\shared\\mesh\\enable-sql-tailnet.ps1 as administrator.";
        if (rule is null) return new("firewall", Verdict.Warn, $"SQL Server listens on 1433 but there's no {SqlRuleName} rule: peers can't reach it (fine unless it hosts a shared database).", fix);
        if (!Interfaces(rule.Interfaces).Any(i => i.Equals(TailscaleAdapter, StringComparison.OrdinalIgnoreCase)))
            return new("firewall", Verdict.Fail, $"{SqlRuleName} is scoped to '{rule.Interfaces}', not the {TailscaleAdapter} adapter.", fix);
        if (!adapterExists) return new("firewall", Verdict.Fail, $"{SqlRuleName} names the {TailscaleAdapter} adapter, but no adapter has that name, so it admits nothing.", "Rename Tailscale's adapter back to Tailscale, or rerun enable-sql-tailnet.ps1 -InterfaceAlias <its name>.");
        if (!rule.Enabled) return new("firewall", Verdict.Warn, $"{SqlRuleName} is disabled: peers can't reach this machine's SQL Server.", $"Enable-NetFirewallRule -Name {SqlRuleName}");
        return new("firewall", Verdict.Ok, $"{SqlRuleName} admits 1433 on the {TailscaleAdapter} adapter only, and no broad 1433 rule.");
    }

    /// <summary>Whether a rule's local ports ("1433", "1000-2000", "80,1433") include 1433.</summary>
    public static bool Covers1433(string localPorts) => localPorts.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Any(p =>
    {
        var dash = p.IndexOf('-');
        if (dash < 0) return p == "1433";
        return int.TryParse(p[..dash], out var lo) && int.TryParse(p[(dash + 1)..], out var hi) && lo <= 1433 && 1433 <= hi;
    });

    private static IEnumerable<string> Interfaces(string interfaces) =>
        interfaces.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).DefaultIfEmpty("Any");

    public static Check Clock(TimeSpan skew, int limitSeconds)
    {
        var off = skew.Negate().TotalSeconds;
        return skew.Duration() > TimeSpan.FromSeconds(Math.Max(1, limitSeconds))
            ? new("clock", Verdict.Warn, $"This machine's clock is {off:+0.0;-0.0;0.0}s off the shared database's (limit {limitSeconds}s).",
                "Resync this PC's time (w32tm /resync); mesh timing uses the database clock, but logs and alerts read local time.")
            : new("clock", Verdict.Ok, $"Within {limitSeconds}s of the shared database ({off:+0.0;-0.0;0.0}s).");
    }

    /// <summary>One peer's UI sync latency against <see cref="UiLatencyP50Ms"/>, <see cref="UiLatencyP95Ms"/> and
    /// <see cref="UiLatencyPollMs"/>, its figures attached.</summary>
    public static Check UiLatency(MeshUiLatency.PeerFigures f)
    {
        var name = $"ui-latency {f.Peer}";
        var detail = $"p50 {f.P50Ms:0} ms, p95 {f.P95Ms:0} ms (max {f.MaxMs:0} ms) over {f.Rows} row{(f.Rows == 1 ? "" : "s")}: push {f.Push}, hint {f.Hint}, poll {f.Poll}.";
        var figures = new { peer = f.Peer, rows = f.Rows, p50Ms = Math.Round(f.P50Ms), p95Ms = Math.Round(f.P95Ms), maxMs = Math.Round(f.MaxMs), push = f.Push, hint = f.Hint, poll = f.Poll };
        if (f.P95Ms > UiLatencyPollMs)
            return new(name, Verdict.Fail, detail + $" Over the {UiLatencyPollMs / 1000:0} s poll: the timed catch-up isn't keeping up.",
                $"Check {f.Peer} and this machine reach the shared database (db mesh, ping {f.Peer}) and the daemon runs on both.", figures);
        if (f.P50Ms > UiLatencyP50Ms || f.P95Ms > UiLatencyP95Ms)
            return new(name, Verdict.Warn, detail + $" Over target (p50 {UiLatencyP50Ms:0} ms, p95 {UiLatencyP95Ms:0} ms): hints from {f.Peer} may be lost.",
                $"Check {f.Peer}'s gateway answers (health {f.Peer}) so its mesh-ui pokes arrive; a relayed path (ping {f.Peer}) is slower.", figures);
        return new(name, Verdict.Ok, detail, null, figures);
    }

    private static Check Guard(string name, Func<Check> check)
    {
        try { return check(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new(name, Verdict.Fail, "The check itself failed: " + OneLine(ex), "Run it again; report the message if it repeats.");
        }
    }

    private static string OneLine(Exception ex) => OneLine(ex.Message);

    private static string OneLine(string text) => string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>The real <see cref="Probes.Health"/>: <c>GET /health</c> on the member's gateway, its certificate checked against the
    /// pin on its own row (Windows' checks when it wrote none), within <paramref name="timeout"/>.</summary>
    public static Func<MeshMembers.Member, Health> HttpHealth(TimeSpan timeout) => member =>
    {
        var pin = GatewayRemotes.NormalizePin(member.GatewayPin);
        var refused = false;
        using var handler = new SocketsHttpHandler
        {
            ConnectTimeout = timeout,
            SslOptions = new System.Net.Security.SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, cert, _, errors) =>
                {
                    var trusted = GatewayClient.PinMatches(cert, pin, errors);
                    if (!trusted) refused = true;
                    return trusted;
                },
            },
        };
        using var http = new HttpClient(handler) { Timeout = timeout };
        var watch = Stopwatch.StartNew();
        try
        {
            using var response = http.GetAsync(GatewayRemotes.NormalizeUrl(member.GatewayUrl) + "/health").GetAwaiter().GetResult();
            var text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            var ms = watch.Elapsed.TotalMilliseconds;
            if (!response.IsSuccessStatusCode) return new(false, false, $"{(int)response.StatusCode} {response.ReasonPhrase}");
            return Answered(text, ms, MeshPaths.Tailscale);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UriFormatException or InvalidOperationException)
        {
            return new(false, refused, OneLine(ex));
        }
    };

    /// <summary>A gateway's <c>/health</c> body as a <see cref="Health"/>: how long it took, over the link when
    /// <paramref name="via"/> says so, and the version, protocol and dashboard flag it names.</summary>
    public static Health Answered(string body, double ms, string via)
    {
        string? version = null, protocol = null;
        bool? dashboard = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("version", out var v)) version = v.ToString();
            if (doc.RootElement.TryGetProperty("protocol", out var pr)) protocol = pr.ToString();
            if (doc.RootElement.TryGetProperty("dashboard", out var d) && d.ValueKind is JsonValueKind.True or JsonValueKind.False) dashboard = d.GetBoolean();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        return new(true, false, $"Answered in {ms:0} ms" + (via == ViaLink ? " over its mesh link" : "")
            + (version is null ? "" : $", version {version}") + (protocol is null ? "" : $", protocol {protocol}"), dashboard, via);
    }

    /// <summary>The real <see cref="Probes.LinkHealth"/>: the member's <c>/health</c> over its MindAttic link, asked of this machine's
    /// own gateway (<see cref="GatewayClient.PeerHealthAsync"/>), within <paramref name="timeout"/>.</summary>
    public static Func<MeshMembers.Member, Health> LinkHealth(TimeSpan timeout) => member =>
    {
        if (GatewayClient.LocalRemote() is not { } local) return new(false, false, "this machine's gateway isn't running, so no mesh link carries it", Via: ViaLink);
        using var client = new GatewayClient(local);
        var watch = Stopwatch.StartNew();
        var (json, error) = client.PeerHealthAsync(member.Machine, timeout, CancellationToken.None).GetAwaiter().GetResult();
        return json is null ? new(false, false, error ?? "no answer over its mesh link", Via: ViaLink) : Answered(json, watch.Elapsed.TotalMilliseconds, ViaLink);
    };

    /// <summary>A member's gateway health as <paramref name="transport"/> (the <c>mesh.transport</c> setting) chooses, in
    /// <see cref="PeerStreams"/>' order (M.ORCH-T4084): over its link when the setting includes the MindAttic transport, then, when
    /// it includes Tailscale too and the link didn't answer, its recorded URL. The answer's <see cref="Health.Via"/> names which
    /// carried it. Null when Tailscale alone is left and the member recorded no gateway.</summary>
    public static Health? HealthOver(string? transport, MeshMembers.Member member, Func<MeshMembers.Member, Health> link, Func<MeshMembers.Member, Health> tailscale)
    {
        Health? failed = null;
        foreach (var kind in Term.MeshTransportChoice.Kinds(transport))
        {
            if (kind == Term.MeshOverlayKind.MindAtticTransport)
            {
                var over = link(member);
                if (over.Ok) return over;
                failed = over;
            }
            else if (kind == Term.MeshOverlayKind.Tailscale && member.GatewayUrl is { Length: > 0 })
            {
                var over = tailscale(member);
                if (over.Ok || failed is null) return over;
                failed = over with { Detail = $"{over.Detail}; over its mesh link: {failed.Detail}" };
            }
        }
        return failed;
    }

    private static TimeSpan OpenTimed(string connection)
    {
        var b = new SqlConnectionStringBuilder(connection) { Pooling = false };
        if (MeshOrgTables.ConnectTimeoutSeconds > 0) b.ConnectTimeout = MeshOrgTables.ConnectTimeoutSeconds;
        var watch = Stopwatch.StartNew();
        using var c = new SqlConnection(b.ConnectionString);
        c.Open();
        return watch.Elapsed;
    }

    private static string? BackendState()
    {
        if (TermTailscale.Run("status", "--json") is not { } json) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("BackendState", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    private static string? ReadTicketsConnection()
    {
        try
        {
            if (!File.Exists(MeshTls.TicketsFile)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(MeshTls.TicketsFile));
            // The password may live only in the sealed sql-login.json (M.ORCH-T2711), so fill it as MeshConfig.Load does.
            return doc.RootElement.TryGetProperty("SqlServer", out var s) && s.ValueKind == JsonValueKind.String ? MeshSqlLogin.Fill(s.GetString()) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static IReadOnlyList<string> ResolveIpv4(string name)
    {
        try { return System.Net.Dns.GetHostAddresses(name).Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToList(); }
        catch (Exception ex) when (ex is SocketException or ArgumentException) { return []; }
    }

    private static bool Listens1433() =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == 1433);

    private const string FirewallScript = """
        $ErrorActionPreference = 'Stop'
        $rules = @{}
        foreach ($r in Get-NetFirewallRule -PolicyStore ActiveStore -Direction Inbound -Action Allow) { $rules[$r.InstanceID] = $r }
        $ports = @{}
        foreach ($f in @($rules.Values | Get-NetFirewallPortFilter)) {
            $p = @($f.LocalPort) -join ','
            if (($f.Protocol -eq 'TCP' -or $f.Protocol -eq '6') -and $p -ne 'Any' -and $p -ne '') { $ports[$f.InstanceID] = $p }
        }
        $explicit = @($ports.Keys | ForEach-Object { $rules[$_] })
        if ($explicit.Count -eq 0) { '[]'; return }
        $out = @(foreach ($i in @($explicit | Get-NetFirewallInterfaceFilter)) {
            $r = $rules[$i.InstanceID]
            [pscustomobject]@{ Name = $r.Name; DisplayName = [string]$r.DisplayName; Enabled = ([string]$r.Enabled -eq 'True');
                LocalPorts = $ports[$i.InstanceID]; Interfaces = (@($i.InterfaceAlias) -join ',') }
        })
        ConvertTo-Json -InputObject $out -Compress
        """;

    private static IReadOnlyList<FirewallRule>? ReadFirewallRules()
    {
        if (!OperatingSystem.IsWindows()) return [];
        try
        {
            var psi = new ProcessStartInfo("powershell.exe")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            };
            foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command", FirewallScript }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(TimeSpan.FromSeconds(60))) { try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } return null; }
            if (p.ExitCode != 0 || !output.Wait(TimeSpan.FromSeconds(2))) return null;
            var json = output.Result.Trim();
            if (json.Length == 0) return [];
            return JsonSerializer.Deserialize<List<FirewallRule>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or JsonException) { return null; }
    }
}
