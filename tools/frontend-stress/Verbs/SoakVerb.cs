using System.Globalization;
using System.Text.Json;
using MindAttic.Orchestrator.FrontendStress.Drive;
using MindAttic.Orchestrator.FrontendStress.Sampling;

namespace MindAttic.Orchestrator.FrontendStress.Verbs;

/// <summary>
/// One frontend under one steady load for <c>soakHours</c> (M.ORCH-T4274): the first of <c>--frontends</c> is started on a
/// throwaway profile while the load verb's fake CLIs stream (<c>--clis</c>, else the largest of <c>cliCounts</c>), left
/// <c>settleSeconds</c>, then sampled every <c>sampleSeconds</c> with its tree rooted at its own process, each row written to
/// soak.jsonl as it comes. The growth of private memory (MB an hour), handles and threads (an hour) is the slope of a least
/// squares line over the samples, written to soak.json, and memory past thresholds.leakMbPerHour, or the frontend ending
/// before the soak does, fails the soak. The load is stopped and the frontend ended at the end, a failure included.
/// </summary>
public sealed class SoakVerb : IVerb
{
    public const string SoakFileName = "soak.json", RowsFileName = "soak.jsonl";

    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    public string Name => "soak";
    public string Summary => "hold one load for the soak hours and watch for growth";

    public sealed record SoakResult(string Frontend, int Clis, double Hours, int Samples, double? PrivateMbPerHour, double? HandlesPerHour,
        double? ThreadsPerHour, bool Ended, bool Failed, string Why);

    public int Run(StressOptions options, TextWriter output)
    {
        if (!OperatingSystem.IsWindows())
        {
            output.WriteLine("soak: the comparison is on Windows; nothing was run.");
            return 2;
        }
        return RunAsync(options, output).GetAwaiter().GetResult();
    }

    static async Task<int> RunAsync(StressOptions options, TextWriter output)
    {
        var frontend = options.Frontends.FirstOrDefault();
        if (frontend is null)
        {
            output.WriteLine("soak: no frontend to soak.");
            return 2;
        }
        var clis = options.Clis ?? options.CliCounts.DefaultIfEmpty(0).Max();
        var folder = Path.Combine(options.ResultsFolder(DateTime.UtcNow), frontend.Name);
        Directory.CreateDirectory(folder);
        var given = Environment.GetCommandLineArgs().Skip(2).ToList();
        if (clis > 0 && !Load(given, clis, stop: false, output))
        {
            Load(given, clis, stop: true, output);
            output.WriteLine("soak: the load didn't start.");
            return 1;
        }
        var points = new List<(double Hours, SampleRow Row)>();
        var ended = false;
        try
        {
            using var launched = FrontendLauncher.Start(frontend, options, output);
            if (launched is null) return 1;
            await Task.Delay(TimeSpan.FromSeconds(options.SettleSeconds));
            var sampler = new Sampler([frontend], options.Hosts)
            {
                Launched = new Dictionary<string, (int, string)>(StringComparer.OrdinalIgnoreCase) { [frontend.Name] = (launched.Process.Id, launched.ProfileFolder) },
            };
            sampler.Prime();
            var start = DateTime.UtcNow;
            var until = start + TimeSpan.FromHours(options.SoakHours);
            await using var rows = new StreamWriter(Path.Combine(folder, RowsFileName));
            while (DateTime.UtcNow < until)
            {
                await Task.Delay(TimeSpan.FromSeconds(options.SampleSeconds));
                if (launched.Process.HasExited)
                {
                    ended = true;
                    break;
                }
                foreach (var row in sampler.Sample())
                {
                    await rows.WriteLineAsync(JsonSerializer.Serialize(row, Json).ReplaceLineEndings(" "));
                    if (row.Group == Sampler.Frontend) points.Add(((row.Utc - start).TotalHours, row));
                }
            }
        }
        finally
        {
            if (clis > 0) Load(given, clis, stop: true, output);
        }
        var memory = Slope(points.Select(p => (p.Hours, p.Row.PrivateBytes / 1048576.0)));
        var handles = Slope(points.Select(p => (p.Hours, (double)p.Row.Handles)));
        var threads = Slope(points.Select(p => (p.Hours, (double)p.Row.Threads)));
        var leak = options.Thresholds.LeakMbPerHour;
        var failed = ended || memory > leak;
        var why = ended ? "the frontend ended before the soak did"
            : memory > leak ? $"private memory grew {memory:0.0} MB an hour, past thresholds.leakMbPerHour ({leak})"
            : $"private memory grew {memory?.ToString("0.0", CultureInfo.InvariantCulture) ?? "-"} MB an hour, within {leak}";
        var result = new SoakResult(frontend.Name, clis, points.Count > 0 ? Math.Round(points[^1].Hours, 3) : 0, points.Count,
            memory, handles, threads, ended, failed, why);
        File.WriteAllText(Path.Combine(folder, SoakFileName), JsonSerializer.Serialize(result, Json));
        output.WriteLine($"soak: {frontend.Name} at {clis} CLIs: {why}; written to {Path.Combine(folder, SoakFileName)}");
        return failed ? 1 : 0;
    }

    static bool Load(List<string> given, int clis, bool stop, TextWriter output)
    {
        List<string> args = [.. given.Where(a => a != "--stop"), "--clis", clis.ToString(CultureInfo.InvariantCulture)];
        if (stop) args.Add("--stop");
        if (!StressOptions.TryLoad(args, out var loadOptions, out var error))
        {
            output.WriteLine($"soak: load options: {error}");
            return false;
        }
        return new LoadVerb().Run(loadOptions, output) == 0;
    }

    /// <summary>The least squares slope of <paramref name="points"/> (units an hour), rounded; null for fewer than two.</summary>
    static double? Slope(IEnumerable<(double X, double Y)> points)
    {
        var list = points.ToList();
        if (list.Count < 2) return null;
        double mx = list.Average(p => p.X), my = list.Average(p => p.Y);
        double sxx = list.Sum(p => (p.X - mx) * (p.X - mx));
        return sxx <= 0 ? null : Math.Round(list.Sum(p => (p.X - mx) * (p.Y - my)) / sxx, 3);
    }
}
