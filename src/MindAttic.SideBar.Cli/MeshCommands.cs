using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator mesh serve</c> (docs/MESH_ARCHITECTURE.md b, M.ORCH-T2588): serves this machine's gateway to the mesh. Adds its
/// MagicDNS name and Tailscale address to the dev certificate, turns the gateway on bound to the Tailscale address (the gateway adds
/// loopback itself), waits for the daemon to start it, then writes its <c>https://100.x:port</c> URL and certificate pin on this
/// machine's own <c>mesh_members</c> row, where peers read the pin they trust it by. Under <c>mesh.transport mindattic</c>
/// (M.ORCH-T4559) peers reach it only over its mesh link: the gateway is turned on bound to loopback and no URL is written.
/// </summary>
internal sealed class MeshServeCommand : Command
{
    /// <summary>The address a gateway reached only over the mesh link binds on.</summary>
    internal const string Loopback = "127.0.0.1";

    /// <summary>Whether <paramref name="transport"/> reaches peers only over the MindAttic transport's link, never an overlay URL.</summary>
    internal static bool LinkOnly(string? transport) => MindAttic.SideBar.Mesh.Transport.PeerRpc.HttpRoute(transport) is (true, false);

    public override int Execute(CommandContext context)
    {
        if (MeshConfig.Load() is not { } config) { AnsiConsole.MarkupLine($"[red]This machine isn't in a mesh: no {Markup.Escape(MeshConfig.FilePath)} (setup-node.ps1 makes it).[/]"); return 1; }
        var store = Ctx.Store();
        var s = store.LoadSettingsToChange();
        if (LinkOnly(s.Gateway.MeshTransport)) return ServeOverLink(store, s, config);
        // M.ORCH-T3388: the gateway binds on the address of each overlay this node's MeshOverlay setting selects; the URL peers
        // read is the first (Tailscale's while it is selected).
        var choice = s.Gateway.MeshOverlay;
        var overlays = MeshOverlayChoice.Selected(choice);
        foreach (var kind in MeshOverlayChoice.Kinds(choice).Where(k => MeshOverlayChoice.Of(k) is null))
            AnsiConsole.MarkupLine($"[yellow]The {kind} overlay has no implementation in this build yet; the gateway doesn't bind on it.[/]");
        var addresses = MeshOverlayChoice.SelfAddresses(choice);
        if (addresses.Count == 0)
        {
            AnsiConsole.MarkupLine($"[red]No mesh overlay this machine runs on ({Markup.Escape(MeshOverlayChoice.Normalize(choice) ?? choice)}) is up here: it has no address for this machine.[/]");
            return 1;
        }
        foreach (var o in overlays.Where(o => o.SelfIpv4() is null))
            AnsiConsole.MarkupLine($"[yellow]The {o.Kind} overlay isn't up here; the gateway binds on the others only.[/]");
        var ip = addresses[0];
        var bind = string.Join(',', addresses);

        var names = s.Gateway.DevCertNames.ToList();
        foreach (var name in overlays.Select(o => o.SelfDnsName).Concat(addresses))
            if (name is { Length: > 0 } && !names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
        var g = s.Gateway with { Enabled = true, Bind = bind, DevCertNames = names };
        var changedUtc = DateTime.UtcNow;
        var changed = NeedsChange(s.Gateway, g, TermGateway.Running(), addresses);
        if (changed)
        {
            store.UpdateSettings(cur => cur with { Gateway = cur.Gateway with { Enabled = true, Bind = bind, DevCertNames = names } });
            GatewayAcl.Publish();
            AnsiConsole.MarkupLine($"[green]Gateway on[/] at {Markup.Escape(bind)} port {g.Port}; waiting for the daemon to start it.");
        }

        var running = WaitForGateway(addresses, changed ? changedUtc : null, TimeSpan.FromSeconds(s.MeshServeWaitSeconds));
        if (running is null)
        {
            AnsiConsole.MarkupLine($"[yellow]The gateway isn't serving on {Markup.Escape(bind)} after {s.MeshServeWaitSeconds}s; is the dashboard (or orchestrator daemon) running? Run this again once it is.[/]");
            return 2;
        }
        var url = $"https://{ip}:{running.Port}";
        try { MeshMembers.For(s, config)!.Serve(url, GatewayRemotes.NormalizePin(running.CertSha256)); }
        catch (SqlException ex)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(MeshTls.Explain(ex, config.ConnectionString))}[/]");
            return 3;
        }
        catch (Exception ex) when (ex is MeshSchemaException or MeshStoreException) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]"); return 3; }
        AnsiConsole.MarkupLine($"[green]Serving[/] {Markup.Escape(config.Machine)} to the mesh at {Markup.Escape(url)}, pin {Markup.Escape(running.CertSha256)}.");
        return 0;
    }

    /// <summary>Under <c>mesh.transport mindattic</c>: turns the gateway on bound to loopback unless one already runs with a
    /// certificate (a gateway always serves loopback), and waits for it. Its <c>mesh_members</c> row gets no URL: peers reach it
    /// over the link.</summary>
    private static int ServeOverLink(JsonStore store, OrchestratorSettings s, MeshConfig config)
    {
        var changedUtc = DateTime.UtcNow;
        var changed = TermGateway.Running() is not { CertSha256.Length: > 0 } && (!s.Gateway.Enabled || s.Gateway.Bind != Loopback);
        if (changed)
        {
            store.UpdateSettings(cur => cur with { Gateway = cur.Gateway with { Enabled = true, Bind = Loopback } });
            GatewayAcl.Publish();
            AnsiConsole.MarkupLine($"[green]Gateway on[/] at {Loopback} port {s.Gateway.Port}; waiting for the daemon to start it.");
        }
        if (WaitForGateway([], changed ? changedUtc : null, TimeSpan.FromSeconds(s.MeshServeWaitSeconds)) is not { } running)
        {
            AnsiConsole.MarkupLine($"[yellow]The gateway isn't serving after {s.MeshServeWaitSeconds}s; is the dashboard (or orchestrator daemon) running? Run this again once it is.[/]");
            return 2;
        }
        AnsiConsole.MarkupLine($"[green]Serving[/] {Markup.Escape(config.Machine)} to the mesh over its link (mesh.transport mindattic): gateway on loopback port {running.Port}, no URL written.");
        return 0;
    }

    /// <summary>Whether <c>mesh serve</c> has to save <paramref name="wanted"/> (and so restart the gateway): never while a gateway
    /// already serves <paramref name="ip"/> with a certificate (bound to it or to every address), which peers pin by its fingerprint;
    /// otherwise only when the settings differ by content (a record compares its lists by reference).</summary>
    internal static bool NeedsChange(GatewaySettings current, GatewaySettings wanted, TermGatewayStatus? running, string ip) =>
        NeedsChange(current, wanted, running, [ip]);

    /// <summary>As above, for a gateway that has to serve every one of <paramref name="addresses"/> (one per overlay, M.ORCH-T3388).</summary>
    internal static bool NeedsChange(GatewaySettings current, GatewaySettings wanted, TermGatewayStatus? running, IReadOnlyList<string> addresses)
    {
        if (running is { } r && !string.IsNullOrEmpty(r.CertSha256) && ServesAll(r.Bind, addresses)) return false;
        return current with { DevCertNames = wanted.DevCertNames } != wanted
            || !current.DevCertNames.SequenceEqual(wanted.DevCertNames, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Whether a gateway bound to <paramref name="bind"/> (one address or several, comma-separated) answers on
    /// <paramref name="ip"/>: bound to it, or to every address.</summary>
    internal static bool Serves(string? bind, string ip) =>
        GatewaySettings.BindList(bind).Any(b => b == ip || b is "0.0.0.0" or "*" or "::");

    /// <summary>Whether a gateway bound to <paramref name="bind"/> answers on every one of <paramref name="addresses"/>.</summary>
    internal static bool ServesAll(string? bind, IReadOnlyList<string> addresses) => addresses.All(a => Serves(bind, a));

    /// <summary>The gateway once it serves on <paramref name="ip"/> (started after <paramref name="sinceUtc"/> when its settings just
    /// changed, so the restarted one with the new certificate), or null after <paramref name="wait"/>.</summary>
    internal static TermGatewayStatus? WaitForGateway(string ip, DateTime? sinceUtc, TimeSpan wait) => WaitForGateway([ip], sinceUtc, wait);

    /// <summary>As above, once it serves on every one of <paramref name="addresses"/>.</summary>
    internal static TermGatewayStatus? WaitForGateway(IReadOnlyList<string> addresses, DateTime? sinceUtc, TimeSpan wait)
    {
        var until = DateTime.UtcNow + wait;
        while (true)
        {
            if (TermGateway.Running() is { } r && ServesAll(r.Bind, addresses) && !string.IsNullOrEmpty(r.CertSha256)
                && (sinceUtc is null || r.ProcessStartUtc >= sinceUtc.Value.AddSeconds(-2))) return r;
            if (DateTime.UtcNow >= until) return null;
            Thread.Sleep(1000);
        }
    }
}

/// <summary>
/// <c>orchestrator mesh doctor [--json] [--no-tailscale]</c> (M.ORCH-T2709, M.ORCH-T4445): runs <see cref="MeshDoctor"/>'s checks of this machine's mesh links and
/// prints them as a table (or JSON). Exit 0 when all are ok, 1 when any warns, 2 when any fails. The ui-latency checks read the
/// samples this machine's daemon and dashboard kept (M.ORCH-T3022); in JSON each carries its per-peer figures.
/// </summary>
internal sealed class MeshDoctorCommand : Command<MeshDoctorCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--json")]
        [System.ComponentModel.Description("Print the checks as JSON instead of a table.")]
        public bool Json { get; init; }

        [CommandOption("--no-tailscale")]
        [System.ComponentModel.Description("Also prove no Tailscale address is used (always on when the node forbids Tailscale).")]
        public bool NoTailscale { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var checks = MeshDoctor.Run(new MeshDoctor.Probes { UiLatency = () => MeshUiLatency.Load(Ctx.Store()) }, Ctx.Settings, settings.NoTailscale);
        if (settings.Json)
        {
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(checks.Select(c => new { check = c.Name, verdict = c.Verdict.ToString().ToLowerInvariant(), detail = c.Detail, fix = c.Fix, figures = c.Figures }),
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            return MeshDoctor.ExitCode(checks);
        }
        var table = new Table().Border(TableBorder.Rounded).AddColumns("Check", "Result", "Detail", "Fix");
        foreach (var c in checks)
        {
            var verdict = c.Verdict switch { MeshDoctor.Verdict.Ok => "[green]ok[/]", MeshDoctor.Verdict.Warn => "[yellow]warn[/]", _ => "[red]fail[/]" };
            table.AddRow(Markup.Escape(c.Name), verdict, Markup.Escape(c.Detail), Markup.Escape(c.Fix ?? ""));
        }
        AnsiConsole.Write(table);
        if (MeshConfig.Load() is { } config) AnsiConsole.WriteLine(MeshHubOptions.From(Ctx.Settings).Describe(config.Machine));
        return MeshDoctor.ExitCode(checks);
    }
}

/// <summary>
/// <c>orchestrator mesh start &lt;machine&gt; &lt;repo&gt; --login &lt;who&gt; [--prompt &lt;text&gt; | --prompt-file &lt;path&gt;]</c> (M.ORCH-T2715):
/// starts a CLI on another mesh machine through its gateway on this machine's peer key (pinned TLS, as mirrored tabs use), with an
/// opening prompt when given, and prints the session and agent id it started so <c>orchestrator tell</c> can reach it. That machine
/// runs its own <c>orchestrator start --peer</c> checks. Exit 1: refused or not reachable; 2: bad arguments.
/// </summary>
internal sealed class MeshStartCommand : Command<MeshStartCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<MACHINE>")]
        public string Machine { get; init; } = "";

        [CommandArgument(1, "<REPO>")]
        public string Repo { get; init; } = "";

        [CommandOption("--login <WHO>")]
        [System.ComponentModel.Description("The login the CLI runs on there: an email, or a member's name, alias or initials. It has to be signed in on that machine.")]
        public string? Login { get; init; }

        [CommandOption("--prompt <TEXT>")]
        [System.ComponentModel.Description("The CLI's opening prompt.")]
        public string? Prompt { get; init; }

        [CommandOption("--prompt-file <PATH>")]
        [System.ComponentModel.Description("Read the opening prompt from this file instead.")]
        public string? PromptFile { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (settings.Prompt is not null && settings.PromptFile is not null) { AnsiConsole.MarkupLine("[red]Give --prompt or --prompt-file, not both.[/]"); return 2; }
        string? prompt = settings.Prompt;
        if (settings.PromptFile is { } file)
        {
            try { prompt = File.ReadAllText(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                AnsiConsole.MarkupLine($"[red]Couldn't read {Markup.Escape(file)}: {Markup.Escape(ex.Message)}[/]");
                return 2;
            }
        }
        if (string.IsNullOrWhiteSpace(prompt)) prompt = null;
        var max = Ctx.Settings.Gateway.MaxStartPromptChars;
        if (prompt is not null && prompt.Length > max)
        {
            AnsiConsole.MarkupLine($"[red]The prompt is {prompt.Length} characters; a remote start takes up to {max} (the Vault's Gateway.MaxStartPromptChars, and that machine's own).[/]");
            return 2;
        }
        if (Login(settings.Login) is not { } login) return 2;

        var machine = settings.Machine.Trim();
        var store = Ctx.Store();
        var remote = GatewayRemotes.Find(store.LoadSettings().Gateway, machine);
        if (remote is null) { AnsiConsole.MarkupLine($"[red]No mesh machine named {Markup.Escape(machine)} is known here: orchestrator mesh join pairs this machine with the mesh's members.[/]"); return 1; }
        if (!GatewayRemotes.IsMeshPeer(remote)) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(remote.Name)} is a gateway remote here but not a paired mesh peer: run orchestrator mesh join (--again to pair anew).[/]"); return 1; }

        PeerStart started;
        using (var client = new GatewayClient(remote, () => GatewayRemotes.Find(store.LoadSettings().Gateway, remote.Name), () => MeshJoin.NoteRefused(store, remote.Name)))
            started = client.StartOnPeerAsync(settings.Repo.Trim(), login, prompt, CancellationToken.None).GetAwaiter().GetResult();
        if (started.ExitCode != 0)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(remote.Name)}:[/] {Markup.Escape(started.Output.Trim())}");
            return 1;
        }
        AnsiConsole.MarkupLine($"[green]Started[/] {Markup.Escape(settings.Repo.Trim())} on {Markup.Escape(remote.Name)} as {Markup.Escape(login)}.");
        if (started.Session is not null)
            Console.Out.WriteLine($"Session {started.Session}, agent {started.Agent ?? "?"}{(started.Pid is { } pid ? $", host pid {pid}" : "")}.");
        else
            AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(remote.Name)} didn't name the session it started (its Orchestrator is older than this one, or the start handed the work to a CLI already open there):[/] {Markup.Escape(started.Output.Trim())}");
        if (prompt is not null && !started.Prompted)
            AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(remote.Name)}'s Orchestrator is older than this one and dropped the prompt: update that machine, or send it with orchestrator tell.[/]");
        return 0;
    }

    /// <summary>The login email <paramref name="who"/> names: an email as given, else the member it resolves to; null (said in red) when none.</summary>
    private static string? Login(string? who)
    {
        if (string.IsNullOrWhiteSpace(who)) { AnsiConsole.MarkupLine("[red]Name the login the CLI runs on there: --login <who> (it has to be signed in on that machine).[/]"); return null; }
        if (who.Contains('@', StringComparison.Ordinal)) return who.Trim();
        return OrgChoice.Resolve(null) is { } scope && OrgHelpCommand.Resolve(who, scope) is { } person ? person.Email : null;
    }
}

