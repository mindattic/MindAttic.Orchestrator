using System.ComponentModel;
using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Mesh;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator mesh restore-epoch [--bump]</c> (M.ORCH-T2631): shows the shared database's restore epoch; <c>--bump</c>, the
/// restore runbook's step right after a restore, raises it, so every claim made before the restore is fenced until its holder
/// claims it again (<see cref="MeshClaims.BumpEpoch"/>). Exit 1: not in a mesh; 3: the shared database didn't answer or its schema
/// is behind.
/// </summary>
internal sealed class MeshRestoreEpochCommand : Command<MeshRestoreEpochCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--bump")]
        [Description("Raise the restore epoch (run once after restoring the shared database).")]
        public bool Bump { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (MeshClaims.For(Ctx.Settings) is not { } mesh)
        {
            AnsiConsole.MarkupLine($"[red]This machine isn't in a mesh: no {Markup.Escape(MeshConfig.FilePath)} (setup-node.ps1 makes it).[/]");
            return 1;
        }
        try
        {
            if (settings.Bump)
            {
                var epoch = mesh.BumpEpoch();
                AnsiConsole.MarkupLine($"[green]Restore epoch is now {epoch}.[/] Every claim made before it is fenced until its holder claims it again; " +
                    "each machine's daemon does that on its next pass for the work still running there.");
                return 0;
            }
            var (current, changed) = mesh.Epoch();
            AnsiConsole.MarkupLine(changed is { } at
                ? $"Restore epoch {current}, bumped {at.ToLocalTime():yyyy-MM-dd HH:mm}."
                : $"Restore epoch {current}: never bumped.");
            return 0;
        }
        catch (SqlException ex) { AnsiConsole.MarkupLine($"[red]The shared database didn't answer: {Markup.Escape(ex.Message)}[/]"); return 3; }
        catch (MeshSchemaException ex) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]"); return 3; }
    }
}
