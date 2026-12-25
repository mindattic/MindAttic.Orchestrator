using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator mesh invite [--found]</c> (M.ORCH-T3780, docs/electron/mesh-transport.md section 4): makes a one-time join code
/// on this issuer node, live for <c>MeshJoinCodeMinutes</c> and burned after <c>MeshJoinCodeAttempts</c> wrong tries, and shows it
/// once. A node holding the mesh root but no issuer certificate makes its own issuer first; <c>--found</c> founds a mesh here when
/// there is neither. <c>--member &lt;who&gt;</c> (M.ORCH-T5002, docs/MESH_ARCHITECTURE.md l) makes the code for that member's own
/// machine, <c>&lt;who&gt;</c> named as <c>orchestrator org</c> names one: the machine that joins on it is kept by them. Exit 1 when
/// this node can't issue or no one member is named.
/// </summary>
internal sealed class MeshInviteCommand : Command<MeshInviteCommand.Settings>
{
    public sealed class Settings : OrgSettings
    {
        [CommandOption("--member <WHO>")]
        [System.ComponentModel.Description("Make the code for this member's own machine, which joins as kept by them: email, the part before the @, name, first name, login alias or initials. Without it the code is for one of your own machines.")]
        public string? Member { get; init; }

        [CommandOption("--found")]
        [System.ComponentModel.Description("Found a new mesh on this machine (its root key sealed here) when it holds no issuer or root yet.")]
        public bool Found { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var now = DateTimeOffset.UtcNow;
        // Settled before anything is made: a member that can't be named never falls back to a code for the owner's own machine.
        string? keeper = null;
        if (settings.Member is not null)
        {
            if (OrgChoice.Resolve(settings.Org) is not { } scope || OrgHelpCommand.Resolve(settings.Member, scope) is not { } member) return 1;
            keeper = MindAttic.SideBar.Sessions.AccountDirs.Normalize(member.Email);
            if (!NodeCertificate.IsKeeper(keeper))
            {
                AnsiConsole.MarkupLine($"[red]{Markup.Escape(member.Label)} has no email a machine can be kept under.[/]");
                return 1;
            }
        }
        if (EnrolIssuer.Issuer(settings.Found, now, out var problem) is not { } issuer)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(problem!)}[/]");
            return 1;
        }
        var s = Ctx.Settings;
        // M.ORCH-T4557: the founding machine is a node of its mesh too, so its Gateway links up as one without joining itself.
        using (issuer)
            if (settings.Found && EnrolIssuer.BecomeNode(issuer, TimeSpan.FromDays(s.MeshNodeCertDays), now) is { } became)
                AnsiConsole.MarkupLine($"[green]{Markup.Escape(became)}[/] [grey]Restart the Gateway for it to link up as this node.[/]");
        var code = new JoinCodes(JoinCodes.DefaultFile).Issue(now, TimeSpan.FromMinutes(s.MeshJoinCodeMinutes), s.MeshJoinCodeAttempts, keeper);
        AnsiConsole.MarkupLine(keeper is null ? "Join code for one of your own machines (shown once, good for one machine):"
            : $"Join code for a machine of [bold]{Markup.Escape(keeper)}[/]'s own (shown once, good for one machine):");
        AnsiConsole.MarkupLine($"  [bold]{Markup.Escape(code.Text)}[/]");
        AnsiConsole.MarkupLine($"[grey]Live until {code.Expires.ToLocalTime():HH:mm}. On the new machine run: orchestrator mesh join <code> --via {Markup.Escape(Environment.MachineName)}[/]");
        AnsiConsole.MarkupLine("[grey]Leave --via out when it's on this network or MeshRendezvous is set on both.[/]");
        AnsiConsole.MarkupLine("[grey]Then approve it here with orchestrator mesh approve; nothing joins until you do.[/]");
        return 0;
    }
}

