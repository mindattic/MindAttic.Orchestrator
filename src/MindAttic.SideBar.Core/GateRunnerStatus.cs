using System.Text.Json;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar;

/// <summary>
/// What the repo gates did last and do now (M.ORCH-T4995), as the daemon holding their lease (<see cref="Pid"/>) wrote it at
/// <see cref="AtUtc"/>: one entry per gate, and how many suites and builds they have in flight. This machine's own state row
/// (<see cref="StateName"/>), written at the end of each pass and when a gate outlasts its wait; a daemon without the lease
/// writes nothing, so an old <see cref="AtUtc"/> means no daemon runs them.
/// </summary>
public sealed record GateRunnerStatus(int Pid, DateTime AtUtc, int InFlight, IReadOnlyList<GateRunnerStatus.Gate> Gates)
{
    /// <summary>The name of the state row this is kept in.</summary>
    public const string StateName = "gate-runner";

    /// <summary>One gate's last step: when it started, when it ended (null while it runs), what it has running (a suite's repo, a
    /// branch), and why it failed (null when it didn't).</summary>
    public sealed record Gate(string Name, DateTime? StartedUtc, DateTime? EndedUtc, string? Doing, string? Error);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The status kept in <paramref name="db"/>; null when none is kept or it can't be read.</summary>
    public static GateRunnerStatus? Load(OrchestratorDb db)
    {
        try { return db.LoadState(StateName) is { } row ? JsonSerializer.Deserialize<GateRunnerStatus>(row.Value, Json) : null; }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException or System.Data.Common.DbException) { return null; }
    }

    /// <summary>Keeps this status in <paramref name="db"/>.</summary>
    public void Save(OrchestratorDb db) => db.SaveState(StateName, JsonSerializer.Serialize(this, Json));
}
