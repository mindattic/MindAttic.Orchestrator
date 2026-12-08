using MindAttic.Orchestrator.Status;

namespace MindAttic.Orchestrator.Ui.Dashboard.Live;

/// <summary>
/// Every login's latest reading of Claude's meter as the status stream pushes it (M.ORCH-T854, M.ORCH-T3688), by
/// <see cref="MeterReading.Key"/>, laid over the figures the last snapshot gave so the 5-hour and weekly figures show what's real now.
/// Used on one thread (the UI's).
/// </summary>
public sealed class LiveReadings
{
    private readonly Dictionary<string, MeterReading> readings = new(StringComparer.Ordinal);

    /// <summary>Merges each reading into the one held for its login; returns whether any login signed in or out.</summary>
    public bool Apply(IEnumerable<MeterReading> next)
    {
        var signedInMoved = false;
        foreach (var r in next)
        {
            var was = readings.GetValueOrDefault(r.Key);
            if (was?.SignedIn is { } before && r.SignedIn is { } now && before != now) signedInMoved = true;
            readings[r.Key] = MeterReading.Merge(was, r);
        }
        return signedInMoved;
    }

    /// <summary><paramref name="key"/>'s latest reading; null when none has been pushed.</summary>
    public MeterReading? Get(string key) => readings.GetValueOrDefault(key);

    /// <summary>
    /// A pushed window's % used: none once its window has reset (the snapshot's says what follows); otherwise the reading, or the
    /// snapshot's figure for the same window when that's higher (usage never falls within a window, so the higher is the truer).
    /// Full precision: only the tiles round it.
    /// </summary>
    public static double? Window(double? livePercent, DateTime? liveResetUtc, double? shown, DateTime? shownResetUtc, DateTime nowUtc)
    {
        if (livePercent is not { } p || liveResetUtc is not { } reset || reset <= nowUtc) return null;
        return shown is { } s && MeterReading.SameWindow(shownResetUtc, reset) ? Math.Max(p, s) : p;
    }
}
