using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Ui.Dashboard.Guard;

/// <summary>One subagent the daemon shed at Critical (M.ORCH-T4043): when, its ticket, the subagent and its login.</summary>
public sealed record GuardShed(DateTime AtUtc, string TicketId, string AgentId, string? Login);

/// <summary>
/// The daemon's subagent sheds, kept in the store (the last <see cref="GuardModel.KeepActions"/>) so another process's
/// <see cref="GuardModel"/> (UiHost's) shows them among the guard's last actions with their ticket ids.
/// </summary>
public static class GuardSheds
{
    /// <summary>The store's name for the sheds.</summary>
    public const string Name = "guard-sheds";

    /// <summary>Keeps <paramref name="shed"/> first, the oldest dropped past <see cref="GuardModel.KeepActions"/>.</summary>
    public static void Record(JsonStore store, GuardShed shed)
    {
        var sheds = store.Load<List<GuardShed>>(Name);
        sheds.Insert(0, shed);
        store.Save(Name, sheds.Take(GuardModel.KeepActions).ToList());
    }

    /// <summary>The kept sheds, newest first; none when the store can't be read.</summary>
    public static IReadOnlyList<GuardShed> Load(JsonStore store) => store.Load<List<GuardShed>>(Name);

    /// <summary><paramref name="shed"/> as the guard action the slice shows.</summary>
    public static GuardAction Action(GuardShed shed) =>
        new(shed.AtUtc, "shed", $"RAM was critical, so the newest subagent {shed.AgentId} ({shed.Login ?? "global login"}) on {shed.TicketId} " +
            "was stopped and its ticket requeued", shed.TicketId);
}