/// <summary>
/// <c>orchestrator mesh admit &lt;machine&gt; --nonce &lt;nonce&gt;</c> (M.ORCH-T2589): the gateway's <c>/mesh/join</c> runs it here
/// once Tailscale whois says the caller is a node of this machine's own Tailscale user. The joiner's peer key for this machine comes
/// on standard input, never the command line. It checks the nonce against the joiner's <c>mesh_members</c> row, mints a peer key for
/// the joiner, keeps the joiner as a peer remote pinned from that row, and prints the minted key as its last line. Exit 2: refused;
/// 3: the shared database didn't answer.
/// </summary>
internal sealed class MeshAdmitCommand : Command<MeshAdmitCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<MACHINE>")]
        public string Machine { get; init; } = "";

        [CommandOption("--nonce <NONCE>")]
        public string Nonce { get; init; } = "";
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (MeshConfig.Load() is not { } config) { Console.Error.WriteLine("This machine isn't in a mesh."); return 2; }
        var peerKey = Console.In.ReadLine()?.Trim() ?? "";
        // A peer key makes its holder the owner's own peer, so whois or a link never admits a kept node (M.ORCH-T5002).
        var enrolled = new MindAttic.SideBar.Mesh.Transport.RosterStore(MindAttic.SideBar.Mesh.Transport.RosterStore.DefaultFile);
        if (enrolled.Unreadable) { Console.Error.WriteLine("this machine's mesh roster can't be read, so it can't tell whose machine that is"); return 2; }
        if (enrolled.Roster?.IsKept(settings.Machine, DateTimeOffset.UtcNow) == true) { Console.Error.WriteLine("a member's own machine isn't paired as the owner's"); return 2; }
        var store = Ctx.Store();
        var s = store.LoadSettingsToChange();
        string? refusal, key;
        GatewayRemote? remote;
        try
        {
            refusal = MeshJoin.Admit(MeshMembers.For(s, config)!, settings.Machine, settings.Nonce, peerKey, s.MeshJoinNonceMinutes,
                null, DateTime.UtcNow, out key, out remote, s.MeshPeerKeyGraceMinutes,
                MeshPaths.UsesTransport(s.Gateway.MeshTransport) ? new MindAttic.SideBar.Mesh.Transport.RosterStore(MindAttic.SideBar.Mesh.Transport.RosterStore.DefaultFile).Roster : null);
        }
        catch (SqlException ex) { Console.Error.WriteLine(MeshTls.Explain(ex, config.ConnectionString)); return 3; }
        catch (Exception ex) when (ex is MeshSchemaException or MeshStoreException) { Console.Error.WriteLine(ex.Message); return 3; }
        if (refusal is not null || key is null || remote is null) { Console.Error.WriteLine(refusal ?? "refused"); return 2; }
        MeshJoin.Keep(store, remote);
        Console.WriteLine(key);
        return 0;
    }
}

