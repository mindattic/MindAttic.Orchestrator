using MindAttic.Orchestrator.FrontendStress;
using MindAttic.Orchestrator.FrontendStress.Load;
using MindAttic.Orchestrator.FrontendStress.Verbs;

// Each verb is its own file under Verbs/; a task that builds one fills that file and leaves this one alone (M.ORCH-T4180).
IVerb[] verbs =
[
    new PlanVerb(), new LoadVerb(), new SampleVerb(), new MeasureVerb(),
    new RunVerb(), new SoakVerb(), new MeshLatencyVerb(), new ReportVerb(),
    new FakeCli(), new ChatDriver(),
];

var output = Console.Out;
var verb = args.Length > 0 ? verbs.FirstOrDefault(v => string.Equals(v.Name, args[0], StringComparison.OrdinalIgnoreCase)) : null;
if (verb is null)
{
    Usage();
    return args.Length == 0 || args[0] is "--help" or "-h" or "-?" ? 0 : 2;
}

if (!StressOptions.TryLoad(args[1..], out var options, out var error))
{
    Console.Error.WriteLine($"frontend-stress {verb.Name}: {error}");
    return 2;
}
if (options.Help)
{
    Usage();
    return 0;
}
return verb.Run(options, output);

void Usage()
{
    output.WriteLine("frontend-stress <verb> [options]");
    output.WriteLine();
    foreach (var v in verbs) output.WriteLine($"  {v.Name,-14} {v.Summary}");
    output.WriteLine();
    output.WriteLine($"Options (each overrides {StressOptions.SettingsFileName}):");
    foreach (var (option, help) in StressOptions.OptionHelp) output.WriteLine($"  {option,-26} {help}");
}
