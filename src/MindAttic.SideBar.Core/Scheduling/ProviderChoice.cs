using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Scheduling;

/// <summary>
/// Which provider the daemon's automatic dispatch (<see cref="OrphanWatch"/>, <see cref="OrgReach"/>, <see cref="AssignedDispatch"/>)
/// starts a ticket on (M.ORCH-T5632): Claude while any Claude login that may take it has room, else the
/// <see cref="OrchestratorSettings.ProviderSpillover"/> provider while its own limits are under
/// <see cref="OrchestratorSettings.ProviderCapPercent"/>, and Claude again (so the ticket waits) when neither has room.
/// </summary>
public static class ProviderChoice
{
    /// <summary>No spillover: automatic dispatch is Claude's alone.</summary>
    public const string Off = "Off";

    /// <summary>What <see cref="OrchestratorSettings.ProviderSpillover"/> may be: off, or Codex, the one other provider that reports
    /// its own limits and works a ticket as an unsandboxed chat (M.ORCH-T5629).</summary>
    public static IReadOnlyList<string> Names { get; } = [Off, Providers.Codex];

    /// <summary>The choice named by <paramref name="value"/> (any case, trimmed); null when it names none.</summary>
    public static string? Normalize(string? value) =>
        Names.FirstOrDefault(n => n.Equals(value?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The provider <paramref name="item"/> starts on now. A ticket assigned to a user is always Claude's: it starts only on
    /// their Claude login.</summary>
    public static string For(QueueItem item, Snapshot snapshot, OrchestratorSettings settings, OrgRouting orgs) =>
        Normalize(settings.ProviderSpillover) is { } spill && spill != Off && item.Assignee is null
        && ClaudeIsOut(item, snapshot, orgs) && HasRoom(spill, snapshot, settings.ProviderCapPercent)
            ? spill : Providers.Claude;

    /// <summary>Whether every Claude login here that may take <paramref name="item"/> is stopped (at its cutoff, locked, or signed in as
    /// another member), by the pace each is held to. With no such login known it isn't: nothing says Claude ran out.</summary>
    private static bool ClaudeIsOut(QueueItem item, Snapshot snapshot, OrgRouting orgs)
    {
        var logins = snapshot.Accounts.Select(a => (a.Email, Stopped: a.Pace.Stop)).ToList();
        if (snapshot.GlobalEmail is { } global) logins.Add((global, snapshot.Pace is { Stop: true }));
        var may = logins.Where(l => orgs.MayTake(item, l.Email)).ToList();
        return may.Count > 0 && may.All(l => l.Stopped);
    }

    /// <summary>Whether none of <paramref name="provider"/>'s own unexpired windows, 5-hour or weekly, is at
    /// <paramref name="capPercent"/> (0: never held), as its hooks judge it (M.ORCH-T5624). One it hasn't reported counts as untouched.</summary>
    internal static bool HasRoom(string provider, Snapshot snapshot, int capPercent) =>
        capPercent <= 0 || !snapshot.ProviderUsage.Where(u => u.Provider == provider).SelectMany(u => u.Limits)
            .Any(l => l.ResetsUtc > snapshot.TakenUtc && l.UsedPercent >= capPercent);
}