/// <summary>
/// <c>orchestrator mesh join [--again]</c> (docs/MESH_ARCHITECTURE.md b, M.ORCH-T2590): pairs this machine with every other mesh member.
/// Refreshes this machine's gateway URL and pin on its own <c>mesh_members</c> row, writes a fresh join nonce there, then for each
/// member with a gateway calls its <c>/mesh/join</c> (pinned with the pin from that member's own row) and keeps it as a peer remote
/// with the key it answers. Members already kept as peers are left alone unless <c>--again</c>. setup-node.ps1 runs it last.
/// When <c>mesh.transport</c> selects the MindAttic transport the call goes over the member's mesh link, through this machine's own
/// gateway, and to its <c>/mesh/join</c> only when the setting selects Tailscale too and the link didn't admit (M.ORCH-T4243).
/// Exit 1: not ready (no mesh, or no gateway on Tailscale); 2: a peer refused or didn't answer; 3: the shared database didn't answer.
/// With a join code, <c>mesh join &lt;code&gt; --via &lt;host&gt;</c> joins with a code instead (M.ORCH-T3780, <see cref="MeshEnrol.Join"/>);
/// with neither <c>--via</c> nor <c>MeshRendezvous</c> the issuer is found on this network (M.ORCH-T5183, <see cref="MeshEnrol.JoinOnLan"/>).
/// </summary>
internal sealed class MeshJoinCommand : Command<MeshJoinCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[CODE]")]
        [System.ComponentModel.Description("A join code from orchestrator mesh invite on an issuer node: join with it instead of pairing over Tailscale.")]
        public string? Code { get; init; }

        [CommandOption("--via <HOST>")]
        [System.ComponentModel.Description("With a code: the issuer's host name or address (its gateway), optionally with :port. Without it the join goes through MeshRendezvous, or with none set finds the issuer on this network.")]
        public string? Via { get; init; }

        [CommandOption("--again")]
        [System.ComponentModel.Description("Pair anew with members already kept as peers here (each gets a new key).")]
        public bool Again { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.Code))
        {
            var rendezvous = MindAttic.SideBar.Mesh.Transport.MeshTraversalOptions.From(Ctx.Settings).RendezvousUris;
            var via = string.IsNullOrWhiteSpace(settings.Via) && rendezvous.Count > 0 ? "rendezvous" : settings.Via;
            if (string.IsNullOrWhiteSpace(via))
            {
                if (Ctx.Settings.MeshLanDiscovery && string.IsNullOrWhiteSpace(Ctx.Settings.MeshRendezvous))
                    return MeshEnrol.JoinOnLan(settings.Code, TimeSpan.FromSeconds(Ctx.Settings.MeshJoinTimeoutSeconds));
                AnsiConsole.MarkupLine("[red]A join code needs --via <the issuer's host name or address>, a MeshRendezvous that is an address, or MeshLanDiscovery on and MeshRendezvous empty to find the issuer on this network.[/]");
                return 1;
            }
            return MeshEnrol.Join(settings.Code, via, TimeSpan.FromSeconds(Ctx.Settings.MeshJoinTimeoutSeconds), rendezvous,
                TimeSpan.FromMinutes(Ctx.Settings.MeshJoinCodeMinutes));
        }
        if (MeshConfig.Load() is not { } config) { AnsiConsole.MarkupLine($"[red]This machine isn't in a mesh: no {Markup.Escape(MeshConfig.FilePath)} (setup-node.ps1 makes it).[/]"); return 1; }
        var s = Ctx.Settings;
        // Under mesh.transport mindattic (M.ORCH-T4559) peers come over the link, so a running gateway on loopback is enough.
        var linkOnly = MeshServeCommand.LinkOnly(s.Gateway.MeshTransport);
        var ip = linkOnly ? null : MeshOverlays.Current.SelfIpv4();
        if (TermGateway.Running() is not { } running || !linkOnly && (ip is null || !MeshServeCommand.Serves(running.Bind, ip)))
        {
            AnsiConsole.MarkupLine(linkOnly
                ? "[red]This machine's gateway isn't running: run orchestrator mesh serve first.[/]"
                : "[red]The gateway isn't serving on this machine's overlay address: run orchestrator mesh serve first.[/]");
            return 1;
        }
        // Under mesh.transport mindattic the signed roster names the peers (M.ORCH-T4560): no nonce, key or URL is traded.
        // Under both it names the members with no gateway URL (M.ORCH-T5188).
        var held = MeshPaths.UsesTransport(s.Gateway.MeshTransport) ? new MindAttic.SideBar.Mesh.Transport.RosterStore(MindAttic.SideBar.Mesh.Transport.RosterStore.DefaultFile).Roster : null;
        var roster = linkOnly ? held : null;
        if (linkOnly && roster is null)
        {
            AnsiConsole.MarkupLine("[red]This machine holds no mesh roster: enrol it with a join code first (orchestrator mesh join <CODE>).[/]");
            return 1;
        }
        ShareWithMesh();
        var members = MeshMembers.For(s, config)!;
        IReadOnlyList<MeshJoin.Paired> results;
        try
        {
            if (roster is not null) results = MeshJoin.KeepRoster(roster, config.Machine, s.Gateway.Remotes, settings.Again, Keep, DateTimeOffset.UtcNow);
            else
            {
                members.Serve($"https://{ip}:{running.Port}", GatewayRemotes.NormalizePin(running.CertSha256));
                var enrolled = new MindAttic.SideBar.Mesh.Transport.RosterStore(MindAttic.SideBar.Mesh.Transport.RosterStore.DefaultFile);
                if (enrolled.Unreadable) { AnsiConsole.MarkupLine("[red]This machine's mesh roster can't be read, so it can't tell a member's own machine from yours; nothing was paired.[/]"); return 1; }
                results = MeshJoin.PairAsync(members, s.Gateway.Remotes, settings.Again,
                    MeshJoin.Over(s.Gateway.MeshTransport, MeshJoin.Link(TimeSpan.FromSeconds(s.MeshJoinTimeoutSeconds)), MeshJoin.Http(TimeSpan.FromSeconds(s.MeshJoinTimeoutSeconds))), Keep,
                    null, CancellationToken.None, m => enrolled.Roster?.IsKept(m.Machine, DateTimeOffset.UtcNow) != true).GetAwaiter().GetResult();
                if (held is not null)
                    results = [.. results, .. MeshJoin.KeepMembers(held, config.Machine, members.List(), s.Gateway.Remotes, linkOnly: false, settings.Again, Keep, DateTimeOffset.UtcNow)];
            }
        }
        catch (SqlException ex)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(MeshTls.Explain(ex, config.ConnectionString))}[/]");
            return 3;
        }
        catch (Exception ex) when (ex is MeshSchemaException or MeshStoreException) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]"); return 3; }
        if (results.Count == 0)
        {
            AnsiConsole.MarkupLine(roster is not null
                ? "[grey]Nothing to keep: every node in the roster is a peer here already (--again keeps them anew).[/]"
                : "[grey]Nothing to pair: every member with a gateway is a peer here already (--again pairs them anew).[/]");
            return 0;
        }
        var paths = MeshPaths.Reader(s);
        foreach (var r in results) AnsiConsole.MarkupLine(PairedLine(r, paths(r.Machine)));
        PokeMesh(config.Machine);
        return results.All(r => r.Ok) ? 0 : 2;
    }

    /// <summary>One member's pairing result, naming the path it is reached over and its latency (M.ORCH-T3892).</summary>
    internal static string PairedLine(MeshJoin.Paired r, MeshPaths.PeerPath path) => r.Ok
        ? $"[green]Paired[/] with {Markup.Escape(r.Machine)} ({Markup.Escape(path.Over)})."
        : $"[yellow]{Markup.Escape(r.Machine)} refused or didn't answer ({Markup.Escape(path.Over)}):[/] {Markup.Escape(r.Problem ?? "")}";

    /// <summary>This machine joined or left a peer (M.ORCH-T2693): its own dashboard and every paired peer's read the mesh at once,
    /// rather than at their next timed read.</summary>
    internal static void PokeMesh(string machine)
    {
        MeshPokeBus.TrySend(new MeshPokeEvent { What = MeshPokeBus.Members, From = machine });
        var store = Ctx.Store();
        MeshPoker.Poke(MeshPokeBus.Members, store.LoadSettings);
        MeshPoker.Flush(store.LoadSettings());
    }

    /// <summary>Keeps <paramref name="remote"/> in this machine's settings, read fresh so a concurrent change isn't lost.</summary>
    internal static void Keep(GatewayRemote remote) => MeshJoin.Keep(Ctx.Store(), remote);

    /// <summary>The gateway lists only shared sessions, so the first join shares every CLI here with the owner's paired machines
    /// (M.ORCH-T2691); once the owner turns that off, a re-join leaves it off.</summary>
    private static void ShareWithMesh()
    {
        var before = TermBroadcast.Read();
        if (before.MeshShareApplied)
        {
            if (!before.ShareAll) AnsiConsole.MarkupLine("[grey]Sharing every session is off here (orchestrator broadcast share all turns it on); your paired machines still see every session you didn't unshare.[/]");
            return;
        }
        if (TermBroadcast.Update(b => b.ApplyMeshShare()) is null)
            AnsiConsole.MarkupLine("[yellow]Couldn't turn on sharing every session (orchestrator broadcast share all); your paired machines still see every session you didn't unshare.[/]");
        else
            AnsiConsole.MarkupLine("[green]Sharing every session[/] here (orchestrator broadcast unshare all turns it off for all but your paired machines).");
    }
}

