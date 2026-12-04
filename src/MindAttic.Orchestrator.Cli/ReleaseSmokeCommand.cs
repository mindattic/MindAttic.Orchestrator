using MindAttic.Orchestrator;
using MindAttic.Orchestrator.Release;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator release smoke [--json]</c> (M.ORCH-T2756): the release gate's smoke run against this machine's installed build
/// (<see cref="ReleaseSmoke"/>): one line per check, ok or failed with why. Exit 0 when all five pass, 2 naming the first that failed.
/// </summary>
internal sealed class ReleaseSmokeCommand : AsyncCommand<ReleaseSmokeCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--json")]
        [System.ComponentModel.Description("Print each check's result as JSON instead of lines.")]
        public bool Json { get; init; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        var s = Ctx.Settings;
        var root = s.WorkspaceRoot is { Length: > 0 } r ? r : new OrchestratorOptions().WorkspaceRoot;
        var results = await ReleaseSmoke.RunAsync(ReleaseSmoke.Checks(root), TimeSpan.FromSeconds(Math.Max(1, s.ReleaseSmokeTimeoutSeconds)));
        var failed = ReleaseSmoke.FirstFailure(results);
        if (settings.Json)
        {
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
            {
                ok = failed is null,
                failed = failed?.Check,
                checks = results.Select(x => new { check = x.Check, ok = x.Ok, detail = x.Detail }),
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        else
        {
            foreach (var x in results)
                AnsiConsole.MarkupLine($"{(x.Ok ? "[green]ok[/]    " : "[red]failed[/]")} {x.Check,-9} {Markup.Escape(x.Detail)}");
            if (failed is not null) AnsiConsole.MarkupLine($"[red]Smoke run failed: {Markup.Escape(failed.Check)} ({Markup.Escape(failed.Detail)}).[/]");
        }
        return failed is null ? 0 : 2;
    }
}
