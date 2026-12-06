using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Status;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Term.Wpf;

namespace MindAttic.Orchestrator.TermViewer;

/// <summary>
/// One hosted CLI in its own window while the dashboard is down (M.ORCH-T960): the dashboard's <see cref="RelayTerminal"/> on the
/// session's pipe, titled with the CLI's title and its login's badge. Keys, paste (Ctrl+V, Shift+Insert), copy (Ctrl+C or Ctrl+X
/// with a selection) and resize work as in a dashboard tab. Closing the window only detaches: the CLI keeps running in its host.
/// Session > End CLI kills it.
/// <para>Folding back (docs/app-bus.md, "Fallback viewers"): the window closes itself, quietly, once the dashboard is up again. The
/// signal is the dashboard's <c>app-present</c> on the bus, confirmed by its single-instance mutex and show event
/// (<see cref="DashboardPresence"/>); the same check runs every thirty seconds for when the bus is down, and when this window's
/// connection is replaced (a protocol 1 host serves one viewer, so the dashboard reattaching takes it from here). A protocol 2
/// host (M.ORCH-T930) keeps this window attached beside the dashboard's tab, so there the fold rests on the presence signal
/// and the thirty-second check, never on being replaced. This window reconnects a dropped link only while the dashboard is absent
/// (M.ORCH-T1040; a --stay pop-out whenever its host lives, M.ORCH-T976), so it can't take a protocol 1 session back from the
/// dashboard, yet a passing pipe drop while the dashboard is down doesn't leave it detached.</para>
/// <para>Own mode (<c>--own</c>, M.ORCH-T3329): the CLI's own window when the CliWindows setting is on. It stays beside the
/// dashboard as a pop-out does, comes up on the bus's <c>focus</c> for its session and says <c>activated</c> when the person
/// activates it. Any viewer draws nothing while minimized, and releases its renderer if it stays minimized (as a hidden tab).</para>
/// </summary>
internal sealed class ViewerWindow : Window
{
    private static readonly Serilog.ILogger log = OrchestratorLog.For("TermViewer");

