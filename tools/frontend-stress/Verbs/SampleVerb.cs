using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using MindAttic.Orchestrator.FrontendStress.Sampling;

namespace MindAttic.Orchestrator.FrontendStress.Verbs;

/// <summary>Samples the frontends that are running, and the shared hosts apart from them, for measureSeconds every
/// sampleSeconds (M.ORCH-T4266). It starts nothing and reads from outside. A frontend's rows go to
/// results\&lt;utc&gt;\&lt;frontend&gt;\samples.jsonl; the hosts', what they host and the sampler's own go to
/// results\&lt;utc&gt;\backend\samples.jsonl.</summary>
public sealed class SampleVerb : IVerb
{
    public const string SamplesFileName = "samples.jsonl";

    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public string Name => "sample";
    public string Summary => "sample one frontend's processes from outside";

    public int Run(StressOptions options, TextWriter output)
    {
        if (!OperatingSystem.IsWindows())
        {
            output.WriteLine("sample: the comparison is on Windows; nothing was sampled.");
            return 2;
        }

        var folder = options.ResultsFolder(DateTime.UtcNow);
        var sampler = new Sampler(options.Frontends, options.Hosts);
        var writers = new Dictionary<string, StreamWriter>();
        var totals = new Dictionary<(string Group, string Name), Total>();
        var interval = TimeSpan.FromSeconds(options.SampleSeconds);
        var count = (long)Math.Floor(options.MeasureSeconds / options.SampleSeconds);
        try
        {
            sampler.Prime();
            var clock = Stopwatch.StartNew();
            for (var i = 1L; i <= count; i++)
            {
                var wait = interval * i - clock.Elapsed;
                if (wait > TimeSpan.Zero) Thread.Sleep(wait);
                foreach (var row in sampler.Sample())
                {
                    var file = row.Group == Sampler.Frontend ? row.Name : Sampler.Backend;
                    if (!writers.TryGetValue(file, out var writer))
                    {
                        Directory.CreateDirectory(Path.Combine(folder, file));
                        writers[file] = writer = new StreamWriter(Path.Combine(folder, file, SamplesFileName));
                    }
                    writer.WriteLine(JsonSerializer.Serialize(row, Json));
                    if (!totals.TryGetValue((row.Group, row.Name), out var total)) totals[(row.Group, row.Name)] = total = new Total();
                    total.Add(row);
                }
            }
        }
        finally
        {
            foreach (var writer in writers.Values) writer.Dispose();
        }

        var inv = CultureInfo.InvariantCulture;
        output.WriteLine(string.Create(inv, $"sample: {count} samples, one every {options.SampleSeconds}s, on Windows"));
        output.WriteLine();
        output.WriteLine($"  {"group",-9} {"name",-16} {"samples",7} {"procs",5} {"CPU mean",9} {"CPU peak",9} {"private MB",11} {"peak MB",9} {"working MB",11} {"handles",8} {"threads",8}");
        foreach (var ((group, name), t) in totals.OrderBy(t => Order(t.Key.Group)).ThenBy(t => t.Key.Name, StringComparer.Ordinal))
            output.WriteLine(string.Create(inv, $"  {group,-9} {name,-16} {t.Samples,7} {t.Processes,5} {t.Cpu / t.Samples,9:0.000} {t.CpuPeak,9:0.000} {Mb(t.PrivateBytes / t.Samples),11:0.0} {Mb(t.PrivatePeak),9:0.0} {Mb(t.WorkingSet / t.Samples),11:0.0} {t.Handles,8} {t.Threads,8}"));
        output.WriteLine();
        output.WriteLine("  CPU is a share of one core; procs, handles and threads are the last sample's.");
        foreach (var frontend in options.Frontends.Where(f => !totals.ContainsKey((Sampler.Frontend, f.Name))))
            output.WriteLine($"  {frontend.Name}: not measured ({Path.GetFileName(StressOptions.ExePath(frontend))} is not running)");
        foreach (var host in options.Hosts.Where(h => !totals.ContainsKey((Sampler.Backend, h.Name))))
            output.WriteLine($"  {host.Name}: not measured ({host.Image} is not running)");
        output.WriteLine();
        foreach (var file in writers.Keys) output.WriteLine($"  {Path.Combine(folder, file, SamplesFileName)}");
        return 0;
    }

    static int Order(string group) => Array.IndexOf([Sampler.Frontend, Sampler.Backend, Sampler.Hosted, Sampler.Self], group);

    static double Mb(double bytes) => bytes / (1024 * 1024);

    sealed class Total
    {
        public long Samples, PrivatePeak;
        public double Cpu, CpuPeak, PrivateBytes, WorkingSet;
        public int Processes, Handles, Threads;

        public void Add(SampleRow row)
        {
            Samples++;
            Cpu += row.Cpu;
            CpuPeak = Math.Max(CpuPeak, row.Cpu);
            PrivateBytes += row.PrivateBytes;
            PrivatePeak = Math.Max(PrivatePeak, row.PrivateBytes);
            WorkingSet += row.WorkingSet;
            Processes = row.Processes;
            Handles = row.Handles;
            Threads = row.Threads;
        }
    }
}
