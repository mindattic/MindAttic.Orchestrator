using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary><c>orchestrator db admin bootstrap</c> (M.ORCH-T3219): makes or resets mindattic-01's provisioning login and keeps
/// it sealed here as Vault Databases entry <see cref="RemoteSqlAdmin.EntryName"/>; the password is never shown.</summary>
internal sealed class DbAdminBootstrapCommand : Command<DbAdminBootstrapCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--server <NAME>")]
        [Description("The server's overlay machine name, reached with the overlay's ssh as root.")]
        [DefaultValue(RemoteSqlAdmin.DefaultServer)]
        public string Server { get; init; } = RemoteSqlAdmin.DefaultServer;

        [CommandOption("--host <ADDRESS>")]
        [Description("The address the entry connects to.")]
        [DefaultValue(RemoteSqlAdmin.DefaultHost)]
        public string Host { get; init; } = RemoteSqlAdmin.DefaultHost;

        [CommandOption("--port <PORT>")]
        [Description("SQL Server's port there.")]
        [DefaultValue(RemoteSqlAdmin.DefaultPort)]
        public int Port { get; init; } = RemoteSqlAdmin.DefaultPort;
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (!GatewayRemotes.IsValidName(settings.Server)) { AnsiConsole.MarkupLine("[red]--server isn't an overlay machine name.[/]"); return 2; }
        var overlay = MeshOverlays.Current;
        if (overlay.SshStart("root", settings.Server.Trim(), "true") is null) { AnsiConsole.MarkupLine($"[red]The mesh overlay ({overlay.Kind}) isn't installed here.[/]"); return 1; }
        AnsiConsole.MarkupLine("Approve the overlay's SSH browser check if one opens.");
        var (ok, message) = RemoteSqlAdmin.Bootstrap(settings.Server.Trim(), settings.Host, settings.Port, Ctx.Settings.MeshDbCredentialChars,
            (server, script, stdin) => OverlaySsh(overlay, server, script, stdin), VaultDatabasesFile.Default, RemoteSqlAdmin.SealedFile,
            log: line => AnsiConsole.MarkupLine(Markup.Escape(line)));
        AnsiConsole.MarkupLine(ok ? $"[green]{Markup.Escape(message)}[/]" : $"[red]{Markup.Escape(message)}[/]");
        return ok ? 0 : 1;
    }

    /// <summary>Runs <paramref name="script"/> as root on <paramref name="server"/> through the overlay's ssh, the script on the
    /// command line (base64, no secret in it) and <paramref name="stdin"/> written to its standard input only.</summary>
    private static (int ExitCode, string Output) OverlaySsh(IMeshOverlay overlay, string server, string script, string stdin)
    {
        var b64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(script));
        var psi = overlay.SshStart("root", server, $"bash -c \"$(echo {b64} | base64 -d)\"");
        if (psi is null) return (1, "the mesh overlay isn't installed here");
        psi.RedirectStandardInput = psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        try
        {
            using var p = Process.Start(psi);
            if (p is null) return (1, "the overlay's ssh didn't start");
            var output = new System.Text.StringBuilder();
            p.OutputDataReceived += (_, e) => { if (e.Data is { } d) lock (output) output.AppendLine(d); };
            p.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not { } d) return;
                lock (output) output.AppendLine(d);
                if (d.Contains("https://", StringComparison.Ordinal)) Console.Error.WriteLine(d);
            };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            p.StandardInput.Write(stdin);
            p.StandardInput.Close();
            p.WaitForExit();
            lock (output) return (p.ExitCode, output.ToString());
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return (1, ex.Message); }
    }
}

/// <summary><c>orchestrator db admin check</c> (M.ORCH-T3219): connects as the provisioner and prints the server's version and the
/// login's server roles, and the user databases it can't enter (M.ORCH-T3238).</summary>
internal sealed class DbAdminCheckCommand : Command<DbAdminCheckCommand.Settings>
{
    public sealed class Settings : CommandSettings { }

    public override int Execute(CommandContext context, Settings settings)
    {
        var (sql, problem) = RemoteSqlAdmin.Sql(connectTimeoutSeconds: Ctx.Settings.MeshConnectTimeoutSeconds);
        if (sql is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(problem ?? "")}[/]"); return 1; }
        try
        {
            var (ok, lines) = RemoteSqlAdmin.Check(sql);
            foreach (var line in lines) AnsiConsole.MarkupLine(Markup.Escape(line));
            return ok ? 0 : 1;
        }
        catch (SqlException ex) { AnsiConsole.MarkupLine($"[red]The server refused {RemoteSqlAdmin.Login}: {Markup.Escape(ex.Message)}[/]"); return 3; }
    }
}

