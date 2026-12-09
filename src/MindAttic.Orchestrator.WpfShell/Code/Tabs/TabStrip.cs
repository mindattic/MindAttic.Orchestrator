using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.Ui.Contract;
using LoginTabsEntry = MindAttic.Orchestrator.Ui.Contract.LoginTabs;

namespace MindAttic.Orchestrator.WpfShell.Code.Tabs;

/// <summary>
/// The CLI tab strip's rules, as Electron's tabs\tabStrip.ts, tabNav.ts and drops.ts: which login's strip a page shows, each
/// tab's badge, tip and blink, where a dragged tab lands and which waiting CLI the waiting button opens.
/// </summary>
public static class TabStrip
{
    /// <summary>A waiting tab's blink, as TabBlinker: each blink dims the label for 140 ms, once a second.</summary>
    public static readonly TimeSpan BlinkFlash = TimeSpan.FromMilliseconds(140);

    public static readonly TimeSpan BlinkPeriod = TimeSpan.FromMilliseconds(1000);

    /// <summary>The login whose strip holds tab <paramref name="tabId"/>.</summary>
    public static LoginTabsEntry? LoginOfTab(TabsSlice? slice, string tabId) =>
        slice?.Logins.FirstOrDefault(entry => entry.Tabs.Any(tab => tab.Id == tabId));

    /// <summary>Login <paramref name="email"/>'s strip (case ignored).</summary>
    public static LoginTabsEntry? LoginTabs(TabsSlice? slice, string email) =>
        slice?.Logins.FirstOrDefault(entry => string.Equals(entry.Login, email, StringComparison.OrdinalIgnoreCase));

    /// <summary>The badge a tab state leads with, as Electron's tabBadgeOf: its own for busy, goal, asking, idle and locked; none for disabled.</summary>
    public static (MaStatus Light, string Word)? Badge(TabState status) => status switch
    {
        TabState.Busy => (MaStatus.Good, "Working"),
        TabState.Goal => (MaStatus.Good, "Working toward a goal"),
        TabState.Asking => (MaStatus.Warning, "Waiting on you"),
        TabState.Idle => (MaStatus.Other, "Idle"),
        TabState.Locked => (MaStatus.Bad, "Locked"),
        _ => null,
    };

    /// <summary>A tab's tip: its name and repo.</summary>
    public static string Tip(TabEntry tab) => string.Join(" · ", new[] { tab.Title, tab.Repo }.Where(part => !string.IsNullOrEmpty(part)));

    /// <summary>A tab blinks while its CLI waits on you.</summary>
    public static bool Blinks(TabEntry tab) => tab.Status == TabState.Asking;

    /// <summary>TabBlinker.PhaseOf: a stable 0..1 from the tab's key (32-bit FNV-1a, mod 1000), so two tabs never blink in unison.</summary>
    public static double BlinkPhase(string key)
    {
        var hash = 2166136261u;
        foreach (var c in key) hash = unchecked((hash ^ c) * 16777619u);
        return hash % 1000 / 1000.0;
    }

    /// <summary>CLI <paramref name="tabId"/>'s queued prompts as its tab shows them ("2 queued"), or null when it has none.</summary>
    public static string? QueueText(PromptsSlice? prompts, string tabId) =>
        prompts?.Queues.FirstOrDefault(queue => queue.SessionId == tabId) is { Items.Count: > 0 } queue ? queue.CountText : null;

    /// <summary>
    /// The strip's reorder as drops.ts's tabReorderPlan: tab <paramref name="moved"/> dropped at <paramref name="newIndex"/> of
    /// <paramref name="keys"/> (the order before the drag) lands between its new neighbours; null when nothing moves.
    /// </summary>
    public static CmdTabsReorderParams? Reorder(IReadOnlyList<string> keys, string moved, int newIndex)
    {
        if (!keys.Contains(moved) || keys.Count < 2) return null;
        var order = keys.Where(key => key != moved).ToList();
        var at = Math.Clamp(newIndex, 0, order.Count);
        order.Insert(at, moved);
        if (order.SequenceEqual(keys)) return null;
        return new CmdTabsReorderParams(moved, Before: at < order.Count - 1 ? order[at + 1] : null, After: at > 0 ? order[at - 1] : null);
    }

    /// <summary>
    /// Ctrl+J, as tabNav.ts's nextWaitingRoute: of the waiting CLIs (oldest wait first) the one after the shown CLI when it is
    /// one of them, wrapping to the first; otherwise the first. Null when none waits.
    /// </summary>
    public static OrchestratorRoute.Cli? NextWaiting(IReadOnlyList<string> keys, OrchestratorRoute? shown)
    {
        if (keys.Count == 0) return null;
        var at = shown is OrchestratorRoute.Cli cli ? keys.ToList().IndexOf(cli.TabId) : -1;
        return new OrchestratorRoute.Cli(keys[at < 0 ? 0 : (at + 1) % keys.Count]);
    }
}
