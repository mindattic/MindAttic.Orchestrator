using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator mesh db</c> (M.ORCH-T2718, docs/MESH_OPERATIONS.md "Sharing a node's own database"): a node's own databases,
/// reached by other mesh nodes. The host runs <c>host</c>, <c>grant</c>, <c>revoke</c>; a peer runs <c>connect-string</c>; the
/// peer's gateway runs <c>receive</c>. Exit 1: refused or not ready; 3: the shared or local database didn't answer, or the shared
/// schema is too old.
/// </summary>
internal static class MeshDb
{
    /// <summary>This machine's mesh config, said in red when there is none.</summary>
    public static MeshConfig? Config()
    {
        if (MeshConfig.Load() is { } config) return config;
        AnsiConsole.MarkupLine($"[red]This machine isn't in a mesh: no {Markup.Escape(MeshConfig.FilePath)} (setup-node.ps1 makes it).[/]");
        return null;
    }

    /// <summary>The named database's row, said in red when the schema is older or there's no such name.</summary>
    public static (MeshDatabases.Row? Row, int Exit) Row(MeshDatabases databases, string name, string connection)
    {
        try
        {
            var row = databases.List(requireSchema: true).FirstOrDefault(r => string.Equals(r.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (row is null) AnsiConsole.MarkupLine($"[red]No database named {Markup.Escape(name)} is in mesh_databases: its host runs orchestrator mesh db host first.[/]");
            return (row, row is null ? 1 : 0);
        }
        catch (SqlException ex) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(MeshTls.Explain(ex, connection))}[/]"); return (null, 3); }
        catch (Exception ex) when (ex is MeshSchemaException or MeshStoreException) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]"); return (null, 3); }
    }

    public static MeshDbShare.LocalSql Local(string? instance) =>
        MeshDbShare.Sql(MeshDbShare.LocalConnection(instance, Ctx.Settings.MeshConnectTimeoutSeconds));
}

internal sealed class MeshDbHostCommand : Command<MeshDbHostCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<NAME>")]
        public string Name { get; init; } = "";

        [CommandOption("--database <DB>")]
        [System.ComponentModel.Description("The database's name on this machine's SQL Server.")]
        public string Database { get; init; } = "";

        [CommandOption("--instance <INSTANCE>")]
        [System.ComponentModel.Description("This machine's SQL Server instance (default: localhost).")]
        public string? Instance { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Name) || string.IsNullOrWhiteSpace(settings.Database)) { AnsiConsole.MarkupLine("[red]host <name> --database <db>[/]"); return 2; }
        if (MeshDb.Config() is not { } config) return 1;
        if (MeshOverlays.Current.SelfIpv4() is not { } ip) { AnsiConsole.MarkupLine("[red]The mesh overlay isn't up here (it has no address for this machine): peers reach a hosted database at this machine's overlay address.[/]"); return 1; }
        try
        {
            if (!MeshDbShare.DatabaseExists(MeshDb.Local(settings.Instance), settings.Database.Trim()))
            {
                AnsiConsole.MarkupLine($"[red]There's no database {Markup.Escape(settings.Database)} on this machine's SQL Server{(settings.Instance is { } i ? $" ({Markup.Escape(i)})" : "")}.[/]");
                return 1;
            }
        }
        catch (SqlException ex) { AnsiConsole.MarkupLine($"[red]This machine's SQL Server didn't answer with Windows authentication: {Markup.Escape(ex.Message)}[/]"); return 3; }

        try { MeshDatabases.For(Ctx.Settings, config)!.Upsert(settings.Name, settings.Database, "sqlserver"); }
        catch (SqlException ex) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(MeshTls.Explain(ex, config.ConnectionString))}[/]"); return 3; }
        catch (Exception ex) when (ex is MeshSchemaException or MeshStoreException) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]"); return 3; }
        AnsiConsole.MarkupLine($"[green]Hosting[/] {Markup.Escape(settings.Name.Trim())}: {Markup.Escape(settings.Database.Trim())} on {Markup.Escape(config.Machine)}, reached at {Markup.Escape(ip)} (grants write that address).");

        var firewall = MeshDoctor.Firewall(new MeshDoctor.Probes().SqlListens1433(), new MeshDoctor.Probes().TailscaleAdapterExists(), new MeshDoctor.Probes().FirewallRules());
        var color = firewall.Verdict == MeshDoctor.Verdict.Ok ? "green" : firewall.Verdict == MeshDoctor.Verdict.Warn ? "yellow" : "red";
        AnsiConsole.MarkupLine($"[{color}]Firewall:[/] {Markup.Escape(firewall.Detail)}{(firewall.Fix is { } fix ? " " + Markup.Escape(fix) : "")}");
        return 0;
    }
}

