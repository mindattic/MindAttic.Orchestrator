using System.Globalization;
using System.Text.Json;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Budget;

/// <summary>
/// The other providers' own limits, published for their CLIs' hooks (M.ORCH-T5623): the <c>provider-limits</c> row of the
/// machine-local <c>state</c>, written by the process that keeps the pace status, from what each provider's CLI last
/// reported of itself (<see cref="Activity.ProviderLogReader"/>: Codex's 5-hour and weekly percent and their resets). A
/// Codex CLI's pace gate holds on these, never on Claude's meter (M.ORCH-T5624). Claude's limits are not here: its pace is
/// <see cref="RateLimitStatusWriter"/>'s.
/// </summary>
public sealed class ProviderLimitsState
{
    /// <summary>The row's name in <c>state</c>.</summary>
    public const string StateName = "provider-limits";

    private string? lastWritten;
    private DateTime lastWrittenUtc;

    /// <summary>The row's JSON for <paramref name="usage"/> at <paramref name="nowUtc"/>, without its timestamp: each
    /// provider but Claude, its unexpired windows, and the cap its hooks hold at.</summary>
    public static string Body(IReadOnlyList<ProviderUsage> usage, int capPercent, DateTime nowUtc)
    {
        var providers = usage
            .Where(u => u.Provider != Providers.Claude)
            .OrderBy(u => u.Provider, StringComparer.Ordinal)
            .ToDictionary(
                u => u.Provider.ToLowerInvariant(),
                u => u.Limits.Where(l => l.ResetsUtc > nowUtc).OrderBy(l => l.Window, StringComparer.Ordinal).Select(l => new Dictionary<string, object>
                {
                    ["window"] = l.Window,
                    ["used_percent"] = Math.Round(l.UsedPercent, 1),
                    ["resets"] = Utc(l.ResetsUtc),
                    ["seen"] = Utc(l.SeenUtc),
                }).ToList());
        return JsonSerializer.Serialize(new Dictionary<string, object> { ["cap_percent"] = capPercent, ["providers"] = providers });
    }

    /// <summary>Saves the row when it changed, and at least once a minute so its readers can tell a live daemon from a dead
    /// one. A database that can't be written is left for the next refresh: the hooks fail open on a missing or old row.</summary>
    public void Publish(OrchestratorDb? db, IReadOnlyList<ProviderUsage> usage, int capPercent, DateTime nowUtc)
    {
        if (db is null) return;
        var body = Body(usage, capPercent, nowUtc);
        if (body == lastWritten && nowUtc - lastWrittenUtc < TimeSpan.FromMinutes(1)) return;
        using var doc = JsonDocument.Parse(body);
        var row = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (object)p.Value.Clone());
        row["timestamp"] = Utc(nowUtc);
        try
        {
            db.SaveState(StateName, JsonSerializer.Serialize(row));
            lastWritten = body;
            lastWrittenUtc = nowUtc;
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or IOException or UnauthorizedAccessException) { }
    }

    private static string Utc(DateTime at) =>
        at.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "Z";
}