/// <summary>
/// <c>orchestrator mesh schema --print|--check|--apply</c> (hidden, M.ORCH-T2604): setup-node.ps1's owner step. <c>--print</c> writes the
/// shared mesh database's whole idempotent schema (<see cref="MeshSchema.Script"/>), which setup-node runs on the server as its
/// administrator. <c>--apply</c> (M.ORCH-T5370) runs it, on the machine whose own SQL Server holds the database (the connection
/// names localhost), as this Windows user; it refuses anywhere else. <c>--check</c> asks the shared database with this machine's own login whether that step is needed: exit 0 when
/// the schema is current and the login is not <c>db_owner</c>, 2 (with the reason) when the owner step is due, 3 when the
/// database can't be reached, 1 when this machine isn't in a mesh.
/// </summary>
internal sealed class MeshSchemaCommand : Command<MeshSchemaCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--print")]
        public bool Print { get; init; }

        [CommandOption("--check")]
        public bool Check { get; init; }

        [CommandOption("--apply")]
        public bool Apply { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (settings.Print)
        {
            Console.Out.Write(MeshSchema.Script.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
            return 0;
        }
        if (!settings.Check && !settings.Apply) { Console.Error.WriteLine("Give --print (the schema's T-SQL), --check (whether the owner step is due) or --apply (run it on this machine's SQL Server)."); return 1; }
        if (MeshConfig.Load() is not { } config) { Console.Error.WriteLine("This machine isn't in a mesh."); return 1; }
        if (MeshHubOptions.From(Ctx.Settings).IsSpoke(config.Machine))
        {
            // A spoke only asks the hub's version; the hub's owner changes the schema (M.ORCH-T5171).
            if (settings.Apply) { Console.Error.WriteLine($"This machine is a spoke, which never changes the shared schema: {MeshSchema.UpdateNotice}."); return 1; }
            try
            {
                var version = config.Store(Ctx.Settings).SchemaVersionAsync().GetAwaiter().GetResult();
                Console.WriteLine(version < MeshSchema.Version ? $"The hub's schema is version {version}; this build needs {MeshSchema.Version}: {MeshSchema.UpdateNotice}." : $"The hub's schema version is {version}.");
                return version < MeshSchema.Version ? 2 : 0;
            }
            catch (MeshStoreException ex) { Console.Error.WriteLine(ex.Message); return 3; }
        }
        if (settings.Apply) return ApplyHere(config);
        MeshSchema.State state;
        try
        {
            var timeout = Ctx.Settings.MeshConnectTimeoutSeconds;
            using var connection = new SqlConnection(timeout > 0
                ? new SqlConnectionStringBuilder(config.ConnectionString) { ConnectTimeout = timeout }.ConnectionString
                : config.ConnectionString);
            connection.Open();
            state = MeshSchema.Read(connection);
        }
        catch (SqlException ex) { Console.Error.WriteLine(MeshTls.Explain(ex, config.ConnectionString)); return 3; }
        if (OwnerStepDue(state) is { } why) { Console.WriteLine(why); return 2; }
        Console.WriteLine($"Schema version {state.Version}, this login holds data rights only.");
        return 0;
    }

    private static int ApplyHere(MeshConfig config)
    {
        if (!config.IsOnThisMachine)
        {
            Console.Error.WriteLine($"The shared database isn't on this machine's SQL Server ({MeshDoctor.DataSourceHost(config.ConnectionString)}): run --apply on the machine that holds it.");
            return 1;
        }
        try
        {
            using var connection = new SqlConnection(config.LocalAdminConnection(Ctx.Settings.MeshConnectTimeoutSeconds));
            connection.Open();
            using (var command = connection.CreateCommand()) { command.CommandText = MeshSchema.Script; command.ExecuteNonQuery(); }
            Console.WriteLine($"Applied schema version {MeshSchema.Read(connection).Version} to {connection.Database} on this machine's SQL Server.");
            return 0;
        }
        catch (SqlException ex) { Console.Error.WriteLine($"Couldn't apply the schema on this machine's SQL Server as this Windows user (its administrator): {ex.Message}"); return 3; }
    }

    /// <summary>Why setup-node's owner step has to run for a login that found <paramref name="state"/>, or null when it needn't.</summary>
    internal static string? OwnerStepDue(MeshSchema.State state) =>
        state.Version < MeshSchema.Version ? $"The schema is version {state.Version}; this build needs {MeshSchema.Version}."
        : state.DbOwner ? "This machine's login is db_owner; node logins get data rights only."
        : null;
}

