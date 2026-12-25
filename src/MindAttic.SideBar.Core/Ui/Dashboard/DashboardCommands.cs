using System.Text.Json;
using MindAttic.SideBar.Billing;
using MindAttic.SideBar.Tickets;
using MindAttic.SideBar.Ui.Dashboard.Notices;
using MindAttic.SideBar.Ui.Dashboard.People;
using MindAttic.SideBar.Ui.Dashboard.Plans;
using MindAttic.SideBar.Ui.Dashboard.Presence;
using MindAttic.SideBar.Ui.Dashboard.Prompts;
using MindAttic.SideBar.Ui.Dashboard.Sessions;

namespace MindAttic.SideBar.Ui.Dashboard;

/// <summary>Something only the window's own process can do, handed back by a command instead of done by it (M.ORCH-T3691): UiHost
/// never opens a window, so Electron main (or the WPF view model) carries it out. <see cref="Target"/> is a path, a ticket id or
/// empty, by <see cref="Kind"/>; <see cref="Launch"/> is the program a ticket kind starts, since only Core knows where Tickets
/// Desktop is installed.</summary>
public sealed record HostInstruction(string Kind, string Target, HostLaunch? Launch = null)
{
    /// <summary>Open the file at <see cref="Target"/> in whatever program opens it.</summary>
    public const string OpenFile = "openFile";

    /// <summary>Show the file at <see cref="Target"/> selected in Explorer.</summary>
    public const string RevealFile = "revealFile";

    /// <summary>Open ticket <see cref="Target"/> in Tickets Desktop (over the app bus when it listens).</summary>
    public const string OpenTicket = "openTicket";

    /// <summary>Open Tickets Desktop, or bring it forward.</summary>
    public const string OpenTicketsApp = "openTicketsApp";

    /// <summary>Open the Roadmap in Tickets Desktop where it was left.</summary>
    public const string OpenRoadmap = "openRoadmap";

    /// <summary>Show the window that picks projects to commit and push.</summary>
    public const string ShowCommitProjects = "showCommitProjects";

    /// <summary>Show the window that commits and pushes every dirty project, from login <see cref="Target"/>'s tab (empty: the
    /// one shown).</summary>
    public const string ShowCommitAll = "showCommitAll";
}

/// <summary>A program and its arguments, for the window process to start (M.ORCH-T4031).</summary>
public sealed record HostLaunch(string Program, IReadOnlyList<string> Arguments);

/// <summary>Opens ticket <paramref name="Id"/> in Tickets Desktop (any ticket link in the window).</summary>
public sealed record OpenTicketCommand(string Id)
{
    public const string Name = "cmd.tickets.open";
}

/// <summary>The upper-right Tickets button: opens Tickets Desktop, or brings it forward.</summary>
public sealed record OpenTicketsAppCommand
{
    public const string Name = "cmd.tickets.app";
}

/// <summary>The Dashboard menu's Roadmap item, and the sidebar's Stories strip, which opens it at <see cref="Repo"/> (null: where it was left).</summary>
public sealed record ShowRoadmapCommand
{
    public string? Repo { get; init; }

    public const string Name = "cmd.roadmap.show";
}

/// <summary>One named command: its params and result types, where the WPF dashboard invokes it, and whether this host runs it.</summary>
public sealed record DashboardCommand(string Name, Type Params, Type Result, string Origin, bool Handled);

/// <summary>What invoking a command came to: its result, or why it was refused (never both).</summary>
public sealed record CommandOutcome(string Name, object? Result, IReadOnlyList<string> Problems)
{
    /// <summary>Whether it ran.</summary>
    public bool Ok => Problems.Count == 0;

    /// <summary>The result as <typeparamref name="T"/>, or default when it was refused or is something else.</summary>
    public T? ResultAs<T>() => Result is T result ? result : default;

    internal static CommandOutcome Refused(string name, params string[] problems) => new(name, null, problems);
}

