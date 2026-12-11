using System.ComponentModel;
using System.Text.Json;
using MindAttic.Orchestrator;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Dashboard.Unattended;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary><c>orchestrator unattended</c> (M.ORCH-T3876): each login's unattended state, its cutoffs, its work and queue and its
/// CLIs' /allocate, as the dashboard's unattended slice has them.</summary>
internal sealed class UnattendedCommand : Command<UnattendedCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--json")]
        [Description("Write the slice as JSON.")]
        public bool Json { get; init; }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var store = Ctx.Store();
        var now = DateTime.UtcNow;
        var pids = (CliRoster.Read(store.Db)?.Clis ?? []).ToDictionary(c => c.SessionId, c => c.Pid, StringComparer.OrdinalIgnoreCase);
        var options = OrchestratorOptions.Load(store);
        var read = UnattendedModel.Read(store, options.WorkspaceRoot,
            session => pids.TryGetValue(session, out var pid) ? Ctx.LoginOfCli(pid)?.Email : null, now) with
        {
            Paces = LoginScope.Paces(new StatusAggregator(options, store, new RateLimitStatusWriter(), Ctx.Lease(store)).Refresh()),
        };
        var slice = UnattendedModel.Of(read, now);
        if (settings.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(slice, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
            return 0;
        }
        foreach (var line in UnattendedModel.Lines(slice)) AnsiConsole.MarkupLine(Markup.Escape(line));
        return 0;
    }
}
