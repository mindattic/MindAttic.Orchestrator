using System.ComponentModel;
using System.Text.Json;
using MindAttic.SideBar.Foreman;
using MindAttic.SideBar.Settings;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary><c>orchestrator foreman</c> (M.ORCH-T5553): prints the <c>foreman</c> row the daemon's <see cref="ForemanLoop"/> writes. It
/// only reads; the mode is the <see cref="OrchestratorSettings.ForemanMode"/> setting.</summary>
internal sealed class ForemanCommand : Command<ForemanCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--json")]
        [Description("Write the row as JSON.")]
        public bool Json { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var store = new JsonStore();
        ForemanStatus status = new();
        if (store.Has(ForemanLoop.StateName) && !store.TryLoad(ForemanLoop.StateName, out status))
        {
            Console.Error.WriteLine("The foreman row couldn't be read.");
            return 1;
        }
        if (settings.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(status, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
            return 0;
        }
        var set = ForemanModes.Normalize(store.LoadSettings().ForemanMode) ?? ForemanModes.Off;
        AnsiConsole.MarkupLine($"Foreman: [bold]{Markup.Escape(set)}[/]" + (status.AtUtc == default ? "; it has never run here"
            : $"; last pass {Markup.Escape(status.AtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"))}" + (status.Mode == set ? "" : $" in {Markup.Escape(status.Mode)}")));
        if (status.Clis.Count > 0)
        {
            var table = new Table().Border(TableBorder.Rounded).AddColumns("Repo", "Session", "Pid", "State", "Idle since", "Next", "Why", "Last prompt");
            foreach (var c in status.Clis)
                table.AddRow(Markup.Escape(c.Repo ?? ""), Markup.Escape(c.Session), c.Pid?.ToString() ?? "", c.State,
                    c.IdleSinceUtc?.ToLocalTime().ToString("HH:mm:ss") ?? "", Markup.Escape(c.NextTicket ?? ""), Markup.Escape(c.Why ?? c.Reason ?? ""),
                    c.PromptedUtc is { } at ? Markup.Escape($"{at.ToLocalTime():HH:mm:ss} {c.Result}") : "");
            AnsiConsole.Write(table);
        }
        foreach (var p in MindAttic.SideBar.Sessions.ParkedClis.All())
            AnsiConsole.MarkupLine(Markup.Escape($"Parked: {p.Title} on {p.Login ?? "the global login"} since {p.ParkedUtc.ToLocalTime():yyyy-MM-dd HH:mm} (session {p.SessionId}); a click on its sidebar row resumes it"));
        if (status.Reviews.Count > 0)
        {
            // M.ORCH-T5559: each repo's last review.
            var table = new Table().Border(TableBorder.Rounded).AddColumns("Repo", "Reviewed", "Result", "Judged", "Problem");
            foreach (var r in status.Reviews)
                table.AddRow(Markup.Escape(r.Repo), r.AtUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "", r.AtUtc is null ? "" : Markup.Escape(ForemanReview.InWords(r)),
                    r.JudgedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "", Markup.Escape(r.Problem ?? ""));
            AnsiConsole.Write(table);
        }
        if (status.IdleSecondsByReason.Count > 0)
            AnsiConsole.MarkupLine(Markup.Escape($"Idle past the limit on {status.Day:yyyy-MM-dd}: {TimeSpan.FromSeconds(status.IdleSeconds).TotalMinutes:0} min over every CLI (" +
                string.Join(", ", status.IdleSecondsByReason.OrderByDescending(r => r.Value).Select(r => $"{r.Key} {r.Value / 60:0}")) + ")"));
        return 0;
    }
}
