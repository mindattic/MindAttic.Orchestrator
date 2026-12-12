using System.Diagnostics;

namespace MindAttic.Orchestrator.FrontendStress.Sampling;

/// <summary>One group's totals at one sample. Cpu is a share of one core: 1.0 is one core busy for the whole interval.</summary>
public sealed record SampleRow(
    DateTime Utc, string Group, string Name, int Processes, long PrivateBytes, long WorkingSet, double Cpu, int Handles, int Threads);

/// <summary>Samples each frontend's whole process tree and, apart from them, the shared hosts (M.ORCH-T4266), so the hosts'
/// cost is reported once and charged to no frontend. Groups: frontend (a frontend's exe and every descendant, with the
/// WebView2 processes started for it), backend (a host's own processes), hosted (what the hosts started: the CLIs) and
/// sampler (this process).</summary>
public sealed class Sampler(IReadOnlyList<FrontendOptions> frontends, IReadOnlyList<HostOptions> hosts)
{
    public const string Frontend = "frontend", Backend = "backend", Hosted = "hosted", Self = "sampler";

    /// <summary>The frontends the harness started, by name: each one's tree is rooted at its own process and its WebView2 found
    /// by its throwaway profile only, so the person's own window of the same exe is never counted (M.ORCH-T4273). A frontend
    /// not named here is found by its exe, as before.</summary>
    public IReadOnlyDictionary<string, (int Pid, string Profile)> Launched { get; init; } =
        new Dictionary<string, (int Pid, string Profile)>(StringComparer.OrdinalIgnoreCase);

    const string WebView2Image = "msedgewebview2.exe";

    readonly Dictionary<(int Pid, long CreateTime), string> commandLines = [];
    Dictionary<(int Pid, long CreateTime), long> cpuBefore = [];
    long ticksBefore;

    /// <summary>Takes the first reading CPU is measured from; the samples after it cover the time since the one before.</summary>
    public void Prime() => Sample();

    public IReadOnlyList<SampleRow> Sample()
    {
        var snapshot = ProcessSnapshot.Take();
        var ticks = Stopwatch.GetTimestamp();
        var utc = DateTime.UtcNow;
        var seconds = ticksBefore == 0 ? 0 : Stopwatch.GetElapsedTime(ticksBefore, ticks).TotalSeconds;
        var rows = new List<SampleRow>();

        var hostPids = new Dictionary<string, List<int>>();
        var allHosts = new HashSet<int>();
        foreach (var host in hosts)
        {
            var pids = snapshot.Named(host.Image)
                .Where(p => host.CommandLine.Length == 0 || CommandLine(p).Contains(host.CommandLine, StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Pid).ToList();
            hostPids[host.Name] = pids;
            allHosts.UnionWith(pids);
        }

        var webViews = snapshot.Named(WebView2Image).ToList();
        var allFrontends = new HashSet<int>();
        foreach (var frontend in frontends)
        {
            var exe = Path.GetFileName(StressOptions.ExePath(frontend));
            var launched = Launched.TryGetValue(frontend.Name, out var root) ? root : ((int Pid, string Profile)?)null;
            IEnumerable<int> roots = launched is { } one ? (snapshot.Processes.ContainsKey(one.Pid) ? new[] { one.Pid } : Array.Empty<int>()) : snapshot.Named(exe).Select(p => p.Pid);
            var tree = snapshot.Tree(roots, allHosts);
            if (tree.Count == 0) continue;

            // WebView2's browser process is found by parent when the frontend started it, and by the exe name or the user
            // data folder on its command line when it was started for it by another.
            var own = webViews.Where(p => !tree.Contains(p.Pid) && (launched is { } mine
                ? mine.Profile.Length > 0 && CommandLine(p).Contains(mine.Profile, StringComparison.OrdinalIgnoreCase)
                : IsWebViewOf(p, exe, frontend.UserDataFolder))).Select(p => p.Pid);
            tree.UnionWith(snapshot.Tree(own, allHosts));
            allFrontends.UnionWith(tree);
            rows.Add(Row(Frontend, frontend.Name, tree));
        }

        foreach (var host in hosts)
        {
            var pids = hostPids[host.Name];
            if (pids.Count == 0) continue;
            rows.Add(Row(Backend, host.Name, pids));
            var below = snapshot.Tree(pids, new HashSet<int>()).Where(pid => !allHosts.Contains(pid) && !allFrontends.Contains(pid)).ToList();
            if (below.Count > 0) rows.Add(Row(Hosted, host.Name, below));
        }
        rows.Add(Row(Self, "frontend-stress", [Environment.ProcessId]));

        cpuBefore = snapshot.Processes.Values.ToDictionary(p => (p.Pid, p.CreateTime), p => p.CpuTicks);
        ticksBefore = ticks;
        foreach (var gone in commandLines.Keys.Where(key => !cpuBefore.ContainsKey(key)).ToList()) commandLines.Remove(gone);
        return rows;

        SampleRow Row(string group, string name, IEnumerable<int> pids)
        {
            int count = 0, handles = 0, threads = 0;
            long privateBytes = 0, workingSet = 0, cpu = 0;
            foreach (var pid in pids)
            {
                var p = snapshot.Processes[pid];
                count++;
                handles += p.Handles;
                threads += p.Threads;
                privateBytes += p.PrivateBytes;
                workingSet += p.WorkingSet;
                // A process born since the last sample spent all of its time in this interval.
                cpu += p.CpuTicks - cpuBefore.GetValueOrDefault((p.Pid, p.CreateTime));
            }
            var share = seconds > 0 ? cpu / (double)TimeSpan.TicksPerSecond / seconds : 0;
            return new SampleRow(utc, group, name, count, privateBytes, workingSet, Math.Round(share, 4), handles, threads);
        }
    }

    bool IsWebViewOf(ProcessEntry webView, string exe, string userDataFolder)
    {
        var line = CommandLine(webView);
        return line.Contains($"--webview-exe-name={exe}", StringComparison.OrdinalIgnoreCase)
            || (userDataFolder.Length > 0 && line.Contains(Environment.ExpandEnvironmentVariables(userDataFolder), StringComparison.OrdinalIgnoreCase));
    }

    string CommandLine(ProcessEntry process)
    {
        var key = (process.Pid, process.CreateTime);
        if (!commandLines.TryGetValue(key, out var line)) commandLines[key] = line = ProcessSnapshot.CommandLine(process.Pid);
        return line;
    }
}
