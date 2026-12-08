namespace MindAttic.Orchestrator.FrontendStress.Verbs;

public sealed class LoadVerb : IVerb
{
    public string Name => "load";
    public string Summary => "start the fake CLIs and chats on the hosts";

    public int Run(StressOptions options, TextWriter output) => VerbStub.NotBuilt(this, output);
}
