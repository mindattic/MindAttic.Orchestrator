using System.ComponentModel;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Settings;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary><c>orchestrator db logins</c> (M.ORCH-T3227): audits the app_* and mesh_* logins on mindattic-01 as the provisioner,
/// then opens each Vault Databases entry on this node. Exit 1 when a login is flagged or an entry fails to open. On a spoke
/// (M.ORCH-T5176) it reads no server: every entry pointing at another machine is a finding (exit 1). <c>--revoke-spoke</c> prints on
/// the hub the steps that take the app logins back, and on the spoke itself removes its entries and sealed files.</summary>
internal sealed class DbLoginsCommand : Command<DbLoginsCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--revoke-spoke <MACHINE>")]
        [Description("Take back the app logins handed to this spoke. On the hub: print the T-SQL and commands, changing nothing. On the spoke: remove its app entries and sealed passwords. (Run on a spoke without this, db logins flags every entry that points at another machine.)")]
        public string? RevokeSpoke { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var machine = MeshConfig.Load()?.Machine ?? Environment.MachineName;
        var hub = MeshHubOptions.From(Ctx.Settings);
        if (settings.RevokeSpoke is { } spoke) return Revoke(spoke.Trim(), machine, hub);
        if (hub.IsSpoke(machine)) return Spoke(machine);
        var (sql, problem) = RemoteSqlAdmin.Sql(connectTimeoutSeconds: Ctx.Settings.MeshConnectTimeoutSeconds);
        if (sql is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(problem ?? "")}[/]"); return 1; }
        var registry = VaultDatabasesFile.Default;
        var ok = true;
        try
        {
            var (auditOk, lines) = DbLoginsAudit.Audit(sql, machine, registry);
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

    private static int Spoke(string machine)
    {
        var registry = VaultDatabasesFile.Default;
        var addresses = SpokeLogins.LocalAddresses();
        var findings = SpokeLogins.Findings(registry, machine, addresses);
        AnsiConsole.MarkupLine("[bold]Vault Databases entries on this spoke[/]");
        foreach (var f in findings) AnsiConsole.MarkupLine($"[red]FLAG: {Markup.Escape(f)}[/]");
        if (findings.Count == 0) AnsiConsole.MarkupLine("None points at another machine.");
        else AnsiConsole.MarkupLine(Markup.Escape($"Remove the app logins with: orchestrator db logins --revoke-spoke {machine}"));
        var (ok, probe) = DbLoginsAudit.Probe(registry, DbLoginsAudit.OpenReal, connectTimeoutSeconds: Ctx.Settings.MeshConnectTimeoutSeconds,
            include: e => SpokeLogins.IsHere(e.Host, machine, addresses));
        foreach (var l in probe) AnsiConsole.MarkupLine(l.Contains(": failed") ? $"[red]{Markup.Escape(l)}[/]" : Markup.Escape(l));
        return ok && findings.Count == 0 ? 0 : 1;
    }

    /// <summary>Plain console lines: Spectre would wrap the T-SQL at the window's width.</summary>
    private static int Revoke(string spoke, string machine, MeshHubOptions hub)
    {
        if (spoke.Length == 0) { Console.Error.WriteLine("Name the spoke."); return 2; }
        if (hub.HubMachine is null) { Console.Error.WriteLine("No hub is named (the MeshHubMachine setting), so there are no spokes."); return 1; }
        if (hub.IsHub(spoke)) { Console.Error.WriteLine($"{spoke} is the hub: it keeps its logins."); return 2; }
        var registry = VaultDatabasesFile.Default;
        if (hub.IsHub(machine))
        {
            Func<string, IReadOnlyList<string>>? databasesOf = null;
            if (RemoteSqlAdmin.Sql(connectTimeoutSeconds: Ctx.Settings.MeshConnectTimeoutSeconds).Sql is { } sql)
                try
                {
                    var logins = DbLoginsAudit.Read(sql);
                    databasesOf = login => [.. logins.Where(l => string.Equals(l.Name, login, StringComparison.OrdinalIgnoreCase)).SelectMany(l => l.Databases).Select(d => d.Database)];
                }
                catch (SqlException ex) { Console.Error.WriteLine($"The server wasn't read: {ex.Message}"); }
            foreach (var line in SpokeLogins.HubSteps(spoke, SpokeLogins.Known(registry), databasesOf)) Console.WriteLine(line);
            return 0;
        }
        if (!string.Equals(spoke, machine, StringComparison.OrdinalIgnoreCase)) { Console.Error.WriteLine($"Run this on the hub ({hub.HubMachine}) or on {spoke}."); return 2; }
        if (!hub.IsSpoke(machine)) { Console.Error.WriteLine($"{machine} still reads SQL itself (MeshStoreAccess isn't hub); nothing was removed."); return 1; }
        try
        {
            var folder = Path.GetDirectoryName(MeshConfig.FilePath)!;
            var handed = SpokeLogins.Handed(registry, folder, machine, SpokeLogins.LocalAddresses());
            if (handed.Count == 0) { Console.WriteLine("No app login is kept here."); return 0; }
            foreach (var line in SpokeLogins.Remove(registry, handed, folder)) Console.WriteLine(line);
            Console.WriteLine($"The logins still exist on the server ({string.Join(", ", handed.Select(l => l.Name))}). To drop them, on {hub.HubMachine} run: orchestrator db logins --revoke-spoke {machine}");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine($"Stopped partway, so run it again: {ex.Message}");
            return 3;
        }
    }
}
