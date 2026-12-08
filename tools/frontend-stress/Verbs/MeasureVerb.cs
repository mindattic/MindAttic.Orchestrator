namespace MindAttic.Orchestrator.FrontendStress.Verbs;

public sealed class MeasureVerb : IVerb
{
    public string Name => "measure";
    public string Summary => "measure one frontend under one load";

    public int Run(StressOptions options, TextWriter output) => VerbStub.NotBuilt(this, output);
}