/// <summary>
/// <c>orchestrator mesh tls --cert &lt;file&gt; [--apply]</c> (hidden, M.ORCH-T2635): setup-node.ps1's certificate step. Connects to
/// the shared server with this machine's own login, accepting only the certificate in <c>--cert</c>; with <c>--apply</c> and a
/// match, copies it to <see cref="MeshTls.CertFile"/> and pins it in the mesh connection and in the Tickets one when that names
/// the same server. Nothing changes until the server presents that certificate, so running it before the server's restart is
/// harmless. On a spoke it says it doesn't apply (exit 0). Exit 0 verified, 2 the server presents another certificate, 3 it didn't answer, 1 no mesh or no file.
/// </summary>
internal sealed class MeshTlsCommand : Command<MeshTlsCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--cert <FILE>")]
        public string? Cert { get; init; }

        [CommandOption("--apply")]
        public bool Apply { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (MeshHubOptions.From(Ctx.Settings).NotOnSpoke(MeshConfig.Load()?.Machine ?? Environment.MachineName, "Pinning the shared server's certificate") is { } spoke) { Console.WriteLine(spoke); return 0; }
        if (MeshConfig.Load() is not { } config) { Console.Error.WriteLine("This machine isn't in a mesh."); return 1; }
        var cert = settings.Cert is { Length: > 0 } c ? Path.GetFullPath(c) : MeshTls.CertFile;
        if (!File.Exists(cert)) { Console.Error.WriteLine($"No certificate file at {cert}."); return 1; }
        var timeout = Ctx.Settings.MeshConnectTimeoutSeconds;
        var pinned = MeshTls.Pinned(config.ConnectionString, cert);
        try
        {
            using var connection = new SqlConnection(timeout > 0 ? new SqlConnectionStringBuilder(pinned) { ConnectTimeout = timeout }.ConnectionString : pinned);
            connection.Open();
        }
        catch (SqlException ex) when (MeshTls.IsCertificateFailure(ex))
        {
            Console.Error.WriteLine("The shared server doesn't present that certificate yet (it loads its certificate when SQL Server starts): " + ex.Message);
            return 2;
        }
        catch (SqlException ex) { Console.Error.WriteLine("The shared database didn't answer: " + ex.Message); return 3; }
        if (!settings.Apply) { Console.WriteLine("The shared server presents that certificate."); return 0; }

        if (!string.Equals(cert, MeshTls.CertFile, StringComparison.OrdinalIgnoreCase)) File.Copy(cert, MeshTls.CertFile, overwrite: true);
        var changed = new List<string>();
        if (Environment.GetEnvironmentVariable(MeshConfig.EnvVar) is not { Length: > 0 } && MeshTls.PinFile(MeshConfig.FilePath, MeshTls.CertFile))
            changed.Add(MeshConfig.FilePath);
        if (TicketsConnection() is { } tickets && MeshTls.SameServer(tickets, config.ConnectionString) && MeshTls.PinFile(MeshTls.TicketsFile, MeshTls.CertFile))
            changed.Add(MeshTls.TicketsFile);
        Console.WriteLine(changed.Count > 0
            ? $"Pinned the shared server's certificate ({MeshTls.CertFile}) in {string.Join(" and ", changed)}."
            : "The shared server's certificate is pinned already.");
        return 0;
    }

    private static string? TicketsConnection()
    {
        try
        {
            if (!File.Exists(MeshTls.TicketsFile)) return null;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(MeshTls.TicketsFile));
            return doc.RootElement.TryGetProperty("SqlServer", out var s) && s.ValueKind == System.Text.Json.JsonValueKind.String ? s.GetString() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
    }
}

