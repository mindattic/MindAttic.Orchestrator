using System.Diagnostics;
using System.Globalization;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Activity;

/// <summary>What one more running agent (a CLI or one of its subagents) costs this node: RAM (GB), commit charge (GB) and
/// kernel handles. What <see cref="NodeAdmission"/> divides the room left by.</summary>
public sealed record AgentCost(double RamGb, double CommitGb, double Handles);

/// <summary>One reading of what the agents running now cost each: the Claude processes' working set, private bytes and handles
/// divided by <see cref="Agents"/>.</summary>
public sealed record AgentCostSample(double RamGb, double CommitGb, double Handles, int Agents, DateTimeOffset At);

/// <summary>One machine's learned per-agent cost: the smoothed readings (unclamped, so a bound changed later applies at once),
/// how many readings went into it, and when it last moved.</summary>
public sealed record LearnedAgentCost(double RamGb, double CommitGb, double Handles, int Samples, DateTimeOffset At);

/// <summary>The per-agent costs the daemons have learned, kept in the store under <see cref="AgentCostLearning.StoreName"/>,
/// one entry per machine name: the store travels with the repo, but what an agent costs is each machine's own.</summary>
public sealed class LearnedAgentCosts
{
    /// <summary>Each machine's learned cost, by machine name.</summary>
    public Dictionary<string, LearnedAgentCost> Machines { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The learned cost of <paramref name="machine"/>, or null.</summary>
    public LearnedAgentCost? Of(string machine) => Machines.TryGetValue(machine, out var c) ? c : null;
}

/// <summary>
/// Self-correction of the per-subagent costs <see cref="NodeAdmission"/> counts room with (M.ORCH-T3159, the house rule that
/// every number a user gives is a setting that learns within the user's bounds). The daemon reads, every
/// <see cref="OrchestratorSettings.HealthSampleSeconds"/>, what the Claude processes on this machine hold (working set, private
/// bytes, handles) and divides it by the agents running (the CLIs plus their subagents), then smooths each figure
/// (an exponential moving average at <see cref="OrchestratorSettings.AgentCostLearnWeight"/>). Admission uses the smoothed cost
/// held between the user's min and max settings (<see cref="OrchestratorSettings.MemoryPerSubagentMinGb"/> and the rest);
/// with learning off, or before anything is learned, the configured <see cref="OrchestratorSettings.MemoryPerSubagentGb"/>,
/// <see cref="OrchestratorSettings.AdmissionPerSubagentCommitGb"/> and <see cref="OrchestratorSettings.AdmissionPerSubagentHandles"/>.
/// </summary>
public static class AgentCostLearning
{
    /// <summary>The store name the learned costs are kept under.</summary>
    public const string StoreName = "agent-costs";

    private const double Gb = 1024.0 * 1024 * 1024;

    private static LearnedAgentCost? current;

    /// <summary>This machine's learned cost as this process last learned or loaded it (the daemon sets it); null for none, and
    /// admission then counts on the configured costs.</summary>
    public static LearnedAgentCost? Current
    {
        get => Volatile.Read(ref current);
        set => Volatile.Write(ref current, value);
    }

    /// <summary>The configured per-subagent costs, as <paramref name="s"/> sets them.</summary>
    public static AgentCost Configured(OrchestratorSettings s) =>
        new(s.MemoryPerSubagentGb, s.AdmissionPerSubagentCommitGb, s.AdmissionPerSubagentHandles);

    /// <summary><paramref name="value"/> held between <paramref name="min"/> and <paramref name="max"/>; a max under the min
    /// pins it to the min, and a value that isn't a number is the min.</summary>
    public static double Clamp(double value, double min, double max)
    {
        if (max < min) max = min;
        return double.IsFinite(value) ? Math.Clamp(value, min, max) : min;
    }

