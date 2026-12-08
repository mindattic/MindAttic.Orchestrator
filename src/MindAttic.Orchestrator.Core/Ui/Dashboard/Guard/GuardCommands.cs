using System.Globalization;
using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Ui.Dashboard.Guard;

/// <summary>Reclaim now: the guard's reclaim pass (collect, trim working sets; close only from the daemon) run at once.</summary>
public sealed record GuardReclaimCommand
{
    public const string Name = "cmd.guard.reclaim";
}

/// <summary>Sets any of the guard's lines, each a MemoryGuard* setting inside its own range, as the Settings modal and CLI set it.</summary>
public sealed record GuardThresholdsCommand(double? StartPercent = null, double? TightGb = null, double? CriticalGb = null, double? EmergencyGb = null,
    double? PerSubagentGb = null, double? TightCommitPercent = null, double? CriticalCommitPercent = null, double? EmergencyCommitPercent = null,
    double? ResumeMarginGb = null, double? ResumeMarginCommit = null)
{
    public const string Name = "cmd.guard.setThresholds";

    /// <summary>Each line given, by the setting it writes.</summary>
    public IEnumerable<SetSettingCommand> Settings() =>
        new (string Setting, double? Value)[]
        {
            (nameof(OrchestratorSettings.MemoryGuardStartPercent), StartPercent), (nameof(OrchestratorSettings.MemoryTightGb), TightGb),
            (nameof(OrchestratorSettings.MemoryCriticalGb), CriticalGb), (nameof(OrchestratorSettings.MemoryEmergencyGb), EmergencyGb),
            (nameof(OrchestratorSettings.MemoryPerSubagentGb), PerSubagentGb), (nameof(OrchestratorSettings.MemoryTightCommitPercent), TightCommitPercent),
            (nameof(OrchestratorSettings.MemoryCriticalCommitPercent), CriticalCommitPercent),
            (nameof(OrchestratorSettings.MemoryEmergencyCommitPercent), EmergencyCommitPercent),
            (nameof(OrchestratorSettings.MemoryResumeMarginGb), ResumeMarginGb), (nameof(OrchestratorSettings.MemoryResumeMarginCommit), ResumeMarginCommit),
        }.Where(t => t.Value is not null).Select(t => new SetSettingCommand(t.Setting, t.Value!.Value.ToString(CultureInfo.InvariantCulture)));
}

/// <summary>Holds new work (true) or releases it (false): the master /allocate switch, off or on.</summary>
public sealed record GuardHoldCommand(bool Hold)
{
    public const string Name = "cmd.guard.hold";
}

/// <summary>The guard panel's commands (M.ORCH-T3877) over a <see cref="GuardModel"/>. None changes the guard's rules: reclaim runs
/// the pass the guard runs itself, the lines are the MemoryGuard* settings inside their ranges, and holding is the existing
/// master /allocate switch.</summary>
public static class GuardCommands
{
    /// <summary>Declares and handles reclaim, setThresholds and hold on <paramref name="commands"/>; <paramref name="reclaim"/> is
    /// the pass (<see cref="MemoryReclaim.Run"/> by default).</summary>
    public static void Add(DashboardCommands commands, GuardModel guard, Func<OrchestratorSettings, string>? reclaim = null)
    {
        commands.Declare<GuardReclaimCommand, bool>(GuardReclaimCommand.Name, "the memory guard panel's Reclaim now (Electron)");
        commands.Handle<GuardReclaimCommand, bool>(GuardReclaimCommand.Name, async (_, ct) =>
        {
            var settings = guard.Store.TryLoadSettings(out var s) ? s : new OrchestratorSettings();
            var note = await Task.Run(() => (reclaim ?? MemoryReclaim.Run)(settings), ct).ConfigureAwait(false);
            guard.Record(new(guard.Clock(), "reclaim", string.IsNullOrWhiteSpace(note) ? "Reclaimed" : note));
            return true;
        });
        commands.Declare<GuardThresholdsCommand, bool>(GuardThresholdsCommand.Name, "the memory guard panel's lines (Electron; the Settings modal's Memory group)", Check);
        commands.Handle<GuardThresholdsCommand, bool>(GuardThresholdsCommand.Name, p => SetThresholds(guard, p));
        commands.Declare<GuardHoldCommand, bool>(GuardHoldCommand.Name, "the memory guard panel's Hold / Release new work (Electron)");
        commands.Handle<GuardHoldCommand, bool>(GuardHoldCommand.Name, p => Hold(guard, p.Hold));
    }

    /// <summary>What's wrong with <paramref name="p"/>: no line given, or a line outside its setting's range.</summary>
    public static IEnumerable<string> Check(GuardThresholdsCommand p)
    {
        var settings = p.Settings().ToList();
        return settings.Count == 0 ? ["Give at least one line."] : settings.SelectMany(SettingChange.Check);
    }

    /// <summary>Writes each line <paramref name="p"/> gives; false when its check refuses any (nothing is written then).</summary>
    public static bool SetThresholds(GuardModel guard, GuardThresholdsCommand p)
    {
        if (Check(p).Any()) return false;
        var changes = p.Settings().ToList();
        foreach (var change in changes) SettingChange.Apply(guard.Store, change);
        guard.Record(new(guard.Clock(), "thresholds", "Lines set: " + string.Join(", ", changes.Select(c => $"{c.Setting} {c.Value}"))));
        return true;
    }

    /// <summary>Holds new work (the master /allocate switch off) or releases it; whether it changed.</summary>
    public static bool Hold(GuardModel guard, bool hold)
    {
        if (guard.Store.TryLoadSettings(out var s) && s.Allocate == !hold) return false;
        guard.Store.UpdateSettings(x => x with { Allocate = !hold });
        guard.Record(new(guard.Clock(), hold ? "hold" : "release", hold ? "New work held by hand" : "New work released"));
        return true;
    }
}