    private readonly TermSessionRecord session;
    private PaneRequest pane;
    // Every badge this session's titles have carried (M.ORCH-T1440): one the login has since been renamed away from is swapped
    // for its current one, never shown beside it ("JR: RD: Repo").
    private readonly HashSet<string> badgesSeen = new(StringComparer.Ordinal);
    private TextBlock? badgeText;
    private readonly bool stay;
    private readonly bool watchOnly;
    private readonly bool own;
    // Names whatever keeps typing waiting on this window's thread (M.ORCH-T1733), as the dashboard's does.
    private readonly UiStallProbe stalls;
    private readonly TextBlock status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0), Foreground = Brushes.Gainsboro };
    private readonly Border host = new() { Background = Brushes.Black };
    // Only a backstop (M.ORCH-T2208): presence and the CLI's title come on the bus, the login's look from a watch on its file.
    private readonly DispatcherTimer watch = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly DispatcherTimer lookChanged = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private FileSystemWatcher? lookFile;
    private bool looking;
    private readonly CancellationTokenSource stop = new();
    private RelayTerminal? relay;
    private string liveTitle;
    private int? exitCode;
    private int upLooks;
    private bool closing;

    public ViewerWindow(TermSessionRecord session, PaneRequest pane, bool stay = false, bool watchOnly = false, bool own = false)
    {
        this.session = session;
        this.pane = pane;
        this.stay = stay;
        this.watchOnly = watchOnly;
        this.own = own;
        var stallLog = TimeSpan.FromMilliseconds(Math.Max(0, new OrchestratorSettings().UiStallLogMs));
        stalls = new UiStallProbe(Dispatcher, () => stallLog);
        // A tab renamed in the dashboard keeps its name in its pop-out window too (M.ORCH-T1432), over the CLI's own title.
        liveTitle = pane.CustomName is { Length: > 0 } custom ? custom : session.Title is { Length: > 0 } t ? t : pane.Title;
        foreach (var title in new[] { session.Title, pane.Title })
            if (title is { Length: > 0 } && title.IndexOf(':') is > 0 and <= 4 and var colon && title[..colon].All(char.IsLetterOrDigit)) badgesSeen.Add(title[..colon]);
        if (pane.Initials is { Length: > 0 } initials) badgesSeen.Add(initials);
        Width = 1100;
        Height = 700;
        Background = Brushes.Black;
        try { Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/logo.ico")); }
        catch (Exception ex) { log.Warning(ex, "The window icon couldn't be loaded"); }

        var menu = new Menu { VerticalAlignment = VerticalAlignment.Center };
        var item = new MenuItem { Header = "_Session" };
        item.Items.Add(Item("_Copy", "Ctrl+C", Copy));
        item.Items.Add(Item("_Paste", "Ctrl+V", Paste));
        item.Items.Add(new Separator());
        if (!watchOnly) item.Items.Add(Item("_Take size", null, TakeSize));
        item.Items.Add(Item("_Reattach", null, Reattach));
        item.Items.Add(Item("Close (the CLI keeps running)", null, Close));
        item.Items.Add(new Separator());
        item.Items.Add(Item("_End CLI...", null, EndCli));
        menu.Items.Add(item);

        var bar = new DockPanel { LastChildFill = true, Background = new SolidColorBrush(Color.FromRgb(0x1F, 0x1F, 0x1F)) };
        if (Badge() is { } badge)
        {
            DockPanel.SetDock(badge, Dock.Right);
            bar.Children.Add(badge);
        }
        DockPanel.SetDock(menu, Dock.Left);
        bar.Children.Add(menu);
        if (watchOnly)
        {
            var tag = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x5A, 0x4A, 0x10)), CornerRadius = new CornerRadius(3), Margin = new Thickness(4, 3, 4, 3),
                Padding = new Thickness(6, 0, 6, 0), ToolTip = "Read-only: nothing typed here reaches the CLI, and this window never changes its size",
                Child = new TextBlock { Text = "WATCH ONLY", Foreground = Brushes.Gold, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center },
            };
            DockPanel.SetDock(tag, Dock.Left);
            bar.Children.Add(tag);
        }
        bar.Children.Add(status);

        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(host);
        Content = root;

        UpdateTitle();
        SetStatus(own
            ? "This CLI's own window: closing it closes only the window, and the CLI keeps running"
            : stay
            ? (watchOnly ? "Watching only: this window shows the CLI beside its tab and never types into it" : "Popped out: this window and the CLI's tab both show it; Session > Take size makes this window's size the CLI's")
            : "Dashboard down: this CLI runs in its own window, and goes back to its tab when the dashboard returns");
        PreviewKeyDown += OnPreviewKeyDown;
        Loaded += (_, _) => Attach();
        Activated += (_, _) =>
        {
            relay?.Terminal.Focus();
            if (own) SayActivated();
        };
        StateChanged += (_, _) => FollowMinimized();
        // Armed by real input only (M.ORCH-T2206), handled or not.
        AddHandler(PreviewKeyDownEvent, new KeyEventHandler((_, _) => stalls.Arm()), handledEventsToo: true);
        AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) => stalls.Arm()), handledEventsToo: true);
        AddHandler(PreviewTextInputEvent, new TextCompositionEventHandler((_, _) => stalls.Arm()), handledEventsToo: true);
        Closing += (_, _) => Detach();
        // Cancel() runs every registration tied to the token synchronously before it returns, so disposing right after is safe
        // even though ListenForDashboard's background task is still holding the token (bughunt 2026-10-28: never disposed before).
        Closed += (_, _) => { stop.Cancel(); stop.Dispose(); stalls.Dispose(); watch.Stop(); lookChanged.Stop(); lookFile?.Dispose(); };
        watch.Tick += (_, _) => Look();
        watch.Start();
        lookChanged.Tick += (_, _) => { lookChanged.Stop(); RefreshLook(); };
        ListenForDashboard();
        WatchLookFile();
    }

    private static MenuItem Item(string header, string? gesture, Action act)
    {
        var item = new MenuItem { Header = header, InputGestureText = gesture ?? "" };
        item.Click += (_, _) =>
        {
            try { act(); }
            catch (Exception ex) { log.Error(ex, "{Header:l} failed; contained", header); }
        };
        return item;
    }

    /// <summary>The login's badge ("RD") in its colour; null when the session's login has none.</summary>
    private Border? Badge()
    {
        if (string.IsNullOrWhiteSpace(pane.Initials)) return null;
        Brush fill = Brushes.DimGray;
        try { if (pane.TabColor is { Length: > 0 } hex && new BrushConverter().ConvertFromInvariantString(hex) is Brush b) fill = b; }
        catch (Exception ex) when (ex is FormatException or NotSupportedException) { }
        return new Border
        {
            Background = fill, CornerRadius = new CornerRadius(3), Margin = new Thickness(6, 3, 6, 3), Padding = new Thickness(6, 0, 6, 0),
            Child = badgeText = new TextBlock { Text = pane.Initials, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center },
            ToolTip = pane.Email ?? session.Login,
        };
    }

    /// <summary>The window's title: the login's badge, then the CLI's own title (its record's, which follows its OSC title).</summary>
    internal static string TitleOf(string? initials, string? title, string id, int? exitCode)
    {
        var text = string.IsNullOrWhiteSpace(title) ? id : title.Trim();
        if (!string.IsNullOrWhiteSpace(initials) && !text.StartsWith(initials + ":", StringComparison.OrdinalIgnoreCase)) text = initials + ": " + text;
        return exitCode is { } code ? $"{text} (exited {code})" : text;
    }

    private void UpdateTitle() => Title = TitleOf(pane.Initials, PaneRequest.Rebadged(liveTitle, badgesSeen, pane.Initials), session.Id, exitCode);

    /// <summary>The login renamed, or given a new Prefix, while this window is open (M.ORCH-T1440): its badge and title take the
    /// login's current look, read from the login's own file, so it follows the change whether the dashboard is up or not.</summary>
    private void FollowLook(LoginLook? look)
    {
        if (look is null || pane.WithLook(look) is var now && ReferenceEquals(now, pane)) return;
        if (pane.Initials is { Length: > 0 } was) badgesSeen.Add(was);
        pane = now;
        if (badgeText is not null) badgeText.Text = pane.Initials;
        UpdateTitle();
    }

    /// <summary>The CLI's own title as its record now says it, unless the tab was renamed in the dashboard.</summary>
    private void FollowTitle(string? title)
    {
        if (pane.CustomName is { Length: > 0 } || title is not { Length: > 0 } || title == liveTitle) return;
        liveTitle = title;
        UpdateTitle();
    }

    /// <summary>The login's look read off the UI thread, then followed.</summary>
    private async void RefreshLook()
    {
        try
        {
            var request = pane;
            var look = await Task.Run(() => request.CurrentLook());
            if (!closing) FollowLook(look);
        }
        catch (Exception ex) { log.Error(ex, "Following the login's look failed; contained"); }
    }

    /// <summary>Watches the login's look file (the folder <see cref="PaneRequest.CurrentLook"/> reads), so a rename or a new
    /// Prefix reaches this window as it's saved (M.ORCH-T2208); the folder is found off the UI thread.</summary>
    private void WatchLookFile()
    {
        var request = pane;
        var token = stop.Token;
        _ = Task.Run(() =>
        {
            try
            {
                var folder = request.ConfigDir is { Length: > 0 } dir ? dir
                    : AccountDirs.Normalize(request.Email) is { } email ? new AccountDirs().For(email).Directory
                    : Setup.AgentGate.ClaudeDir;
                if (!Directory.Exists(folder) || token.IsCancellationRequested) return;
                var watcher = new FileSystemWatcher(folder, LoginLook.FileName)
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.Size,
                };
                FileSystemEventHandler handler = (_, _) => Dispatcher.InvokeAsync(() => { if (closing) return; lookChanged.Stop(); lookChanged.Start(); });
                watcher.Changed += handler;
                watcher.Created += handler;
                watcher.Renamed += (s, e) => handler(s, e);
                watcher.EnableRaisingEvents = true;
                Dispatcher.InvokeAsync(() =>
                {
                    if (closing || token.IsCancellationRequested) watcher.Dispose();
                    else lookFile = watcher;
                });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { log.Warning(ex, "The login's look file couldn't be watched; the backstop look follows it"); }
        }, token);
    }

    /// <summary>Minimized, the terminal draws nothing (<see cref="RelayTerminal.Paused"/>) and, minimized past
    /// <see cref="RelayTerminal.ReleaseHiddenAfter"/>, gives its renderer up; restored, it redraws from the host's screen.</summary>
    private void FollowMinimized()
    {
        var minimized = WindowState == WindowState.Minimized;
        if (minimized) stalls.Disarm();
        if (relay is { } r) r.Paused = minimized;
    }

    /// <summary>The bus asked for this session's window (<see cref="TermSessionEvents.Focus"/>): restored if minimized, then
    /// activated.</summary>
    private void BringUp()
    {
        if (closing) return;
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        Show();
        Activate();
        relay?.Terminal.Focus();
    }

    /// <summary>Tells the bus the person activated this window (<see cref="TermSessionEvents.Activated"/>), off the UI thread.</summary>
    private void SayActivated()
    {
        var record = session;
        _ = Task.Run(() =>
        {
            try { TermBus.TrySend(new TermSessionEvent(record, TermSessionEvents.Activated)); }
            catch (Exception ex) { log.Warning(ex, "Saying {Id:l}'s window was activated failed", record.Id); }
        });
    }

    private void SetStatus(string text)
    {
        notSent?.Stop();
        status.Text = text;
    }

    private DispatcherTimer? notSent;
    private string? statusBeforeNotSent;

    /// <summary>Keys or a paste were dropped while the link is down (M.ORCH-T979): said for a few seconds, then the status before
    /// it comes back. The input itself is never queued or replayed.</summary>
    private void ShowNotSent()
    {
        try
        {
            if (closing || exitCode is not null) return;
            if (notSent is null)
            {
                notSent = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                notSent.Tick += (_, _) => { notSent.Stop(); if (statusBeforeNotSent is { } before) status.Text = before; statusBeforeNotSent = null; };
            }
            if (!notSent.IsEnabled) statusBeforeNotSent = status.Text;
            notSent.Stop();
            status.Text = "Not sent: reconnecting to the CLI's host; type it again once it's back";
            notSent.Start();
        }
        catch (Exception ex) { log.Error(ex, "Showing the not-sent notice failed; contained"); }
    }

    private void Attach()
    {
        if (closing) return;
        Detach();
        var r = new RelayTerminal(TerminalThemes.Campbell);
        r.Exited += code =>
        {
            exitCode = code;
            UpdateTitle();
            SetStatus($"The CLI exited with {code}. Close this window when you're done with it.");
        };
        r.Detached += OnDetached;
        r.InputDropped += ShowNotSent;
        // The renderer's own 10px scroll bar column never does anything here either (M.ORCH-T1792, as the dashboard's tabs,
        // M.ORCH-T1325): the wheel over the CLI scrolls its scrollback directly, never through that bar.
        TerminalScrollbar.Hide(r);
        r.ReleaseHiddenAfter = TimeSpan.FromMinutes(OrchestratorSettings.DefaultHiddenRendererMinutes);
        r.Paused = WindowState == WindowState.Minimized;
        host.Child = r;
        relay = r;
        // A --stay pop-out reconnects a dropped link while its host lives (M.ORCH-T976). A fallback window does too, but only
        // while the dashboard is absent (M.ORCH-T1040): once its presence is seen the probe says no, the link ends and OnDetached
        // folds the window, so it never takes a protocol 1 session back from the dashboard's tab and ping-pongs with it; while
        // the dashboard is down, a passing pipe drop no longer leaves it detached, holding the slot and dropping keys. A link
        // replaced while the dashboard's mutex or show event exists ends at once too (M.ORCH-T1050), not only after dashboardSeen
        // (two looks), so a dashboard reattaching to a protocol 1 host first never ping-pongs with this window.
        Func<bool> alive = stay ? HostLives : () => !dashboardSeen && !DashboardPresence.IsPresent() && HostLives();
        r.Attach(session.Pipe, session.Protocol, alive, interactive: !watchOnly);
        r.Terminal.Focus();
    }

    /// <summary>Set once the dashboard is seen present (its app-present on the bus, or two looks in a row): a fallback window
    /// stops reconnecting then, and folds (M.ORCH-T1040).</summary>
    private volatile bool dashboardSeen;

    /// <summary>Whether this session's host still runs, by the registry; a file that couldn't be read just now asks the host's
    /// process instead (M.ORCH-T1035). Called off the UI thread.</summary>
    private bool HostLives() => TermSessions.TryGet(session.Id, out var live)
        ? live is not null && live.HostPid == session.HostPid
        : TermSessions.IsHostRunning(session);

    private void Detach()
    {
        if (relay is not { } r) return;
        relay = null;
        host.Child = null;
        // Drops the pipe only: the host and its CLI keep running.
        try { r.Dispose(); }
        catch (Exception ex) { log.Error(ex, "Detaching from {Id:l} failed; contained", session.Id); }
    }

    /// <summary>The pipe went away: the dashboard (or another viewer) took the session, the CLI's host ended, or it never answered.</summary>
    private void OnDetached(string why)
    {
        if (closing) return;
        if (!stay && (dashboardSeen || DashboardPresence.IsPresent()))
        {
            log.Information("{Id:l} was taken by the dashboard; folding back", session.Id);
            Fold();
            return;
        }
        if (exitCode is not null) return;
        if (TermSessions.Get(session.Id) is null)
        {
            SetStatus($"The CLI's host ended ({why}).");
            return;
        }
        SetStatus($"Detached: {why}. Another viewer may have it; Session > Reattach takes it back.");
    }

    /// <summary>Makes this window's size the session's (sends TakeSize); a no-op when it owns it, is watch only, or the host is
    /// protocol 1.</summary>
    private void TakeSize()
    {
        if (watchOnly || relay is not { Connection: { } connection } r) return;
        connection.TakeSize();
        r.Terminal.Focus();
    }

    private void Reattach()
    {
        if (TermSessions.Get(session.Id) is null)
        {
            SetStatus("The CLI's host has ended; there's nothing to reattach to.");
            return;
        }
        SetStatus("Reattached.");
        Attach();
    }

    /// <summary>Closes the window and leaves the CLI to the dashboard's tab.</summary>
    private void Fold()
    {
        if (closing || stay) return;
        closing = true;
        Close();
    }

    /// <summary>Every thirty seconds, for when the bus is down or a file change was missed (M.ORCH-T2208): the dashboard back
    /// (twice in a row, so one starting for a moment and failing doesn't take the window), the CLI's live title and the login's
    /// look, all read off the UI thread.</summary>
    private async void Look()
    {
        if (looking) return;
        looking = true;
        try
        {
            var request = pane;
            var (up, now, look) = await Task.Run(() => (!stay && DashboardPresence.IsUp(), TermSessions.Get(session.Id), request.CurrentLook()));
            if (closing) return;
            if (up)
            {
                if (++upLooks >= 2) { dashboardSeen = true; log.Information("The dashboard is back; {Id:l} folds into its tab", session.Id); Fold(); return; }
            }
            else upLooks = 0;
            FollowTitle(now?.Title);
            FollowLook(look);
        }
        catch (Exception ex) { log.Error(ex, "Looking at the dashboard and session failed; contained"); }
        finally { looking = false; }
    }

    /// <summary>The dashboard says it's present on the bus (app-present from orchestrator-desktop) as it connects: checked at once.
    /// This session's host announcing a change (term-session) brings the CLI's new title with it (M.ORCH-T2208).</summary>
    private void ListenForDashboard()
    {
        var token = stop.Token;
        _ = Task.Run(() => StatusStreamClient.RunAsync((StatusEnvelope envelope) =>
        {
            if (envelope.Kind == TermBus.Kind)
            {
                if (envelope.V <= TermBus.Version && envelope.PayloadAs<TermSessionEvent>() is { Event: TermSessionEvents.Changed or TermSessionEvents.Started } changed
                    && string.Equals(changed.Id, session.Id, StringComparison.OrdinalIgnoreCase) && changed.HostPid == session.HostPid)
                    Dispatcher.InvokeAsync(() => { if (!closing) FollowTitle(changed.Title); });
                else if (envelope.V <= TermBus.Version && envelope.PayloadAs<TermSessionEvent>() is { Event: TermSessionEvents.Focus } focus
                    && string.Equals(focus.Id, session.Id, StringComparison.OrdinalIgnoreCase) && (focus.HostPid == 0 || focus.HostPid == session.HostPid))
                    Dispatcher.InvokeAsync(BringUp);
                return;
            }
            if (envelope.Kind != AppBus.Presence || envelope.V > AppBus.Version) return;
            if (envelope.PayloadAs<AppPresence>() is not { App: AppBus.OrchestratorDesktop }) return;
            if (!stay && DashboardPresence.IsUp()) dashboardSeen = true;
            Dispatcher.InvokeAsync(() =>
            {
                if (closing || !DashboardPresence.IsUp()) return;
                log.Information("The dashboard is present on the bus; {Id:l} folds into its tab", session.Id);
                Fold();
            });
        }, _ => { }, token), token);
    }

    private void EndCli()
    {
        var answer = MessageBox.Show(this, $"End {Title}?\n\nThe CLI and everything it started are stopped; anything it was doing is lost.",
            "End CLI", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return;
        log.Information("Ending {Id:l} at the person's request", session.Id);
        Detach();
        if (!TermHostKill.Kill(TermSessions.Get(session.Id) ?? session))
        {
            // Its host still runs (M.ORCH-T1034): said, and the window stays on it.
            SetStatus("The CLI couldn't be ended (its host may run elevated); it is still running.");
            Attach();
            return;
        }
        closing = true;
        Close();
    }

    private void Copy()
    {
        // ReadSelection, not GetSelectedText: a terminal whose native window is gone throws (M.ORCH-T1613, M.ORCH-T1970).
        if (relay?.ReadSelection() is { Length: > 0 } text)
            try { Clipboard.SetDataObject(text, copy: true); }
            catch (System.Runtime.InteropServices.ExternalException ex) { log.Warning(ex, "The clipboard was busy"); }
    }

    private void Paste()
    {
        if (watchOnly || relay is not { Connection: { } connection }) return;
        string text;
        try { text = Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
        catch (System.Runtime.InteropServices.ExternalException) { return; }
        if (RelayInput.PastePayload(text, (connection.Modes & TermModes.BracketedPaste) != 0) is { Length: > 0 } payload) connection.WriteInput(payload);
        relay.Terminal.Focus();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        try
        {
            if (e.Handled || relay is not { Connection: { } connection } r || Keyboard.FocusedElement is not HwndHost) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var mods = Keyboard.Modifiers;
            // Ctrl+C or Ctrl+X with a selection copies it (reading it clears it); with none, the key is the CLI's (^C interrupts).
            // Handled before the watch-only return (M.ORCH-T978): copying is reading, which a watch-only window does too.
            if (mods == ModifierKeys.Control && key is Key.C or Key.X)
            {
                string? selected;
                try { selected = r.Terminal.GetSelectedText(); }
                catch (Exception) { return; }
                if (string.IsNullOrEmpty(selected)) return;
                try { Clipboard.SetDataObject(selected, copy: true); }
                catch (System.Runtime.InteropServices.ExternalException) { }
                e.Handled = true;
                return;
            }
            if (watchOnly) return;
            // Phase 0 lesson 3: WPF would take these for focus and scrolling; they go to the CLI as win32-input-mode events.
            if (RelayInput.IsForwarded(key, mods))
            {
                connection.WriteInput(RelayInput.NavigationKey(key, (mods & ModifierKeys.Shift) != 0));
                e.Handled = true;
                return;
            }
            if (RelayInput.IsPasteChord(key, mods))
            {
                Paste();
                e.Handled = true;
            }
        }
        catch (Exception ex) { log.Error(ex, "A key in the viewer failed; contained"); }
    }
}