internal sealed class MeshDbGrantCommand : Command<MeshDbGrantCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<NAME>")]
        public string Name { get; init; } = "";

        [CommandArgument(1, "<PEER>")]
        public string Peer { get; init; } = "";

        [CommandOption("--instance <INSTANCE>")]
        [System.ComponentModel.Description("This machine's SQL Server instance (default: localhost).")]
        public string? Instance { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (MeshDb.Config() is not { } config) return 1;
        var (row, exit) = MeshDb.Row(MeshDatabases.For(Ctx.Settings, config)!, settings.Name, config.ConnectionString);
        if (row is null) return exit;
        if (MeshOverlays.Current.SelfIpv4() is not { } ip) { AnsiConsole.MarkupLine("[red]The mesh overlay isn't up here (it has no address for this machine).[/]"); return 1; }

        var store = Ctx.Store();
        GatewayClient? client = null;
        try
        {
            (bool Ok, string Message) result;
            try
            {
                result = MeshDbShare.Grant(row, config.Machine, settings.Peer.Trim(), ip, Ctx.Settings.MeshDbCredentialChars, MeshDb.Local(settings.Instance),
                    peer =>
                    {
                        var remote = GatewayRemotes.Find(store.LoadSettings().Gateway, peer);
                        if (remote is null) return "no mesh machine by that name is known here; orchestrator mesh join pairs them";
                        if (!GatewayRemotes.IsMeshPeer(remote)) return "it's a gateway remote here but not a paired mesh peer";
                        client = new GatewayClient(remote, () => GatewayRemotes.Find(store.LoadSettings().Gateway, remote.Name), () => MeshJoin.NoteRefused(store, remote.Name));
                        var listing = client.ListAsync(CancellationToken.None).GetAwaiter().GetResult();
                        return listing.Online ? null : listing.Problem ?? "offline";
                    },
                    (_, credential) => client!.DeliverDbCredentialAsync(credential, CancellationToken.None).GetAwaiter().GetResult());
            }
            catch (SqlException ex) { AnsiConsole.MarkupLine($"[red]This machine's SQL Server refused the grant: {Markup.Escape(ex.Message)}[/]"); return 3; }
            AnsiConsole.MarkupLine(result.Ok ? $"[green]{Markup.Escape(result.Message)}[/]" : $"[red]{Markup.Escape(result.Message)}[/]");
            return result.Ok ? 0 : 1;
        }
        finally { client?.Dispose(); }
    }
}

internal sealed class MeshDbRevokeCommand : Command<MeshDbRevokeCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<NAME>")]
        public string Name { get; init; } = "";

        [CommandArgument(1, "<PEER>")]
        public string Peer { get; init; } = "";

        [CommandOption("--instance <INSTANCE>")]
        [System.ComponentModel.Description("This machine's SQL Server instance (default: localhost).")]
        public string? Instance { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (MeshDb.Config() is not { } config) return 1;
        var (row, exit) = MeshDb.Row(MeshDatabases.For(Ctx.Settings, config)!, settings.Name, config.ConnectionString);
        if (row is null) return exit;
        if (!string.Equals(row.HostMachine, config.Machine, StringComparison.OrdinalIgnoreCase))
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(row.Name)} is hosted by {Markup.Escape(row.HostMachine)}, not this machine: only its host revokes it.[/]");
            return 1;
        }
        var login = MeshDbShare.LoginName(settings.Peer, row.Name);
        try { MeshDb.Local(settings.Instance).Execute(MeshDbShare.RevokeSql, new Dictionary<string, object> { ["@login"] = login, ["@db"] = row.DatabaseName }); }
        catch (SqlException ex) { AnsiConsole.MarkupLine($"[red]This machine's SQL Server refused: {Markup.Escape(ex.Message)}[/]"); return 3; }
        AnsiConsole.MarkupLine($"[green]Revoked[/] {Markup.Escape(settings.Peer.Trim())}'s {Markup.Escape(row.Name)}: {Markup.Escape(login)} is gone (its sealed password there now opens nothing).");
        return 0;
    }
}

