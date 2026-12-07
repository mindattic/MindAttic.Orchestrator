using System.Windows.Input;
using MindAttic.Components.Wpf.Mvvm;
using Sessions = MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

// ── The next CLI waiting on you (M.ORCH-T3500) ───────────────────────────
// Every CLI blocked on the person ("?" badge): each open tab here, and each CLI a mesh peer's gateway lists as asking that has no
// live tab here. Kept on the global login's tab, oldest wait first; Ctrl+J and the tab strip's "N waiting" show the next one,
// opening a peer's CLI as a tab when it isn't open. A wait is timed from when this dashboard first saw it.

public sealed partial class MainViewModel
{
    /// <summary>A CLI waiting on the person: its open tab, or a mesh peer's listed CLI with none here, and since when (UTC).</summary>
    internal sealed record WaitingCli(string Key, DateTime SinceUtc, TerminalPaneViewModel? Pane, Sessions.WallSession? Peer);

    private readonly Dictionary<string, DateTime> waitingSince = new(StringComparer.Ordinal);
    private List<WaitingCli> waiting = [];
    private System.Windows.Threading.DispatcherTimer? waitingTimer, waitingWatch;
    private object? waitingRead;
    private ICommand? jumpToWaitingCommand;

    /// <summary>"N waiting": how many CLIs are blocked on the person here and on every mesh peer; empty while none is.</summary>
    public string WaitingText => Root.waiting.Count is var n and > 0 ? $"{n} waiting" : "";

    /// <summary>Whether the tab strip's "N waiting" shows.</summary>
    public bool ShowsWaiting => Root.waiting.Count > 0;

    /// <summary>Its accessible name and callout: what it does, and the shortcut.</summary>
    public string WaitingToolTip => Root.waiting.Count switch
    {
        0 => "",
        1 => "1 CLI is waiting on you: show it (Ctrl+J)",
        var n => $"{n} CLIs are waiting on you: show the one waiting longest, then the next (Ctrl+J)",
    };

    /// <summary>Ctrl+J and the "N waiting" badge: the next CLI waiting on the person, longest wait first.</summary>
    public ICommand JumpToWaitingCommand => jumpToWaitingCommand ??= new RelayCommand(() => Root.JumpToWaiting());

    /// <summary>The key a waiting CLI is known by: a peer's <c>gateway/id</c>, its tab's term id, else the tab itself.</summary>
    private static string WaitingKey(TerminalPaneViewModel pane) =>
        pane.Remote?.Key ?? pane.TermId ?? "pane:" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(pane);

    /// <summary>Recounts the waiting CLIs shortly, coalescing a burst of badge changes into one pass; on the UI thread.</summary>
    private void ScheduleWaiting()
    {
        if (root is not null) { root.ScheduleWaiting(); return; }
        if (waitingTimer is null)
        {
            waitingTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            waitingTimer.Tick += (_, _) => { waitingTimer.Stop(); RefreshWaiting(DateTime.UtcNow); };
            // A peer CLI with no tab here changes only with a mesh read: recount once a new one lands.
            waitingWatch = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            waitingWatch.Tick += (_, _) => { if (!ReferenceEquals(meshSidebarRead, waitingRead)) ScheduleWaiting(); };
            waitingWatch.Start();
        }
        if (!waitingTimer.IsEnabled) waitingTimer.Start();
    }

    private void RefreshWaiting(DateTime nowUtc)
    {
        try
        {
            var found = new List<(string Key, TerminalPaneViewModel? Pane, Sessions.WallSession? Peer)>();
            var open = new Dictionary<string, TerminalPaneViewModel>(StringComparer.Ordinal);
            foreach (var pane in AllTerminals.Panes.Where(p => !p.Ended))
            {
                var key = WaitingKey(pane);
                open.TryAdd(key, pane);
                if (pane.ShowsPaneAskingBadge) found.Add((key, pane, null));
            }
            var read = meshSidebarRead;
            waitingRead = read;
            if (read is not null)
            {
                var members = read.Members.Where(m => !string.Equals(m, meshMachineRead, StringComparison.OrdinalIgnoreCase))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var session in read.Sources.Where(s => s.Online && members.Contains(s.Gateway)).SelectMany(s => s.Sessions))
                {
                    if (session.IsMenu || session.State != Term.TermSessionStates.Running || session.Activity != Term.TermActivity.Asking
                        || found.Any(f => f.Key == session.Key)) continue;
                    // An open tab's own badge says; one just opened shows none until the next read, so the listing still does.
                    var tab = open.GetValueOrDefault(session.Key);
                    if (tab is null || !(tab.ShowsPaneBusyBadge || tab.ShowsPaneGoalBadge || tab.ShowsPaneIdleBadge)) found.Add((session.Key, tab, session));
                }
            }
            foreach (var key in waitingSince.Keys.Where(k => found.All(f => f.Key != k)).ToList()) waitingSince.Remove(key);
            var next = found.Select(f => new WaitingCli(f.Key, waitingSince.TryGetValue(f.Key, out var since) ? since : waitingSince[f.Key] = nowUtc, f.Pane, f.Peer))
                .OrderBy(w => w.SinceUtc).ThenBy(w => w.Key, StringComparer.Ordinal).ToList();
            var changed = next.Count != waiting.Count;
            waiting = next;
            if (!changed) return;
            foreach (var tab in loginTabs)
            {
                tab.Raise(nameof(WaitingText));
                tab.Raise(nameof(ShowsWaiting));
                tab.Raise(nameof(WaitingToolTip));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Error(ex, "Counting the CLIs waiting on you failed; contained");
        }
    }

    /// <summary>Which of <paramref name="keys"/> (longest wait first) to show next: the one after <paramref name="shown"/> when it
    /// is one of them, wrapping to the first; otherwise the first. Null when none waits.</summary>
    internal static int? NextWaitingIndex(IReadOnlyList<string> keys, string? shown)
    {
        if (keys.Count == 0) return null;
        var at = shown is null ? -1 : keys.ToList().IndexOf(shown);
        return at < 0 ? 0 : (at + 1) % keys.Count;
    }

    private void JumpToWaiting()
    {
        RefreshWaiting(DateTime.UtcNow);
        var shown = SelectedTab.Terminals.SelectedPane is { } pane ? WaitingKey(pane) : null;
        if (NextWaitingIndex([.. waiting.Select(w => w.Key)], shown) is not { } index) return;
        var next = waiting[index];
        if (next.Pane is { Ended: false } open) ShowPane(open);
        else if (next.Peer is { } session && meshSidebarRead is { } read)
            OpenPeerTab(session, MeshSidebar.Name(session.Gateway, meshMachineRead, hereName.Value,
                read.DisplayNames.TryGetValue(session.Gateway, out var display) ? display : null));
    }
}