/// <summary>
/// <c>orchestrator mesh remove &lt;machine&gt;</c> (docs/MESH_ARCHITECTURE.md b, M.ORCH-T2591), on any machine of the mesh: deletes the
/// machine's <c>mesh_members</c> row, has every reachable peer revoke its key and drop its remote (<c>/mesh/remove</c>), does the same
/// here, then drops its SQL login <c>mesh_&lt;machine&gt;</c> on the database box through <c>tailscale ssh root@&lt;box&gt;</c>, or
/// prints the T-SQL to run there. Its peer tokens stop working on their next request everywhere its key was revoked.
/// </summary>
internal sealed class MeshRemoveCommand : Command<MeshRemoveCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<MACHINE>")]
        public string Machine { get; init; } = "";
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (MeshConfig.Load() is not { } config) { AnsiConsole.MarkupLine("[red]This machine isn't in a mesh.[/]"); return 1; }
        var machine = settings.Machine.Trim();
        if (MeshJoin.DropLoginSql(machine) is not { } sql) { AnsiConsole.MarkupLine("[red]A machine name is 1 to 40 letters, digits, dots, dashes or underscores.[/]"); return 1; }
        if (string.Equals(machine, config.Machine, StringComparison.OrdinalIgnoreCase)) { AnsiConsole.MarkupLine("[red]Remove a machine from another one of the mesh, not from itself.[/]"); return 1; }
        var s = Ctx.Settings;
        var options = MeshHubOptions.From(s);
        if (options.IsSpoke(config.Machine)) { AnsiConsole.MarkupLine($"[red]A machine is removed on the mesh's hub{Markup.Escape(options.HubMachine is { } hub ? $" ({hub})" : "")}: run orchestrator mesh remove there.[/]"); return 1; }
        var problems = 0;

        try { AnsiConsole.MarkupLine(new MeshMembers(config, s.MeshConnectTimeoutSeconds).Remove(machine) ? $"[green]Deleted[/] {Markup.Escape(machine)}'s mesh_members row." : $"[grey]{Markup.Escape(machine)} had no mesh_members row.[/]"); }
        catch (SqlException ex) { problems++; AnsiConsole.MarkupLine($"[yellow]The shared database didn't answer ({Markup.Escape(ex.Message)}); its row stays until this runs again.[/]"); }
        catch (MeshSchemaException ex) { problems++; AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(ex.Message)}[/]"); }
        // Its presence row goes with it (M.ORCH-T2959); every dashboard ignores a non-member's row meanwhile anyway.
        try { MeshUiState.For(s, config)?.Delete(MeshUiKeys.PresenceKey(machine), Guid.NewGuid()); }
        catch (Exception ex) when (ex is SqlException or MeshSchemaException or MeshStoreException) { }

        foreach (var peer in s.Gateway.Remotes.Where(r => GatewayRemotes.IsMeshPeer(r) && !string.Equals(r.Name, machine, StringComparison.OrdinalIgnoreCase)))
        {
            using var client = new GatewayClient(peer);
            var (exit, output) = client.RemovePeerAsync(machine, CancellationToken.None).GetAwaiter().GetResult();
            if (exit != 0) problems++;
            AnsiConsole.MarkupLine($"{(exit == 0 ? "[green]" : "[yellow]")}{Markup.Escape(peer.Name)}:[/] {Markup.Escape(output)}");
        }

        var revoked = TermPeerKeys.Revoke(machine, DateTime.UtcNow);
        var store = Ctx.Store();
        var dropped = false;
        store.UpdateSettings(local =>
        {
            var remotes = local.Gateway.Remotes.Where(r => !string.Equals(r.Name, machine, StringComparison.OrdinalIgnoreCase)).ToList();
            dropped = remotes.Count != local.Gateway.Remotes.Count;
            return dropped ? local with { Gateway = local.Gateway with { Remotes = remotes } } : local;
        });
        AnsiConsole.MarkupLine($"[green]Here:[/] {(revoked ? "revoked its key" : "it held no live key")}{(dropped ? ", removed its remote" : "")}.");
        MeshJoinCommand.PokeMesh(config.Machine);

        if (!(config.IsOnThisMachine ? DropLoginHere(config, sql) : DropLogin(sql)))
        {
            problems++;
            AnsiConsole.MarkupLine("[yellow]Its SQL login wasn't dropped from here. On the database box run:[/]");
            Console.WriteLine(sql);
        }
        return problems == 0 ? 0 : 2;
    }

    /// <summary>Runs <paramref name="sql"/> on this machine's own SQL Server, which holds the shared database, as this Windows user
    /// (M.ORCH-T5370). False when it can't.</summary>
    private static bool DropLoginHere(MeshConfig config, string sql)
    {
        AnsiConsole.MarkupLine("Dropping its SQL login on this machine's SQL Server.");
        try
        {
            using var connection = new SqlConnection(config.LocalAdminConnection(Ctx.Settings.MeshConnectTimeoutSeconds));
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
            return true;
        }
        catch (SqlException) { return false; }
    }

    /// <summary>Runs <paramref name="sql"/> on the database box named in this machine's mesh config (<c>Server</c>) through
    /// <c>tailscale ssh</c>, with the box's own administrator connection, as setup-node.ps1 makes a login. False when it can't.</summary>
    private static bool DropLogin(string sql)
    {
        string? server = null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(MeshConfig.FilePath));
            if (doc.RootElement.TryGetProperty("Server", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String) server = v.GetString();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        if (string.IsNullOrWhiteSpace(server) || !GatewayRemotes.IsValidName(server) ) return false;
        var overlay = MeshOverlays.Current;
        var bash = string.Join('\n',
            "set -e",
            "CS=$(grep -m1 '^ConnectionStrings__Gadfly=' /etc/gadfly/env)",
            "USR=$(printf '%s' \"$CS\" | sed -E 's/.*(User ID|UID)=([^;]*).*/\\2/I')",
            "export SQLCMDPASSWORD=$(printf '%s' \"$CS\" | sed -E 's/.*Password=([^;]*).*/\\1/I')",
            "SQLCMD=$(command -v sqlcmd || ls /opt/mssql-tools18/bin/sqlcmd /opt/mssql-tools/bin/sqlcmd 2>/dev/null | head -1)",
            $"\"$SQLCMD\" -S \"$({overlay.RemoteSelfAddressCommand}),1433\" -U \"$USR\" -C -b -Q \"{sql}\"");
        var b64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(bash));
        AnsiConsole.MarkupLine($"Dropping its SQL login on {Markup.Escape(server)} through the overlay's SSH (approve the browser check if one opens).");
        try
        {
            var psi = overlay.SshStart("root", server, $"echo {b64} | base64 -d | bash");
            if (psi is null) return false;
            using var p = System.Diagnostics.Process.Start(psi);
            if (p is null) return false;
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }
}
