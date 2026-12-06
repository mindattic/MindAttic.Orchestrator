using System.ComponentModel;
using MindAttic.Orchestrator.Settings;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary><c>orchestrator db</c> (M.ORCH-T658): where the orchestrator's data is kept, and moving it between
/// data/orchestrator.db (SQLite) and its SQL Server database.</summary>
internal sealed class DbStatusCommand : Command<DbStatusCommand.Settings>
{
    public sealed class Settings : CommandSettings { }

    public override int Execute(CommandContext context, Settings settings)
    {
        var db = new OrchestratorDb(OrchestratorDb.LivePath);
        var connection = OrchestratorServer.Configured();
        AnsiConsole.MarkupLine(connection is null
            ? $"[bold]SQLite[/]: everything is in {Markup.Escape(db.Path)}. Run [blue]orchestrator db migrate[/] to move the orchestrator's data to SQL Server."
            : $"[bold]SQL Server[/]: the orchestrator's data is in {Markup.Escape(new OrchestratorServer(connection).Describe())}; " +
              $"{Markup.Escape(db.LocalPath)} keeps this machine's leases, marks and session states, and {Markup.Escape(db.Path)} a copy of the settings, assignments and saved state for the hooks.");
        try
        {
            var table = new Table().Border(TableBorder.Rounded).AddColumn("Table").AddColumn("SQL Server", c => c.RightAligned()).AddColumn("orchestrator.db", c => c.RightAligned());
            foreach (var (name, server, local) in OrchestratorMigration.Counts(db, connection))
                table.AddRow(name, server?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "–", local.ToString(System.Globalization.CultureInfo.InvariantCulture));
            AnsiConsole.Write(table);
            return 0;
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or IOException or InvalidOperationException)
        {
            AnsiConsole.MarkupLine($"[red]Couldn't read the row counts: {Markup.Escape(ex.Message)}[/]");
            return 2;
        }
    }
}

internal sealed class DbMigrateCommand : Command<DbMigrateCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--server <NAME>")]
        [Description("The SQL Server instance (default: localhost, the full instance beside the Prose database).")]
        [DefaultValue("localhost")]
        public string Server { get; init; } = "localhost";

        [CommandOption("--database <NAME>")]
        [Description("The database to keep it in (created when it isn't there).")]
        [DefaultValue(OrchestratorServer.DefaultDatabase)]
        public string Database { get; init; } = OrchestratorServer.DefaultDatabase;

        [CommandOption("--connection <STRING>")]
        [Description("A full connection string, instead of --server and --database.")]
        public string? Connection { get; init; }

        [CommandOption("--replace")]
        [Description("Copy over a SQL Server database that already holds data.")]
        public bool Replace { get; init; }

        [CommandOption("--mesh")]
        [Description("The mesh's server, in this node's own database (MindAttic.Orchestrator.<machine>), with its mesh login; database.json keeps the string without the password.")]
        public bool Mesh { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        string connection, saved;
        if (settings.Mesh)
        {
            if (settings.Connection is not null)
            {
                AnsiConsole.MarkupLine("[red]--mesh and --connection name different targets; give one.[/]");
                return 2;
            }
            if (MindAttic.Orchestrator.Mesh.MeshConfig.Load() is not { } mesh)
            {
                AnsiConsole.MarkupLine($"[red]This machine isn't in a mesh: no {Markup.Escape(MindAttic.Orchestrator.Mesh.MeshConfig.FilePath)}.[/]");
                return 2;
            }
            try
            {
                if (OrchestratorServer.ForMesh(mesh) is not { } target)
                {
                    AnsiConsole.MarkupLine($"[red]The mesh login's password isn't sealed in {Markup.Escape(MindAttic.Orchestrator.Mesh.MeshSqlLogin.FilePath)} for this user; run [blue]orchestrator mesh seal-password[/] first.[/]");
                    return 2;
                }
                (connection, saved) = target;
            }
            catch (ArgumentException ex)
            {
                AnsiConsole.MarkupLine($"[red]The mesh's connection string can't be read: {Markup.Escape(ex.Message)}[/]");
                return 2;
            }
        }
        else saved = connection = settings.Connection ?? OrchestratorServer.DefaultConnection(settings.Server, settings.Database);
        try { _ = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connection); }
        catch (ArgumentException ex)
        {
            // A malformed --connection is a bad option, not a crash: said in one line and never echoed, since it may hold
            // a password (M.ORCH-T716). The builder's message names only the keyword or index it stopped at.
            AnsiConsole.MarkupLine($"[red]--connection isn't a valid SQL Server connection string: {Markup.Escape(ex.Message)}[/]");
            return 2;
        }
        var db = new OrchestratorDb(OrchestratorDb.LivePath);
        try
        {
            var copied = Move(db, connection, saved, settings.Replace);
            foreach (var c in copied) AnsiConsole.MarkupLine($"  {c.Table,-14} {c.Rows,7} rows");
            AnsiConsole.MarkupLine($"[green]The orchestrator's data is in {Markup.Escape(new OrchestratorServer(connection).Describe())} now[/]; every process uses it within seconds. " +
                $"{Markup.Escape(db.Path)} keeps this machine's state and the hooks' copy. [blue]orchestrator db back[/] returns it all to SQLite.");
            return 0;
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or IOException or InvalidOperationException)
        {
            AnsiConsole.MarkupLine($"[red]Not moved: {Markup.Escape(ex.Message)}[/]");
            return 2;
        }
    }

    /// <summary>Copies <paramref name="db"/> into the SQL Server database <paramref name="connection"/> names and switches this machine
    /// to it, database.json keeping <paramref name="saved"/>; also what <c>orchestrator db cutover</c> runs (M.ORCH-T3299).</summary>
    internal static IReadOnlyList<OrchestratorMigration.Copied> Move(OrchestratorDb db, string connection, string saved, bool replace)
    {
        // Held for the copy: no daemon, dashboard or CLI writes the file between its rows being read and SQL Server taking over.
        var copied = db.HoldingWrites(() =>
        {
            var tables = OrchestratorMigration.ToServer(db, connection, replace, configure: false);
            OrchestratorServer.Configure(saved);
            return tables;
        });
        // Cleared once the hold is let go: its own write lock would otherwise wait on the hold's (M.ORCH-T2301).
        OrchestratorMigration.ClearServerOwned(db);
        db.SyncMirror();
        return copied;
    }
}