/// <summary>
/// Every dashboard action as a named, typed command (M.ORCH-T3691): each is declared once with its params record, result record,
/// where WPF invokes it and how its params are checked, and handled where the work lives, so the WPF menus, buttons and tray and a
/// later UiHost's JSON-RPC router (<c>cmd.*</c> methods) call the same thing by the same name. Params arrive typed or as JSON (web
/// casing); a command declared but not handled here is refused with why, never guessed at.
/// </summary>
public sealed class DashboardCommands
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly Lock gate = new();

    /// <summary>Every declared command in declaration order.</summary>
    public IReadOnlyList<DashboardCommand> All
    {
        get
        {
            lock (gate) return [.. entries.Values.OrderBy(e => e.Order).Select(e => new DashboardCommand(e.Name, e.Params, e.Result, e.Origin, e.Handler is not null))];
        }
    }

    /// <summary>The declared command named <paramref name="name"/>, or null.</summary>
    public DashboardCommand? Find(string name) => All.FirstOrDefault(c => c.Name == name);

    /// <summary>Declares <paramref name="name"/> (<c>cmd.area.verb</c>, once) with its params and result types, where WPF invokes it
    /// and <paramref name="validate"/>'s problems with a given params record.</summary>
    public void Declare<TParams, TResult>(string name, string origin, Func<TParams, IEnumerable<string>>? validate = null)
    {
        if (string.IsNullOrWhiteSpace(name) || !name.StartsWith("cmd.", StringComparison.Ordinal) || name.Any(char.IsWhiteSpace))
            throw new ArgumentException($"A command's name is cmd.area.verb, not \"{name}\".", nameof(name));
        lock (gate)
        {
            if (entries.ContainsKey(name)) throw new ArgumentException($"{name} is already declared.", nameof(name));
            entries[name] = new(name, typeof(TParams), typeof(TResult), origin, entries.Count,
                p => validate is null ? [] : [.. validate((TParams)p)]);
        }
    }

    /// <summary>Runs <paramref name="handler"/> for <paramref name="name"/>, replacing any handler it had; its types must be the
    /// declared ones.</summary>
    public void Handle<TParams, TResult>(string name, Func<TParams, CancellationToken, Task<TResult>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (gate)
        {
            if (!entries.TryGetValue(name, out var entry)) throw new ArgumentException($"{name} isn't declared.", nameof(name));
            if (entry.Params != typeof(TParams) || entry.Result != typeof(TResult))
                throw new ArgumentException($"{name} takes {entry.Params.Name} and returns {entry.Result.Name}.", nameof(name));
            entry.Handler = async (p, ct) => await handler((TParams)p, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Runs <paramref name="handler"/>, done at once, for <paramref name="name"/>.</summary>
    public void Handle<TParams, TResult>(string name, Func<TParams, TResult> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Handle<TParams, TResult>(name, (p, _) => Task.FromResult(handler(p)));
    }

    /// <summary>Invokes <paramref name="name"/> with <paramref name="parameters"/> (its params record, a <see cref="JsonElement"/>
    /// of it, or null for a command that takes none). Refuses, saying why, an unknown name, params of another shape, params its
    /// check finds wrong and a command this host doesn't run; a handler's own failure is the caller's to see.</summary>
    public async Task<CommandOutcome> InvokeAsync(string name, object? parameters = null, CancellationToken cancellationToken = default)
    {
        Entry? entry;
        lock (gate) entries.TryGetValue(name ?? "", out entry);
        if (entry is null) return CommandOutcome.Refused(name ?? "", $"There is no command {name}.");
        if (Bind(entry, parameters) is not { } bound) return CommandOutcome.Refused(name!, $"{name} takes {entry.Params.Name}.");
        var problems = entry.Validate(bound);
        if (problems.Count > 0) return CommandOutcome.Refused(name!, [.. problems]);
        if (entry.Handler is not { } handler) return CommandOutcome.Refused(name!, $"{name} isn't run by this host.");
        return new(name!, await handler(bound, cancellationToken).ConfigureAwait(false), []);
    }

    private static object? Bind(Entry entry, object? parameters)
    {
        if (parameters is JsonElement json)
        {
            if (json.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) parameters = null;
            else
            {
                try { return json.Deserialize(entry.Params, Json); }
                catch (JsonException) { return null; }
                catch (NotSupportedException) { return null; }
            }
        }
        if (parameters is null)
            return entry.Params.GetConstructor(Type.EmptyTypes) is not null ? Activator.CreateInstance(entry.Params) : null;
        return entry.Params.IsInstanceOfType(parameters) ? parameters : null;
    }

    /// <summary>The dashboard's commands over <paramref name="model"/>: every action declared, with the ones Core can run (the
    /// sidebar's expanded nodes, the prompt queue, and the shell and Tickets Desktop instructions) handled; the rest are handled by
    /// whoever hosts the model.</summary>
    public static DashboardCommands For(DashboardModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var commands = new DashboardCommands();

        commands.Declare<OpenTicketCommand, HostInstruction>(OpenTicketCommand.Name, "any ticket link (OpenInTicketsCommand)",
            p => TicketsDesktop.IsTicketId(p.Id) ? [] : [$"Not a ticket id: {p.Id}"]);
        commands.Handle<OpenTicketCommand, HostInstruction>(OpenTicketCommand.Name, p => new(HostInstruction.OpenTicket, p.Id.ToUpperInvariant(),
            TicketsDesktop.OpenLaunch(p.Id, model.Aggregator.Options)));
        commands.Declare<OpenTicketsAppCommand, HostInstruction>(OpenTicketsAppCommand.Name, "the Tickets button (OpenTicketsAppCommand)");
        commands.Handle<OpenTicketsAppCommand, HostInstruction>(OpenTicketsAppCommand.Name, _ => new(HostInstruction.OpenTicketsApp, "", TicketsDesktop.AppLaunch(model.Aggregator.Options)));
        commands.Declare<ShowRoadmapCommand, HostInstruction>(ShowRoadmapCommand.Name, "Dashboard menu > Roadmap (ShowRoadmapCommand)",
            p => TicketsDesktop.IsRoadmapTarget(p.Repo) ? [] : [$"Not a repo: {p.Repo}"]);
        commands.Handle<ShowRoadmapCommand, HostInstruction>(ShowRoadmapCommand.Name, p => new(HostInstruction.OpenRoadmap, "", TicketsDesktop.RoadmapLaunch(p.Repo, model.Aggregator.Options)));

        commands.Declare<TogglePlansCommand, bool>(TogglePlansCommand.Name, "the menu bar's Plans button (TogglePlansCommand)");
        commands.Declare<ClosePlansCommand, bool>(ClosePlansCommand.Name, "the Plans list's close button, Esc (ClosePlansCommand)");
        commands.Declare<OpenPlanCommand, HostInstruction>(OpenPlanCommand.Name, "a plan row's title (OpenPlanCommand)", p => FullPath(p.Path));
        commands.Handle<OpenPlanCommand, HostInstruction>(OpenPlanCommand.Name, p => new(HostInstruction.OpenFile, p.Path));
        commands.Declare<RevealPlanCommand, HostInstruction>(RevealPlanCommand.Name, "a plan row's folder button (RevealPlanCommand)", p => FullPath(p.Path));
        commands.Handle<RevealPlanCommand, HostInstruction>(RevealPlanCommand.Name, p => new(HostInstruction.RevealFile, p.Path));

        commands.Declare<SetExpandedCommand, bool>(SetExpandedCommand.Name, "a sidebar node's chevron (MainViewModel.Expansion)",
            p => p.Login is null ? Blank(p.Machine, "machine") : [.. Blank(p.Machine, "machine"), .. Blank(p.Login, "login")]);
        commands.Handle<SetExpandedCommand, bool>(SetExpandedCommand.Name, p =>
        {
            model.Expansion.SetExpanded(p);
            return true;
        });
        commands.Declare<ReorderLoginsCommand, bool>(ReorderLoginsCommand.Name, "dragging a login among its machine's logins (LoginReorderDrag)",
            p => [.. Blank(p.Login, "login"), .. p.Machine is null ? [] : Blank(p.Machine, "machine"),
                .. p.Before is null ? [] : Blank(p.Before, "login before"), .. p.After is null ? [] : Blank(p.After, "login after")]);
        commands.Handle<ReorderLoginsCommand, bool>(ReorderLoginsCommand.Name, p =>
            Sidebar.SidebarRules.Reorder(model.Sidebar.Slice, p, model.MeshExpansion, MindAttic.SideBar.Sessions.LoginLook.GlobalEmail(new MindAttic.SideBar.Sessions.AccountDirs())));

        commands.Declare<PromptReorder, bool>("cmd.prompts.reorder", "dragging a queued prompt (PromptQueueViewModel)",
            p => p.Index < 0 ? [.. QueueItem(p.SessionId, p.ItemId), "The index can't be below 0."] : QueueItem(p.SessionId, p.ItemId));
        commands.Handle<PromptReorder, bool>("cmd.prompts.reorder", p => PromptCommands.Reorder(model.MeshUi.Replica, p));
        commands.Declare<PromptRemove, bool>("cmd.prompts.remove", "a queued prompt's remove button (PromptQueueViewModel)", p => QueueItem(p.SessionId, p.ItemId));
        commands.Handle<PromptRemove, bool>("cmd.prompts.remove", p => PromptCommands.Remove(model.MeshUi.Replica, p));
        commands.Declare<PromptEdit, bool>(PromptEdit.Name, "a queued prompt's Edit, F2 or a double-click (PromptQueueModel.Edit)",
            p => [.. QueueItem(p.SessionId, p.ItemId), .. Blank(p.Text, "prompt's text")]);
        commands.Handle<PromptEdit, bool>(PromptEdit.Name, p => PromptCommands.Edit(model.MeshUi.Replica, p));
        commands.Declare<PromptDeliverNow, bool>("cmd.prompts.deliverNow", "a queued prompt's send-next button (PromptQueueViewModel)", p => QueueItem(p.SessionId, p.ItemId));
        commands.Handle<PromptDeliverNow, bool>("cmd.prompts.deliverNow", p => PromptCommands.DeliverNow(model.MeshUi.Replica, p));
        commands.Declare<PromptImageRequest, string?>("cmd.prompts.image", "a queued image's thumbnail (PromptQueueViewModel)",
            p => [.. Blank(p.SessionId, "CLI session"), .. Blank(p.Sha256, "image")]);
        commands.Handle<PromptImageRequest, string?>("cmd.prompts.image", p =>
            PromptCommands.ImageDataUrl(model.MeshUi.Replica, p, Mesh.PromptImages.MaxBytes(model.Store.TryLoadSettings(out var s) ? s : new())));
        commands.Declare<PromptQueueCommand, PromptQueued>(PromptQueueCommand.Name, "the compose box's Send (PromptComposeBox)",
            p => p.Images is null || p.Images.Any(i => i is null || string.IsNullOrWhiteSpace(i.DataBase64)) ? ["An image is empty."] : []);
        commands.Handle<PromptQueueCommand, PromptQueued>(PromptQueueCommand.Name, p =>
            PromptCommands.Queue(model.MeshUi.Replica, p, Environment.MachineName, Mesh.PromptImages.MaxBytes(model.Store.TryLoadSettings(out var s) ? s : new())));

        commands.Declare<DismissNotice, bool>(NoticesContract.Dismiss, "the notices window's Dismiss (NoticesWindow, DismissNotice)",
            p => [.. Blank(p.Id, "notice"), .. Blank(p.Text, "notice's message")]);
        commands.Handle<DismissNotice, bool>(NoticesContract.Dismiss, p => model.Notices.Dismiss(p));
        commands.Declare<MarkNotificationsRead, bool>(NoticesContract.MarkRead, "a toast's dismiss or open, the notifications list (DismissToastCommand, OpenToastCommand)",
            p => p.Ids is null || p.Ids.Count == 0 ? ["Name the toasts read."] : p.Ids.Any(string.IsNullOrWhiteSpace) ? ["A toast id is blank."] : []);
        commands.Handle<MarkNotificationsRead, bool>(NoticesContract.MarkRead, p => model.Notices.MarkRead(p.Ids));
        commands.Declare<InboxAct, InboxActed>(NoticesContract.InboxAct, "an inbox row's Approve, Clear, Release, Delegate, Work it now, Approve/Decline addition (ApproveInboxCommand ...)",
            p => InboxCommands.Check(p, model.Notices.Inbox));
        commands.Handle<InboxAct, InboxActed>(NoticesContract.InboxAct, p =>
            InboxCommands.Row(model.Notices.Inbox, p.Id) is { } row ? InboxCommands.Act(p, row, model.Aggregator.Options.WorkspaceRoot) : new InboxActed("", false));
        commands.Declare<Work.StartQueueCommand, Work.QueueActed>(Work.StartQueueCommand.Name, "a queue row's Start (QueueRowViewModel.StartCommand)",
            p => [.. Blank(p.Id, "ticket"), .. p.Login is null ? [] : Email(p.Login)]);
        commands.Declare<Work.ReleaseQueueCommand, Work.QueueActed>(Work.ReleaseQueueCommand.Name, "a queue row's Release (QueueRowViewModel.ReleaseCommand)", p => Blank(p.Id, "ticket"));
        Work.QueueCommands.Add(commands, model);

        commands.Declare<SessionsQuicksaveShownCommand, bool>(SessionsQuicksaveShownCommand.Name, "Dashboard menu > Quicksave this CLI (QuicksaveShownCommand)");
        OpenCliQuicksave.Add(commands, model);
        commands.Declare<SessionsQuickSaveAllCommand, bool>(SessionsQuickSaveAllCommand.Name, "Dashboard menu and tray > Quick Save All (QuickSaveAllCommand)");
        OpenCliSaveAll.Add(commands, model);
        commands.Declare<SessionsQuickLoadAllCommand, bool>(SessionsQuickLoadAllCommand.Name, "Dashboard menu and tray > Quick Load All (QuickLoadAllCommand)");
        OpenCliLoadAll.Add(commands, model);
        SessionsModel.Add(commands, model.Sessions);
        commands.Declare<SessionsQuicksavesCommand, IReadOnlyList<Contract.QuicksaveHandoff>>(SessionsQuicksavesCommand.Name, "the sidebar's Quicksaves (QuicksavesPanel)",
            p => p.Limit is null or >= 0 ? [] : ["The limit can't be negative."]);
        commands.Handle<SessionsQuicksavesCommand, IReadOnlyList<Contract.QuicksaveHandoff>>(SessionsQuicksavesCommand.Name,
            (p, ct) => Task.Run(() => MindAttic.SideBar.Sessions.QuicksaveHandoffs.Pending(p.Limit ?? MindAttic.SideBar.Sessions.QuicksaveHandoffs.DefaultLimit), ct));
        commands.Declare<SessionsDeleteQuicksaveCommand, bool>(SessionsDeleteQuicksaveCommand.Name, "a Quicksave's Delete (QuicksavesPanel)",
            p => Blank(p.Code, "code"));
        commands.Handle<SessionsDeleteQuicksaveCommand, bool>(SessionsDeleteQuicksaveCommand.Name,
            (p, ct) => Task.Run(() => MindAttic.SideBar.Sessions.QuicksaveHandoffs.Retire(p.Code), ct));
        commands.Declare<WriteUsageReportCommand, HostInstruction>(WriteUsageReportCommand.Name, "Dashboard menu > Usage report (UsageReportCommand)");

        commands.Declare<AddLoginCommand, bool>(AddLoginCommand.Name, "Users > Add login (AddAccountCommand)", p => Email(p.Email));
        commands.Declare<SignInCommand, bool>(SignInCommand.Name, "a login card's Sign in, Sign in all (LoginCommand, SignInAllCommand)",
            p => p.Email is null ? [] : Email(p.Email));
        commands.Declare<SignOutCommand, bool>(SignOutCommand.Name, "a login card's Log out (LogOutCommand)", p => Email(p.Email));
        commands.Declare<RenameLoginCommand, bool>(RenameLoginCommand.Name, "user settings' name (SaveUserSettingsCommand)",
            p => [.. Email(p.Email), .. Blank(p.NewName, "new name")]);
        commands.Declare<LockLoginCommand, bool>(LockLoginCommand.Name, "a login's Lock / Unlock (ToggleLockCommand)", p => Email(p.Email));
        commands.Declare<DeleteLoginCommand, bool>(DeleteLoginCommand.Name, "Settings > Users > Delete (DeleteLoginCommand)",
            p => [.. Email(p.Email), .. LoginCommands.DeleteProblems(model, p.Email)]);
        commands.Declare<SaveCredentialCommand, bool>(SaveCredentialCommand.Name, "a member's credential Save (UserCredential.Save)",
            p => [.. Email(p.Email), .. string.IsNullOrEmpty(p.Password) ? ["The password is empty."] : Array.Empty<string>()]);
        commands.Declare<DeleteCredentialCommand, bool>(DeleteCredentialCommand.Name, "a member's credential Delete (UserCredential.Delete)", p => Email(p.Email));
        LoginCommands.Add(commands, model);
        commands.Declare<SetOrgLimitCommand, bool>(SetOrgLimitCommand.Name, "user settings' limits, Reset (SaveUserSettingsCommand, ResetLimitCommand)", OrgLimit);
        commands.Handle<SetOrgLimitCommand, bool>(SetOrgLimitCommand.Name, p => SetOrgLimit(model, p));
        commands.Declare<AllowOrgCommand, bool>(AllowOrgCommand.Name, "/org allow (OrgAllowCommand)", OrgAllow);
        commands.Handle<AllowOrgCommand, bool>(AllowOrgCommand.Name, p => AllowOrg(model, p, DateTime.UtcNow));
        commands.Declare<DisallowOrgCommand, bool>(DisallowOrgCommand.Name, "/org disallow (OrgDisallowCommand)", p => Allowable(p.Email));
        commands.Handle<DisallowOrgCommand, bool>(DisallowOrgCommand.Name, p => DisallowOrg(model, p, DateTime.UtcNow));
        commands.Declare<SetUsageCreditsCommand, bool>(SetUsageCreditsCommand.Name, "a login menu's May run into usage credits (OrgLimitCommand --usage-credits)",
            p => [.. Allowable(p.Email), .. p.StopUsd is < 0 ? ["The usage credit stop is 0 or more dollars."] : Array.Empty<string>(),
                .. !p.On && p.StopUsd is not null ? ["A usage credit stop needs usage credits on."] : Array.Empty<string>()]);
        commands.Handle<SetUsageCreditsCommand, bool>(SetUsageCreditsCommand.Name, p => SetUsageCredits(model, p, DateTime.UtcNow));
        commands.Declare<SwitchOrgCommand, bool>(SwitchOrgCommand.Name, "the org switcher (MainViewModel.Orgs)", p => Blank(p.OrgId, "org"));
        commands.Declare<SetBillingCommand, bool>(SetBillingCommand.Name, "the billing switch (MainViewModel.Billing)",
            p => BillingModes.Parse(p.Mode) is null ? [$"Not a billing mode: \"{p.Mode}\" (team or api, chosen by a person)."] : []);

        commands.Declare<NewCliCommand, bool>(NewCliCommand.Name, "Dashboard menu > New CLI…, Ctrl+Shift+N (NewCliWindow's Start)",
            p => [.. p.CommandLine is null ? Email(p.Login) : [], .. Blank(p.Repo, "repo"), .. p.Machine is null ? [] : Blank(p.Machine, "machine"), .. NewCli.Problems(p)]);
        commands.Declare<CliProvidersCommand, IReadOnlyList<CliProviderChoice>>(CliProvidersCommand.Name, "the New CLI dialog's provider and model lists (LauncherProviders)");
        NewCli.Add(commands, model);
        commands.Declare<CloseTabCommand, bool>(CloseTabCommand.Name, "a CLI tab's close button (TerminalsViewModel.CloseCommand)", p => Blank(p.TabId, "tab"));
        commands.Declare<RenameTabCommand, bool>(RenameTabCommand.Name, "a CLI tab's Rename… (the Rename tab modal)",
            p => [.. Blank(p.TabId, "tab"), .. Blank(p.Title, "name")]);
        commands.Declare<RestartTabCommand, bool>(RestartTabCommand.Name, "a terminal page's Restart session (orchestrator restart)", p => Blank(p.TabId, "tab"));
        commands.Declare<TermPasteImageCommand, string?>(TermPasteImageCommand.Name, "an image pasted on a CLI's bridge page (M.ORCH-T4900)", TermPaste.Problems);
        commands.Declare<CliVisibleCommand, bool>(CliVisibleCommand.Name, "a CLI page's Show CLI toggle (M.ORCH-T4895)", p => Blank(p.TabId, "tab"));
        commands.Declare<SetLoginCliWindowsCommand, bool>(SetLoginCliWindowsCommand.Name, "a login's User Settings > Show CLI windows (M.ORCH-T4926)", p => Blank(p.Login, "login"));
        commands.Declare<CliAllToChatCommand, string>(CliAllToChatCommand.Name, "Dashboard > Open every CLI as a chat (M.ORCH-T4865)", _ => []);
        commands.Declare<CliToChatCommand, string?>(CliToChatCommand.Name, "a terminal page's Open as chat (M.ORCH-T4857)", p => Blank(p.TabId, "tab"));
        commands.Declare<UndockTabCommand, bool>(UndockTabCommand.Name, "a CLI tab's Undock (M.ORCH-T4870)", p => Blank(p.TabId, "tab"));
        commands.Declare<DockTabCommand, bool>(DockTabCommand.Name, "the tab menu's Dock sessions (M.ORCH-T4870)", p => Blank(p.TabId, "tab"));
        commands.Declare<UndockedTabsCommand, IReadOnlyList<Ui.Contract.UndockedTab>>(UndockedTabsCommand.Name, "the undocked CLIs Dock sessions lists (M.ORCH-T4870)", _ => []);
        commands.Declare<CliPidsCommand, Ui.Contract.CliPidsResult>(CliPidsCommand.Name, "a CLI tab's Copy PID and Copy host PID (M.ORCH-T4869)", p => Blank(p.TabId, "tab"));
        commands.Declare<ReorderTabCommand, bool>(ReorderTabCommand.Name, "dragging a CLI tab along its strip (MaTabControl.AllowReorder)",
            p => [.. Blank(p.TabId, "tab"), .. p.Before is null ? [] : Blank(p.Before, "tab before"), .. p.After is null ? [] : Blank(p.After, "tab after")]);
        // Declared before TabActions.Add, which handles it: a Handle of an undeclared command throws (M.ORCH-T4307).
        commands.Declare<MoveTabCommand, bool>(MoveTabCommand.Name, "a CLI tab's Move to, dropping a tree CLI on a login (MoveToAccountAsync)", p => MoveTab(model, p));
        TabActions.Add(commands, model);
        CliToChat.Add(commands, model);
        CliVisibility.Add(commands, model);
        TermPaste.Add(commands);
        CliPids.Add(commands, model);
        TabDock.Add(commands);
        Presence.BroadcastPause.Add(commands, Presence.BroadcastPause.For(model));
        PresenceModel.Add(commands, model.Presence);
        commands.Declare<RestartDaemonCommand, bool>(RestartDaemonCommand.Name, "tray > Restart Daemon (Tray.RestartDaemon)");
        // Off the model's thread: asking the daemon's owner waits for it to be up (M.ORCH-T4999).
        commands.Handle<RestartDaemonCommand, bool>(RestartDaemonCommand.Name, (_, ct) => Task.Run(() =>
        {
            var installer = new MindAttic.SideBar.Setup.Installer();
            try
            {
                installer.EnsureDaemon(installer.InstalledDaemonExe);
                return true;
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
            {
                // WPF's tray balloon (parity row 81, M.ORCH-T4877), as a shared notice every frontend shows.
                OrchestratorLog.For("Dashboard").Warning("Restart Daemon failed: {Error:l}", ex.Message);
                model.Notices.Publish(Guid.NewGuid().ToString("N"),
                    new Notices.ToastRow("Couldn't restart the daemon", ex.Message, "over", DateTime.UtcNow));
                return false;
            }
        }, ct));
        commands.Declare<OpenProjectCommand, bool>(OpenProjectCommand.Name, "Projects menu > Open Project…, a login's + Add (OpenProjectWindow)",
            p => [.. Email(p.Login), .. Blank(p.Kind, "provider"), .. p.Repo is null ? [] : Blank(p.Repo, "repo")]);
        commands.Declare<RefreshProjectsCommand, bool>(RefreshProjectsCommand.Name, "Git menu and a login's menu > Refresh projects (RefreshProjectListAsync)",
            p => p.Login is null ? [] : Email(p.Login));
        commands.Declare<StartCommitCommand, HostInstruction>(StartCommitCommand.Name,
            "Git menu and a login's menu > Commit and push projects…, Commit + push all dirty projects… (CommitProjectsWindow, CommitAllWindow)",
            p => p.Login is null ? [] : Email(p.Login));
        commands.Handle<StartCommitCommand, HostInstruction>(StartCommitCommand.Name, p =>
            p.All ? new(HostInstruction.ShowCommitAll, p.Login ?? "") : new(HostInstruction.ShowCommitProjects, ""));
        CommitRuns.Add(commands, model);
        commands.Declare<SetLoginColourCommand, bool>(SetLoginColourCommand.Name, "a login's Change Color (LoginColorMenu)",
            p => [.. Email(p.Login), .. p.Colour is null || MindAttic.SideBar.Sessions.LoginLook.CleanColor(p.Colour) is not null ? [] : new[] { $"Not a colour: \"{p.Colour}\" (#RRGGBB)." }]);
        LookCommands.Add(commands, model);
        PeerCommands.Add(commands, model);
        DesktopCommands.Add(commands);
        TimelapseCommands.Add(commands, model);
        ProjectsModel.Add(commands, model);
        ProjectCreate.Add(commands, model);
        SidebarDock.Add(commands);
        SidebarRedeploy.Add(commands);
        Updates.MemberUpdatesModel.For(model).Add(commands);
        AuditRunModel.Add(commands, model);
        LayoutModel.Add(commands, model);
        PreferencesModel.Add(commands, model);
        WelcomeCommands.Add(commands, model);
        ProviderCommands.Add(commands, model);
        TermKeyCommands.Add(commands, model);
        WallModel.Add(commands, model);
        commands.Declare<SetSettingCommand, bool>(SetSettingCommand.Name, "the Orchestrator's settings (Vault; the dashboard's own switches)", SettingChange.Check);
        commands.Handle<SetSettingCommand, bool>(SetSettingCommand.Name, p =>
        {
            var saved = SettingChange.Apply(model.Store, p);
            if (saved && p.Setting == nameof(Settings.OrchestratorSettings.ForemanMode)) Sidebar.ForemanFeed.For(model).Tick();
            return saved;
        });
        commands.Declare<ListSettingsCommand, IReadOnlyList<Ui.Contract.SettingInfo>>(ListSettingsCommand.Name, "the settings cog's list of every Vault setting (M.ORCH-T5131)", _ => []);
        commands.Handle<ListSettingsCommand, IReadOnlyList<Ui.Contract.SettingInfo>>(ListSettingsCommand.Name, _ => SettingChange.List(model.Store.LoadSettings()));
        Tickets.TicketTreeCommands.Add(commands, model.TicketTree);
        Unattended.UnattendedCommands.Add(commands, model.Store, Unattended.UnattendedModel.For(model), () => model.MeshFeed.Last);
        Guard.GuardCommands.Add(commands, Guard.GuardModel.For(model));
        Joins.MeshJoinCommands.Add(commands, model, Joins.MeshJoinsModel.For(model));
        return commands;
    }

    private static IEnumerable<string> Blank(string? value, string what) =>
        string.IsNullOrWhiteSpace(value) ? [$"The {what} is blank."] : [];

    private static IEnumerable<string> FullPath(string? path) =>
        string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ? [$"Not a full path: \"{path}\"."] : [];

    private static IEnumerable<string> Email(string? email) =>
        email is { Length: > 2 } && email.IndexOf('@') is > 0 and var at && at < email.Length - 1 && !email.Any(char.IsWhiteSpace)
            ? [] : [$"Not an email: \"{email}\"."];

    /// <summary>A login a person may allow past its weekly target: an email, and never the API key's (ORCH-LAW-1).</summary>
    private static IEnumerable<string> Allowable(string? email) =>
        [.. Email(email), .. ApiKeyPerson.Is(email) ? ["The API key is never allowed or chosen."] : Array.Empty<string>()];

    private static IEnumerable<string> OrgAllow(AllowOrgCommand p) =>
        [.. Allowable(p.Email), .. p.Until is null || Utc(p.Until) is not null ? [] : new[] { $"Not an ISO 8601 time: \"{p.Until}\"." }];

    private static DateTime? Utc(string text) =>
        DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    private static string UserName(DashboardModel model, string email) =>
        model.Users.Source.Value.Users.FirstOrDefault(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase))?.Title ?? email;

    private static int WeeklyTarget(DashboardModel model) =>
        (model.Store.TryLoadSettings(out var s) ? s : new Settings.OrchestratorSettings()).WeeklyStopPercent;

    /// <summary>Lets the login past its weekly target as <c>/org allow</c> does (M.ORCH-T4091): until its weekly reset, or until
    /// the time given. False when no time is given and its reset isn't known, or the time is already past.</summary>
    private static bool AllowOrg(DashboardModel model, AllowOrgCommand p, DateTime nowUtc)
    {
        var reset = Budget.WeeklyAllowances.WeekReset(model.Store.Db, new MindAttic.SideBar.Sessions.AccountDirs(), p.Email, nowUtc);
        if ((p.Until is null ? reset : Utc(p.Until)) is not { } until || until <= nowUtc) return false;
        Budget.WeeklyAllowances.Allow(model.Store, p.Email, UserName(model, p.Email), until, reset, WeeklyTarget(model), nowUtc);
        Unattended.UnattendedModel.For(model).Tick();
        return true;
    }

    /// <summary>Takes the login's allowance back as <c>/org disallow</c> does; false when it had none in force.</summary>
    private static bool DisallowOrg(DashboardModel model, DisallowOrgCommand p, DateTime nowUtc)
    {
        var taken = Budget.WeeklyAllowances.Disallow(model.Store, p.Email, UserName(model, p.Email), WeeklyTarget(model), nowUtc) is not null;
        Unattended.UnattendedModel.For(model).Tick();
        return taken;
    }

    /// <summary>Turns the login's usage credits on or off as <c>/org limit &lt;who&gt; --usage-credits</c> does (M.ORCH-T5368),
    /// saying so in the Org log.</summary>
    private static bool SetUsageCredits(DashboardModel model, SetUsageCreditsCommand p, DateTime nowUtc)
    {
        var name = UserName(model, p.Email);
        var optIn = Budget.UsageCreditOptIns.Set(model.Store, p.Email, name, p.On, p.StopUsd, nowUtc);
        try { OrchestratorLog.For("Org").Information("{Credits:l}", $"{name} ({p.Email}) {Budget.UsageCreditOptIns.Text(optIn)}."); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        return true;
    }

    private static IEnumerable<string> QueueItem(string? session, string? item) => [.. Blank(session, "CLI session"), .. Blank(item, "queued prompt")];

    /// <summary>A move names a tab and a login, and a machine that isn't blank when it names one; when the model's tabs know the
    /// tab, it isn't on that login already, unless the login is another machine's (M.ORCH-T4115).</summary>
    private static IEnumerable<string> MoveTab(DashboardModel model, MoveTabCommand p)
    {
        foreach (var problem in Blank(p.TabId, "tab")) yield return problem;
        foreach (var problem in Email(p.ToLogin)) yield return problem;
        if (p.ToNode is not null) foreach (var problem in Blank(p.ToNode, "machine")) yield return problem;
        if (!NewCli.IsPeer(model, p.ToNode) && !string.IsNullOrWhiteSpace(p.TabId) && model.Tabs.LoginOf(p.TabId) is { } from
            && string.Equals(from, p.ToLogin, StringComparison.OrdinalIgnoreCase))
            yield return $"That CLI is on {p.ToLogin} already.";
    }

    private static IEnumerable<string> OrgLimit(SetOrgLimitCommand p)
    {
        foreach (var problem in Email(p.Email)) yield return problem;
        if (p.Reset && (p.WeeklyPercent is not null || p.FiveHourPercent is not null)) yield return "A reset takes no percentages.";
        if (!p.Reset && p.WeeklyPercent is null && p.FiveHourPercent is null) yield return "Give a weekly or 5-hour percentage, or reset.";
        if (p.WeeklyPercent is < 0 or > 100) yield return "The weekly percentage is 0 to 100.";
        if (p.FiveHourPercent is < 0 or > 100) yield return "The 5-hour percentage is 0 to 100.";
    }

    /// <summary>Stores the member's cutoffs as <c>/org limit</c> does, named by its Users row (M.ORCH-T3745); WPF's own handler
    /// replaces this one there, so it also refreshes its tabs.</summary>
    private static bool SetOrgLimit(DashboardModel model, SetOrgLimitCommand p)
    {
        var name = UserName(model, p.Email);
        static int? Percent(double? percent) => percent is { } v ? (int)Math.Round(v) : null;
        if (p.Reset) Budget.UsageCutoffs.Reset(model.Store, p.Email, name);
        else Budget.UsageCutoffs.Set(model.Store, p.Email, name, Percent(p.WeeklyPercent), Percent(p.FiveHourPercent));
        return true;
    }

    private sealed class Entry(string name, Type @params, Type result, string origin, int order, Func<object, IReadOnlyList<string>> validate)
    {
        public string Name { get; } = name;
        public Type Params { get; } = @params;
        public Type Result { get; } = result;
        public string Origin { get; } = origin;
        public int Order { get; } = order;
        public Func<object, IReadOnlyList<string>> Validate { get; } = validate;
        public Func<object, CancellationToken, Task<object?>>? Handler { get; set; }
    }
}
