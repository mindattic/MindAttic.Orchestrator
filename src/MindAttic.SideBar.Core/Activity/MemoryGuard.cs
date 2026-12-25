using System.Globalization;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Activity;

/// <summary>How short the machine is of RAM, worst last; each level does what the one before it does and more.</summary>
public enum MemoryLevel
{
    /// <summary>Enough RAM free: nothing is held back.</summary>
    Ok,
    /// <summary>Nothing new starts (subagents, CLIs, main-line tests); running work finishes.</summary>
    Tight,
    /// <summary>The newest /allocate subagent is shed each minute and its ticket requeued.</summary>
    Critical,
    /// <summary>Every tool call is refused so turns end, until memory recovers.</summary>
    Emergency,
}

/// <summary>Free physical RAM, and commit charge as a percent of the commit limit; the commit is only
/// <paramref name="CommitCounted"/> while the pagefile has a fixed size (a system-managed one moves the limit as it grows).
/// <paramref name="UsedPercent"/> is physical RAM in use (Windows' memory load); unknown reads as 100, so the guard stays awake.
/// <paramref name="CommitGb"/> and <paramref name="CommitLimitGb"/> are the commit charge and limit and <paramref name="Handles"/>
/// the machine's kernel handles (M.ORCH-T3155), each 0 when unknown. <paramref name="TotalGb"/> is the RAM installed, what
/// <see cref="OrchestratorSettings.MemoryReservePercent"/> is a percent of (M.ORCH-T5722); 0 when unknown, and then it holds nothing.</summary>
public sealed record MemoryReading(double FreeGb, double CommitPercent, bool CommitCounted, bool Simulated = false, double UsedPercent = 100,
    double CommitGb = 0, double CommitLimitGb = 0, long Handles = 0, [property: System.Text.Json.Serialization.JsonIgnore] double TotalGb = 0)
{
    /// <summary>Under <see cref="OrchestratorSettings.MemoryGuardStartPercent"/> of RAM in use the guard is dormant (M.ORCH-T1591):
    /// no level, no subagent cap. Windows 11 fills RAM on purpose, so at the line the guard first reclaims memory
    /// (<see cref="MemoryReclaim"/>); it only scales work back if the free-RAM lines are still crossed.</summary>
    public bool Dormant(OrchestratorSettings s) => UsedPercent < s.MemoryGuardStartPercent;

    /// <summary>The free RAM (GB) kept back for running work and the machine itself (M.ORCH-T5722):
    /// <see cref="OrchestratorSettings.MemoryReservePercent"/> of <see cref="TotalGb"/>; 0 (none) when the total is unknown or the
    /// percent is 0. With <paramref name="margin"/>, what must be free before new work starts again.</summary>
    public double ReserveGb(OrchestratorSettings s, bool margin = false) =>
        TotalGb <= 0 || s.MemoryReservePercent <= 0 ? 0 : TotalGb * (s.MemoryReservePercent + (margin ? s.MemoryReserveResumePercent : 0)) / 100;

    /// <summary>The reading in one line: GB of RAM free, the commit percent when it counts or its limit is known, the machine's
    /// handles when known, and "(simulated)" when it is.</summary>
    public string Describe() =>
        $"{FreeGb.ToString("0.0", CultureInfo.InvariantCulture)} GB RAM free" +
        (CommitCounted || CommitLimitGb > 0 ? $", commit {CommitPercent.ToString("0", CultureInfo.InvariantCulture)}%" : "") +
        (Handles > 0 ? $", {Handles.ToString("N0", CultureInfo.InvariantCulture)} handles" : "") +
        (Simulated ? " (simulated)" : "");
}

/// <summary>The guard's judgment: its level, the reading it was judged on, and why in a few words.</summary>
public sealed record MemoryState(MemoryLevel Level, MemoryReading Reading, string Why)
{
    /// <summary>The level in lower case ("ok", "tight", ...), as the pace file's <c>memory_level</c> and the daemon's log name it.</summary>
    public string Key => Level.ToString().ToLowerInvariant();

