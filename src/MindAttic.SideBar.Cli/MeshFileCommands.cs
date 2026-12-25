using System.ComponentModel;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary><c>orchestrator mesh send &lt;machine&gt; &lt;file&gt;</c> (M.ORCH-T5189): sends a file over the machine's mesh link, through
/// this machine's gateway (<c>POST /mesh/send</c>), into its mesh inbox. Exit 0 sent, 1 bad arguments, 2 the roster names no such
/// machine, 3 it can't be reached (no other file would get there now either), 4 this file couldn't be read or wasn't kept.</summary>
internal sealed class MeshSendCommand : Command<MeshSendCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<machine>")]
        public string Machine { get; init; } = "";

        [CommandArgument(1, "<file>")]
        public string File { get; init; } = "";

        [CommandOption("--timeout <minutes>")]
        [Description("Minutes the transfer may take before it stops, to be resumed by the next send; MeshDeployTimeoutMinutes when left out.")]
        public int? TimeoutMinutes { get; init; }

        public override ValidationResult Validate() =>
            TimeoutMinutes is < 1 ? ValidationResult.Error("--timeout is at least 1 minute.") : ValidationResult.Success();
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var file = Path.GetFullPath(settings.File);
        if (!File.Exists(file)) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(file)} doesn't exist.[/]"); return 1; }
        var timeout = TimeSpan.FromMinutes(settings.TimeoutMinutes ?? Math.Max(1, Ctx.Settings.MeshDeployTimeoutMinutes));
        if (GatewayClient.LocalRemote() is not { } local) { AnsiConsole.MarkupLine("[red]This machine's gateway isn't running.[/]"); return Exit(MeshSendOutcome.Unreachable); }
        using var gateway = new GatewayClient(local);
        var (outcome, why) = gateway.SendFileAsync(settings.Machine, file, timeout, CancellationToken.None).GetAwaiter().GetResult();
        var name = Path.GetFileName(file);
        AnsiConsole.MarkupLine(outcome == MeshSendOutcome.Sent
            ? $"[green]{Markup.Escape($"{name} sent to {settings.Machine}.")}[/]"
            : $"[red]{Markup.Escape($"{name} not sent to {settings.Machine}: {why}")}[/]");
        return Exit(outcome);
    }

    internal static int Exit(MeshSendOutcome outcome) => outcome switch
    {
        MeshSendOutcome.Sent => 0,
        MeshSendOutcome.UnknownMachine => 2,
        MeshSendOutcome.Unreachable => 3,
        _ => 4,
    };
}

/// <summary><c>orchestrator mesh collect &lt;folder&gt;</c> (M.ORCH-T5189): moves every file other machines sent here out of this node's
/// mesh inbox into a folder, a newer one replacing one of the same name. Exit 0 also when there was none, 4 when one couldn't be moved.</summary>
internal sealed class MeshCollectCommand : Command<MeshCollectCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<folder>")]
        public string Folder { get; init; } = "";
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var folder = Path.GetFullPath(settings.Folder);
        var (moved, failed) = FileTransfer.Collect(Path.Combine(TermGateway.DefaultDirectory, FileTransfer.InboxFolder), folder);
        foreach (var file in moved) AnsiConsole.WriteLine(file);
        foreach (var problem in failed) AnsiConsole.MarkupLine($"[red]{Markup.Escape(problem)}[/]");
        AnsiConsole.WriteLine($"{moved.Count} file(s) collected.");
        return failed.Count == 0 ? 0 : 4;
    }
}
