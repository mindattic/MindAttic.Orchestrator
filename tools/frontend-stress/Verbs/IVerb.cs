namespace MindAttic.Orchestrator.FrontendStress.Verbs;

public interface IVerb
{
    string Name { get; }
    string Summary { get; }

    /// <summary>The process exit code.</summary>
    int Run(StressOptions options, TextWriter output);
}

public static class VerbStub
{
    public const int NotBuiltExitCode = 3;

    public static int NotBuilt(IVerb verb, TextWriter output)
    {
        output.WriteLine($"{verb.Name}: not built yet");
        return NotBuiltExitCode;
    }
}
