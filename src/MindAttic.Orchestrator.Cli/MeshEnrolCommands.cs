using System.Security.Cryptography.X509Certificates;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator mesh invite [--found]</c> (M.ORCH-T3780, docs/electron/mesh-transport.md section 4): makes a one-time join code
/// on this issuer node, live for <c>MeshJoinCodeMinutes</c> and burned after <c>MeshJoinCodeAttempts</c> wrong tries, and shows it
/// once. A node holding the mesh root but no issuer certificate makes its own issuer first; <c>--found</c> founds a mesh here when
/// there is neither. Exit 1 when this node can't issue.
/// </summary>
internal sealed class MeshInviteCommand : Command<MeshInviteCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--found")]
        [System.ComponentModel.Description("Found a new mesh on this machine (its root key sealed here) when it holds no issuer or root yet.")]
        public bool Found { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var now = DateTimeOffset.UtcNow;
        if (MeshEnrol.Issuer(settings.Found, now, out var problem) is not { } issuer)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(problem!)}[/]");
            return 1;
        }
        issuer.Dispose();
        var s = Ctx.Settings;
        var code = new JoinCodes(JoinCodes.DefaultFile).Issue(now, TimeSpan.FromMinutes(s.MeshJoinCodeMinutes), s.MeshJoinCodeAttempts);
        AnsiConsole.MarkupLine("Join code (shown once, good for one machine):");
        AnsiConsole.MarkupLine($"  [bold]{Markup.Escape(code.Text)}[/]");
        AnsiConsole.MarkupLine($"[grey]Live until {code.Expires.ToLocalTime():HH:mm}. On the new machine run: orchestrator mesh join <code> --via {Markup.Escape(Environment.MachineName)}[/]");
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
            AnsiConsole.MarkupLine("[grey]Check each is yours, then: orchestrator mesh approve <key> (or --refuse).[/]");
            return 0;
        }
        var key = settings.Key.Trim();
        if (settings.Refuse)
        {
            if (!enrolment.Refuse(key, Environment.UserName)) { AnsiConsole.MarkupLine($"[red]No join {Markup.Escape(key)} is waiting.[/]"); return 2; }
            AnsiConsole.MarkupLine($"Refused {Markup.Escape(key)}.");
            return 0;
        }
        using var issuer = MeshEnrol.Issuer(found: false, now, out var problem);
        if (issuer is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(problem!)}[/]"); return 1; }
        if (!File.Exists(MeshCa.RootCertFile)) { AnsiConsole.MarkupLine($"[red]No mesh root certificate at {Markup.Escape(MeshCa.RootCertFile)}.[/]"); return 1; }
        using var root = X509CertificateLoader.LoadCertificateFromFile(MeshCa.RootCertFile);
        var (grant, refused) = enrolment.Approve(key, issuer, [issuer], root, [Environment.MachineName],
            TimeSpan.FromDays(Ctx.Settings.MeshNodeCertDays), Environment.UserName, now);
        if (grant is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(refused ?? "refused")}[/]"); return 2; }
        AnsiConsole.MarkupLine($"[green]Approved[/] {Markup.Escape(grant.Certificate.GetNameInfo(X509NameType.SimpleName, false))} until {grant.Certificate.NotAfter:yyyy-MM-dd}; it collects its certificate on its next ask.");
        return 0;
    }
}

/// <summary>
/// <c>orchestrator mesh enrol submit|collect --from &lt;address&gt; --chain &lt;hash&gt;</c> (M.ORCH-T3780): the gateway's
/// <c>/mesh/enrol</c> runs it with the body on standard input; it prints one line of JSON and exits as <see cref="EnrolWire"/> says.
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
        if (settings.Step == "collect") answer = EnrolWire.Collect(body, enrolment, now);
        else if (settings.Step == "submit" && settings.Chain.Length == 64 && settings.Chain.All(char.IsAsciiHexDigit))
            answer = EnrolWire.Submit(body, Convert.FromHexString(settings.Chain), settings.From, new JoinCodes(JoinCodes.DefaultFile), enrolment, now);
        else answer = (EnrolWire.Refused, """{"error":"bad enrol step"}""");
        Console.WriteLine(answer.Json);
        return answer.Exit;
    }
}

