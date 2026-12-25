using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Setup;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator mesh handshake &lt;node&gt;|--here --app &lt;repo&gt;[,...] --commit &lt;sha&gt;[,...] [--timeout s] [--json]</c>
/// (M.ORCH-T2755): waits up to <c>MeshHandshakeTimeoutSeconds</c> (Vault; <c>--timeout</c> overrides) until the node's daemon
/// answers, it speaks mesh protocol 2 on a schema-10 shared database (M.ORCH-T3031), its gateway answers, its dashboard runs in an interactive desktop session (M.ORCH-T2817), <c>mesh doctor</c> passes for it and its <c>mesh_builds</c> rows show each app's expected commit
/// (<see cref="MeshHandshake"/>). A node kept here by its link address alone is checked over its link, never by its mesh_members
/// row's pin (M.ORCH-T4563). On a spoke the members, builds, clock and schema version come from the hub, no SQL opened for them
/// (M.ORCH-T5664). Exit 0 when all pass, 2 naming the first that failed, 1 on bad arguments or no mesh here.
/// </summary>
internal sealed class MeshHandshakeCommand : Command<MeshHandshakeCommand.Settings>
{
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(5);

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[NODE]")]
        [System.ComponentModel.Description("The mesh node, by its machine or display name.")]
        public string? Node { get; init; }

        [CommandOption("--here")]
        [System.ComponentModel.Description("Handshake this machine (its daemon is also checked directly, and every mesh doctor check counts).")]
        public bool Here { get; init; }

        [CommandOption("--app <REPOS>")]
        [System.ComponentModel.Description("The apps whose build to check, comma-separated (MindAttic.Orchestrator,...).")]
        public string? App { get; init; }

        [CommandOption("--commit <SHAS>")]
        [System.ComponentModel.Description("The expected commit (7+ hex characters) per app, comma-separated in --app's order; one commit applies to every app.")]
        public string? Commit { get; init; }

        [CommandOption("--timeout <SECONDS>")]
        [System.ComponentModel.Description("Seconds to keep trying; the Vault's MeshHandshakeTimeoutSeconds when left out. 0 checks once.")]
        public int? Timeout { get; init; }

