using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using MindAttic.Orchestrator.FrontendStress.Drive;
using MindAttic.Orchestrator.FrontendStress.Load;
using MindAttic.Orchestrator.FrontendStress.Probes;
using MindAttic.Orchestrator.FrontendStress.Sampling;

namespace MindAttic.Orchestrator.FrontendStress.Verbs;

/// <summary>Times each frontend's start, repeats times, and sizes its install (M.ORCH-T4268). A start is cold with no host
/// running and warm with the hosts up. With hosts running it measures warm only and ends none of them; with none it
/// measures cold, ending after each start the hosts that start left, then warm on the last one's, and ends those too. Each
/// frontend's starts go to results\&lt;utc&gt;\&lt;frontend&gt;\startup.json and the sizes to results\&lt;utc&gt;\install.json.
/// With the hosts up and the load verb's stress-N tabs open, each frontend is then started once more and watched for
/// measureSeconds while those terminals stream (M.ORCH-T4771): frame gaps and long tasks (<see cref="StallProbe"/>) and the
/// time to switch tabs once every tabSwitchSeconds (<see cref="TabSwitchProbe"/>), to stall.json and tabswitch.json.</summary>
public sealed class MeasureVerb : IVerb
{
    public const string StartupFileName = "startup.json", InstallFileName = "install.json", StallFileName = "stall.json", TabSwitchFileName = "tabswitch.json", EchoFileName = "echo.json";

    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    public string Name => "measure";
    public string Summary => "time each frontend's cold and warm start, and size its install";

    /// <summary>The median of a time over one kind of start, and its spread.</summary>
    sealed record Spread(int Runs, double Median, double Min, double Max);

    sealed record StartSummary(string Start, int Runs, Spread? FirstPaintMs, Spread? FirstContentfulPaintMs, Spread? ConnectedMs, bool ConnectedAtMost);

    public int Run(StressOptions options, TextWriter output)
    {
        if (!OperatingSystem.IsWindows())
        {
            output.WriteLine($"measure: {Frontends.Platform}; nothing was measured.");
            return 2;
        }
        return RunAsync(options, output).GetAwaiter().GetResult();
    }

