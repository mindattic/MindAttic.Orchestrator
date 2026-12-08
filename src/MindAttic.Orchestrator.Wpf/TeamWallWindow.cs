using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Wpf;

/// <summary>
/// The Team Wall (M.ORCH-T936, Phase 3 of docs/spikes/cli-host-viewer.md): every live CLI of this machine and of every
/// teammate's gateway (<c>orchestrator gateway remote add</c>) as a grid of small read-only terminals rendering the real TUI.
/// <list type="bullet">
/// <item>Every <see cref="TeamWall.RefreshEvery"/> it looks at this machine's registry and each gateway's <c>GET /sessions</c>,
/// all at once and off the UI thread, and merges them (<see cref="TeamWall.Merge"/>); the streams themselves are live.</item>
/// <item>It pages rather than scrolls: a renderer is an HWND, which a ScrollViewer can't clip. A page holds what fits, at most
/// <see cref="TeamWall.MaxStreaming"/>, and only the page on screen has terminals at all; the rest have no connection. Minimized,
/// every tile pauses.</item>
/// <item>A gateway that can't be reached, refuses its token or times out shows as offline in the header and never blocks the
/// window; every exception is contained.</item>
/// </list>
/// It is its own window rather than a panel of the dashboard because the dashboard's own terminal HWNDs would draw over a panel.
/// </summary>
internal sealed class TeamWallWindow : Window
{
    private static readonly Serilog.ILogger log = OrchestratorLog.For("TeamWall");
    private static TeamWallWindow? shown;

    /// <summary>How the wall's read-only viewers name themselves in their Hello (the host logs it).</summary>
    internal static readonly string ViewerId = $"wall-{Environment.ProcessId}";

    private readonly JsonStore store = new();
    private readonly Grid tilesHost = new();
    private readonly TextBlock empty = new()
    {
        Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontSize = 14,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(40),
        Text = "Looking for CLIs…",
    };
    private readonly WrapPanel chips = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock pageText = new() { Foreground = Brushes.Silver, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
    private readonly Button previous, next;
    private readonly Button focusPark = new() { Width = 0, Height = 0, Opacity = 0, IsTabStop = false };
    private readonly DispatcherTimer timer = new() { Interval = TeamWall.RefreshEvery };
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<string, TeamWallTile> tiles = new(StringComparer.Ordinal);
    // Concurrent (M.ORCH-T1014): a tile's reconnect reads it from a thread-pool thread (ConnectFor) while SyncClients and
    // Shutdown change it on the UI thread. A client disposed under a reconnect fails that attach, which the relay contains.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, GatewayClient> clients = new(StringComparer.OrdinalIgnoreCase);
    // The settings as last read or pushed (M.ORCH-T2209): a refresh reads the store only when it has none, so a timed look costs
    // no database read; the status bus's settings push (Follow) and the Refresh button keep it current.
    private OrchestratorSettings? settings;
    private IReadOnlyList<WallSession> all = [];
    private IReadOnlyList<WallGateway> gateways = [];
    private MeshPeers.Snapshot? mesh;
    private volatile HashSet<string> listed = new(StringComparer.Ordinal);
    private int page;
    private bool refreshing, closed;
    // The activity feed's consumer (M.ORCH-T965): this machine's CLIs' agent rows as the dashboard already matched them (no read of
    // its own), aged by the ActivityStaleMinutes setting the wall's refresh loads anyway; and, at phone width, a list in place of tiles.
    private Func<string, AgentBoardRow?>? activityOf;
    private TimeSpan staleAfter = TimeSpan.FromMinutes(OrchestratorSettings.DefaultActivityStaleMinutes);
    private bool phone;
    private readonly MaStackPanel phoneList = new() { Spacing = 8 };
    private readonly ScrollViewer phoneScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, PanningMode = PanningMode.VerticalOnly, Visibility = Visibility.Collapsed };