internal sealed class DbBackCommand : Command<DbBackCommand.Settings>
{
    public sealed class Settings : CommandSettings { }

    public override int Execute(CommandContext context, Settings settings)
    {
        var db = new OrchestratorDb(OrchestratorDb.LivePath);
        if (OrchestratorServer.Configured() is not { } connection)
        {
            AnsiConsole.MarkupLine($"Everything is in {Markup.Escape(db.Path)} already.");
            return 0;
        }
        try
        {
            foreach (var c in OrchestratorMigration.ToSqlite(db, connection)) AnsiConsole.MarkupLine($"  {c.Table,-14} {c.Rows,7} rows");
            AnsiConsole.MarkupLine($"[green]Everything is in {Markup.Escape(db.Path)} again[/]; the SQL Server database is left as it was.");
            return 0;
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or IOException or InvalidOperationException)
        {
            AnsiConsole.MarkupLine($"[red]Not moved back: {Markup.Escape(ex.Message)}[/]");
            return 2;
        }
    }
}

/// <summary><c>orchestrator db local-check</c> (M.ORCH-T3230): what on this machine still opens a local database (sessions on
/// MSSQLSERVER and running LocalDB instances, ConnectionStrings__* variables, Vault Databases entries and database.json naming
/// one); names only. Exit 0 only when nothing is found, 1 otherwise.</summary>
internal sealed class DbLocalCheckCommand : Command<DbLocalCheckCommand.Settings>
{
    public sealed class Settings : CommandSettings { }

    public override int Execute(CommandContext context, Settings settings)
    {
        var found = MindAttic.Orchestrator.Setup.LocalSqlCheck.ForThisMachine().Run();
        if (found.Count == 0)
        {
            AnsiConsole.MarkupLine("[green]Nothing on this machine opens a local database.[/]");
            return 0;
        }
        var table = new Table().Border(TableBorder.Rounded).AddColumn("Where").AddColumn("What");
        foreach (var f in found) table.AddRow(Markup.Escape(f.Source), Markup.Escape(f.Detail));
        AnsiConsole.Write(table);
        AnsiConsole.MarkupLine($"[red]{found.Count} still open a local database.[/]");
        return 1;
    }
}
