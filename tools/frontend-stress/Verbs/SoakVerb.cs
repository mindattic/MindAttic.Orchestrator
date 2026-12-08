namespace MindAttic.Orchestrator.FrontendStress.Verbs;

public sealed class SoakVerb : IVerb
{
    public string Name => "soak";
    public string Summary => "hold one load for the soak hours and watch for growth";

    public int Run(StressOptions options, TextWriter output) => VerbStub.NotBuilt(this, output);
}