    private TeamWallWindow()
    {
        Title = "Team Wall";
        Width = 1500;
        Height = 920;
        Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14));
        try { Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/logo.ico")); }
        catch (Exception ex) { log.Warning(ex, "The Team Wall's icon couldn't be loaded"); }

        previous = Bar("‹", "Previous page");
        previous.Click += (_, _) => { page--; Render(); };
        next = Bar("›", "Next page");
        next.Click += (_, _) => { page++; Render(); };
        var refresh = Bar("Refresh", "Look at every gateway now");
        refresh.Click += (_, _) => { settings = null; _ = RefreshAsync(); };

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(previous);
        right.Children.Add(pageText);
        right.Children.Add(next);
        right.Children.Add(refresh);
        right.Children.Add(focusPark);
        var heading = new TextBlock { Text = "Team Wall", Foreground = Brushes.White, FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 16, 0) };
        var bar = new DockPanel { Background = new SolidColorBrush(Color.FromRgb(0x1F, 0x1F, 0x1F)), LastChildFill = true, MinHeight = 40 };
        DockPanel.SetDock(heading, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(heading);
        bar.Children.Add(right);
        bar.Children.Add(chips);

        phoneScroll.SetResourceReference(StyleProperty, "MaBodyScroll");
        phoneScroll.Content = phoneList;
        System.Windows.Automation.AutomationProperties.SetName(phoneList, "What each CLI is doing");
        var body = new Grid { Margin = new Thickness(6) };
        body.Children.Add(tilesHost);
        body.Children.Add(phoneScroll);
        body.Children.Add(empty);
        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(body);
        Content = root;

        tilesHost.SizeChanged += (_, _) => Render();
        SizeChanged += (_, _) => { if (MainWindow.WantsCompact(ActualWidth, ActualHeight, phone) != phone) Render(); };
        StateChanged += (_, _) => { Render(); PauseWhileHidden(); };
        IsVisibleChanged += (_, _) => { Render(); PauseWhileHidden(); };
        Loaded += (_, _) => _ = RefreshAsync();
        timer.Tick += (_, _) => _ = RefreshAsync();
        timer.Start();
        Closed += (_, _) => Shutdown();
    }

    /// <summary>Opens the wall, or brings it forward when it's open already, and returns it; null when it couldn't open. Never
    /// throws. <paramref name="title"/> retitles it (a client's dashboard is the wall of its host, M.ORCH-T1473).
    /// <paramref name="activityOf"/> gives a local session's agent row for its activity strip (M.ORCH-T965); without it no strip shows.</summary>
    public static Window? Open(string? title = null, Func<string, AgentBoardRow?>? activityOf = null)
    {
        try
        {
            if (shown is { } open)
            {
                if (activityOf is not null) open.activityOf = activityOf;
                DashboardWindow.Restore(open);
                return open;
            }
            var wall = new TeamWallWindow { activityOf = activityOf };
            if (title is not null) wall.Title = title;
            shown = wall;
            wall.Closed += (_, _) => { if (ReferenceEquals(shown, wall)) shown = null; };
            wall.Show();
            return wall;
        }
        catch (Exception ex)
        {
            log.Error(ex, "Opening the Team Wall failed; contained");
            return null;
        }
    }

    /// <summary>The settings pushed on the status bus (M.ORCH-T2209), taken by the open wall when they're its own store's.</summary>
    internal static void Follow(MindAttic.Orchestrator.Status.SettingsPayload pushed)
    {
        if (shown is { } open && MindAttic.Orchestrator.Status.StateBus.SameStore(pushed.Store, MindAttic.Orchestrator.Status.StateBus.StoreOf(open.store.Db)))
            open.settings = pushed.Settings;
    }

    /// <summary>Minimized or hidden, no looks at all (M.ORCH-T2209); shown again, one look at once, then every
    /// <see cref="TeamWall.RefreshEvery"/> again.</summary>
    private void PauseWhileHidden()
    {
        var visible = IsVisible && WindowState != WindowState.Minimized;
        if (closed || visible == timer.IsEnabled) return;
        if (!visible) { timer.Stop(); return; }
        timer.Start();
        _ = RefreshAsync();
    }

    private static Button Bar(string text, string tip) =>
        TeamWallTile.FlatButton(text, tip, new Thickness(4, 6, 4, 6), new Thickness(10, 2, 10, 2), 12);

    /// <summary>Takes keyboard focus off a tile's renderer (a click on it opens the pop-out; focus left there would open it
    /// again when the window is next activated).</summary>
    internal void ParkFocus()
    {
        try { focusPark.Focus(); }
        catch (Exception) { }
    }

    /// <summary>How a tile opens its stream: this machine's own session's pipe, or the gateway, with interact when the gateway lists
    /// the session so (M.ORCH-T2557), watch only otherwise.</summary>
    internal Func<CancellationToken, Task<Stream>> ConnectFor(WallSession session)
    {
        if (session.IsLocal)
        {
            var pipe = session.Pipe ?? TermProtocol.PipeName(session.Id);
            return ct => RelayConnection.ConnectPipeAsync(pipe, ct);
        }
        var gateway = session.Gateway;
        var id = session.Id;
        var watch = !session.CanInteract;
        var transport = (settings ?? store.LoadSettings()).Gateway.MeshTransport;
        return ct => clients.TryGetValue(gateway, out var client)
            ? PeerStreams.For(client, transport)(id, watch, ct)
            : Task.FromException<Stream>(new InvalidOperationException($"Gateway {gateway} is no longer configured."));
    }

    /// <summary>Whether a dropped tile should attach again: its host still runs (this machine's), or its gateway still listed it
    /// at the last look (a teammate's). Called off the UI thread.</summary>
    internal Func<bool> AliveFor(WallSession session)
    {
        if (session.IsLocal)
        {
            var id = session.Id;
            return () => !closed && TermSessions.Get(id) is not null;
        }
        var key = session.Key;
        return () => !closed && listed.Contains(key);
    }

    /// <summary>Looks at every source at once and merges what they say. One look at a time; never throws.</summary>
    private async Task RefreshAsync()
    {
        if (refreshing || closed) return;
        refreshing = true;
        try
        {
            var ct = lifetime.Token;
            var settings = this.settings ??= await Task.Run(store.LoadSettings, ct).ConfigureAwait(true);
            staleAfter = TimeSpan.FromMinutes(Math.Max(0, settings.ActivityStaleMinutes));
            timer.Interval = OrchestratorSettings.SecondsSpan(settings.TeamWallRefreshSeconds, 1);
            var remotes = settings.Gateway.Remotes;
            SyncClients(remotes);
            var local = Task.Run(LocalSource, ct);
            var looks = clients.Values.Select(c => RemoteSourceAsync(c, ct)).ToList();
            var meshLook = Task.Run(() => MeshSource(settings), ct);
            var sources = new List<WallSource> { await local.ConfigureAwait(true) };
            sources.AddRange(await Task.WhenAll(looks).ConfigureAwait(true));
            mesh = await meshLook.ConfigureAwait(true);
            if (closed) return;
            // A remote that is a mesh member is labelled from its heartbeat (M.ORCH-T2567) and its protocol (M.ORCH-T2568).
            if (mesh is { } m)
                sources = [.. sources.Select(s => m.Find(s.Gateway) is { } peer ? s with { LastSeenUtc = peer.LastSeenUtc, Notice = peer.NeedsUpdate ? peer.Label : null } : s)];
            // Settings order for the remotes, after this machine's own.
            var order = remotes.Select((r, i) => (r.Name, i)).ToDictionary(x => x.Name, x => x.i, StringComparer.OrdinalIgnoreCase);
            sources = [.. sources.OrderBy(s => s.Gateway == TeamWall.LocalGateway ? -1 : order.GetValueOrDefault(s.Gateway, int.MaxValue))];
            var layout = TeamWall.Merge(all, sources, settings.ExcludeLauncherFromTeamWall);
            all = layout.Tiles;
            gateways = layout.Gateways;
            listed = new HashSet<string>(all.Select(t => t.Key), StringComparer.Ordinal);
            Render();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { log.Error(ex, "Refreshing the Team Wall failed; contained"); }
        finally { refreshing = false; }
    }

    /// <summary>The mesh's other machines and orphaned claims, or null outside a mesh or while its database can't be reached.</summary>
    private static MeshPeers.Snapshot? MeshSource(OrchestratorSettings settings)
    {
        try { return MeshPeers.Read(settings); }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException) { return null; }
    }

    private static WallSource LocalSource()
    {
        try
        {
            var sessions = TermSessions.Enumerate().Select(r => TeamWall.FromLocal(r, "You")).ToList();
            return new WallSource(TeamWall.LocalGateway, "You", true, null, sessions);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Reading this machine's sessions failed; contained");
            return new WallSource(TeamWall.LocalGateway, "You", false, "its sessions couldn't be read", []);
        }
    }

    private static async Task<WallSource> RemoteSourceAsync(GatewayClient client, CancellationToken ct)
    {
        var remote = client.Remote;
        try
        {
            var listing = await client.ListAsync(ct).ConfigureAwait(false);
            return listing.Online
                ? new WallSource(remote.Name, remote.Who, true, null, listing.Sessions.Select(s => TeamWall.FromRemote(remote, s)).ToList())
                : new WallSource(remote.Name, remote.Who, false, listing.Problem, []);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Looking at gateway {Name:l} failed; contained", remote.Name);
            return new WallSource(remote.Name, remote.Who, false, "failed", []);
        }
    }

    /// <summary>One client per configured remote; a remote that changed (URL, pin, token) gets a new one.</summary>
    private void SyncClients(IReadOnlyList<GatewayRemote> remotes)
    {
        var wanted = remotes.Where(r => GatewayRemotes.IsValidName(r.Name))
            .GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.Last()).ToList();
        foreach (var (name, client) in clients.ToArray())
            if (wanted.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)) is not { } r || r != client.Remote)
            {
                clients.TryRemove(new KeyValuePair<string, GatewayClient>(name, client));
                try { client.Dispose(); } catch (Exception) { }
            }
        foreach (var r in wanted)
            if (!clients.ContainsKey(r.Name))
                // Its streams send the gateway the fresh token the member is given since, before theirs expires (M.ORCH-T1041).
                // A peer refusing this machine's key is handed to the daemon, which pairs with it again (M.ORCH-T2602).
                try { clients[r.Name] = new GatewayClient(r, () => GatewayRemotes.Find(store.LoadSettings().Gateway, r.Name), () => MeshJoin.NoteRefused(store, r.Name)); }
                catch (Exception ex) { log.Error(ex, "Setting up gateway {Name:l} failed; contained", r.Name); }
    }

    /// <summary>Lays out the page on screen: its tiles in the grid, streaming up to the cap; every tile off it disposed.</summary>
    private void Render()
    {
        if (closed || !IsLoaded) return;
        try
        {
            phone = MainWindow.WantsCompact(ActualWidth, ActualHeight, phone);
            if (phone)
            {
                RenderPhone();
                return;
            }
            tilesHost.Visibility = Visibility.Visible;
            phoneScroll.Visibility = Visibility.Collapsed;
            var width = tilesHost.ActualWidth;
            var height = tilesHost.ActualHeight;
            var pageSize = TeamWall.PageSize(width, height);
            page = TeamWall.ClampPage(page, all.Count, pageSize);
            var onScreen = TeamWall.Page(all, page, pageSize);
            var visible = IsVisible && WindowState != WindowState.Minimized;
            var streaming = TeamWall.Streaming(onScreen, TeamWall.MaxStreaming, visible);

            var keep = onScreen.Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var key in tiles.Keys.Where(k => !keep.Contains(k)).ToList())
            {
                var gone = tiles[key];
                tiles.Remove(key);
                tilesHost.Children.Remove(gone);
                gone.Dispose();
            }

            var (columns, rows) = TeamWall.Shape(onScreen.Count, width);
            Resize(tilesHost.ColumnDefinitions, columns, () => new ColumnDefinition());
            Resize(tilesHost.RowDefinitions, rows, () => new RowDefinition());
            for (var i = 0; i < onScreen.Count; i++)
            {
                var s = onScreen[i];
                if (!tiles.TryGetValue(s.Key, out var tile))
                {
                    tile = new TeamWallTile(s, this);
                    tiles[s.Key] = tile;
                    tilesHost.Children.Add(tile);
                }
                else tile.Update(s);
                tile.ShowActivity(LineFor(s));
                // Moving a tile to another cell keeps it in the same parent: its renderer's HWND is never torn down.
                Grid.SetColumn(tile, i % columns);
                Grid.SetRow(tile, i / columns);
                if (s.LostSinceUtc is { } since) tile.Pause(MeshPeers.Unreachable(s.Gateway, since) + ": its CLIs show again once it answers.");
                else if (streaming.Contains(s.Key)) tile.Resume();
                else tile.Pause(!visible ? "Paused while the wall is minimized."
                    : !s.Streamable ? "Its terminal host serves one viewer at a time (protocol 1), so watching it would take it from its owner's tab."
                    : "Paused: more tiles than stream at once.");
            }

            var pages = TeamWall.PageCount(all.Count, pageSize);
            pageText.Text = $"{page + 1} / {pages}";
            System.Windows.Automation.AutomationProperties.SetName(pageText, $"Page {page + 1} of {pages}");
            previous.IsEnabled = page > 0;
            next.IsEnabled = page < pages - 1;
            empty.Visibility = all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            empty.Text = gateways.Count <= 1 && !clients.Any()
                ? "No live CLIs here yet, and no teammates' gateways.\nAdd one with: orchestrator gateway remote add <name> <url> --pin <sha256>"
                : "No live CLIs on any gateway right now.";
            ShowChips();
        }
        catch (Exception ex) { log.Error(ex, "Laying out the Team Wall failed; contained"); }
    }

    /// <summary>A session's activity line (M.ORCH-T965): this machine's own, from the row its dashboard tab matched; null for a
    /// teammate's (their gateway sends no activity until the bus kind of M.ORCH-T962, and its masking, M.ORCH-T963) or one unmatched.</summary>
    private CliActivityLine? LineFor(WallSession session)
    {
        if (!session.IsLocal || activityOf is not { } of) return null;
        try { return CliActivityLines.Describe(of(session.Id), DateTime.UtcNow, staleAfter); }
        catch (Exception ex)
        {
            log.Error(ex, "Reading {Key:l}'s activity failed; contained", session.Key);
            return null;
        }
    }

    /// <summary>The phone-width view (M.ORCH-T965): below the dashboard's own phone breakpoint (<see cref="MainWindow.WantsCompact"/>)
    /// a terminal tile is unreadable, so every CLI is a card in one scrolling list instead, with its activity line and age, stale
    /// ones dimmed; a tap opens it larger. No terminal streams in this view: every tile is let go.</summary>
    private void RenderPhone()
    {
        foreach (var tile in tiles.Values)
        {
            tilesHost.Children.Remove(tile);
            try { tile.Dispose(); } catch (Exception ex) { log.Error(ex, "Closing a tile failed; contained"); }
        }
        tiles.Clear();
        tilesHost.Visibility = Visibility.Collapsed;
        phoneScroll.Visibility = all.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        phoneList.Children.Clear();
        foreach (var s in all) phoneList.Children.Add(PhoneCard(s));
        pageText.Text = "";
        previous.IsEnabled = next.IsEnabled = false;
        empty.Visibility = all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        empty.Text = gateways.Count <= 1 && !clients.Any()
            ? "No live CLIs here yet, and no teammates' gateways."
            : "No live CLIs on any gateway right now.";
        ShowChips();
    }

    private Border PhoneCard(WallSession s)
    {
        var line = LineFor(s);
        var text = string.IsNullOrWhiteSpace(s.Title) ? s.Repo ?? s.Id : s.Title!.Trim();
        var exited = s.State == TermSessionStates.Exited;
        var light = new MaStatusLight
        {
            VerticalAlignment = VerticalAlignment.Center,
            Status = exited ? MaStatus.Bad : line is null ? MaStatus.Other : TeamWallTile.StatusOf(line.Freshness),
            Label = exited ? "Exited" : line?.StateWord ?? "Live",
        };
        var who = new TextBlock { Text = s.Person, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var top = new MaStackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        top.Children.Add(light);
        top.Children.Add(who);
        top.Children.Add(name);
        var doing = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = exited ? "Exited" : line is null ? s.IsLocal ? "No activity seen yet" : "Activity isn't shared by this gateway" : $"{line.Text} · {line.Age}",
        };
        doing.SetResourceReference(StyleProperty, "MaMutedText");
        var stack = new MaStackPanel { Spacing = 4 };
        // The card's theme text, not the wall's own dark chrome.
        stack.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "MaText");
        stack.Children.Add(top);
        stack.Children.Add(doing);
        var card = new Border { Child = stack, Cursor = System.Windows.Input.Cursors.Hand, Opacity = line?.Freshness == ActivityFreshness.Stale ? 0.55 : 1 };
        card.SetResourceReference(StyleProperty, "MaCard");
        card.ToolTip = TeamWall.CanPopOut(s) ? s.CanInteract ? "Tap to open it larger and type into it" : "Tap to open it larger, watch only" : "Its host serves one viewer at a time: it can't be opened larger";
        System.Windows.Automation.AutomationProperties.SetName(card, $"{s.Person}: {text}. {doing.Text}");
        card.MouseLeftButtonUp += (_, _) =>
        {
            try { TeamWall.PopOut(s, interact: s.CanInteract); }
            catch (Exception ex) { log.Error(ex, "Opening {Key:l} larger failed; contained", s.Key); }
        };
        return card;
    }

    private static void Resize<T>(IList<T> definitions, int count, Func<T> make)
    {
        while (definitions.Count > count) definitions.RemoveAt(definitions.Count - 1);
        while (definitions.Count < count) definitions.Add(make());
    }

    /// <summary>The header's line per source: green with how many CLIs, or grey "offline" with why in its tooltip.</summary>
    private void ShowChips()
    {
        chips.Children.Clear();
        foreach (var g in gateways)
        {
            var dot = new Ellipse
            {
                Width = 8, Height = 8, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
                Fill = new SolidColorBrush(g.Online ? Color.FromRgb(0x4C, 0xC3, 0x6B) : Color.FromRgb(0x8A, 0x8A, 0x8A)),
            };
            var label = g.Gateway == TeamWall.LocalGateway ? "This machine" : g.Person;
            var text = new TextBlock
            {
                Text = (g.Online ? $"{label}: {g.Sessions}" : g.LostSinceUtc is { } since ? MeshPeers.Unreachable(g.Gateway, since) : $"{label}: offline")
                    + (g.Notice is { } notice ? $" ({notice})" : ""),
                Foreground = g.Notice is not null ? NoticeBrush : g.Online ? Brushes.Gainsboro : Brushes.Gray, VerticalAlignment = VerticalAlignment.Center,
            };
            var chip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 18, 0) };
            chip.Children.Add(dot);
            chip.Children.Add(text);
            chip.ToolTip = g.Online ? $"{label} ({(g.Gateway == TeamWall.LocalGateway ? "this machine" : "gateway " + g.Gateway)}): {g.Sessions} live CLI(s)"
                : $"{label} (gateway {g.Gateway}) is offline: {g.Problem}";
            chips.Children.Add(chip);
        }
        // Mesh machines no gateway here shows (lost or behind on protocol), and claims stranded on a lost machine (M.ORCH-T2567).
        var shown = gateways.Select(g => g.Gateway).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var peer in mesh?.Peers ?? [])
            if (!shown.Contains(peer.Machine) && peer.Label is { } peerLabel)
                chips.Children.Add(new TextBlock { Text = peerLabel, Foreground = peer.Lost ? Brushes.Gray : NoticeBrush, Margin = new Thickness(0, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center });
        foreach (var orphan in mesh?.Orphans ?? [])
            chips.Children.Add(new TextBlock
            {
                Text = orphan.Label, Foreground = NoticeBrush, Margin = new Thickness(0, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center,
                ToolTip = $"Its lease ran out at {orphan.ExpiredUtc.ToLocalTime():HH:mm}; the ticket returns to the queue at {orphan.FreesUtc.ToLocalTime():HH:mm} unless {orphan.Machine} renews it first.",
            });
    }

    private static readonly Brush NoticeBrush = new SolidColorBrush(Color.FromRgb(0xE0, 0xB0, 0x4C));

    private void Shutdown()
    {
        if (closed) return;
        closed = true;
        timer.Stop();
        try { lifetime.Cancel(); } catch (Exception) { }
        lifetime.Dispose();
        foreach (var tile in tiles.Values)
            try { tile.Dispose(); } catch (Exception ex) { log.Error(ex, "Closing a tile failed; contained"); }
        tiles.Clear();
        foreach (var name in clients.Keys)
            if (clients.TryRemove(name, out var client))
                try { client.Dispose(); } catch (Exception) { }
    }
}
