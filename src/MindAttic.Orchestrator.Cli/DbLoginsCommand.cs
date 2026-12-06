using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary><c>orchestrator db logins</c> (M.ORCH-T3227): audits the app_* and mesh_* logins on mindattic-01 as the provisioner,
/// then opens each Vault Databases entry on this node. Exit 1 when a login is flagged or an entry fails to open.</summary>
internal sealed class DbLoginsCommand : Command<DbLoginsCommand.Settings>
{
    /// <summary>No options; a concrete type because Spectre can't build the abstract <see cref="CommandSettings"/> (M.ORCH-T3249).</summary>
    public sealed class Settings : CommandSettings;

    public override int Execute(CommandContext context, Settings settings)
    {
        var (sql, problem) = RemoteSqlAdmin.Sql(connectTimeoutSeconds: Ctx.Settings.MeshConnectTimeoutSeconds);
        if (sql is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(problem ?? "")}[/]"); return 1; }
        var registry = VaultDatabasesFile.Default;
        var ok = true;
        try
        {
            var (auditOk, lines) = DbLoginsAudit.Audit(sql, MeshConfig.Load()?.Machine ?? Environment.MachineName, registry);
            AnsiConsole.MarkupLine("[bold]Logins on the server[/]");
            foreach (var l in lines) AnsiConsole.MarkupLine(l.Contains("FLAG") ? $"[red]{Markup.Escape(l)}[/]" : Markup.Escape(l));
            ok &= auditOk;
        }
        catch (SqlException ex) { AnsiConsole.MarkupLine($"[red]The server refused {RemoteSqlAdmin.Login}: {Markup.Escape(ex.Message)}[/]"); return 3; }
        var (probeOk, probe) = DbLoginsAudit.Probe(registry, DbLoginsAudit.OpenReal, connectTimeoutSeconds: Ctx.Settings.MeshConnectTimeoutSeconds);
        AnsiConsole.MarkupLine("[bold]Vault Databases entries on this node[/]");
        foreach (var l in probe) AnsiConsole.MarkupLine(l.Contains(": failed") ? $"[red]{Markup.Escape(l)}[/]" : Markup.Escape(l));
        return ok && probeOk ? 0 : 1;
    }
}
