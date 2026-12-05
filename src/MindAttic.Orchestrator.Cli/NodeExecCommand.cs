using MindAttic.Orchestrator.Mesh;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary><c>orchestrator node exec &lt;tailnet-name&gt; [--user U] -- &lt;command&gt;</c> (M.ORCH-T2911): runs a PowerShell command on a node
/// over SSH with the mesh install key, like <c>node update</c>, its output streamed here and its exit code returned.</summary>
internal sealed class NodeExecCommand : Command<NodeExecCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<tailnet-name>")]
        public string Name { get; init; } = "";

        [CommandOption("--user <user>")]
        public string? User { get; init; }

        public override ValidationResult Validate()
        {
            if (NodeInstall.ValidateName(Name) is { } badName) return ValidationResult.Error(badName);
            if (User is { } u && NodeInstall.ValidateUser(u) is { } badUser) return ValidationResult.Error(badUser);
            return ValidationResult.Success();
        }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var command = NodeExec.Command(context.Remaining.Raw);
        if (command is null) { AnsiConsole.MarkupLine("[red]Give the PowerShell command to run after --.[/]"); return 1; }

        var keyFile = MeshInstallKey.UnsealToTempFile();
        if (keyFile is null) { AnsiConsole.MarkupLine("[red]This machine has no mesh install key it can open; make it with orchestrator node install-key.[/]"); return 1; }
        try
        {
            var target = NodeInstall.Target(settings.User ?? Environment.UserName, settings.Name);
            MindAttic.Orchestrator.OrchestratorLog.For("Node").Information("node exec on {Target:l}: {Command:l}", target, command);
            var exit = NodeInstall.Run("ssh", NodeExec.Args(keyFile, target, command));
            if (exit == 255) AnsiConsole.MarkupLine($"[red]ssh couldn't get in to {Markup.Escape(target)}; orchestrator node install {Markup.Escape(settings.Name)} --check says why.[/]");
            MindAttic.Orchestrator.OrchestratorLog.For("Node").Information("node exec on {Target:l} exited {Exit}", target, exit);
            return exit;
        }
        finally { File.Delete(keyFile); }
    }
}

/// <summary>The ssh call <c>node exec</c> makes, built here so it can be tested without a node.</summary>
internal static class NodeExec
{
    /// <summary>The words after <c>--</c> as one PowerShell command, or null when there are none.</summary>
    internal static string? Command(IEnumerable<string> raw) =>
        string.Join(' ', raw).Trim() is { Length: > 0 } command ? command : null;

    /// <summary>The command, then its exit code passed on (a cmdlet's failure as 1), encoded so no shell between here and there rewrites it.</summary>
    internal static IReadOnlyList<string> Args(string keyFile, string target, string command) =>
        NodeInstall.SshArgs(keyFile, target, NodeInstall.PowerShell(Script(command)));

    internal static string Script(string command) =>
        $"$ProgressPreference = 'SilentlyContinue'; $global:LASTEXITCODE = 0; {command}\nif (-not $?) {{ if ($LASTEXITCODE) {{ exit $LASTEXITCODE }} exit 1 }}; exit $LASTEXITCODE";
}
