using System.Collections.Concurrent;
using System.Diagnostics;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;
using MindAttic.SideBar.Ui.Dashboard.Tabs;

namespace MindAttic.SideBar.Ui.Dashboard;

/// <summary>Shows (<paramref name="Visible"/> true) or hides (false) CLI tab <paramref name="TabId"/>'s own window, or with none
/// only asks (M.ORCH-T4895); answers whether it is shown now.</summary>
public sealed record CliVisibleCommand(string TabId, bool? Visible = null)
{
    public const string Name = "cmd.cli.visible";
}

/// <summary>Sets whether a CLI started on <paramref name="Login"/> opens its own window (true), runs headless (false), or follows
/// the global Show CLI windows setting (null), as the login's User Settings choose (M.ORCH-T4926).</summary>
public sealed record SetLoginCliWindowsCommand(string Login, bool? Show)
{
    public const string Name = "cmd.login.setCliWindows";
}

/// <summary>
/// A headless CLI made visible by hand (owner, 2026-12-12: "you can toggle visibility on or off if you want to see the cli";
/// M.ORCH-T4895): on opens the CLI itself on its CliHost session (<see cref="FallbackViewers.OpenOwn"/>, which holds the
/// session's viewer slot) as a tab titled "RD: Repo" in its login's own Windows Terminal window running <c>orchestrator attach</c>,
/// one window per login in the login's colour (M.ORCH-T4981), or in a TermViewer window without Windows Terminal; off closes
/// the tab or window this opened (it ends the attach, never the CLI). The CLI runs on headless either way; the
/// bridge page stays. Only a CliHost CLI on this machine has one: a chat runs in ChatHost with no console to show.
/// </summary>
public static class CliVisibility
{
    /// <summary>The windows opened here, by session id.</summary>
    private static readonly ConcurrentDictionary<string, Process> Shown = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The window title of each peer's CLI opened or asked for here, by tab id (M.ORCH-T5480): what finds its window.</summary>
    private static readonly ConcurrentDictionary<string, string> PeerTitles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Each tab's show lock, so one tab's window is opened by one caller at a time.</summary>
    private static readonly ConcurrentDictionary<string, object> ShowLocks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How long a window shown here has to take its slot before it counts as shown anyway.</summary>
    private static readonly TimeSpan SlotWait = TimeSpan.FromSeconds(3);

    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        commands.Handle<CliVisibleCommand, bool>(CliVisibleCommand.Name, p => Set(model, p.TabId, p.Visible));
        commands.Handle<SetLoginCliWindowsCommand, bool>(SetLoginCliWindowsCommand.Name, p => SetLoginDefault(model, p.Login, p.Show));
        CliWindows.Add(commands, model);
    }

    /// <summary>Tab <paramref name="tabId"/>'s own window as of now: whether it is shown, and the window opened here (null when
    /// none is, or another viewer holds its slot) (M.ORCH-T4983).</summary>
    internal static (bool Shown, Process? Window) WindowOf(string tabId) =>
        (IsShown(tabId), Shown.TryGetValue(tabId, out var window) && !Exited(window) ? window : null);

    /// <summary>Saves <paramref name="login"/>'s own choice (null: follow the global setting) into the settings' per-login map,
    /// one entry per login whatever the casing, and publishes the preferences again; false for a blank login.</summary>
    public static bool SetLoginDefault(DashboardModel model, string login, bool? show)
    {
        if (AccountDirs.Normalize(login) is not { } email) return false;
        model.Store.UpdateSettings(s =>
        {
            var map = new Dictionary<string, bool>(s.ShowCliWindowsByLogin, StringComparer.Ordinal);
            foreach (var same in map.Keys.Where(k => k.Equals(email, StringComparison.OrdinalIgnoreCase)).ToList()) map.Remove(same);
            if (show is { } on) map[email] = on;
            return s with { ShowCliWindowsByLogin = map };
        });
        PreferencesModel.For(model).Tick();
        OrchestratorLog.For("Dashboard").Information("Show CLI windows for {Login:l}: {Choice:l}", email,
            show is { } v ? (v ? "shown" : "hidden") : "follows the global setting");
        return true;
    }

    /// <summary>
    /// Applies Show CLI windows (M.ORCH-T4926) to every CLI that starts on this machine from now on, however it was started (a
    /// frontend's New CLI or Open Project, /allocate, Quick Load, the CLI): each new terminal tab whose session started after
    /// this call opens its own window when its login's setting says so (<see cref="OrchestratorSettings.ShowsCliWindow"/>).
    /// CLIs already running are left as they are. Called once by the one host that owns the machine's tabs (UiHost), so two
    /// frontends never open two windows.
    /// </summary>
    public static void Watch(DashboardModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var since = DateTime.UtcNow;
        var seen = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        model.Tabs.Changed += () =>
        {
            foreach (var login in model.Tabs.Slice().Logins)
                foreach (var tab in login.Tabs)
                    if (tab.Kind == Tabs.TabKind.Terminal && tab.Node is null && seen.TryAdd(tab.Id, 0))
                    {
                        var (email, id) = (login.Login, tab.Id);
                        ThreadPool.QueueUserWorkItem(_ => ShowIfWanted(model, email, id, since));
                    }
        };
    }

    /// <summary>The CLIs added from a frontend's New CLI (M.ORCH-T5102): they start headless with the keyboard in the frontend,
    /// whatever Show CLI windows says; Show CLI still opens one by hand.</summary>
    private static readonly ConcurrentDictionary<string, byte> AddedInUi = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Keeps CLI <paramref name="tabId"/>, just added from a frontend, headless: <see cref="Watch"/> opens no window for it.</summary>
    public static void KeepHeadless(string tabId) => AddedInUi.TryAdd(tabId, 0);

    private static void ShowIfWanted(DashboardModel model, string login, string tabId, DateTime since)
    {
        try
        {
            if (AddedInUi.ContainsKey(tabId)) return;
            if (TermSessions.Get(tabId) is not { } session || session.StartedUtc < since) return;
            if (!model.Store.LoadSettings().ShowsCliWindow(login)) return;
            Set(model, tabId, true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "Show CLI windows: {Tab:l} couldn't be shown", tabId);
        }
    }

    /// <summary>Sets tab <paramref name="tabId"/>'s window as <paramref name="visible"/> asks (null: leaves it); whether it is
    /// shown now. Another machine's CLI opens attached over its mesh link (<see cref="SetPeer"/>). False, with why logged, for no
    /// such tab, a chat, or no running session here.</summary>
    public static bool Set(DashboardModel model, string tabId, bool? visible)
    {
        var log = OrchestratorLog.For("Dashboard");
        bool No(string why)
        {
            if (visible == true) log.Warning("Show CLI {Tab:l}: not shown: {Why:l}", tabId, why);
            return false;
        }
        if (PeerSession.OfTab(tabId) is { } peer) return SetPeer(model, tabId, peer, visible, log, No);
        if (model.Tabs.Get(tabId) is not { } tab) return No("no such tab");
        if (tab.Kind != Tabs.TabKind.Terminal) return No("a chat runs in ChatHost, with no console to show");
        if (TermSessions.Get(tabId) is not { HostPid: > 0 } session) return No("its session isn't running here");
        switch (visible)
        {
            case true:
                // One show at a time per tab (bughunt M.ORCH-T5465): two callers at once (a new CLI's own Focus and Show CLI
                // windows) both saw it unshown and each opened a window, the first left untracked.
                lock (ShowLocks.GetOrAdd(tabId, _ => new object()))
                {
                    if (IsShown(tabId)) return true;
                    if (Shown.TryRemove(tabId, out var gone)) gone.Dispose();
                    if (FallbackViewers.OpenOwn(session) is not { } window) return No("neither a Windows Terminal tab nor a TermViewer could start; the log says why");
                    Shown[tabId] = window;
                    // Its close button closes the CLI too (M.ORCH-T5255); Hide lets it go first, so SideBar's own close doesn't.
                    CliLifetimes.WatchWindow(model, tabId, window, w =>
                    {
                        if (!Shown.TryGetValue(tabId, out var held) || !ReferenceEquals(held, w) ||
                            !Shown.TryRemove(new KeyValuePair<string, Process>(tabId, w))) return false;
                        w.Dispose();
                        return true;
                    });
                    var until = DateTime.UtcNow + SlotWait;
                    while (!TermViewerSlot.IsHeld(tabId) && !window.HasExited && DateTime.UtcNow < until) Thread.Sleep(50);
                    log.Information("Show CLI {Tab:l}: its own window is open", tabId);
                    return !window.HasExited;
                }
            case false:
                Hide(tabId, log);
                // The closed window's viewer slot is let go by CliHost a moment after the window exits; answer once it has,
                // so the page's toggle reads Show CLI again (live proof, M.ORCH-T4927).
                var freed = DateTime.UtcNow + SlotWait;
                while (TermViewerSlot.IsHeld(tabId) && DateTime.UtcNow < freed) Thread.Sleep(50);
                return IsShown(tabId);
            default:
                return IsShown(tabId);
        }
    }

    /// <summary>
    /// <see cref="Set"/> for <paramref name="peer"/>'s CLI (M.ORCH-T5480): shown, it is a Windows Terminal window here running
    /// <c>orchestrator attach machine:session --supervised</c> (<see cref="FallbackViewers.OpenPeer"/>), which waits by itself for a
    /// link that is down. Closing the window, by hand or by hiding it, only detaches: the CLI is its own machine's, and runs on.
    /// </summary>
    private static bool SetPeer(DashboardModel model, string tabId, PeerSession peer, bool? visible, Serilog.ILogger log, Func<string, bool> no)
    {
        if (visible == true)
        {
            lock (ShowLocks.GetOrAdd(tabId, _ => new object()))
            {
                if (IsShown(tabId)) return true;
                if (PeerCliOf(model, tabId) is not { } session) return no("the last mesh read doesn't list it");
                if (Shown.TryRemove(tabId, out var gone)) gone.Dispose();
                // Its tab carries whether its window is shown, as this machine's own CLIs' do.
                if (model.Tabs.Get(tabId) is null) PeerCommands.Open(model, new OpenPeerTabCommand(session.Gateway, session.Id));
                var (title, look) = PeerLook(session);
                if (FallbackViewers.OpenPeer(peer, title, look) is not { } window) return no("no Windows Terminal window could start for it; the log says why");
                Shown[tabId] = window;
                PeerTitles[tabId] = title;
                CliLifetimes.WatchWindow(model, tabId, window, w =>
                {
                    if (!Shown.TryRemove(new KeyValuePair<string, Process>(tabId, w))) return false;
                    w.Dispose();
                    model.Tabs.SetWindow(tabId, false, null);
                    return true;
                });
                log.Information("Show CLI {Tab:l}: its own window is open, attached over its mesh link", tabId);
                return !Exited(window);
            }
        }
        if (visible == false)
        {
            Hide(tabId, log);
            var freed = DateTime.UtcNow + SlotWait;
            while (TermViewerSlot.IsHeld(peer.Address) && DateTime.UtcNow < freed) Thread.Sleep(50);
        }
        return IsShown(tabId);
    }

    /// <summary>The CLI behind peer tab <paramref name="tabId"/> as the last mesh read lists it.</summary>
    private static WallSession? PeerCliOf(DashboardModel model, string tabId) =>
        model.MeshFeed.Last?.Sources.SelectMany(s => s.Sessions).FirstOrDefault(s => string.Equals(s.Key, tabId, StringComparison.OrdinalIgnoreCase));

    /// <summary>A peer CLI's window: the title as this machine's own ("RD: Repo") after its machine's name, and its login's look here.</summary>
    private static (string Title, LoginLook Look) PeerLook(WallSession session)
    {
        var email = AccountDirs.Normalize(session.Login);
        var look = LoginLook.For(email is null ? "" : new AccountDirs().For(email).Directory, email);
        var name = !string.IsNullOrWhiteSpace(session.Repo) ? session.Repo : !string.IsNullOrWhiteSpace(session.Title) ? session.Title : session.Id;
        return (FallbackViewers.WtTitle($"{session.Gateway} {look.Initials}: {name}"), look);
    }

    /// <summary>Works out peer tab <paramref name="tabId"/>'s window title when it isn't known, as after UiHost started again with the
    /// window still open; nothing for this machine's own.</summary>
    internal static void KnowPeer(DashboardModel model, string tabId)
    {
        if (PeerSession.OfTab(tabId) is null || PeerTitles.ContainsKey(tabId) || PeerCliOf(model, tabId) is not { } session) return;
        PeerTitles.TryAdd(tabId, PeerLook(session).Title);
    }

    /// <summary><paramref name="login"/> as it is, each of its peer tabs' window titles known (<see cref="KnowPeer"/>), so arranging and
    /// focus mode find those windows too.</summary>
    internal static LoginTabs KnowPeers(DashboardModel model, LoginTabs login)
    {
        foreach (var tab in login.Tabs) KnowPeer(model, tab.Id);
        return login;
    }

    /// <summary>The title of peer tab <paramref name="tabId"/>'s window; null when it isn't known.</summary>
    internal static string? PeerTitle(string tabId) => PeerTitles.GetValueOrDefault(tabId);

    private static bool IsShown(string tabId) =>
        TermViewerSlot.IsHeld(PeerSession.SlotOf(tabId)) || (Shown.TryGetValue(tabId, out var window) && !Exited(window));

    private static void Hide(string tabId, Serilog.ILogger log)
    {
        if (!Shown.TryRemove(tabId, out var window)) return;
        using (window)
        {
            try
            {
                if (window.HasExited) return;
                // The CLI's host is untouched.
                AttachClosing.End(PeerSession.SlotOf(tabId), window, "Show CLI off (CliVisibility.Hide)");
                log.Information("Show CLI {Tab:l}: its own window is closed; the CLI runs on headless", tabId);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                log.Warning(ex, "Show CLI {Tab:l}: its window couldn't be closed", tabId);
            }
        }
    }

    private static bool Exited(Process window)
    {
        try { return window.HasExited; }
        catch (InvalidOperationException) { return true; }
    }
}