    /// <summary>The settings' free-RAM lines it was judged against, for the hooks' own live check.</summary>
    public MemoryLines Lines { get; init; } = MemoryLines.Of(new OrchestratorSettings());
}

/// <summary>The free-RAM lines (GB) for each level, what one more subagent is assumed to take, the matching commit-charge
/// percent lines, and the margin a reading must clear by (GB and commit points) before stepping back down.</summary>
public sealed record MemoryLines(double TightGb, double CriticalGb, double EmergencyGb, double PerSubagentGb,
    double TightCommitPercent, double CriticalCommitPercent, double EmergencyCommitPercent,
    double ResumeMarginGb, double ResumeMarginCommit, double StartPercent)
{
    /// <summary>The percent of all RAM that must be free for new work to start (M.ORCH-T5722), for the hooks' own live check.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double ReservePercent { get; init; }

    /// <summary>The lines <paramref name="s"/> sets.</summary>
    public static MemoryLines Of(OrchestratorSettings s) => new(s.MemoryTightGb, s.MemoryCriticalGb, s.MemoryEmergencyGb, s.MemoryPerSubagentGb,
        s.MemoryTightCommitPercent, s.MemoryCriticalCommitPercent, s.MemoryEmergencyCommitPercent,
        s.MemoryResumeMarginGb, s.MemoryResumeMarginCommit, s.MemoryGuardStartPercent) { ReservePercent = s.MemoryReservePercent };
}

/// <summary>
/// The memory guard (M.ORCH-T1494). Out of RAM, Windows pages to a pagefile that, system-managed, grows until the disk is
/// full and only a hard restart recovers, losing everything in flight. So low RAM scales work back the way the 5-hour and
/// weekly stops do: <see cref="MemoryLevel.Tight"/> starts nothing new and lets running work finish,
/// <see cref="MemoryLevel.Critical"/> sheds the newest subagent, <see cref="MemoryLevel.Emergency"/> refuses tool calls.
/// <para>This reverses M.ORCH-T357/T374, which kept machine health alert-only because a hold judged fresh every sample
/// flapped and /allocate refilled the moment it read normal. Here a level is entered at once but left only one step at a time,
/// once clear of the line by <see cref="OrchestratorSettings.MemoryResumeMarginGb"/> (and
/// <see cref="OrchestratorSettings.MemoryResumeMarginCommit"/> points) for
/// <see cref="SettleFor"/>: at the defaults new work resumes at 6 GB free, not 4.</para>
/// <para>Since M.ORCH-T5722 new work also stops, dormant or not, while less than
/// <see cref="OrchestratorSettings.MemoryReservePercent"/> of all RAM is free.</para>
/// </summary>
public sealed class MemoryGuard
{
    /// <summary>How long a reading must stay clear before each step down, by default; live,
    /// <see cref="OrchestratorSettings.MemorySettleSeconds"/> (M.ORCH-T1595).</summary>
    public static readonly TimeSpan SettleFor = TimeSpan.FromSeconds(60);

    /// <summary>How often the machine is read, by default (readings in between reuse the last); live,
    /// <see cref="OrchestratorSettings.MemorySampleSeconds"/> (M.ORCH-T1595).</summary>
    public static readonly TimeSpan SampleEvery = TimeSpan.FromSeconds(5);

    /// <summary>A simulated free-RAM figure (GB) in this file stands in for the real one while the file is under
    /// <see cref="SimulateFor"/> old, for trying the guard out live; it lapses by itself so it can't be left on.</summary>
    public static string SimulatePath => Path.Combine(Platform.Paths.PlatformPaths.Current.DataFolder, "memory-simulate.txt");

    /// <summary>How long a <see cref="SimulatePath"/> file counts after it was last written: 30 minutes.</summary>
    public static readonly TimeSpan SimulateFor = TimeSpan.FromMinutes(30);

