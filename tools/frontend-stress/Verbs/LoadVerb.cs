using MindAttic.Orchestrator.FrontendStress.Load;

namespace MindAttic.Orchestrator.FrontendStress.Verbs;

/// <summary>Prints the fake CLIs a load of --clis would be and starts none: the contract's cmd.cli.new takes a Launcher
/// provider key and no command line or tab name, and the harness starts no TermHost behind UiHost (M.ORCH-T4264).</summary>
public sealed class LoadVerb : IVerb
{
    public string Name => "load";
    public string Summary => "start the fake CLIs and chats on the hosts";

    public int Run(StressOptions options, TextWriter output)
    {
        var count = options.Clis ?? options.CliCounts.Max();
        output.WriteLine($"load: {count} fake CLIs, each a TermHost session running");
        for (var i = 1; i <= count; i++) output.WriteLine($"  {CliLoad.CommandLine(options, i, options.BytesPerSecondPerCli)}");
        output.WriteLine();
        output.WriteLine("load: none was started. cmd.cli.new takes a provider key, not a command line or a tab name, so no contract");
        output.WriteLine("command can start these; the harness starts no TermHost behind UiHost. See M.ORCH-T4264.");
        return VerbStub.NotBuiltExitCode;
    }
}