/// <summary><c>orchestrator db provision &lt;app&gt;</c> (M.ORCH-T3225): makes or resets the app's login on mindattic-01 as the
/// provisioner, db_owner in only the named databases, and keeps its password sealed here behind one Vault Databases entry per
/// ConnectionStrings name; the password is never shown. On a mesh node (M.ORCH-T3226) every paired peer must answer first, the
/// entries are recorded in mesh_databases as kind remote on mindattic-01 and each peer is handed the credential, or it is all undone.
/// Once <c>MeshHubMachine</c> names a hub (M.ORCH-T5176), only the hub provisions and it hands the login to no one.</summary>
internal sealed class DbProvisionCommand : Command<DbProvisionCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<APP>")]
        [Description("The app; its login is app_<app>.")]
        public string App { get; init; } = "";

        [CommandOption("--database <NAME>")]
        [Description("A database the login is db_owner in; repeat for more. It is taken out of every other database.")]
        public string[] Databases { get; init; } = [];

        [CommandOption("--entry <NAME=DATABASE>")]
        [Description("A Vault Databases entry (the app's ConnectionStrings name) and the database it opens; repeat for more. Default: one entry per database, named after it.")]
        public string[] Entries { get; init; } = [];

        [CommandOption("--create-databases <PREFIX>")]
        [Description("Grant CREATE ANY DATABASE, for an app that makes its own databases named <PREFIX>...; without it the grant is revoked.")]
        public string? CreateDatabases { get; init; }

        [CommandOption("--host <ADDRESS>")]
        [Description("The address the entries connect to.")]
        [DefaultValue(RemoteSqlAdmin.DefaultHost)]
        public string Host { get; init; } = RemoteSqlAdmin.DefaultHost;

        [CommandOption("--port <PORT>")]
        [Description("SQL Server's port there.")]
        [DefaultValue(RemoteSqlAdmin.DefaultPort)]
        public int Port { get; init; } = RemoteSqlAdmin.DefaultPort;
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (!AppLogins.IsValidApp(settings.App)) { AnsiConsole.MarkupLine("[red]The app name must be 1 to 60 letters, digits, - or _.[/]"); return 2; }
        var entries = new List<(string Name, string Database)>();
        foreach (var value in settings.Entries)
        {
            if (AppLogins.ParseEntry(value) is not { } e) { AnsiConsole.MarkupLine($"[red]--entry {Markup.Escape(value)} isn't NAME=DATABASE.[/]"); return 2; }
            entries.Add(e);
        }
        var mesh = MeshConfig.Load();
        var hub = MeshHubOptions.From(Ctx.Settings);
        if (SpokeLogins.ProvisionRefusal(hub, mesh?.Machine ?? Environment.MachineName) is { } refusal) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(refusal)}[/]"); return 1; }
        var (sql, problem) = RemoteSqlAdmin.Sql(connectTimeoutSeconds: Ctx.Settings.MeshConnectTimeoutSeconds);
        if (sql is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(problem ?? "")}[/]"); return 1; }
        var app = settings.App.Trim();
        if (mesh is not { } config)
        {
            var (made, said) = AppLogins.Provision(app, settings.Databases, entries, settings.CreateDatabases, settings.Host, settings.Port,
                Ctx.Settings.MeshDbCredentialChars, sql, VaultDatabasesFile.Default, AppLogins.SealedFile(app));
            foreach (var line in said) AnsiConsole.MarkupLine(made ? Markup.Escape(line) : $"[red]{Markup.Escape(line)}[/]");
            if (made) AnsiConsole.MarkupLine("[yellow]This machine isn't in a mesh: nothing was recorded in mesh_databases or handed to other nodes.[/]");
            return made ? 0 : 1;
        }

        var store = Ctx.Store();
        var peers = store.LoadSettings().Gateway.Remotes
            .Where(r => GatewayRemotes.IsMeshPeer(r) && !string.Equals(r.Name, config.Machine, StringComparison.OrdinalIgnoreCase))
            .Select(r => r.Name).ToList();
        var clients = new Dictionary<string, GatewayClient>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var (ok, lines) = AppLogins.ProvisionEverywhere(app, settings.Databases, entries, settings.CreateDatabases, settings.Host, settings.Port,
                Ctx.Settings.MeshDbCredentialChars, peers,
                peer =>
                {
                    if (GatewayRemotes.Find(store.LoadSettings().Gateway, peer) is not { } remote || !GatewayRemotes.IsMeshPeer(remote)) return "it's no longer a paired mesh peer here";
                    var client = clients[peer] = new GatewayClient(remote, () => GatewayRemotes.Find(store.LoadSettings().Gateway, remote.Name),
                        () => MeshJoin.NoteRefused(store, remote.Name));
                    var listing = client.ListAsync(CancellationToken.None).GetAwaiter().GetResult();
                    return listing.Online ? null : listing.Problem ?? "offline";
                },
                (name, db) => new MeshDatabases(config, Ctx.Settings.MeshConnectTimeoutSeconds).Upsert(name, db, AppLogins.RemoteKind, RemoteSqlAdmin.DefaultServer),
                (peer, credential) => clients[peer].DeliverDbCredentialAsync(credential, CancellationToken.None).GetAwaiter().GetResult(),
                sql, VaultDatabasesFile.Default, AppLogins.SealedFile(app), hub: hub, machine: config.Machine);
            foreach (var line in lines) AnsiConsole.MarkupLine(ok ? Markup.Escape(line) : $"[red]{Markup.Escape(line)}[/]");
            return ok ? 0 : 1;
        }
        finally
        {
            foreach (var client in clients.Values) client.Dispose();
        }
    }
}
