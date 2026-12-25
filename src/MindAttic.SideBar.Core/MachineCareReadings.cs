using System.Text.Json;
using MindAttic.SideBar.Activity;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar;

/// <summary>A reading and when it was taken (UTC). Its age is its own: a probe that fails or hangs leaves its last reading to go
/// stale, whatever the other probes do.</summary>
public sealed record Taken<T>(T Value, DateTime AtUtc);

/// <summary>Physical RAM: GB free and installed, and the percent in use.</summary>
public sealed record RamReading(double FreeGb, double TotalGb, double UsedPercent);

/// <summary>How the machine is doing by <see cref="MachineHealth.Judge"/>, and why when it isn't ok.</summary>
public sealed record HealthReading(HealthLevel Level, string? Why);

/// <summary>How one job of <see cref="MachineCare"/> stands: when it last ended well, since when it runs (null between runs), what
/// its last run failed with, and whether the run it's in has gone on past <see cref="OrchestratorSettings.MachineCareStuckMinutes"/>.
/// One that never ended well, failed or is stuck isn't <see cref="Healthy"/>.</summary>
public sealed record CareState(string Name, DateTime? OkUtc, DateTime? RunningSinceUtc, string? Error, bool Stuck)
{
    /// <summary>Whether its last run ended well and it isn't stuck in another.</summary>
    public bool Healthy => OkUtc is not null && Error is null && !Stuck;
}

/// <summary>
/// This machine's own readings, taken once by <see cref="MachineCare"/> in the daemon (M.ORCH-T4996): the daemon and the mesh rows it
/// publishes read <see cref="Latest"/>, and other processes (UiHost) the state row <see cref="StateName"/>. Ask for one through
/// <see cref="Fresh{T}"/>, which gives nothing for one older than <see cref="StaleSeconds"/>, so a reader then measures for itself.
/// </summary>
public sealed record MachineCareReadings(int Pid, DateTime AtUtc, double StaleSeconds)
{
    /// <summary>The volatile state row the lease holder keeps them in, this machine's own.</summary>
    public const string StateName = "machine-care";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static MachineCareReadings? latest;

    /// <summary>This process's own, null where no <see cref="MachineCare"/> runs.</summary>
    public static MachineCareReadings? Latest { get => Volatile.Read(ref latest); internal set => Volatile.Write(ref latest, value); }

    public Taken<RamReading>? Ram { get; init; }

    /// <summary>The physical volumes (<see cref="DiskVolumes.Here"/>).</summary>
    public Taken<IReadOnlyList<DiskVolumes.Volume>>? Volumes { get; init; }

    /// <summary>The memory guard's judgment; a null value while the guard is off.</summary>
    public Taken<MemoryState?>? Memory { get; init; }

    /// <summary>The disk floor's hold; a null value while nothing is held.</summary>
    public Taken<DiskHold?>? DiskHold { get; init; }

    public Taken<HealthReading>? Health { get; init; }

    /// <summary>How each job stands.</summary>
    public IReadOnlyList<CareState> Cares { get; init; } = [];

    /// <summary><paramref name="reading"/> while it's no older than <see cref="StaleSeconds"/> at <paramref name="nowUtc"/>, else null.</summary>
    public Taken<T>? Fresh<T>(Taken<T>? reading, DateTime nowUtc) =>
        reading is { } r && (nowUtc - r.AtUtc).TotalSeconds <= StaleSeconds ? r : null;

    /// <summary>This process's volumes while fresh, else measured now.</summary>
    public static IReadOnlyList<DiskVolumes.Volume> VolumesNow() =>
        Latest is { } l && l.Fresh(l.Volumes, DateTime.UtcNow) is { } v ? v.Value : DiskVolumes.Here();

    /// <summary>This process's RAM reading while fresh, else measured now; null when the machine can't say.</summary>
    public static RamReading? RamNow() =>
        Latest is { } l && l.Fresh(l.Ram, DateTime.UtcNow) is { } r ? r.Value : Measure();

    /// <summary>RAM measured now; null when the machine can't say.</summary>
    internal static RamReading? Measure() =>
        MindAttic.SideBar.Platform.Machine.MachineReadings.Current.Memory() is { } m ? new(m.FreeGb, m.TotalGb, m.UsedPercent) : null;

    /// <summary>The ones the daemon keeps in <paramref name="db"/>; null when none are kept or they can't be read.</summary>
    public static MachineCareReadings? Load(OrchestratorDb db)
    {
        try { return db.LoadState(StateName) is { } row ? JsonSerializer.Deserialize<MachineCareReadings>(row.Value, Json) : null; }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException or InvalidOperationException or System.Data.Common.DbException) { return null; }
    }

    /// <summary>Keeps these in <paramref name="db"/>.</summary>
    internal void Save(OrchestratorDb db) => db.SaveState(StateName, JsonSerializer.Serialize(this, Json));
}
