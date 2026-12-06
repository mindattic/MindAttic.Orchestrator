using System.ComponentModel;
using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary><c>orchestrator db host-store</c> (M.ORCH-T3220): as the provisioner, makes <c>MindAttic.Orchestrator.&lt;machine&gt;</c>
/// on mindattic-01 (files under OrchestratorRemoteDataPath) and makes <c>mesh_&lt;machine&gt;</c> db_owner of it; safe to rerun.</summary>
internal sealed class DbHostStoreCommand : Command<DbHostStoreCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--machine <NAME>")]
        [Description("The node whose store to make; default this machine's mesh name.")]
        public string? Machine { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var machine = (settings.Machine ?? MeshConfig.Load()?.Machine ?? Environment.MachineName).Trim();
        if (!GatewayRemotes.IsValidName(machine)) { AnsiConsole.MarkupLine("[red]--machine isn't a machine name.[/]"); return 2; }
        var (sql, problem) = RemoteSqlAdmin.Sql(connectTimeoutSeconds: Ctx.Settings.MeshConnectTimeoutSeconds);
        if (sql is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(problem ?? "")}[/]"); return 1; }
        try
        {
            var (ok, message) = RemoteSqlAdmin.HostStore(sql, machine, Ctx.Settings.OrchestratorRemoteDataPath);
            AnsiConsole.MarkupLine(ok ? $"[green]{Markup.Escape(message)}[/]" : $"[red]{Markup.Escape(message)}[/]");
            return ok ? 0 : 1;
        }
        catch (SqlException ex) { AnsiConsole.MarkupLine($"[red]The server refused {RemoteSqlAdmin.Login}: {Markup.Escape(ex.Message)}[/]"); return 3; }
    }
}
