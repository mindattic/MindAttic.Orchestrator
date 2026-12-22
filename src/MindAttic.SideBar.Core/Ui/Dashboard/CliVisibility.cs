using System.Collections.Concurrent;
using System.Diagnostics;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;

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
    /// shown now. False, with why logged, for no such tab, another machine's, a chat, or no running session here.</summary>
    public static bool Set(DashboardModel model, string tabId, bool? visible)
    {
        var log = OrchestratorLog.For("Dashboard");
        bool No(string why)
        {
            if (visible == true) log.Warning("Show CLI {Tab:l}: not shown: {Why:l}", tabId, why);
            return false;
        }
        if (model.Tabs.Get(tabId) is not { } tab) return No("no such tab");
        if (tab.Node is not null) return No($"it runs on {tab.Node}, whose own UI shows it");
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

    private static bool IsShown(string tabId) =>
        TermViewerSlot.IsHeld(tabId) || (Shown.TryGetValue(tabId, out var window) && !Exited(window));

    private static void Hide(string tabId, Serilog.ILogger log)
    {
        if (!Shown.TryRemove(tabId, out var window)) return;
        using (window)
        {
            try
            {
                if (window.HasExited) return;
                // The CLI's host is untouched.
                AttachClosing.End(tabId, window, "Show CLI off (CliVisibility.Hide)");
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
