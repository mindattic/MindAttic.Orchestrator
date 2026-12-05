using System.ComponentModel;
using MindAttic.Orchestrator;
using MindAttic.Orchestrator.Sessions;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator restart &lt;session|pid|repo&gt;</c> (M.ORCH-T2842): restarts a running Claude CLI where it is, as <c>move</c>
/// does but keeping its login: its Launcher tab gets a restart-resume with <c>"reason":"restart"</c> and no <c>configDir</c> or
/// <c>billing</c>, ends the CLI at its next idle point and starts <c>claude --resume</c> on the same session and login.
/// </summary>
internal sealed class RestartCommand : Command<RestartCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<SESSION|PID|REPO>")]
        [Description("The CLI to restart: its session id, its claude.exe process id or its Launcher tab's (orchestrator clis lists them), or the repo (folder) it runs in.")]
        public string Target { get; init; } = "";
    }

    /// <summary>The restart and the Launcher tabs it sees; tests point both elsewhere (never the real tabs).</summary>
    internal static Func<(AccountMove Move, IReadOnlyList<HostSession> Hosts)>? Override { get; set; }

    public override int Execute(CommandContext context, Settings settings)
    {
        var (move, hosts) = Override?.Invoke() ?? (AccountMove.Default(), new HostSessionScanner(OrchestratorOptions.Load()).Scan());
        var now = DateTime.UtcNow;
        var found = AccountMove.Find(move.Live(hosts, now), settings.Target);
        if (found.Count == 0)
        {
            AnsiConsole.MarkupLine($"[red]No live Claude CLI is {Markup.Escape(settings.Target)}: orchestrator clis lists them.[/]");
            return 1;
        }
        if (found.Count > 1)
        {
            AnsiConsole.MarkupLine($"[red]{found.Count} Claude CLIs run in {Markup.Escape(settings.Target)}: name one by its pid ({string.Join(", ", found.Select(c => c.Pid))}).[/]");
            return 1;
        }
        var result = move.RestartAsync(found[0], now).GetAwaiter().GetResult();
        AnsiConsole.MarkupLine(result.Ok ? Markup.Escape(result.Message) : $"[red]{Markup.Escape(result.Message)}[/]");
        return result.Ok ? 0 : 1;
    }
}