/// <summary>
/// <c>orchestrator mesh approve [&lt;key&gt;] [--refuse]</c> (M.ORCH-T3780): with no key, lists the machines waiting to join on this
/// node's codes, each with its machine, Windows user, OS, address and key fingerprint; with one, signs its node certificate for
/// <c>MeshNodeCertDays</c> (or refuses it), which the joiner then collects. Nothing is ever approved without this command.
/// Exit 1 when this node can't issue, 2 when the join isn't waiting.
/// </summary>
internal sealed class MeshApproveCommand : Command<MeshApproveCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[KEY]")]
        [System.ComponentModel.Description("The waiting join's key: the first 8 characters of its NodeId, as the list shows it.")]
        public string? Key { get; init; }

        [CommandOption("--refuse")]
        [System.ComponentModel.Description("Refuse the join instead.")]
        public bool Refuse { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var now = DateTimeOffset.UtcNow;
        var enrolment = new Enrolment(Enrolment.DefaultFile);
        if (string.IsNullOrWhiteSpace(settings.Key))
        {
            var waiting = enrolment.Waiting(now);
            if (waiting.Count == 0) { AnsiConsole.MarkupLine("[grey]No machine is waiting to join.[/]"); return 0; }
            foreach (var join in waiting)
                AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(join.Id)}[/]  {Markup.Escape(join.Describe())}, until {join.Expires.ToLocalTime():HH:mm}  [grey]NodeId {Markup.Escape(join.NodeId)}[/]");
            AnsiConsole.MarkupLine("[grey]Check each is the machine and person you made a code for, then: orchestrator mesh approve <key> (or --refuse).[/]");
            return 0;
        }
        var key = settings.Key.Trim();
        var (exit, line) = EnrolIssuer.Answer(enrolment, key, !settings.Refuse, TimeSpan.FromDays(Ctx.Settings.MeshNodeCertDays), now);
        if (exit != 0) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(line)}[/]"); return exit; }
        AnsiConsole.MarkupLine(settings.Refuse ? Markup.Escape(line) : $"[green]Approved[/]{Markup.Escape(line["Approved".Length..])}");
        return 0;
    }
}

/// <summary>
/// <c>orchestrator mesh enrol submit|collect|rotate --from &lt;address&gt; --chain &lt;hash&gt;</c> (M.ORCH-T3780, rotate
/// M.ORCH-T3791): the gateway's <c>/mesh/enrol</c> and <c>/mesh/rotate</c> run it with the body on standard input; it prints one line of JSON and exits as <see cref="EnrolWire"/> says.
/// </summary>
internal sealed class MeshEnrolCommand : Command<MeshEnrolCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<STEP>")]
        public string Step { get; init; } = "";

        [CommandOption("--from <ADDRESS>")]
        public string From { get; init; } = "";

        [CommandOption("--chain <HASH>")]
        public string Chain { get; init; } = "";
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var body = Console.In.ReadLine() ?? "";
        var now = DateTimeOffset.UtcNow;
        var enrolment = new Enrolment(Enrolment.DefaultFile);
        (int Exit, string Json) answer;
        if (settings.Step == "collect") answer = EnrolWire.Collect(body, enrolment, now, new RosterStore(RosterStore.DefaultFile).Signed);
        else if (settings.Step == "rotate") answer = Rotate(body, now);
        else if (settings.Step == "submit" && settings.Chain.Length == 64 && settings.Chain.All(char.IsAsciiHexDigit))
            answer = EnrolWire.Submit(body, Convert.FromHexString(settings.Chain), settings.From, new JoinCodes(JoinCodes.DefaultFile), enrolment, now);
        else answer = (EnrolWire.Refused, """{"error":"bad enrol step"}""");
        Console.WriteLine(answer.Json);
        return answer.Exit;
    }

    /// <summary>A member's key rotation through this issuer (M.ORCH-T3791), the old key accepted for <c>MeshRotateGraceHours</c>.</summary>
    private static (int, string) Rotate(string body, DateTimeOffset now)
    {
        using var issuer = MeshCa.LoadIssuer(MeshCa.IssuerKeyFile, MeshCa.IssuerCertFile);
        if (issuer is null || !File.Exists(MeshCa.RootCertFile)) return (EnrolWire.Refused, """{"error":"this machine isn't a mesh issuer"}""");
        using var root = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificateFromFile(MeshCa.RootCertFile);
        var s = Ctx.Settings;
        return EnrolWire.Rotate(body, issuer, root, new RosterStore(RosterStore.DefaultFile), TimeSpan.FromDays(s.MeshNodeCertDays),
            TimeSpan.FromHours(s.MeshRotateGraceHours), Environment.UserName, now);
    }
}

