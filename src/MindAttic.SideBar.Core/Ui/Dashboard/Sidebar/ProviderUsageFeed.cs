using System.Runtime.CompilerServices;
using MindAttic.SideBar.Ui.Contract;
using MindAttic.SideBar.Ui.Dashboard.Logins;
using UsageBand = MindAttic.SideBar.Ui.Contract.UsageBand;
using UsageWindow = MindAttic.SideBar.Ui.Contract.UsageWindow;

namespace MindAttic.SideBar.Ui.Dashboard.Sidebar;

/// <summary>
/// The other providers' own limits (M.ORCH-T5626), as UiHost publishes them at providerUsage: each provider but Claude whose CLI
/// reported a limit that hasn't reset (<see cref="Snapshot.ProviderUsage"/>), its 5-hour and weekly windows, and the cap its CLIs
/// hold at. Worked out after each <see cref="LoginCardsFeed"/> pass, from that pass's snapshot.
/// </summary>
public sealed class ProviderUsageFeed
{
    private static readonly ConditionalWeakTable<DashboardModel, ProviderUsageFeed> Owned = [];

    private ProviderUsageFeed(DashboardModel model)
    {
        model.LoginsFeed.Passed += Pass;
        if (model.LoginsFeed.Last is { } last) Pass(last, DateTime.UtcNow);
    }

    /// <summary><paramref name="model"/>'s one feed; made on first use.</summary>
    public static ProviderUsageFeed For(DashboardModel model) => Owned.GetValue(model, m => new(m));

    /// <summary>The slice as a host publishes it.</summary>
    public UiSliceValue<ProviderUsageSlice> Source { get; } = new(OrchestratorStatePaths.ProviderUsage, new(null, []));

    private void Pass(LoginCardsRead cards, DateTime nowUtc)
    {
        var next = Of(cards.Snapshot.ProviderUsage, cards.Settings.ProviderCapPercent, nowUtc);
        var held = Source.Value;
        if (held.CapPercent == next.CapPercent && held.Providers.SequenceEqual(next.Providers)) return;
        Source.Set(next);
    }

    /// <summary>The slice <paramref name="usage"/> comes to at <paramref name="nowUtc"/>; a cap of 0 or less holds nothing, so it's none.</summary>
    internal static ProviderUsageSlice Of(IReadOnlyList<ProviderUsage> usage, int capPercent, DateTime nowUtc) =>
        new(capPercent > 0 ? capPercent : null,
        [
            .. usage.Where(u => u.Provider != Providers.Claude && u.Limits.Any(l => l.ResetsUtc > nowUtc))
                .OrderBy(u => u.Provider, StringComparer.Ordinal)
                .Select(u => new ProviderUsageEntry(u.Provider, Window(u, "5h", nowUtc), Window(u, "week", nowUtc))),
        ]);

    private static UsageWindow Window(ProviderUsage usage, string name, DateTime nowUtc)
    {
        var limit = usage.Limits.Where(l => l.Window == name && l.ResetsUtc > nowUtc).MaxBy(l => l.SeenUtc);
        return new(limit?.UsedPercent, limit?.ResetsUtc.ToUniversalTime().ToString("o"), LoginCardsModel.BarPercent(limit?.UsedPercent),
            LoginCardsModel.BandOf(limit?.UsedPercent) switch
            {
                Logins.UsageBand.High => UsageBand.High,
                Logins.UsageBand.Mid => UsageBand.Mid,
                _ => UsageBand.Low,
            });
    }
}
