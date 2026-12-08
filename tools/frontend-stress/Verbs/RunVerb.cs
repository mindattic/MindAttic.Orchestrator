namespace MindAttic.Orchestrator.FrontendStress.Verbs;

public sealed class RunVerb : IVerb
{
    public string Name => "run";
    public string Summary => "run the whole matrix";

    public int Run(StressOptions options, TextWriter output) => VerbStub.NotBuilt(this, output);
}