    static async Task<int> RunAsync(StressOptions options, TextWriter output)
    {
        var inv = CultureInfo.InvariantCulture;
        var folder = options.ResultsFolder(DateTime.UtcNow);
        var written = new List<string>();
        var rows = new List<string>();
        var notes = new List<string>();

        foreach (var frontend in options.Frontends)
        {
            var exe = StressOptions.ExePath(frontend);
            if (!File.Exists(exe))
            {
                notes.Add($"{frontend.Name}: not measured (not installed: {exe})");
                continue;
            }

            var samples = new List<StartupSample>();
            var before = RunningHosts(options);
            var since = DateTime.UtcNow;
            try
            {
                var driven = true;
                if (before.Count > 0)
                    notes.Add($"{frontend.Name} {StartupProbe.Cold}: not measured ({string.Join(", ", before.Select(h => h.Name).Distinct())} running, and the harness ends no host it didn't start)");
                else
                    for (var repeat = 1; repeat <= options.Repeats && driven; repeat++)
                    {
                        driven = Add(samples, await StartupProbe.MeasureAsync(frontend, options, StartupProbe.Cold, repeat, output));
                        if (repeat < options.Repeats && !End(options, StartedSince(options, since), frontend.Name, notes)) break;
                    }

                if (driven && RunningHosts(options).Count == 0)
                    notes.Add($"{frontend.Name} {StartupProbe.Warm}: not measured (no host is running, and the frontend's start left none)");
                else
                    for (var repeat = 1; repeat <= options.Repeats && driven; repeat++)
                        driven = Add(samples, await StartupProbe.MeasureAsync(frontend, options, StartupProbe.Warm, repeat, output));
            }
            finally
            {
                if (before.Count == 0) End(options, StartedSince(options, since), frontend.Name, notes);
            }
            if (samples.Count == 0) continue;

            var summaries = samples.GroupBy(s => s.Start).Select(Summarize).ToList();
            foreach (var s in summaries)
                rows.Add($"  {frontend.Name,-10} {s.Start,-5} {s.Runs,4}  {Cell(s.FirstPaintMs),-22} {Cell(s.FirstContentfulPaintMs),-22} {(s.ConnectedAtMost ? "<= " : "")}{Cell(s.ConnectedMs)}");
            foreach (var note in samples.Where(s => s.Note.Length > 0).Select(s => $"{frontend.Name} {s.Start}: {s.Note}").Distinct())
                notes.Add(note);

            Directory.CreateDirectory(Path.Combine(folder, frontend.Name));
            var file = Path.Combine(folder, frontend.Name, StartupFileName);
            File.WriteAllText(file, JsonSerializer.Serialize(new { frontend = frontend.Name, exe, summaries, samples }, Json));
            written.Add(file);
        }

        output.WriteLine(string.Create(inv, $"measure: startup, {options.Repeats} repeats of each start, up to {options.StartupTimeoutSeconds}s each, on Windows"));
        output.WriteLine();
        output.WriteLine($"  {"frontend",-10} {"start",-5} {"runs",4}  {"first paint ms",-22} {"contentful paint ms",-22} connected ms");
        foreach (var row in rows) output.WriteLine(row);
        output.WriteLine();
        output.WriteLine("  Milliseconds from the start of the frontend's process: the median, then the least and the most. connected is the");
        output.WriteLine("  first stress-N tab name in the page; <= when it was there before the page could be watched.");
        foreach (var note in notes) output.WriteLine($"  {note}");
        output.WriteLine();

        var sizes = InstallSize.Measure(options);
        output.WriteLine("installed size");
        foreach (var f in sizes.Folders)
            output.WriteLine(f.Installed
                ? string.Create(inv, $"  {string.Join("+", f.Frontends),-22} {Mb(f.Bytes),10:0.0} MB {f.Files,7} files  {f.Folder}")
                : $"  {string.Join("+", f.Frontends),-22} not installed  {f.Folder}");
        output.WriteLine(string.Create(inv, $"  {"hosts, counted once",-22} {Mb(sizes.HostBytes),10:0.0} MB {sizes.HostFiles,7} files"));
        foreach (var host in sizes.HostFolders) output.WriteLine($"  {"",-22} {host}");
        output.WriteLine("  A frontend's size leaves out the folders inside it that hold a host's image; frontends in one folder share a row.");
        output.WriteLine();

        await MeasureResponsivenessAsync(options, output, folder, written);

        Directory.CreateDirectory(folder);
        var install = Path.Combine(folder, InstallFileName);
        File.WriteAllText(install, JsonSerializer.Serialize(sizes, Json));
        written.Add(install);
        foreach (var file in written) output.WriteLine($"  {file}");
        return 0;
    }

