namespace MindAttic.Orchestrator.FrontendStress.Verbs;

public sealed class SampleVerb : IVerb
{
    public string Name => "sample";
    public string Summary => "sample one frontend's processes from outside";

    public int Run(StressOptions options, TextWriter output) => VerbStub.NotBuilt(this, output);
}
