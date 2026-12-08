using MindAttic.Orchestrator.Status;

namespace MindAttic.Orchestrator.Ui.Dashboard.Plans;

/// <summary>One row of the Plans list (M.ORCH-T1826): a saved plan's title, the repo it was saved in, its status when the file
/// gives one, its summary, its path, and where and when it was last written.</summary>
public sealed record PlanRow(string Key, string Title, string Repo, string Status, string Summary, string Path, string Where, string AccessibleName)
{
    /// <summary>The row for <paramref name="plan"/>, its "2d ago" counted from <paramref name="nowUtc"/>.</summary>
    public static PlanRow From(PlanEntry plan, DateTime nowUtc)
    {
        var ago = Formatting.Ago(plan.LastWriteTimeUtc, nowUtc);
        return new(plan.Key, plan.Title, plan.Repo, plan.Status ?? "", plan.Summary, plan.Path,
            string.Join(" · ", new[] { plan.Repo, ago }.Where(p => !string.IsNullOrEmpty(p))),
            string.Join(". ", new[]
            {
                $"Plan: {plan.Title}", plan.Repo, plan.Status is { Length: > 0 } status ? $"Status: {status}" : null, $"last changed {ago}",
            }.Where(p => !string.IsNullOrEmpty(p))));
    }
}

/// <summary>The plans slice (M.ORCH-T3686): every saved plan newest first, whether the list is open, the Plans button's and the
/// list's texts, and the Roadmap's done share beside the Dashboard menu's Roadmap item (null until first read).</summary>
public sealed record PlansSlice(IReadOnlyList<PlanRow> Rows, bool IsOpen, string ToolTip, string Title, string EmptyText,
    double? RoadmapFraction, string RoadmapLabel);

/// <summary>One top-level ticket of a phase: its id, name, level, status, who has it and its done share, 0 to 1.</summary>
public sealed record PhaseEpic(string Id, string Name, string Level, string Status, string? Who, double Fraction);

/// <summary>One phase of the Roadmap: a repo's active milestone (none when the repo has no milestone), its acceptance checks,
/// its done share, its open tasks and its top-level tickets.</summary>
public sealed record PhaseRow(string Repo, string? MilestoneId, string? Milestone, int ChecksPassed, int ChecksTotal, double Fraction,
    int OpenTasks, IReadOnlyList<PhaseEpic> Epics);

/// <summary>The phases slice (M.ORCH-T3686): the Roadmap's repos in portfolio order, each its own phase, and the whole Roadmap's
/// done share.</summary>
public sealed record PhasesSlice(IReadOnlyList<PhaseRow> Phases, double Fraction)
{
    public static PhasesSlice Empty { get; } = new([], 0);
}

/// <summary>The menu bar's Plans button: opens the list, or closes it.</summary>
public sealed record TogglePlansCommand
{
    public const string Name = "cmd.plans.toggle";
}

/// <summary>Closes the Plans list (its close button, Esc, the backdrop).</summary>
public sealed record ClosePlansCommand
{
    public const string Name = "cmd.plans.close";
}

/// <summary>Opens a plan's file in whatever program opens markdown (its title).</summary>
public sealed record OpenPlanCommand(string Path)
{
    public const string Name = "cmd.plans.open";
}

/// <summary>Shows a plan's file selected in Explorer.</summary>
public sealed record RevealPlanCommand(string Path)
{
    public const string Name = "cmd.plans.reveal";
}
