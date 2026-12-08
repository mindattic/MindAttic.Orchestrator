namespace MindAttic.Orchestrator.FrontendStress.Verbs;

public sealed class ReportVerb : IVerb
{
    public string Name => "report";
    public string Summary => "write the comparison from a results folder";

    public int Run(StressOptions options, TextWriter output) => VerbStub.NotBuilt(this, output);
}