internal sealed class MeshDbListCommand : Command<MeshDbListCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--instance <INSTANCE>")]
        [System.ComponentModel.Description("This machine's SQL Server instance (default: localhost).")]
        public string? Instance { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (MeshDb.Config() is not { } config) return 1;
        IReadOnlyList<MeshDatabases.Row> rows;
        try { rows = MeshDatabases.For(Ctx.Settings, config)!.List(requireSchema: true); }
        catch (SqlException ex) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(MeshTls.Explain(ex, config.ConnectionString))}[/]"); return 3; }
        catch (Exception ex) when (ex is MeshSchemaException or MeshStoreException) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]"); return 3; }

        IReadOnlyList<string> logins = [];
        string? grantsProblem = null;
        if (rows.Any(r => string.Equals(r.HostMachine, config.Machine, StringComparison.OrdinalIgnoreCase)))
        {
            try { logins = MeshDb.Local(settings.Instance).Query(MeshDbShare.GrantsSql, new Dictionary<string, object>()); }
            catch (SqlException ex) { grantsProblem = ex.Message; }
        }
        var table = new Table().Border(TableBorder.Rounded).AddColumns("Name", "Host", "Database", "Kind", "Granted from here", "Updated (UTC)");
        foreach (var r in rows)
        {
            var mine = string.Equals(r.HostMachine, config.Machine, StringComparison.OrdinalIgnoreCase);
            var peers = mine ? string.Join(", ", logins.Select(l => MeshDbShare.PeerOf(l, r.Name)).OfType<string>()) : "";
            table.AddRow(Markup.Escape(r.Name), Markup.Escape(r.HostMachine), Markup.Escape(r.DatabaseName), Markup.Escape(r.Kind),
                Markup.Escape(mine ? grantsProblem is null ? peers.Length > 0 ? peers : "none" : "?" : ""), r.UpdatedUtc.ToString("yyyy-MM-dd HH:mm"));
        }
        AnsiConsole.Write(table);
        if (grantsProblem is not null) AnsiConsole.MarkupLine($"[yellow]Couldn't read this machine's grants: {Markup.Escape(grantsProblem)}[/]");
        return 0;
    }
}

internal sealed class MeshDbConnectStringCommand : Command<MeshDbConnectStringCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<NAME>")]
        public string Name { get; init; } = "";
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var registry = VaultDatabasesFile.Default;
        string? text;
        try { text = MeshDbShare.RedactedConnection(registry, settings.Name); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(registry.FilePath)} couldn't be read: {Markup.Escape(ex.Message)}[/]");
            return 1;
        }
        if (text is null) { AnsiConsole.MarkupLine($"[red]No database named {Markup.Escape(settings.Name)} in {Markup.Escape(registry.FilePath)}: its host grants it with orchestrator mesh db grant.[/]"); return 1; }
        Console.Out.WriteLine(text);
        return 0;
    }
}

/// <summary><c>orchestrator mesh db receive --from &lt;machine&gt;</c>: the gateway's <c>/mesh/db-credential</c> runs it with the
/// credential's JSON on standard input. Exit 0 kept; 2 refused (not that database's host, or malformed); 3 the shared database
/// didn't answer or its schema is too old. Never prints the password.</summary>
internal sealed class MeshDbReceiveCommand : Command<MeshDbReceiveCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--from <MACHINE>")]
        public string From { get; init; } = "";
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (MeshConfig.Load() is not { } config) { Console.Error.WriteLine("This machine isn't in a mesh."); return 3; }
        if (MeshDbShare.Parse(Console.In.ReadToEnd()) is not { } credential || string.IsNullOrWhiteSpace(settings.From)) { Console.Error.WriteLine("Not a database credential."); return 2; }
        IReadOnlyList<MeshDatabases.Row> rows;
        try { rows = MeshDatabases.For(Ctx.Settings, config)!.List(requireSchema: true); }
        catch (SqlException ex) { Console.Error.WriteLine(MeshTls.Explain(ex, config.ConnectionString)); return 3; }
        catch (Exception ex) when (ex is MeshSchemaException or MeshStoreException) { Console.Error.WriteLine(ex.Message); return 3; }
        string? refusal;
        try { refusal = MeshDbShare.Accept(credential, settings.From.Trim(), config.Machine, rows, VaultDatabasesFile.Default, MeshDbShare.SealedFileFor(credential),
            spoke: MeshHubOptions.From(Ctx.Settings).IsSpoke(config.Machine)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException or LoginTokens.CryptographicFailure)
        {
            Console.Error.WriteLine($"Couldn't keep it here: {ex.GetType().Name}.");
            return 3;
        }
        if (refusal is not null) { Console.Error.WriteLine($"Refused: {refusal}."); return 2; }
        Console.WriteLine($"Kept {credential.Name} from {settings.From.Trim()}.");
        return 0;
    }
}