/// <summary>The joiner's side of <c>orchestrator mesh join &lt;code&gt; --via &lt;host&gt;</c> (M.ORCH-T3780).</summary>
internal static class MeshEnrol
{
    /// <summary>Joins the mesh with <paramref name="code"/> through the issuer's gateway at <paramref name="via"/>, or through the
    /// join mailbox of the first of <paramref name="rendezvous"/> that answers when <paramref name="via"/> is <c>rendezvous</c> (M.ORCH-T4498),
    /// waiting up to <paramref name="patience"/> for the issuer to take each step there, and for a person to approve it. Exit 0
    /// joined, 1 bad input, 2 refused or the issuer couldn't be trusted, 3 it didn't answer.</summary>
    public static int Join(string code, string via, TimeSpan timeout, IReadOnlyList<Uri> rendezvous, TimeSpan patience)
    {
        if (JoinCodes.Normalize(code) is not { } normalized) { AnsiConsole.MarkupLine("[red]That isn't a join code: it's 8 words from orchestrator mesh invite.[/]"); return 1; }
        IReadOnlyList<Uri> uris;
        var mailbox = via.Equals("rendezvous", StringComparison.OrdinalIgnoreCase);
        if (mailbox)
        {
            if (rendezvous.Count == 0) { AnsiConsole.MarkupLine("[red]No mesh rendezvous is set: set MeshRendezvous, or use --via <the issuer's host name or address>.[/]"); return 1; }
            uris = rendezvous;
        }
        else if (Gateway(via) is { } gateway) uris = [gateway];
        else return 1;
        using var key = NodeKeys.LoadOrCreate(NodeKeys.NodeKeyFile);
        for (var i = 0; ; i++)
        {
            var (exit, submitted) = JoinAt(mailbox ? new MailboxEnrolClient(uris[i], timeout, patience) : new EnrolClient(uris[i], timeout), uris[i].Host, normalized, key);
            if (exit != 3 || submitted || i == uris.Count - 1) return exit;
            AnsiConsole.MarkupLine($"Trying {Markup.Escape(uris[i + 1].Host)}.");
        }
    }

    /// <summary>Joins the mesh with <paramref name="code"/> through the issuer that announces it on this network (M.ORCH-T5183), looked
    /// for up to <paramref name="timeout"/>. Exits as <see cref="Join"/> does, 3 when no issuer announced the code.</summary>
    public static int JoinOnLan(string code, TimeSpan timeout)
    {
        if (JoinCodes.Normalize(code) is not { } normalized) { AnsiConsole.MarkupLine("[red]That isn't a join code: it's 8 words from orchestrator mesh invite.[/]"); return 1; }
        if (!QuicPlatform.Available || !QuicPeerLink.IsSupported) { AnsiConsole.MarkupLine("[red]Joining over the local network needs QUIC, which this machine doesn't have: use --via <the issuer's host name or address>.[/]"); return 1; }
        AnsiConsole.MarkupLine($"Looking for the code's issuer on this network (up to {timeout.TotalSeconds:0} s).");
        if (LanJoinWire.FindAsync(JoinCodes.MailboxSecret(normalized), timeout).GetAwaiter().GetResult() is not { } offer)
        {
            AnsiConsole.MarkupLine($"[red]No issuer on this network announced this code.[/] Check the words and that the code is still live, that the issuer's Gateway is running, and that both PCs are on the same network, set to Private in Windows (inbound UDP {LanDiscovery.Port} allowed here; setup-node.ps1 -TransportFirewall adds the rule). Or use --via <the issuer's host name or address>.");
            return 3;
        }
        using var key = NodeKeys.LoadOrCreate(NodeKeys.NodeKeyFile);
        return JoinAt(new LanEnrolClient(offer, timeout), offer.EndPoints[0].Address.ToString(), normalized, key).Exit;
    }

