using System.Globalization;
using System.Text.Json;
using MindAttic.Orchestrator.FrontendStress.Drive;
using MindAttic.Orchestrator.FrontendStress.Sampling;

namespace MindAttic.Orchestrator.FrontendStress.Verbs;

/// <summary>
/// The whole matrix (M.ORCH-T4273): for each scenario and each of its CLI counts, the load verb starts that many fake CLIs at the
/// scenario's byte rate (none for idle), then each frontend in turn is started <c>repeats</c> times on its own throwaway profile,
/// left <c>settleSeconds</c>, and sampled every <c>sampleSeconds</c> for <c>measureSeconds</c> with its tree rooted at the process
/// the harness started (<see cref="Sampler.Launched"/>), so the person's own window of the same frontend is never counted. Then
/// it is ended and the load stopped. Rows go to results\&lt;utc&gt;\&lt;scenario&gt;-&lt;clis&gt;\&lt;frontend&gt;\r&lt;n&gt;.jsonl and each
/// step's medians to run.json, which the report verb reads. A frontend that isn't installed is "not comparable", not a failure.
/// </summary>
public sealed class RunVerb : IVerb
{
    public const string RunFileName = "run.json";

    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    public string Name => "run";
    public string Summary => "run the whole matrix";

    /// <summary>One frontend at one scenario and CLI count: the medians over its repeats, null when it couldn't be measured.</summary>
    public sealed record StepResult(string Scenario, int Clis, long BytesPerSecondPerCli, string Frontend, int Repeats,
        double? PrivateMb, double? WorkingSetMb, double? CpuCores, double? Handles, double? Threads, string? Note);

    public int Run(StressOptions options, TextWriter output)
    {
        if (!OperatingSystem.IsWindows())
        {
            output.WriteLine("run: the comparison is on Windows; nothing was run.");
            return 2;
        }
        return RunAsync(options, output).GetAwaiter().GetResult();
    }

    static async Task<int> RunAsync(StressOptions options, TextWriter output)
    {
        var folder = options.ResultsFolder(DateTime.UtcNow);
        Directory.CreateDirectory(folder);
        var results = new List<StepResult>();
        var given = Environment.GetCommandLineArgs().Skip(2).ToList();
        foreach (var scenario in options.Scenarios)
        {
            var bytes = scenario.BytesPerSecondPerCli ?? options.BytesPerSecondPerCli;
            foreach (var clis in scenario.CliCounts ?? options.CliCounts)
            {
                var step = $"{scenario.Name}-{clis.ToString(CultureInfo.InvariantCulture)}";
                output.WriteLine($"run: {step} ({bytes.ToString(CultureInfo.InvariantCulture)} bytes a second a CLI)");
                if (clis > 0 && !Load(given, clis, bytes, stop: false, output))
                {
                    output.WriteLine($"run: {step}: the load didn't start; skipped.");
                    Load(given, clis, bytes, stop: true, output);
                    continue;
                }
                try
                {
                    foreach (var frontend in options.Frontends)
                        results.Add(await MeasureAsync(options, output, Path.Combine(folder, step, frontend.Name), scenario.Name, clis, bytes, frontend));
                }
                finally
                {
                    if (clis > 0) Load(given, clis, bytes, stop: true, output);
                }
                File.WriteAllText(Path.Combine(folder, RunFileName), JsonSerializer.Serialize(results, Json));
            }
        }
        output.WriteLine($"run: {results.Count.ToString(CultureInfo.InvariantCulture)} step(s) written to {Path.Combine(folder, RunFileName)}");
        return results.Any(r => r.Note is null) ? 0 : 1;
    }

    /// <summary>Starts or stops the load verb's fake CLIs with this run's own options and the step's count and rate.</summary>
    static bool Load(List<string> given, int clis, long bytes, bool stop, TextWriter output)
    {
        List<string> args = [.. given, "--clis", clis.ToString(CultureInfo.InvariantCulture), "--bytes-per-second", bytes.ToString(CultureInfo.InvariantCulture)];
        if (stop) args.Add("--stop");
        if (!StressOptions.TryLoad(args, out var loadOptions, out var error))
        {
            output.WriteLine($"run: load options: {error}");
            return false;
        }
        return new LoadVerb().Run(loadOptions, output) == 0;
    }

    static async Task<StepResult> MeasureAsync(StressOptions options, TextWriter output, string folder, string scenario, int clis, long bytes,
        FrontendOptions frontend)
    {
        Directory.CreateDirectory(folder);
        var rows = new List<SampleRow>();
        var done = 0;
        string? note = null;
        for (var repeat = 1; repeat <= options.Repeats; repeat++)
        {
            using var launched = FrontendLauncher.Start(frontend, options, output);
            if (launched is null)
            {
                note = "not comparable: not installed or not started";
                break;
            }
            await Task.Delay(TimeSpan.FromSeconds(options.SettleSeconds));
            var sampler = new Sampler([frontend], options.Hosts)
            {
                Launched = new Dictionary<string, (int, string)>(StringComparer.OrdinalIgnoreCase) { [frontend.Name] = (launched.Process.Id, launched.ProfileFolder) },
            };
            sampler.Prime();
            var mine = new List<SampleRow>();
            var count = Math.Max(1, (int)Math.Floor(options.MeasureSeconds / options.SampleSeconds));
            for (var i = 0; i < count; i++)
            {
                await Task.Delay(TimeSpan.FromSeconds(options.SampleSeconds));
                mine.AddRange(sampler.Sample());
            }
            await File.WriteAllLinesAsync(Path.Combine(folder, $"r{repeat.ToString(CultureInfo.InvariantCulture)}.jsonl"),
                mine.Select(row => JsonSerializer.Serialize(row, Json).ReplaceLineEndings(" ")));
            var own = mine.Where(row => row.Group == Sampler.Frontend).ToList();
            if (own.Count == 0) note = "its process ended before it was sampled";
            else
            {
                rows.AddRange(own);
                done++;
            }
        }
        if (done == 0)
            return new(scenario, clis, bytes, frontend.Name, 0, null, null, null, null, null, note ?? "not measured");
        return new(scenario, clis, bytes, frontend.Name, done,
            Median(rows.Select(r => r.PrivateBytes / 1048576.0)), Median(rows.Select(r => r.WorkingSet / 1048576.0)),
            Median(rows.Select(r => r.Cpu)), Median(rows.Select(r => (double)r.Handles)), Median(rows.Select(r => (double)r.Threads)), null);
    }

    static double? Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        if (sorted.Count == 0) return null;
        var mid = sorted.Count / 2;
        return Math.Round(sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2, 3);
    }
}
