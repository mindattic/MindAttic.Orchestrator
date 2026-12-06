using System.Diagnostics;
using System.Globalization;
using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Soak;

/// <summary>What one soak runs (M.ORCH-T3152): how many fake agents, for how long, what each holds and how long each lives before
/// it exits and is started again, how often the node is sampled, the CSV it writes, and the stub's command line (the CLI's own
/// hidden <c>soak-stub</c> command, given the MB and minutes).</summary>
public sealed record SoakOptions
{
    public required int Agents { get; init; }
    public required TimeSpan Duration { get; init; }
    public int MbPerAgent { get; init; } = 200;
    public TimeSpan AgentLife { get; init; } = TimeSpan.FromMinutes(3);
    public TimeSpan SampleEvery { get; init; } = TimeSpan.FromMinutes(1);
    public required string CsvPath { get; init; }
    public required Func<int, double, string> StubCommandLine { get; init; }
}

/// <summary>
/// The soak itself (M.ORCH-T3152): keeps <see cref="SoakOptions.Agents"/> cheap stub processes running, each under its own unlisted
/// TermHost (<see cref="TermLauncher"/>) and each started only when <see cref="NodeAdmission"/> admits one more, exactly as a real CLI
/// start is judged; each stub allocates its MB, writes a line every few seconds and exits after its life, and the slot is started
/// again. Every <see cref="SoakOptions.SampleEvery"/> it appends the node's level, free RAM, commit and handles and each long-running
/// MindAttic process's private MB and handles to the CSV. At the emergency line it ends every stub at once and stops. Spends no LLM
/// usage: the stubs are this CLI, not a model.
/// </summary>
public sealed class SoakRun(SoakOptions options, OrchestratorSettings settings, Action<string> say)
{
    private const double Mb = 1024.0 * 1024;
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);

    private sealed class Slot
    {
        public Process? Host;
        public DateTime StartedUtc;
        public TimeSpan Life;
    }

    private readonly Slot[] slots = Enumerable.Range(0, Math.Max(1, options.Agents)).Select(_ => new Slot()).ToArray();
    private readonly HashSet<int> ownHosts = [];
    private readonly Random random = new();
    private int starts, held, failed;

    /// <summary>Runs the soak until its duration is up, <paramref name="cancel"/> fires or the node reaches its emergency line; every
    /// stub is ended before it returns. The CSV holds every sample.</summary>
    public void Run(CancellationToken cancel)
    {
        var end = DateTime.UtcNow + options.Duration;
        var nextSample = DateTime.UtcNow;
        try
        {
            while (!cancel.IsCancellationRequested && DateTime.UtcNow < end)
            {
                var now = DateTime.UtcNow;
                if (now >= nextSample)
                {
                    nextSample = now + options.SampleEvery;
                    if (Sample(now) >= MemoryLevel.Emergency)
                    {
                        say("The node reached its emergency line: ending every stub and stopping the soak.");
                        break;
                    }
                }
                Tend(now);
                cancel.WaitHandle.WaitOne(Tick);
            }
            Sample(DateTime.UtcNow);
        }
        finally { EndAll(); }
        say($"Soak over: {starts} stub starts, {held} held by admission, {failed} failed to start; samples in {options.CsvPath}.");
    }

    /// <summary>Starts every slot whose stub isn't running (admission willing), and ends one that outlived its life by two minutes.</summary>
    private void Tend(DateTime now)
    {
        foreach (var slot in slots)
        {
            if (slot.Host is { } host)
            {
                if (!Exited(host))
                {
                    if (now - slot.StartedUtc > slot.Life + TimeSpan.FromMinutes(2)) Kill(host);
                    else continue;
                }
                host.Dispose();
                slot.Host = null;
            }

            var verdict = NodeAdmission.Admit(settings, now) ?? NodeAdmission.Now(settings);
            if (NodeAdmission.Held(verdict) is { } why)
            {
                held++;
                if (held == 1 || held % 50 == 0) say($"Held a stub start: {why}");
                return; // nothing more starts this tick
            }
            Start(slot, now);
        }
    }

    private void Start(Slot slot, DateTime now)
    {
        // Each life within a quarter of the set one, so the slots don't all restart together.
        var life = TimeSpan.FromSeconds(options.AgentLife.TotalSeconds * (0.75 + random.NextDouble() * 0.5));
        try
        {
            var record = TermLauncher.Start(new TermLaunchSpec
            {
                CommandLine = options.StubCommandLine(options.MbPerAgent, life.TotalMinutes),
                Title = "soak stub",
                Unlisted = true,
                Linger = TimeSpan.Zero,
            });
            slot.Host = Process.GetProcessById(record.HostPid);
            slot.StartedUtc = now;
            slot.Life = life;
            ownHosts.Add(record.HostPid);
            starts++;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            failed++;
            if (failed == 1 || failed % 20 == 0) say($"A stub didn't start: {ex.Message}");
        }
    }

    /// <summary>Appends one sample to the CSV and returns the node's level (<see cref="MemoryLevel.Ok"/> when it can't be read).</summary>
    private MemoryLevel Sample(DateTime now)
    {
        var rows = new List<SoakRow>();
        var level = MemoryLevel.Ok;
        if (NodeAdmission.Now(settings) is { } v)
        {
            level = v.Level;
            rows.Add(new(now, SoakCsv.Node, SoakCsv.Level, (int)v.Level));
            rows.Add(new(now, SoakCsv.Node, SoakCsv.FreeGb, Math.Round(v.Reading.FreeGb, 3)));
            rows.Add(new(now, SoakCsv.Node, SoakCsv.CommitPercent, Math.Round(v.Reading.CommitPercent, 2)));
            rows.Add(new(now, SoakCsv.Node, SoakCsv.Handles, v.Reading.Handles));
        }
        rows.Add(new(now, SoakCsv.Node, SoakCsv.Agents, slots.Count(s => s.Host is { } h && !Exited(h))));
        rows.Add(new(now, SoakCsv.Node, SoakCsv.Starts, starts));
        rows.Add(new(now, SoakCsv.Node, SoakCsv.Held, held));
        rows.AddRange(LongRunning(now));
        try { SoakCsv.Append(options.CsvPath, rows); }
        catch (IOException ex) { say($"Couldn't write {options.CsvPath}: {ex.Message}"); }
        return level;
    }

    /// <summary>The long-running MindAttic processes' figures: the dashboard, the daemon, the gateway, TermHosts the soak didn't
    /// start, and this soak process itself.</summary>
    private IEnumerable<SoakRow> LongRunning(DateTime now)
    {
        var names = new[]
        {
            Setup.Installer.ExeName, Setup.Installer.LegacyExeName, Setup.Installer.DaemonExeName,
            GatewaySupervisor.ProcessName, TermLauncher.HostExeName,
        }.Select(Path.GetFileNameWithoutExtension).Distinct(StringComparer.OrdinalIgnoreCase);
        var rows = new List<SoakRow>();
        var processes = names.SelectMany(n => Process.GetProcessesByName(n!)).Append(Process.GetCurrentProcess());
        foreach (var p in processes)
            using (p)
            {
                try
                {
                    if (ownHosts.Contains(p.Id)) continue;
                    var subject = SoakCsv.Process(p.ProcessName, p.Id);
                    rows.Add(new(now, subject, SoakCsv.PrivateMb, Math.Round(p.PrivateMemorySize64 / Mb, 1)));
                    rows.Add(new(now, subject, SoakCsv.Handles, p.HandleCount));
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { } // exited while read
            }
        return rows;
    }

    private void EndAll()
    {
        foreach (var slot in slots)
            if (slot.Host is { } host)
            {
                Kill(host);
                host.Dispose();
                slot.Host = null;
            }
    }

    private static bool Exited(Process p)
    {
        try { return p.HasExited; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return true; }
    }

    private static void Kill(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException or NotSupportedException) { }
    }

    /// <summary>The stub's body (the CLI's hidden <c>soak-stub</c>): holds <paramref name="mb"/> MB, every page touched so it is
    /// committed and resident, writes a line every two seconds, and returns after <paramref name="minutes"/>.</summary>
    public static void Stub(int mb, double minutes, TextWriter output, CancellationToken cancel)
    {
        var held = new List<byte[]>(Math.Max(0, mb));
        for (var i = 0; i < mb; i++)
        {
            var block = new byte[1024 * 1024];
            for (var b = 0; b < block.Length; b += 4096) block[b] = 1;
            held.Add(block);
        }
        var until = DateTime.UtcNow + TimeSpan.FromMinutes(Math.Max(0, minutes));
        var n = 0;
        output.WriteLine($"soak stub {Environment.ProcessId}: holding {mb} MB for {minutes.ToString("0.#", CultureInfo.InvariantCulture)} min");
        while (DateTime.UtcNow < until && !cancel.IsCancellationRequested)
        {
            output.WriteLine($"soak stub {Environment.ProcessId}: line {++n}, {held.Count} MB held, {DateTime.Now:HH:mm:ss}");
            output.Flush();
            cancel.WaitHandle.WaitOne(TimeSpan.FromSeconds(2));
        }
        GC.KeepAlive(held);
    }
}