    /// <summary>The join through <paramref name="made"/>, which reaches <paramref name="host"/>: its exit, and whether the issuer had
    /// taken the submit there.</summary>
    private static (int Exit, bool Submitted) JoinAt(IEnrolClient made, string host, string normalized, System.Security.Cryptography.ECDsa key)
    {
        var submitted = false;
        using var client = made;
        try
        {
            var (answer, problem) = client.SubmitAsync(normalized, key, Environment.MachineName, Environment.UserName,
                Environment.OSVersion.VersionString, CancellationToken.None).GetAwaiter().GetResult();
            if (answer is null) { AnsiConsole.MarkupLine($"[red]The join was refused: {Markup.Escape(problem ?? "")}[/]"); return (2, submitted); }
            submitted = true;
            AnsiConsole.MarkupLine($"Waiting for approval on {Markup.Escape(host)}: run [bold]orchestrator mesh approve {Markup.Escape(answer.Id)}[/] there (until {answer.Expires.ToLocalTime():HH:mm}).");
            while (true)
            {
                var (state, grant, trouble) = client.CollectAsync(answer.Id, key, CancellationToken.None).GetAwaiter().GetResult();
                if (trouble is not null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(trouble)}[/]"); return (2, submitted); }
                if (state == PendingJoin.Approved && grant is not null)
                {
                    if (EnrolWire.Check(grant, key, DateTimeOffset.UtcNow) is { } bad) { AnsiConsole.MarkupLine($"[red]The certificate the issuer sent doesn't check out: {Markup.Escape(bad)}[/]"); return (2, submitted); }
                    if (EnrolWire.Keep(grant, EnrolWire.NodeCertFile, EnrolWire.ChainFile, MeshCa.RootCertFile, EnrolWire.PeersFile,
                        new RosterStore(RosterStore.DefaultFile)) is { } rosterProblem)
                        AnsiConsole.MarkupLine($"[yellow]The mesh roster wasn't kept: {Markup.Escape(rosterProblem)}; it arrives from a peer once linked.[/]");
                    AnsiConsole.MarkupLine($"[green]Joined[/] mesh {Markup.Escape(MeshCa.MeshId(grant.Root))} as {Markup.Escape(NodeKeys.NodeId(key)[..8])}, certified until {grant.Certificate.NotAfter:yyyy-MM-dd}.");
                    return (0, submitted);
                }
                if (state != PendingJoin.Pending) { AnsiConsole.MarkupLine($"[red]The join was {Markup.Escape(state ?? "refused")} on {Markup.Escape(host)}.[/]"); return (2, submitted); }
                Thread.Sleep(TimeSpan.FromSeconds(3));
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(host)} didn't answer: {Markup.Escape(ex.Message)}[/]");
            return (3, submitted);
        }
    }

    /// <summary>The issuer gateway <paramref name="via"/> names (a host name or address, optionally with :port); null, after saying
    /// so, when it names none.</summary>
    public static Uri? Gateway(string via)
    {
        if (!Uri.TryCreate(via.Contains("://", StringComparison.Ordinal) ? via : $"https://{via}", UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            AnsiConsole.MarkupLine("[red]--via takes the issuer's host name or address, optionally with :port.[/]");
            return null;
        }
        return uri.IsDefaultPort ? new UriBuilder(uri) { Port = TermGateway.DefaultPort }.Uri : uri;
    }
}