    /// <summary>The guard this process judges by: the daemon's carries the hysteresis; a short-lived CLI's reads raw.</summary>
    public static MemoryGuard Shared { get; internal set; } = new() { Reclaim = MemoryReclaim.Run };

    /// <summary>Reads the machine; tests stand in their own.</summary>
    internal Func<MemoryReading?> Read { get; init; } = ReadMachine;

    /// <summary>Gets memory back once RAM in use reaches <see cref="OrchestratorSettings.MemoryGuardStartPercent"/>, at most once
    /// per <see cref="OrchestratorSettings.MemorySettleSeconds"/>, off the caller's thread; returns a line on what it did. Only
    /// <see cref="Shared"/> carries one, so a test's guard never trims the machine it runs on.</summary>
    internal Func<OrchestratorSettings, string>? Reclaim { get; init; }

    /// <summary>When the last reclaim started, and the line it returned (null while one runs or before the first).</summary>
    public (DateTime StartedUtc, string? Note)? LastReclaim { get { lock (gate) return lastReclaim; } }

    private readonly Lock gate = new();
    private MemoryState? last;
    private DateTime sampledUtc;
    private DateTime? clearSinceUtc;
    private (DateTime StartedUtc, string? Note)? lastReclaim;
    private int reclaiming;

    /// <summary>The level now, read at most every <see cref="SampleEvery"/>; null while the guard is off or memory can't be read.</summary>
    public MemoryState? Observe(OrchestratorSettings s, DateTime nowUtc)
    {
        if (!s.MemoryGuard)
        {
            // Clears the level too: left set, Shared.Last would keep reporting whatever level (even Critical/Emergency) was
            // last observed, forever, since nothing else ever resets it once the guard is off.
            lock (gate) { last = null; clearSinceUtc = null; }
            return null;
        }
        lock (gate)
        {
            if (last is not null && nowUtc - sampledUtc < OrchestratorSettings.SecondsSpan(s.MemorySampleSeconds) && nowUtc >= sampledUtc) return last;
            if (Read() is not { } reading) return last;
            sampledUtc = nowUtc;
            if (!reading.Simulated && !reading.Dormant(s)) StartReclaim(s, nowUtc);
            return last = Step(last?.Level ?? MemoryLevel.Ok, reading, s, nowUtc) with { Lines = MemoryLines.Of(s) };
        }
    }

    /// <summary>Starts a <see cref="Reclaim"/> pass in the background unless one runs or ran within the settle time.</summary>
    private void StartReclaim(OrchestratorSettings s, DateTime nowUtc)
    {
        if (Reclaim is not { } reclaim) return;
        if (lastReclaim is { } prior && nowUtc - prior.StartedUtc < OrchestratorSettings.SecondsSpan(s.MemorySettleSeconds) && nowUtc >= prior.StartedUtc) return;
        if (Interlocked.CompareExchange(ref reclaiming, 1, 0) != 0) return;
        lastReclaim = (nowUtc, null);
        Task.Run(() =>
        {
            string note;
            try { note = reclaim(s); }
            catch (Exception e) { note = $"reclaim failed: {e.Message}"; }
            lock (gate) lastReclaim = (nowUtc, note);
            Volatile.Write(ref reclaiming, 0);
        });
    }

    /// <summary>The last level judged, without reading again; null before the first.</summary>
    public MemoryState? Last { get { lock (gate) return last; } }