/// <summary>This node's issuer, and the joiner's side of <c>orchestrator mesh join &lt;code&gt; --via &lt;host&gt;</c> (M.ORCH-T3780).</summary>
internal static class MeshEnrol
{
    /// <summary>This node's issuer certificate with its key: the one kept here, else one made from the mesh root on this machine,
    /// else, with <paramref name="found"/>, a new mesh founded here. Null with why when it can't issue.</summary>
    public static X509Certificate2? Issuer(bool found, DateTimeOffset now, out string? problem)
    {
        problem = null;
        if (MeshCa.LoadIssuer(MeshCa.IssuerKeyFile, MeshCa.IssuerCertFile) is { } issuer) return issuer;
        var root = MeshCa.LoadRoot(MeshCa.RootKeyFile, MeshCa.RootCertFile);
        if (root is null && found && !File.Exists(MeshCa.RootKeyFile)) root = MeshCa.Found(MeshCa.RootKeyFile, MeshCa.RootCertFile, now);
        if (root is null)
        {
            problem = "This machine can't issue join codes: it holds no mesh issuer or root. Run orchestrator mesh invite on an issuer node, or --found to found a mesh here.";
            return null;
        }
        using (root)
        {
            var key = NodeKeys.Create();
            issuer = MeshCa.CreateIssuer(root, key, Environment.MachineName, now);
            MeshCa.SaveIssuer(issuer, key, MeshCa.IssuerKeyFile, MeshCa.IssuerCertFile);
            return issuer;
        }
    }

    /// <summary>Joins the mesh through the issuer's gateway at <paramref name="via"/> with <paramref name="code"/>, waiting for a
    /// person to approve it there. Exit 0 joined, 1 bad input, 2 refused or the issuer couldn't be trusted, 3 it didn't answer.</summary>
    public static int Join(string code, string via, TimeSpan timeout)
    {
        if (JoinCodes.Normalize(code) is not { } normalized) { AnsiConsole.MarkupLine("[red]That isn't a join code: it's 8 words from orchestrator mesh invite.[/]"); return 1; }
        if (via.Equals("rendezvous", StringComparison.OrdinalIgnoreCase))
        {
            AnsiConsole.MarkupLine("[red]Joining through the rendezvous isn't available yet: use --via <the issuer's host name or address>.[/]");
            return 1;
        }
        if (!Uri.TryCreate(via.Contains("://", StringComparison.Ordinal) ? via : $"https://{via}", UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            AnsiConsole.MarkupLine("[red]--via takes the issuer's host name or address, optionally with :port.[/]");
            return 1;
        }
        if (uri.IsDefaultPort) uri = new UriBuilder(uri) { Port = TermGateway.DefaultPort }.Uri;
        using var key = NodeKeys.LoadOrCreate(NodeKeys.NodeKeyFile);
        using var client = new EnrolClient(uri, timeout);
        try
        {
            var (answer, problem) = client.SubmitAsync(normalized, key, Environment.MachineName, Environment.UserName,
                Environment.OSVersion.VersionString, CancellationToken.None).GetAwaiter().GetResult();
            if (answer is null) { AnsiConsole.MarkupLine($"[red]The join was refused: {Markup.Escape(problem ?? "")}[/]"); return 2; }
            AnsiConsole.MarkupLine($"Waiting for approval on {Markup.Escape(uri.Host)}: run [bold]orchestrator mesh approve {Markup.Escape(answer.Id)}[/] there (until {answer.Expires.ToLocalTime():HH:mm}).");
            while (true)
            {
                var (state, grant, trouble) = client.CollectAsync(answer.Id, key, CancellationToken.None).GetAwaiter().GetResult();
                if (trouble is not null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(trouble)}[/]"); return 2; }
                if (state == PendingJoin.Approved && grant is not null)
                {
                    if (EnrolWire.Check(grant, key, DateTimeOffset.UtcNow) is { } bad) { AnsiConsole.MarkupLine($"[red]The certificate the issuer sent doesn't check out: {Markup.Escape(bad)}[/]"); return 2; }
                    EnrolWire.Keep(grant, EnrolWire.NodeCertFile, EnrolWire.ChainFile, MeshCa.RootCertFile, EnrolWire.PeersFile);
                    AnsiConsole.MarkupLine($"[green]Joined[/] mesh {Markup.Escape(MeshCa.MeshId(grant.Root))} as {Markup.Escape(NodeKeys.NodeId(key)[..8])}, certified until {grant.Certificate.NotAfter:yyyy-MM-dd}.");
                    return 0;
                }
                if (state != PendingJoin.Pending) { AnsiConsole.MarkupLine($"[red]The join was {Markup.Escape(state ?? "refused")} on {Markup.Escape(uri.Host)}.[/]"); return 2; }
                Thread.Sleep(TimeSpan.FromSeconds(3));
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(uri.Host)} didn't answer: {Markup.Escape(ex.Message)}[/]");
            return 3;
        }
    }
}
