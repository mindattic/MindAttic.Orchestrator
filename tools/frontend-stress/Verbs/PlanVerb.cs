using System.Globalization;
using MindAttic.Orchestrator.FrontendStress.Drive;

namespace MindAttic.Orchestrator.FrontendStress.Verbs;

/// <summary>Prints what a run would do and starts nothing.</summary>
public sealed class PlanVerb : IVerb
{
    public string Name => "plan";
    public string Summary => "print the matrix a run would cover, and start nothing";

    public int Run(StressOptions options, TextWriter output)
    {
        var inv = CultureInfo.InvariantCulture;
        output.WriteLine($"settings: {options.SettingsPath ?? "built-in defaults (no settings file)"}");
        output.WriteLine();

        output.WriteLine("frontends");
        foreach (var frontend in options.Frontends)
        {
            var exe = StressOptions.ExePath(frontend);
            output.WriteLine($"  {frontend.Name,-10} {exe}{(File.Exists(exe) ? "" : "  (not installed: not measured)")}");
            output.WriteLine($"  {"",-10} driven through {Frontends.Describe(frontend)}");
        }
        output.WriteLine($"  {Frontends.Platform}; each is driven by key events and evaluated script only.");
        output.WriteLine();

        var runSeconds = options.SettleSeconds + options.MeasureSeconds;
        var samples = (long)Math.Floor(options.MeasureSeconds / options.SampleSeconds);
        output.WriteLine("each run");
        output.WriteLine(string.Create(inv, $"  settle {options.SettleSeconds}s, measure {options.MeasureSeconds}s, a sample every {options.SampleSeconds}s ({samples} samples), {options.Repeats} repeats"));
        output.WriteLine(string.Create(inv, $"  fails past: memory growth {options.Thresholds.LeakMbPerHour} MB/hour, echo {options.Thresholds.EchoMs} ms, stall {options.Thresholds.StallMs} ms"));
        output.WriteLine();

        output.WriteLine("matrix");
        output.WriteLine($"  {"frontend",-10} {"scenario",-12} {"CLIs",5} {"bytes/s each",13} {"bytes/s total",14} {"repeats",8} {"seconds",9}");
        var runs = 0L;
        foreach (var frontend in options.Frontends)
            foreach (var scenario in options.Scenarios)
                foreach (var count in options.CountsOf(scenario))
                {
                    var bytes = options.BytesOf(scenario);
                    var seconds = runSeconds * options.Repeats;
                    runs += options.Repeats;
                    output.WriteLine(string.Create(inv, $"  {frontend.Name,-10} {scenario.Name,-12} {count,5} {bytes,13} {count * bytes,14} {options.Repeats,8} {seconds,9}"));
                }
        output.WriteLine();
        output.WriteLine(string.Create(inv, $"run:  {runs} runs, {Duration(runs * runSeconds)} of load, frontends one at a time"));
        output.WriteLine(string.Create(inv, $"soak: {options.SoakHours} hours for each of {options.Frontends.Count} frontends, {Duration(options.SoakHours * 3600 * options.Frontends.Count)} in all"));
        output.WriteLine();

        var folder = options.ResultsFolder(DateTime.UtcNow);
        output.WriteLine("results");
        foreach (var frontend in options.Frontends)
            output.WriteLine($"  {Path.Combine(folder, frontend.Name)}");
        output.WriteLine();
        output.WriteLine("plan only: nothing was started and nothing was written.");
        return 0;
    }

    static string Duration(double seconds)
    {
        var span = TimeSpan.FromSeconds(seconds);
        return string.Create(CultureInfo.InvariantCulture, $"{(long)span.TotalHours}h {span.Minutes:00}m {span.Seconds:00}s");
    }
}
