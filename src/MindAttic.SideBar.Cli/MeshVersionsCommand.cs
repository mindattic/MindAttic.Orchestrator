using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Mesh;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator mesh versions [--json]</c> (M.ORCH-T2737): every mesh node's build of each core app from <c>mesh_builds</c>, a
/// node per row and an app per column, each cell the short commit and its label; a cell behind its app's target
/// (<see cref="MeshBuilds.Behind"/>) is marked. Each node's OS is the runtime identifier its heartbeat reports on <c>mesh_members</c>
/// (M.ORCH-T4751), "?" for a node or schema older than that. On a spoke the hub answers
/// all of it (M.ORCH-T5664). Exit 1 when this machine isn't in a mesh, 3 when the shared database or the hub can't be read.
/// </summary>
internal sealed class MeshVersionsCommand : Command<MeshVersionsCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--json")]
        [System.ComponentModel.Description("Print the builds as JSON instead of a table.")]
        public bool Json { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (MeshConfig.Load() is not { } config) { AnsiConsole.MarkupLine($"[red]This machine isn't in a mesh: no {Markup.Escape(MeshConfig.FilePath)} (setup-node.ps1 makes it).[/]"); return 1; }
        IReadOnlyList<MeshBuilds.Row> rows;
        Dictionary<string, string?> os;
        var hasBuilds = true;
        try
        {
            var store = config.Store(Ctx.Settings);
            rows = MeshBuilds.For(Ctx.Settings, config)!.List();
            os = store.MembersAsync().GetAwaiter().GetResult()
                .ToDictionary(m => m.Machine, m => m.RuntimeId, StringComparer.OrdinalIgnoreCase);
            if (rows.Count == 0) hasBuilds = store.SchemaVersionAsync().GetAwaiter().GetResult() >= MeshBuilds.SchemaVersion;
        }
        catch (SqlException ex) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(MeshTls.Explain(ex, config.ConnectionString))}[/]"); return 3; }
        catch (Exception ex) when (ex is MeshSchemaException or MeshStoreException) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]"); return 3; }

        var behind = MeshBuilds.Behind(rows).ToHashSet();
        var paths = Paths(rows.Select(r => r.Machine), config.Machine, MeshPaths.Reader(Ctx.Settings));
        if (settings.Json)
        {
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(rows.Select(r => new
            {
                machine = r.Machine, os = os.GetValueOrDefault(r.Machine), app = r.App, commit = r.Commit, label = r.VersionLabel, dirty = r.Dirty,
                publishedAt = r.PublishedUtc, reportedAt = r.ReportedUtc, behind = behind.Contains(r),
                path = paths.GetValueOrDefault(r.Machine)?.Path, latencyMs = paths.GetValueOrDefault(r.Machine)?.LatencyMs,
            }), new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        AnsiConsole.WriteLine(MeshHubOptions.From(Ctx.Settings).Describe(config.Machine));
        if (rows.Count == 0)
        {
            AnsiConsole.MarkupLine(hasBuilds
                ? "No builds reported yet: each node's daemon reports its core apps' .publish.json."
                : $"[yellow]No builds: the shared database is older than schema v{MeshBuilds.SchemaVersion}. {Markup.Escape(MeshSchema.UpdateNotice)}[/]");
            return 0;
        }
        var apps = MeshBuildReport.CoreApps.Concat(rows.Select(r => MeshBuildReport.CoreApp(r.App))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var table = new Table().Border(TableBorder.Rounded).AddColumn("Node").AddColumn("OS").AddColumn("Path");
        foreach (var app in apps) table.AddColumn(Markup.Escape(app.Replace("MindAttic.", "")));
        foreach (var machine in rows.Select(r => r.Machine).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            var cells = new List<string> { Markup.Escape(machine), os.GetValueOrDefault(machine) is { } rid ? Markup.Escape(rid) : "[grey]?[/]", PathCell(paths.GetValueOrDefault(machine)) };
            foreach (var app in apps)
            {
                var row = rows.FirstOrDefault(r => string.Equals(r.Machine, machine, StringComparison.OrdinalIgnoreCase) && string.Equals(MeshBuildReport.CoreApp(r.App), app, StringComparison.OrdinalIgnoreCase));
                cells.Add(row is null ? "[grey]-[/]" : Cell(row, behind.Contains(row)));
            }
            table.AddRow(cells.ToArray());
        }
        AnsiConsole.Write(table);
        if (behind.Count > 0) AnsiConsole.MarkupLine($"[yellow]{behind.Count} build(s) behind their app's newest clean publish.[/]");
        return 0;
    }

    /// <summary>How each node but <paramref name="self"/> is reached under <c>mesh.transport</c> (M.ORCH-T3892), by machine.</summary>
    internal static Dictionary<string, MeshPaths.PeerPath> Paths(IEnumerable<string> machines, string self, Func<string, MeshPaths.PeerPath> reader) =>
        machines.Distinct(StringComparer.OrdinalIgnoreCase).Where(m => !string.Equals(m, self, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(m => m, reader, StringComparer.OrdinalIgnoreCase);

    /// <summary>A node's Path cell: "relay in 42 ms", "unreachable", or "here" for this machine, which has no path.</summary>
    internal static string PathCell(MeshPaths.PeerPath? path) =>
        path is null ? "[grey]here[/]" : path.Path is null ? $"[red]{Markup.Escape(path.Label)}[/]" : Markup.Escape(path.Label);

    private static string Cell(MeshBuilds.Row row, bool isBehind)
    {
        var text = Markup.Escape(row.Commit[..Math.Min(7, row.Commit.Length)] + (row.VersionLabel is { } l ? $" {l}" : "") + (row.Dirty ? " dirty" : ""));
        return isBehind ? $"[yellow]{text} (behind)[/]" : text;
    }
}