    /// <summary>The cost admission counts with: <paramref name="learned"/> (or <see cref="Current"/>) held to the current
    /// settings' bounds, or the configured cost when learning is off or nothing is learned.</summary>
    public static AgentCost Effective(OrchestratorSettings s, LearnedAgentCost? learned) =>
        !s.AgentCostLearn || learned is null ? Configured(s) : new(
            Clamp(learned.RamGb, s.MemoryPerSubagentMinGb, s.MemoryPerSubagentMaxGb),
            Clamp(learned.CommitGb, s.AdmissionPerSubagentCommitMinGb, s.AdmissionPerSubagentCommitMaxGb),
            Clamp(learned.Handles, s.AdmissionPerSubagentHandlesMin, s.AdmissionPerSubagentHandlesMax));

    /// <summary><see cref="Effective(OrchestratorSettings, LearnedAgentCost?)"/> of this process's <see cref="Current"/>.</summary>
    public static AgentCost Effective(OrchestratorSettings s) => Effective(s, Current);

    /// <summary>The per-agent sample from the Claude processes' totals (bytes) and the agents running; null with no agent
    /// running or nothing held (no reading to divide).</summary>
    public static AgentCostSample? PerAgent(long workingSetBytes, long privateBytes, long handles, int agents, DateTimeOffset at) =>
        agents <= 0 || (workingSetBytes <= 0 && privateBytes <= 0) ? null
            : new(workingSetBytes / Gb / agents, privateBytes / Gb / agents, (double)Math.Max(0, handles) / agents, agents, at);

    /// <summary>One exponential-moving-average step: <paramref name="sample"/> on its own with nothing before it, otherwise
    /// <paramref name="previous"/> moved <paramref name="weight"/> (0-1) of the way to it.</summary>
    public static double Smooth(double? previous, double sample, double weight) =>
        previous is not { } p || !double.IsFinite(p) ? sample : p + Math.Clamp(weight, 0, 1) * (sample - p);

    /// <summary><paramref name="had"/> with <paramref name="sample"/> folded in at <paramref name="weight"/>.</summary>
    public static LearnedAgentCost Learn(LearnedAgentCost? had, AgentCostSample sample, double weight) => new(
        Smooth(had?.RamGb, sample.RamGb, weight),
        Smooth(had?.CommitGb, sample.CommitGb, weight),
        Smooth(had?.Handles, sample.Handles, weight),
        (had?.Samples ?? 0) + 1,
        sample.At);

    /// <summary>What the Claude processes on this machine hold now, divided by <paramref name="subagents"/> plus one per Claude
    /// process (each CLI is an agent, and its subagents run inside it); null with none running.</summary>
    public static AgentCostSample? ReadMachine(int subagents, DateTimeOffset at)
    {
        long ws = 0, priv = 0, handles = 0;
        var clis = 0;
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (!Providers.IsClaudeProcess(p.ProcessName)) continue;
                    ws += p.WorkingSet64;
                    priv += p.PrivateMemorySize64;
                    handles += p.HandleCount;
                    clis++;
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    // Gone or closed to us since it was listed: nothing to count.
                }
            }
        }
        return clis == 0 ? null : PerAgent(ws, priv, handles, clis + Math.Max(0, subagents), at);
    }

    private static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>The cost read back for a human: what admission counts with, and the learned figures when they differ.</summary>
    public static string Describe(OrchestratorSettings s, LearnedAgentCost? learned)
    {
        var e = Effective(s, learned);
        var head = $"{F(e.RamGb)} GB RAM, {F(e.CommitGb)} GB commit, {e.Handles.ToString("N0", CultureInfo.InvariantCulture)} handles per agent";
        return !s.AgentCostLearn || learned is null ? $"{head} (configured)"
            : $"{head} (learned from {learned.Samples} readings: {F(learned.RamGb)} GB, {F(learned.CommitGb)} GB, " +
              $"{learned.Handles.ToString("N0", CultureInfo.InvariantCulture)}, held to the min/max settings)";
    }
}
