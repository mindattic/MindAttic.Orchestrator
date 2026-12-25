using System.Collections.Concurrent;
using MindAttic.SideBar.Activity;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;
using ChatRow = MindAttic.SideBar.Ui.Contract.ChatRow;
using ChatStatus = MindAttic.SideBar.Ui.Contract.ChatStatus;
using MindAttic.SideBar.Ui.Dashboard.Notices;
using MindAttic.SideBar.Ui.Dashboard.Tabs;

namespace MindAttic.SideBar.Ui.Dashboard.Sessions;

/// <summary>
/// The open CLIs of a host with no panes (M.ORCH-T4110), UiHost's: each terminal tab of the tabs slice that runs on this machine
/// and has a running CliHost session, which is typed into over the session's pipe (<see cref="TermSendKeys"/>, as
/// <c>orchestrator send</c> does). No CLI is on screen here, so a page names the one it shows; what a run did is a shared toast.
/// The tab a window last reported on screen (<see cref="Chose"/>) is kept, with the one each login last had there, so
/// <see cref="Capture"/> saves them as WPF saves each person's chosen tab (M.ORCH-T4302).
/// <paramref name="sessions"/> lists the CliHost sessions (<see cref="TermSessions.Enumerate()"/> by default) and
/// <paramref name="type"/> types text and Enter into the session an id names; <paramref name="start"/> starts a request's CLI in a
/// new CliHost and gives its session id (<see cref="TermLauncher"/> by default); <paramref name="badges"/> reads each session's
/// badge (<see cref="TermActivity.Read"/> by default), which says its CLI's pid and the Claude session it is in (M.ORCH-T4292).
/// </summary>
public sealed class CliHostOpenClis(DashboardModel model, Func<IReadOnlyList<TermSessionRecord>>? sessions = null,
    Func<string, string, Task<bool>>? type = null, Func<PaneRequest, string>? start = null,
    Func<IReadOnlyDictionary<string, TermActivityEntry>>? badges = null) : IOpenClis
{
    private readonly ConcurrentDictionary<string, Cli> clis = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (string Id, DateTime AtUtc)> reopened = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ChatCli> chats = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ChatCli> listed = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, long> chosen = new(StringComparer.OrdinalIgnoreCase);
    private long choices;
    private volatile string? shown;
    private RestoreState? previous;

    public IReadOnlyList<IOpenCli> Open
    {
        get
        {
            var running = Running();
            var open = new List<IOpenCli>();
            foreach (var tab in model.Tabs.Slice().Logins.SelectMany(l => l.Tabs))
            {
                if (tab.Node is not null || tab.Kind != TabKind.Terminal || !running.TryGetValue(tab.Id, out var session)) continue;
                var cli = clis.GetOrAdd(tab.Id, id => new(this, id));
                cli.Name = tab.Title;
                cli.Directory = session.Cwd?.Trim() ?? "";
                cli.Login = session.Login;
                // What started it (its pane file) reopens it the same; a session with none has its record's command line.
                cli.Request = TermPaneFile.Read(tab.Id)
                    ?? new(tab.Title, cli.Directory) { Repo = session.Repo, ConfigDir = session.ConfigDir, Email = session.Login, CommandLine = session.CommandLine };
                open.Add(cli);
            }
            foreach (var gone in clis.Keys.Where(id => !running.ContainsKey(id)).ToList()) clis.TryRemove(gone, out _);
            open.AddRange(OpenChats());
            return open;
        }
    }

    public IOpenCli? Shown => null;

    /// <summary>The last run's autosave, set by <see cref="StartRestore.Begin"/> when it read one: the tabs it had chosen and
    /// the one it had on screen stay so until a window reports another.</summary>
    public RestoreState? Previous
    {
        get => previous;
        set
        {
            previous = value;
            foreach (var id in SessionsModel.RememberedTerms(value)) chosen.TryAdd(id, Interlocked.Increment(ref choices));
            shown ??= SessionsModel.RememberedShown(value);
            if (model.Sessions.Page is null) model.Sessions.KeepPage(value?.Page);
        }
    }

    /// <summary>A window shows tab <paramref name="tabId"/> (null for none): it is the one on screen and its login's chosen
    /// one. False when that is what was on screen already.</summary>
    public bool Chose(string? tabId)
    {
        if (string.Equals(shown, tabId, StringComparison.OrdinalIgnoreCase)) return false;
        shown = tabId;
        if (tabId is { Length: > 0 }) chosen[tabId] = Interlocked.Increment(ref choices);
        return true;
    }

    /// <summary>The tab saved on CliHost session <paramref name="from"/> was reopened in <paramref name="to"/>, which is now
    /// what was chosen or on screen in its place.</summary>
    public void Moved(string? from, string to)
    {
        if (from is not { Length: > 0 }) return;
        if (chosen.TryRemove(from, out var at)) chosen[to] = at;
        if (string.Equals(shown, from, StringComparison.OrdinalIgnoreCase)) shown = to;
    }

    /// <summary>The tab on screen and, by login of the tabs slice, the tab of this machine's it last had there: what the
    /// sessions slice carries (<see cref="SessionsModel.Keep"/>, M.ORCH-T4349).</summary>
    public (string? Shown, IReadOnlyDictionary<string, string> Chosen) Kept()
    {
        var byLogin = new Dictionary<string, string>();
        foreach (var login in model.Tabs.Slice().Logins)
            if (login.Tabs.Where(t => t.Node is null && chosen.ContainsKey(t.Id)).MaxBy(t => chosen.GetValueOrDefault(t.Id)) is { } tab)
                byLogin[login.Login] = tab.Id;
        return (shown, byLogin);
    }

    /// <summary>The open CLIs as a save state, with the tab each login last had on screen as its chosen one and the one on
    /// screen now selected.</summary>
    public RestoreState Capture(string reason, bool clean)
    {
        var state = OpenCliSaveAll.Capture(this, reason, clean);
        var picked = state.Tabs.Where(t => t.HostId is { Length: > 0 } id && chosen.ContainsKey(id))
            .GroupBy(t => t.Login ?? "", StringComparer.OrdinalIgnoreCase)
            .Select(g => g.MaxBy(t => chosen.GetValueOrDefault(t.HostId!))!.HostId!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<RestoreTab> tabs = [.. state.Tabs.Select(t => t.HostId is { } id && picked.Contains(id) ? t with { Chosen = true } : t)];
        var at = shown is { } on ? tabs.FindIndex(t => string.Equals(t.HostId, on, StringComparison.OrdinalIgnoreCase)) : -1;
        return state with { Tabs = tabs, SelectedTab = at >= 0 ? at : null, Page = model.Sessions.Page };
    }

    public void Notify(string title, string text) =>
        model.Notices.Publish(Guid.NewGuid().ToString("N"), new ToastRow(title, text, "working", DateTime.UtcNow));

    /// <summary>The running CliHost session <paramref name="tab"/> was saved on, else the one it was reopened in here, read
    /// from the sessions themselves so it holds before the tabs slice has them (M.ORCH-T4290). One just reopened counts while it
    /// comes up (<see cref="OpenCliLoadAll.ReadyTimeout"/>), so it is never opened twice.</summary>
    public IOpenCli? OpenOf(RestoreTab tab)
    {
        var running = Running();
        if (tab.HostId is { Length: > 0 } host && running.TryGetValue(host, out var session)) return Known(host, session, tab.Request.Title);
        if (tab.SessionId is { Length: > 0 } claude && Badges().FirstOrDefault(b => string.Equals(b.Value.SessionId, claude, StringComparison.OrdinalIgnoreCase)) is { Key: { } term }
            && running.TryGetValue(term, out var same)) return Known(term, same, tab.Request.Title);
        // A tab reopened as a chat (M.ORCH-T4859) is open while its chat is listed, or still coming up.
        if (KeyOf(tab) is { } chatKey && chats.TryGetValue(chatKey, out var chat))
        {
            if (model.Tabs.Get(chat.Id) is not null || DateTime.UtcNow - chat.AtUtc < OpenCliLoadAll.ReadyTimeout) return chat;
            chats.TryRemove(chatKey, out _);
        }
        if (KeyOf(tab) is not { } key || !reopened.TryGetValue(key, out var was)) return null;
        if (running.TryGetValue(was.Id, out var again)) return Known(was.Id, again, tab.Request.Title);
        if (DateTime.UtcNow - was.AtUtc < OpenCliLoadAll.ReadyTimeout) return clis.GetOrAdd(was.Id, id => new(this, id) { Name = tab.Request.Title, Directory = tab.Request.Directory });
        reopened.TryRemove(key, out _);
        return null;
    }

    private Cli Known(string id, TermSessionRecord session, string title)
    {
        var cli = clis.GetOrAdd(id, key => new(this, key));
        if (cli.Name.Length == 0) cli.Name = title;
        if (cli.Directory.Length == 0) cli.Directory = session.Cwd?.Trim() ?? "";
        cli.Login ??= session.Login;
        return cli;
    }

    private static string? KeyOf(RestoreTab tab) => tab.HostId is { Length: > 0 } host ? host : tab.SessionId is { Length: > 0 } session ? session : null;

    /// <summary>Resumes the CLI the Foreman parked (M.ORCH-T5558) that <paramref name="tab"/> was saved from; null for none, or when it
    /// didn't start.</summary>
    public IOpenCli? ResumeParked(RestoreTab tab)
    {
        if (ParkedClis.All().FirstOrDefault(p => p.Id.Equals(tab.HostId, StringComparison.OrdinalIgnoreCase)
            || p.SessionId.Equals(tab.SessionId, StringComparison.OrdinalIgnoreCase)) is not { } parked) return null;
        try
        {
            var cli = clis.GetOrAdd(ParkedClis.Resume(parked.Id, start ?? Start), key => new(this, key));
            (cli.Name, cli.Directory, cli.Login, cli.Request, cli.HandoffCode) = (parked.Title, parked.Request.Directory, parked.Login, parked.Request, tab.HandoffCode);
            return cli;
        }
        catch (InvalidOperationException) { return null; }
    }

    public (IOpenCli? Cli, string Line) Reopen(RestoreTab tab)
    {
        var request = tab.Request;
        try
        {
            var dirs = new AccountDirs();
            request = SessionRestoreStore.ReopenRequest(tab, login => login is null ? Setup.AgentGate.ClaudeDir : dirs.For(login).Directory, LoginLook.ForConfigDir);
            // The login Launcher menu is retired (M.ORCH-T3326): a state saved before that still lists one, which isn't reopened.
            if (request.IsMenu) return (null, $"{request.Title}: the Launcher menu is retired, not reopened");
            if (start is null && ReopenChat(tab, request) is { } chat) return chat;
            var id = (start ?? Start)(request);
            var cli = clis.GetOrAdd(id, key => new(this, key));
            cli.Name = request.Title;
            cli.Directory = request.Directory;
            cli.Login = request.Email;
            cli.Request = request;
            cli.HandoffCode = tab.HandoffCode;
            if (KeyOf(tab) is { } key) reopened[key] = (id, DateTime.UtcNow);
            return (cli, $"{request.Title} in {request.Directory}: reopened{(SessionRestoreStore.Resumes(tab) ? " on its session" : "")}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return (null, $"{request.Title} in {request.Directory}: not reopened ({ex.Message})");
        }
    }

    /// <summary>
    /// Reopens a Claude tab as a chat (M.ORCH-T4859), as a new Claude CLI opens (M.ORCH-T4853): its saved Claude session resumed in
    /// ChatHost on the same login and folder, the page showing its earlier turns, and what quick load types (its /quickload,
    /// /crossrepo, /allocate) sent as messages; an elevated tab's chat elevated too (M.ORCH-T4886). Null, and it reopens as a
    /// terminal, for another provider, a raw command line, or a process with no link to ChatHost.
    /// </summary>
    private (IOpenCli? Cli, string Line)? ReopenChat(RestoreTab tab, PaneRequest request)
    {
        if (!request.Provider.Equals(SideBar.Providers.Claude, StringComparison.OrdinalIgnoreCase) || request.DirectProvider
            || request.CommandLine is not null) return null;
        if (!NewCli.TryChatOpener(model, out var open) || !NewCli.TryChatSender(model, out var send)) return null;
        var settings = model.Store.LoadSettings();
        if ((NodeAdmission.StartHeld(settings) ?? DiskGuard.StartHeld(settings)) is { } held) throw new InvalidOperationException(held);
        var resume = Guid.TryParse(tab.SessionId, out _) ? tab.SessionId : null;
        var chatId = Task.Run(() => open(new(request.Email ?? "", request.Directory) { Resume = resume, Title = request.Title, Elevated = request.Elevated }, CancellationToken.None))
            .GetAwaiter().GetResult();
        var cli = new ChatCli(chatId, send) { Name = request.Title, Directory = request.Directory, Login = request.Email, Request = request,
            HandoffCode = tab.HandoffCode, SessionId = resume };
        if (KeyOf(tab) is { } key) chats[key] = cli;
        return (cli, $"{request.Title} in {request.Directory}: reopened as a chat{(resume is null ? "" : " on its session")}");
    }

    /// <summary>Has the daemon start <paramref name="request"/>'s CLI headless in a new CliHost, as a new CLI starts
    /// (<see cref="NewCli.Start"/>, M.ORCH-T5045); throws with why when the memory or disk guard holds new work, or it couldn't start.</summary>
    private string Start(PaneRequest request) => NewCli.StartPaneThroughEngine(model.Store, request);

    /// <summary>The Claude session the last run's autosave had for CliHost session <paramref name="id"/>.</summary>
    private string? SavedSession(string id) =>
        previous?.Tabs.FirstOrDefault(t => string.Equals(t.HostId, id, StringComparison.OrdinalIgnoreCase))?.SessionId;

    private Dictionary<string, TermSessionRecord> Running()
    {
        var running = new Dictionary<string, TermSessionRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var session in (sessions ?? TermSessions.Enumerate)())
            if (!session.Exited && !session.IsMenu && session.Id.Length > 0 && TermPaneFile.Read(session.Id)?.IsSignIn != true) running[session.Id] = session;
        return running;
    }

    private IReadOnlyDictionary<string, TermActivityEntry> Badges() => badges is not null ? badges() : TermActivity.Read(DateTime.UtcNow);

    private Task<bool> TypeAsync(string id, string text) =>
        type is not null ? type(id, text) : CliHostInput.SendAsync(TermProtocol.PipeName(id), text, submit: true, CancellationToken.None);

    /// <summary>This machine's open chats as CLIs (M.ORCH-T4862), so quick save and the autosave keep them as tabs that reopen as
    /// chats on their Claude session; none in a process with no ChatHost link.</summary>
    private List<IOpenCli> OpenChats()
    {
        if (!NewCli.TryChatLister(model, out var list) || !NewCli.TryChatSender(model, out var send)) return [];
        var rows = list().Where(r => r.Node is null && r.Status != ChatStatus.Unavailable).ToList();
        var open = new List<IOpenCli>();
        foreach (var row in rows)
        {
            var login = string.IsNullOrEmpty(row.Login) ? null : row.Login;
            var known = listed.GetOrAdd(row.ChatId, id => new ChatCli(id, send));
            known.Name = row.Title;
            known.Directory = row.Cwd;
            known.Login = login;
            known.SessionId = row.SdkSessionId;
            known.Request = new PaneRequest(row.Title, row.Cwd) { Email = login };
            open.Add(known);
        }
        foreach (var gone in listed.Keys.Where(id => rows.All(r => r.ChatId != id)).ToList()) listed.TryRemove(gone, out _);
        return open;
    }

    /// <summary>A CLI quick load reopened as a chat (M.ORCH-T4859): ready at once, typed into by sending a chat message.</summary>
    private sealed class ChatCli(string chatId, NewCli.SendChat send) : IOpenCli
    {
        public string Id => chatId;

        public DateTime AtUtc { get; } = DateTime.UtcNow;

        public string Name { get; set; } = "";

        public string Directory { get; set; } = "";

        public PaneRequest Request { get; set; } = new("", "");

        public string? Login { get; set; }

        public string? SessionId { get; set; }

        public string? TermId => null;

        public int? CliPid => null;

        public bool Ended => false;

        public bool Parked => false;

        public bool Ready => true;

        public string? HandoffCode { get; set; }

        public async Task<bool> TypeAsync(string text)
        {
            try
            {
                await send(chatId, text, CancellationToken.None).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                OrchestratorLog.For("Dashboard").Warning("Quick load: chat {ChatId:l} didn't take a message: {Why:l}", chatId, ex.Message);
                return false;
            }
        }
    }

    private sealed class Cli(CliHostOpenClis owner, string id) : IOpenCli
    {
        public string Name { get; set; } = "";

        public string Directory { get; set; } = "";

        public PaneRequest Request { get; set; } = new("", "");

        public string? Login { get; set; }

        private string? lastSession;

        /// <summary>Its badge's Claude session, else the last one known (M.ORCH-T5768): badges read as none once their file is 90
        /// seconds old and name no session before a CLI's first turn, and an autosave then must not forget what to resume.</summary>
        public string? SessionId => owner.Badges().TryGetValue(id, out var entry) && entry.SessionId is { Length: > 0 } now
            ? lastSession = now
            : lastSession ??= owner.SavedSession(id) ?? SessionRestoreStore.ResumedSession(Request);

        public string? TermId => id;

        public int? CliPid => owner.Badges().TryGetValue(id, out var entry) ? entry.CliPid : null;

        public bool Ended => !owner.Running().ContainsKey(id);

        public bool Parked => false;

        public string? HandoffCode { get; set; }

        public Task<bool> TypeAsync(string text) => owner.TypeAsync(id, text);
    }
}