    /// <summary>One judgment from <paramref name="previous"/>: up at once, down a step at a time once clear by the margin for
    /// <see cref="SettleFor"/>.</summary>
    internal MemoryState Step(MemoryLevel previous, MemoryReading r, OrchestratorSettings s, DateTime nowUtc)
    {
        var (raw, why) = Judge(r, s, margin: false);
        if (raw >= previous)
        {
            clearSinceUtc = null;
            return new(raw, r, why);
        }
        var (held, heldWhy) = Judge(r, s, margin: true);
        if (held >= previous)
        {
            clearSinceUtc = null;
            return new(previous, r, $"recovering, not yet clear: {heldWhy}");
        }
        clearSinceUtc ??= nowUtc;
        if (nowUtc - clearSinceUtc < OrchestratorSettings.SecondsSpan(s.MemorySettleSeconds)) return new(previous, r, $"recovering: {r.Describe()}");
        var next = (MemoryLevel)Math.Max((int)held, (int)previous - 1);
        // Each further step down waits its own settle.
        clearSinceUtc = next == MemoryLevel.Ok ? null : nowUtc;
        return new(next, r, next == MemoryLevel.Ok ? r.Describe() : $"recovering: {r.Describe()}");
    }

    /// <summary>The level <paramref name="r"/> reads at on its own, with the step-down margin or without: free RAM, commit
    /// charge and kernel handles, judged by <see cref="NodeAdmission.Judge"/> (M.ORCH-T3155).</summary>
    public static (MemoryLevel Level, string Why) Judge(MemoryReading r, OrchestratorSettings s, bool margin)
    {
        var v = NodeAdmission.Judge(r, s, margin);
        return (v.Level, v.Why);
    }

    /// <summary>How many more subagents fit on the node: the least of the RAM, commit and handle fits (<see cref="NodeAdmission.Fits"/>).</summary>
    public static int Fits(MemoryReading r, OrchestratorSettings s) => NodeAdmission.Fits(r, s);

    /// <summary>The admission verdict now with this guard's hysteresis: <see cref="Observe"/>'s level, and how many more fit
    /// (none past <see cref="MemoryLevel.Ok"/>); null while the guard is off or the machine can't be read.</summary>
    public NodeVerdict? Admit(OrchestratorSettings s, DateTime nowUtc) =>
        Observe(s, nowUtc) is { } m ? new(m.Level, m.Level > MemoryLevel.Ok ? 0 : NodeAdmission.Fits(m.Reading, s), m.Why, m.Reading) : null;

    /// <summary>Why a new CLI mayn't start now (M.ORCH-T1496), or null: short of RAM a new one (each holds 0.5-1 GB, more with
    /// its subagents) is what tips the machine into paging.</summary>
    public static string? StartHeld(OrchestratorSettings s) => NodeAdmission.StartHeld(s);

    /// <summary>What an agent or a refused start is told at <paramref name="m"/>'s level; empty at <see cref="MemoryLevel.Ok"/>.</summary>
    public static string Note(MemoryState m, int running) => m.Level switch
    {
        MemoryLevel.Emergency => $"RAM emergency ({m.Reading.Describe()}): tool calls are refused until memory recovers, so the machine " +
            "doesn't page itself to a full disk. End your turn now with one short line saying where you stopped; your uncommitted work stays where it is.",
        MemoryLevel.Critical => $"Subagents: none new: RAM is critically low ({m.Reading.Describe()}). The newest /allocate subagent is " +
            $"stopped each minute until it recovers. Finish with the {running} running; start nothing heavy (builds, test runs) you can avoid.",
        MemoryLevel.Tight => $"Subagents: none new: RAM is low ({m.Reading.Describe()}). Finish with the {running} running; " +
            "new subagents wait until memory recovers.",
        _ => "",
    };

    private static MemoryReading? ReadMachine() => NodeAdmission.ReadMachine();

    /// <summary>The simulated free RAM in <see cref="SimulatePath"/>, while it's fresh; null otherwise.</summary>
    internal static double? Simulated(DateTime nowUtc)
    {
        try
        {
            var info = new FileInfo(SimulatePath);
            if (!info.Exists || nowUtc - info.LastWriteTimeUtc > SimulateFor) return null;
            return double.TryParse(File.ReadAllText(info.FullName).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var gb) && gb >= 0 ? gb : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