    /// <summary>Stalls and tab switches while the stress-N tabs stream (M.ORCH-T4771): only with UiHost up and those tabs open,
    /// since the harness opens no terminal itself here (the load verb does). Each installed frontend is started, its page watched
    /// for measureSeconds and switched between tabs, then ended; the hosts are left as they were.</summary>
    static async Task MeasureResponsivenessAsync(StressOptions options, TextWriter output, string folder, List<string> written)
    {
        var inv = CultureInfo.InvariantCulture;
        output.WriteLine(string.Create(inv, $"stalls and tab switches: {options.MeasureSeconds:0}s per frontend, a switch every {options.TabSwitchSeconds:0.#}s, frames over {options.Thresholds.FrameMs:0} ms count"));
        int open;
        EchoSummary? floor = null;
        try
        {
            await using var host = await UiHostClient.ConnectAsync(options.UiHostFilePath(), TimeSpan.FromSeconds(options.DriveTimeoutSeconds));
            var tabs = LoadVerb.StressTabs(await host.SubscribeAsync(LoadVerb.TabsPath));
            open = tabs.Count;
            if (open > 0)
            {
                floor = EchoSummary.Of("floor", await EchoFloorProbe.MeasureAsync(host, tabs[0].Id, options));
                var floorFile = Path.Combine(folder, "echo-floor.json");
                Directory.CreateDirectory(folder);
                File.WriteAllText(floorFile, JsonSerializer.Serialize(new { openTabs = open, tab = tabs[0].Title, summary = floor }, Json));
                written.Add(floorFile);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or System.Net.WebSockets.WebSocketException or UnauthorizedAccessException)
        {
            output.WriteLine($"  not measured: UiHost isn't reachable ({ex.Message}); start the hosts and run load first");
            output.WriteLine();
            return;
        }
        if (open == 0)
        {
            output.WriteLine($"  not measured: no {CliLoad.TabPrefix} tab is open, so no terminal streams; run load first");
            output.WriteLine();
            return;
        }

        if (floor is not null)
            output.WriteLine(string.Create(inv, $"  echo through /term alone, {open} tabs: {floor.Echoed}/{floor.Sent} echoed, median {floor.MedianMs:0.0} ms, p95 {floor.P95Ms:0.0}, p99 {floor.P99Ms:0.0}, worst {floor.WorstMs:0.0}"));
        output.WriteLine($"  {"frontend",-10} {"frames",7} {"over",5} {"worst ms",9} {"p95 ms",7} {"long tasks",11} {"observer %",11}  {"switches",9} {"median ms",10} {"p95 ms",7} {"worst ms",9}");
        foreach (var frontend in options.Frontends)
        {
            using var launched = FrontendLauncher.Start(frontend, options, output);
            if (launched is null) continue;
            await using var page = await FrontendLauncher.AttachAsync(launched, options, output);
            if (page is null) continue;
            await StallProbe.InstallAsync(page);
            var switches = await TabSwitchProbe.MeasureAsync(page, options, TimeSpan.FromSeconds(options.MeasureSeconds));
            var stall = await StallProbe.ReadAsync(page, frontend.Name, options);
            var paint = EchoSummary.Of("paint", await EchoPaintProbe.MeasureAsync(page, options));
            var summary = TabSwitchProbe.Summarize(frontend.Name, switches);
            output.WriteLine(stall is null
                ? $"  {frontend.Name,-10} the page's observer answered nothing"
                : string.Create(inv, $"  {frontend.Name,-10} {stall.Frames,7} {stall.FramesOverThreshold,5} {stall.WorstFrameMs,9:0} {stall.P95FrameMs,7:0} {stall.LongTasksOverThreshold + "/" + stall.LongTasks,11} {stall.ObserverOverheadPercent,11:0.00}  {summary.Painted + "/" + summary.Sent,9} {summary.MedianMs,10:0} {summary.P95Ms,7:0} {summary.WorstMs,9:0}"));
            output.WriteLine(string.Create(inv, $"  {frontend.Name,-10} echo painted {paint.Echoed}/{paint.Sent}, median {paint.MedianMs:0.0} ms, p95 {paint.P95Ms:0.0}, p99 {paint.P99Ms:0.0}, worst {paint.WorstMs:0.0}{(floor is null ? "" : string.Create(inv, $"; frontend's own cost (median) {paint.MedianMs - floor.MedianMs:0.0} ms"))}"));
            if (stall is { Note.Length: > 0 }) output.WriteLine($"  {frontend.Name}: {stall.Note}");

            Directory.CreateDirectory(Path.Combine(folder, frontend.Name));
            var stallFile = Path.Combine(folder, frontend.Name, StallFileName);
            File.WriteAllText(stallFile, JsonSerializer.Serialize(new { frontend = frontend.Name, openTabs = open, sample = stall }, Json));
            var switchFile = Path.Combine(folder, frontend.Name, TabSwitchFileName);
            File.WriteAllText(switchFile, JsonSerializer.Serialize(new { frontend = frontend.Name, openTabs = open, summary, switches }, Json));
            var echoFile = Path.Combine(folder, frontend.Name, EchoFileName);
            File.WriteAllText(echoFile, JsonSerializer.Serialize(new { frontend = frontend.Name, openTabs = open, floor, paint }, Json));
            written.Add(echoFile);
            written.Add(stallFile);
            written.Add(switchFile);
        }
        output.WriteLine("  frames: those seen and those over the limit; long tasks: over the limit / all; observer %: the probe's own share of the time;");
        output.WriteLine("  echo painted: a marker typed into the focused tab, timed from Enter to the next changed screencast frame; streaming tabs change the screen anyway, so it is a floor.");
        output.WriteLine("  switches: painted / sent, timed from the key to the next painted frame after the page changed.");
        output.WriteLine();
    }

    static bool Add(List<StartupSample> samples, StartupSample? sample)
    {
        if (sample is not null) samples.Add(sample);
        return sample is not null;
    }

    static StartSummary Summarize(IGrouping<string, StartupSample> starts) => new(
        starts.Key, starts.Count(),
        SpreadOf(starts.Select(s => s.FirstPaintMs)), SpreadOf(starts.Select(s => s.FirstContentfulPaintMs)), SpreadOf(starts.Select(s => s.ConnectedMs)),
        starts.Any(s => s.ConnectedAtMost));

    static Spread? SpreadOf(IEnumerable<double?> times)
    {
        var sorted = times.Where(t => t is not null).Select(t => t!.Value).Order().ToList();
        if (sorted.Count == 0) return null;
        var middle = sorted.Count / 2;
        var median = sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
        return new Spread(sorted.Count, median, sorted[0], sorted[^1]);
    }

    static string Cell(Spread? spread) => spread is null
        ? "-"
        : string.Create(CultureInfo.InvariantCulture, $"{spread.Median:0} ({spread.Min:0}-{spread.Max:0})");

    static double Mb(double bytes) => bytes / (1024 * 1024);

    /// <summary>The shared hosts running now, found as the sampler finds them.</summary>
    static List<(string Name, ProcessEntry Process)> RunningHosts(StressOptions options)
    {
        var snapshot = ProcessSnapshot.Take();
        var running = new List<(string, ProcessEntry)>();
        foreach (var host in options.Hosts)
            foreach (var process in snapshot.Named(host.Image))
                if (host.CommandLine.Length == 0 || ProcessSnapshot.CommandLine(process.Pid).Contains(host.CommandLine, StringComparison.OrdinalIgnoreCase))
                    running.Add((host.Name, process));
        return running;
    }

    /// <summary>The hosts a start of this run left behind: those created since it began, asked only when none ran before.</summary>
    static List<ProcessEntry> StartedSince(StressOptions options, DateTime utc) =>
        RunningHosts(options).Select(h => h.Process).Where(p => DateTime.FromFileTimeUtc(p.CreateTime) >= utc).ToList();

    /// <summary>Ends the hosts a start left, each with its tree, unless any holds a session: a CLI or another process that
    /// isn't a host (a cold UiHost may restore a person's CLIs under it). Then it ends none, notes cold as not measured
    /// further, and answers false (M.ORCH-T4791).</summary>
    static bool End(StressOptions options, List<ProcessEntry> hosts, string frontend, List<string> notes)
    {
        var snapshot = ProcessSnapshot.Take();
        var own = options.Hosts.Select(h => h.Image).Append("conhost.exe").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var holding = hosts
            .Where(h => snapshot.Processes.ContainsKey(h.Pid))
            .SelectMany(h => snapshot.Tree([h.Pid], new HashSet<int>()))
            .Select(pid => snapshot.Processes[pid].Image)
            .Where(image => !own.Contains(image))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (holding.Count > 0)
        {
            notes.Add($"{frontend} {StartupProbe.Cold}: not measured further (a host it started holds a session: {string.Join(", ", holding)}; the harness ends no host holding one, so end them yourself)");
            return false;
        }
        foreach (var host in hosts)
        {
            try
            {
                using var process = Process.GetProcessById(host.Pid);
                if (process.StartTime.ToFileTimeUtc() != host.CreateTime) continue;
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        }
        return true;
    }
}
