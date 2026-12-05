using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3159: the per-agent cost the daemon learns is smoothed (an exponential moving average), held to the user's
/// min/max settings, and falls back to the configured costs when learning is off or nothing is learned; admission counts with it.</summary>
public sealed class AgentCostLearningTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    private static readonly OrchestratorSettings S = new();
    private const long Gb = 1024L * 1024 * 1024;

    [Test]
    public void Per_agent_divides_the_totals_by_the_agents_running()
    {
        var s = AgentCostLearning.PerAgent(4 * Gb, 6 * Gb, 40_000, 4, T0)!;
        Assert.That(s.RamGb, Is.EqualTo(1).Within(1e-9));
        Assert.That(s.CommitGb, Is.EqualTo(1.5).Within(1e-9));
        Assert.That(s.Handles, Is.EqualTo(10_000).Within(1e-9));
        Assert.That(s.Agents, Is.EqualTo(4));
        Assert.That(AgentCostLearning.PerAgent(4 * Gb, 6 * Gb, 40_000, 0, T0), Is.Null, "no agent running: nothing to divide by");
        Assert.That(AgentCostLearning.PerAgent(0, 0, 40_000, 2, T0), Is.Null, "nothing held: no reading");
    }

    [Test]
    public void Smoothing_starts_at_the_first_reading_and_moves_by_the_weight()
    {
        Assert.That(AgentCostLearning.Smooth(null, 2, 0.2), Is.EqualTo(2), "nothing before it: the reading itself");
        Assert.That(AgentCostLearning.Smooth(1, 2, 0.25), Is.EqualTo(1.25).Within(1e-9));
        Assert.That(AgentCostLearning.Smooth(1, 2, 1), Is.EqualTo(2), "weight 1 takes the reading as it is");
        Assert.That(AgentCostLearning.Smooth(1, 2, 0), Is.EqualTo(1), "weight 0 never moves");
        Assert.That(AgentCostLearning.Smooth(1, 2, 5), Is.EqualTo(2), "a weight past 1 is held at 1");
        Assert.That(AgentCostLearning.Smooth(double.NaN, 2, 0.5), Is.EqualTo(2), "a broken previous value starts over");
    }

    [Test]
    public void Learning_folds_each_reading_in_and_counts_them()
    {
        var first = AgentCostLearning.Learn(null, new AgentCostSample(1, 2, 10_000, 3, T0), 0.5);
        Assert.That(first, Is.EqualTo(new LearnedAgentCost(1, 2, 10_000, 1, T0)));
        var second = AgentCostLearning.Learn(first, new AgentCostSample(3, 4, 20_000, 3, T0.AddMinutes(1)), 0.5);
        Assert.That(second.RamGb, Is.EqualTo(2).Within(1e-9));
        Assert.That(second.CommitGb, Is.EqualTo(3).Within(1e-9));
        Assert.That(second.Handles, Is.EqualTo(15_000).Within(1e-9));
        Assert.That(second.Samples, Is.EqualTo(2));
        Assert.That(second.At, Is.EqualTo(T0.AddMinutes(1)));
        var spike = AgentCostLearning.Learn(second, new AgentCostSample(30, 3, 15_000, 1, T0.AddMinutes(2)), 0.1);
        Assert.That(spike.RamGb, Is.EqualTo(4.8).Within(1e-9), "one odd reading moves it only by the weight");
    }

    [Test]
    public void Clamp_holds_within_min_and_max()
    {
        Assert.That(AgentCostLearning.Clamp(5, 1, 4), Is.EqualTo(4));
        Assert.That(AgentCostLearning.Clamp(0.1, 1, 4), Is.EqualTo(1));
        Assert.That(AgentCostLearning.Clamp(2, 1, 4), Is.EqualTo(2));
        Assert.That(AgentCostLearning.Clamp(2, 3, 1), Is.EqualTo(3), "a max under the min pins it to the min");
        Assert.That(AgentCostLearning.Clamp(double.NaN, 1, 4), Is.EqualTo(1));
    }

    [Test]
    public void Effective_cost_is_the_learned_one_held_to_the_settings()
    {
        var learned = new LearnedAgentCost(10, 0.1, 500_000, 20, T0);
        var e = AgentCostLearning.Effective(S, learned);
        Assert.That(e, Is.EqualTo(new AgentCost(S.MemoryPerSubagentMaxGb, S.AdmissionPerSubagentCommitMinGb, S.AdmissionPerSubagentHandlesMax)));
        var inside = AgentCostLearning.Effective(S, new LearnedAgentCost(1.3, 2.2, 12_000, 5, T0));
        Assert.That(inside, Is.EqualTo(new AgentCost(1.3, 2.2, 12_000)), "inside the bounds: as learned");
        var tighter = S with { MemoryPerSubagentMaxGb = 2, AdmissionPerSubagentCommitMinGb = 1, AdmissionPerSubagentHandlesMax = 50_000 };
        Assert.That(AgentCostLearning.Effective(tighter, learned), Is.EqualTo(new AgentCost(2, 1, 50_000)), "a bound changed later applies at once");
    }

    [Test]
    public void Configured_costs_stand_with_learning_off_or_nothing_learned()
    {
        var configured = new AgentCost(S.MemoryPerSubagentGb, S.AdmissionPerSubagentCommitGb, S.AdmissionPerSubagentHandles);
        Assert.That(AgentCostLearning.Effective(S, null), Is.EqualTo(configured));
        Assert.That(AgentCostLearning.Effective(S with { AgentCostLearn = false }, new LearnedAgentCost(3, 3, 3, 9, T0)), Is.EqualTo(configured));
        Assert.That(AgentCostLearning.Describe(S, null), Does.Contain("(configured)"));
        Assert.That(AgentCostLearning.Describe(S, new LearnedAgentCost(1.3, 2.2, 12_000, 5, T0)), Does.Contain("learned from 5 readings"));
    }

    [Test]
    public void Admission_counts_room_at_the_learned_cost()
    {
        // 32 GB free above a 4 GB hold line with RAM awake (99% used, past the guard's start line), commit
        // 50 of a 100 GB limit, handles far under the line.
        var r = new MemoryReading(32, 50, false, UsedPercent: 99, CommitGb: 50, CommitLimitGb: 100, Handles: 200_000);
        var cost = AgentCostLearning.Effective(S, new LearnedAgentCost(2, 4.5, 30_000, 10, T0));
        Assert.That(NodeAdmission.RamFits(r, S, cost), Is.EqualTo(14), "(32 - 4) / 2");
        Assert.That(NodeAdmission.CommitFits(r, S, cost), Is.EqualTo(10), "(95 - 50) / 4.5");
        Assert.That(NodeAdmission.HandleFits(r, S, cost), Is.EqualTo(60), "(2,000,000 - 200,000) / 30,000");
        Assert.That(NodeAdmission.Fits(r, S, cost), Is.EqualTo(10), "the least of the three");
        var capped = AgentCostLearning.Effective(S with { AdmissionPerSubagentCommitMaxGb = 3 }, new LearnedAgentCost(2, 4.5, 30_000, 10, T0));
        Assert.That(NodeAdmission.Fits(r, S, capped), Is.EqualTo(14), "commit capped at 3 GB fits 15, so RAM binds at 14");
    }
}
