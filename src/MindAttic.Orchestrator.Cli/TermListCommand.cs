using System.ComponentModel;
using System.Text.Json;
using MindAttic.Orchestrator.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary><c>orchestrator term list [--json]</c> (M.ORCH-T4625): every headless CLI on this machine, each under its own TermHost,
/// read from the session registry (<see cref="TermSessions"/>), which needs no frontend, no UiHost and no daemon running. It is how
/// to check that CLIs outlive every UI: close all four frontends and the list is the same.</summary>
internal sealed class TermListCommand : Command<TermListCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--json")]
        [Description("One JSON array of the session records instead of the table.")]
        public bool Json { get; init; }
    }

    private static readonly JsonSerializerOptions JsonOut = new() { WriteIndented = true };

    public override int Execute(CommandContext context, Settings settings)
    {
        var live = TermSessions.Enumerate(null, out var complete);
        if (settings.Json)
        {
            Console.Out.WriteLine(JsonSerializer.Serialize(live, JsonOut));
            return complete ? 0 : 3;
        }
        if (live.Count == 0) AnsiConsole.MarkupLine("[grey]No headless CLI is running on this machine.[/]");
        else
        {
            var table = new Table().AddColumns("Id", "Repo", "Login", "State", "Size", "Host pid", "Started");
            foreach (var s in live)
                table.AddRow(
                    Markup.Escape(s.Id.Length > 12 ? s.Id[..12] : s.Id),
                    Markup.Escape(s.Repo ?? s.Title ?? ""),
                    Markup.Escape(s.Login ?? s.Account ?? ""),
                    Markup.Escape(s.ExitCode is { } code ? $"{s.State} ({code})" : s.State),
                    $"{s.Cols}x{s.Rows}",
                    s.HostPid.ToString(),
                    s.StartedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
            AnsiConsole.Write(table);
            AnsiConsole.MarkupLine($"[grey]{live.Count} headless CLI(s), each under its own TermHost; any frontend attaches to them through UiHost /term.[/]");
        }
        if (!complete) { AnsiConsole.MarkupLine("[yellow]A session record couldn't be read just now; the list may be short.[/]"); return 3; }
        return 0;
    }
}