        [CommandOption("--json")]
        [System.ComponentModel.Description("Print the result as JSON.")]
        public bool Json { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (settings.Here == settings.Node is { Length: > 0 }) { AnsiConsole.MarkupLine("[red]Name the node, or give --here for this machine (not both).[/]"); return 1; }
        if (Expected(settings.App, settings.Commit) is not { } expected) return 1;
        if (settings.Timeout is < 0) { AnsiConsole.MarkupLine("[red]--timeout is 0 or more seconds.[/]"); return 1; }
        if (MeshConfig.Load() is not { } config) { AnsiConsole.MarkupLine($"[red]This machine isn't in a mesh: no {Markup.Escape(MeshConfig.FilePath)} (setup-node.ps1 makes it).[/]"); return 1; }

        var s = Ctx.Settings;
        var node = settings.Here ? config.Machine : settings.Node!.Trim();
        var store = config.Store(s);
        var builds = MeshBuilds.For(s, config)!;
        var health = MeshDoctor.HttpHealth(TimeSpan.FromSeconds(10));
        var linkHealth = MeshDoctor.LinkHealth(TimeSpan.FromSeconds(10));
        var timeout = TimeSpan.FromSeconds(settings.Timeout ?? s.MeshHandshakeTimeoutSeconds);

        IReadOnlyList<MeshHandshake.Step> Observe()
        {
            MeshMembers.Member? member = null;
            var dbNow = DateTime.UtcNow;
            IReadOnlyList<MeshBuilds.Row> rows = [];
            var schema = false;
            var uiSchema = false;
            string? problem = null;
            try
            {
                member = store.MembersAsync().GetAwaiter().GetResult().FirstOrDefault(m => string.Equals(m.Machine, node, StringComparison.OrdinalIgnoreCase)
                                                           || string.Equals(m.DisplayName, node, StringComparison.OrdinalIgnoreCase));
                if (member is not null) node = member.Machine;
                // The hub's burn answer carries the database's clock, which a spoke has no other read of yet (store.now is M.ORCH-T5606's).
                dbNow = store is HubMeshStore ? store.BurnAsync(MeshClaims.Protocol).GetAwaiter().GetResult().DbNowUtc
                    : new MeshMembers(config, s.MeshConnectTimeoutSeconds).DbNow();
                rows = builds.List();
                var version = store.SchemaVersionAsync().GetAwaiter().GetResult();
                schema = version >= MeshBuilds.SchemaVersion;
                uiSchema = version >= MeshUiState.SchemaVersion;
            }
            catch (SqlException ex) { problem = MeshTls.Explain(ex, config.ConnectionString); }
            catch (Exception ex) when (ex is MeshSchemaException or MeshStoreException) { problem = ex.Message; }
            var gateway = member is null ? null
                : GatewayRemotes.Find(Ctx.Store().LoadSettings().Gateway, member.Machine) is { } kept && GatewayRemotes.IsLinkOnly(kept) ? linkHealth(member)
                : MeshDoctor.HealthOver(s.Gateway.MeshTransport, member, linkHealth, health);
            var facts = new MeshHandshake.Facts(member?.LastSeen, dbNow, settings.Here ? Installer.DaemonRunning() : null, gateway,
                MeshHandshake.DoctorChecksFor(MeshDoctor.Run(new MeshDoctor.Probes(), s), node, settings.Here), schema,
                [.. rows.Where(r => string.Equals(r.Machine, node, StringComparison.OrdinalIgnoreCase))], problem,
                settings.Here ? MindAttic.SideBar.Sessions.DashboardPresence.InInteractiveSession() : gateway?.Dashboard,
                member?.Protocol, uiSchema);
            return MeshHandshake.Evaluate(node, facts, expected, s.MeshPeerStaleSeconds);
        }

        if (!settings.Json && timeout > TimeSpan.Zero) AnsiConsole.MarkupLine($"[grey]Handshaking {Markup.Escape(node)} for up to {timeout.TotalSeconds:0}s...[/]");
        var outcome = MeshHandshake.Wait(Observe, timeout, Poll, () => DateTime.UtcNow, Thread.Sleep);
        var failed = outcome.FirstFailed;

        if (settings.Json)
        {
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
            {
                node, ok = outcome.Ok, timedOut = outcome.TimedOut, attempts = outcome.Attempts, failed = failed?.Name,
                steps = outcome.Steps.Select(st => new { step = st.Name, ok = st.Ok, detail = st.Detail }),
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            return outcome.Ok ? 0 : 2;
        }
        var table = new Table().Border(TableBorder.Rounded).AddColumns("Step", "Result", "Detail");
        foreach (var st in outcome.Steps)
            table.AddRow(Markup.Escape(st.Name), st.Ok ? "[green]ok[/]" : "[red]fail[/]", Markup.Escape(st.Detail));
        AnsiConsole.Write(table);
        if (failed is null) { AnsiConsole.MarkupLine($"[green]Handshake ok:[/] {Markup.Escape(node)}."); return 0; }
        AnsiConsole.MarkupLine($"[red]Handshake failed at {Markup.Escape(failed.Name)}{(outcome.TimedOut && timeout > TimeSpan.Zero ? $" after {timeout.TotalSeconds:0}s" : "")}:[/] {Markup.Escape(failed.Detail)}");
        return 2;
    }

    /// <summary>The (app, commit) pairs <paramref name="apps"/> and <paramref name="commits"/> name, or null (said in red).</summary>
    internal static IReadOnlyList<(string App, string Commit)>? Expected(string? apps, string? commits)
    {
        var a = Split(apps);
        var c = Split(commits);
        if (a.Length == 0 || c.Length == 0) { AnsiConsole.MarkupLine("[red]Give --app <repo>[[,...]] and --commit <sha>[[,...]].[/]"); return null; }
        if (c.Length != 1 && c.Length != a.Length) { AnsiConsole.MarkupLine($"[red]{a.Length} app(s) but {c.Length} commit(s): give one commit, or one per app.[/]"); return null; }
        if (c.FirstOrDefault(x => x.Length < 7 || !x.All(Uri.IsHexDigit)) is { } bad) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(bad)} isn't a commit: 7 or more hex characters.[/]"); return null; }
        return [.. a.Select((app, i) => (app, c.Length == 1 ? c[0] : c[i]))];
    }

    private static string[] Split(string? list) => (list ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}
