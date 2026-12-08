namespace MindAttic.Orchestrator.FrontendStress.Verbs;

public sealed class MeshLatencyVerb : IVerb
{
    public string Name => "mesh-latency";
    public string Summary => "time a mesh peer's change reaching each frontend";

    public int Run(StressOptions options, TextWriter output) => VerbStub.NotBuilt(this, output);
}
