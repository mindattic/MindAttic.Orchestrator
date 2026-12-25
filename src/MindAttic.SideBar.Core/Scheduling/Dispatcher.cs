using System.Diagnostics;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Scheduling;

/// <summary>
/// Starts a queued ticket in the repo's own checkout, on main (M.ORCH-T1122: never a worktree or a branch of its own, so
/// parallel agents in one repo share the checkout and each touches only its ticket's files). Records the assignment so the
/// ticket leaves the queue until it's closed.
/// </summary>
public sealed class Dispatcher(SessionControl sessions, JsonStore store)
{
    /// <param name="CameUp">Completes true once the new tab is up and staying up (and, with <c>submit</c>,
    /// Enter was pressed in it); false if it never came up.</param>
    public sealed record Result(bool Ok, string Message, Assignment? Assignment, Task<bool>? CameUp = null);

    /// <summary>How long a new tab gets to load its agent before Enter is pressed, and to appear at all.</summary>
    public static readonly TimeSpan SubmitSettle = TimeSpan.FromSeconds(15), SubmitTimeout = TimeSpan.FromMinutes(2);

    /// <summary>The Claude login a dispatched tab opens on, chosen rather than picked (M.ORCH-T613: the dashboard tab it was
    /// started from): <see cref="ConfigDir"/> is the per-CLI login's folder, null for the global login; <see cref="Email"/> its
    /// account's email when known, which the assignment records (M.ORCH-T668).</summary>
    public sealed record TabLogin(string? ConfigDir, string? Email = null);

    /// <param name="submit">Press Enter on the pre-filled prompt once the agent is up (auto-submit repos only).</param>
    /// <param name="login">The login a Claude tab opens on; null picks one as a new tab's is (Auto, else the global login).</param>
    /// <param name="prompt">The tab's opening prompt; null is <see cref="BriefFor"/>'s (M.ORCH-T748: a redispatch carries its work forward).</param>
    public Result Dispatch(QueueItem item, string provider, bool submit = false, TabLogin? login = null, string? prompt = null)
    {
        prompt = prompt is null ? BriefFor(item, provider) : prompt + ClaimNote(item, provider);
        // The caller's plan may be seconds old: an /allocate CLI's `next --claim` (or another window) may have taken the
        // ticket since. Only the assignment the plan saw (a stale one) may be replaced.
        bool ClaimedElsewhere(IEnumerable<Assignment> all) => all.Any(a => a.TicketId == item.Id && a != item.Assignment);
        if (ClaimedElsewhere(store.LoadAssignments())) return new Result(false, $"{item.Id} was just claimed elsewhere; it isn't started twice.", null);
        // A ticket assigned to a user (M.ORCH-T668) starts only on their login: chosen for it when nothing was, refused on another.
        if (item.Assignee is { } who)
        {
            if (provider != Providers.Claude)
                return new Result(false, $"{item.Id} is assigned to {who}: it starts only on {who}'s Claude login, not in {provider}.", null);
            if (login is not null && !TicketPins.Same(login.Email, who))
                return new Result(false, $"{item.Id} is assigned to {who}: it starts only on {who}'s login. Reassign it, or Redelegate now, to start it elsewhere.", null);
            login ??= (PinnedLogin ?? LoginOf)(who);
            if (login is null)
                return new Result(false, $"{item.Id} is assigned to {who}, who isn't signed in on this machine: it waits for them (or Redelegate now).", null);
            // A pin (an assignment, M.ORCH-T668) never opens a locked login (M.ORCH-T2122, M.ORCH-T2124): held, not started, until
            // org unlock, the same as an explicit --account open refuses it.
            if (Budget.LoginLocks.Refusal(Budget.LoginLocks.Load(store), login.Email, who) is { } refusal)
                return new Result(false, $"{item.Id} is assigned to {who}: {refusal}.", null);
        }
        // Nor does a login chosen explicitly (a dashboard tab's Start, a redelegate), the global login included (M.ORCH-T2139).
        else if (provider == Providers.Claude && login is not null && (login.Email ?? (login.ConfigDir is null ? GlobalEmail() : null)) is { } explicitEmail
            && Budget.LoginLocks.Refusal(Budget.LoginLocks.Load(store), explicitEmail, explicitEmail) is { } locked)
            return new Result(false, $"{item.Id} isn't started: {locked}.", null);
        // An org's ticket (M.ORCH-T753) starts only on its own members' logins: a login chosen in another org is refused, and the
        // Auto pick below picks only among the org's. The global login (no email) and the API key aren't judged here.
        var orgs = OrgsNow();
        var orgId = orgs.OrgOf(item);
        if (orgs.Active && !item.IsPinned && provider == Providers.Claude && login?.Email is { } chosen && orgs.OrgOfLogin(chosen) != orgId)
            return new Result(false, $"{item.Id} is {orgs.NameOf(orgId)}'s: it starts only on its members' logins, not {chosen} ({orgs.NameOf(orgs.OrgOfLogin(chosen))}). " +
                "orchestrator orgs repo moves a repo to another org.", null);
        // A mesh pin (M.ORCH-T2624) keeps the ticket on its machine and login: refused elsewhere, opened on the pinned login here.
        if (provider is Providers.Claude or Providers.Codex && (MeshPin ?? MeshPinNow)(item) is { } pinned)
        {
            if (Mesh.MeshPins.Refusal(pinned.Pin with { Login = null }, item.Id, pinned.Machine, null) is { } elsewhere)
                return new Result(false, $"{elsewhere}.", null);
            if (pinned.Pin.Login is { } pinLogin)
            {
                if (login is not null && !TicketPins.Same(login.Email ?? (login.ConfigDir is null ? GlobalEmail() : null), pinLogin))
                    return new Result(false, $"{Mesh.MeshPins.Refusal(pinned.Pin, item.Id, pinned.Machine, login.Email)}.", null);
                login ??= (PinnedLogin ?? LoginOf)(pinLogin);
                if (login is null)
                    return new Result(false, $"{item.Id} is pinned to login {pinLogin}, which isn't signed in on this machine: it waits for it.", null);
            }
        }
        // Codex runs on its own sign-in, but its chat opens under a login here, held to the same locks and orgs (M.ORCH-T5629).
        if (provider == Providers.Codex)
        {
            (login, var refused) = CodexLogin(item, orgs, login);
            if (refused is not null) return new Result(false, refused, null);
        }
        // The repo's own checkout, on main (M.ORCH-T1122): no worktree, no branch. The title names the ticket, which is how a
        // tab in a checkout other agents share is told apart from theirs (OrphanWatch).
        var directory = item.RepoPath;
        var title = $"{item.Repo} {item.Id}";
        Func<string, bool>? eligible = orgs.Active && !item.IsPinned ? email => orgs.OrgOfLogin(email) == orgId : null;
        string? pickedEmail = null;
        // The claim is reserved before the tab opens (M.ORCH-T1975): a claim made elsewhere while the tab opened would leave a
        // second agent working the ticket, and a tab once started can't be told apart to be closed. A start that fails rolls it back.
        // Recorded as dispatched (the Worktree flag, M.ORCH-T1122) so the orphan watch and the claim counts see it, in the checkout.
        // The agent the tab's CLI runs as (M.ORCH-T1743) is named now, so the claim carries it from the start.
        var assignment = new Assignment(item.Id, item.Repo, directory, provider, DateTime.UtcNow, true)
        {
            Account = AccountDirs.Normalize(login?.Email), AgentId = Term.AgentIds.New(),
        };
        bool Mine(Assignment a) => a.TicketId == item.Id && a.Provider == assignment.Provider && a.StartedUtc == assignment.StartedUtc;
        var raced = false;
        Assignment? replaced = null;
        store.UpdateAssignments(all =>
        {
            if (ClaimedElsewhere(all)) { raced = true; return; }
            replaced = all.FirstOrDefault(a => a.TicketId == item.Id);
            all.RemoveAll(a => a.TicketId == item.Id);
            all.Add(assignment);
        });
        if (raced) return new Result(false, $"{item.Id} was just claimed elsewhere; it isn't started twice.", null);
        void RollBack() => store.UpdateAssignments(all =>
        {
            if (all.RemoveAll(Mine) > 0 && replaced is not null && !all.Any(a => a.TicketId == item.Id)) all.Add(replaced);
        });

        string? startError;
        Task<bool>? cameUp;
        var asChat = false;
        try
        {
            (startError, cameUp) = OpenTab is { } seam ? seam(title, directory, provider, prompt, submit)
                : Open(title, directory, provider, prompt, submit, login, eligible, assignment.AgentId, out pickedEmail, out asChat);
        }
        catch { RollBack(); throw; }
        if (startError is not null) { RollBack(); return new Result(false, startError, null); }

        // With no login chosen, the one the picker chose works it (bughunt 2026-10-27).
        if (assignment.Account is null && AccountDirs.Normalize(pickedEmail) is { } picked)
        {
            var reserved = assignment;
            assignment = assignment with { Account = picked };
            store.UpdateAssignments(all =>
            {
                var i = all.FindIndex(a => a.TicketId == item.Id && a.Provider == reserved.Provider && a.StartedUtc == reserved.StartedUtc);
                if (i >= 0) all[i] = all[i] with { Account = picked };
            });
        }
        // Who works it, for Tickets Desktop's link back (M.ORCH-T766): its login now, its session once the daemon sees the tab's.
        Tickets.TicketWorking.Set(Path.GetDirectoryName(item.RepoPath), item.Id, assignment.Account, null);

        return new Result(true, $"Opened {provider} on {item.Id} in {item.Repo}'s checkout ({directory}), on main. " + (asChat
            ? "It runs as a chat, and its prompt is sent."
            : !submit
            ? "Its prompt is pre-filled; press Enter in the tab to begin."
            : "Its prompt submits by itself once the agent is up."), assignment, cameUp);
    }

    /// <summary>What <paramref name="provider"/>'s agent is told about <paramref name="item"/>: <see cref="Scheduler.PromptFor"/>'s brief,
    /// and for Codex (M.ORCH-T5629), whose CLI has no claim hooks, that the ticket is claimed for it already.</summary>
    internal static string BriefFor(QueueItem item, string provider) => Scheduler.PromptFor(item) + ClaimNote(item, provider);

    private static string ClaimNote(QueueItem item, string provider) => provider == Providers.Codex
        ? $" {item.Id} is already claimed for you, so don't claim it again, and work no other ticket."
        : "";

    /// <summary>Why a Codex chat under <paramref name="email"/>'s login may not work <paramref name="item"/> (M.ORCH-T5629): the login is
    /// locked, or it is another org's. Null when it may.</summary>
    /// <param name="email">The login's email; null when the global login's isn't known.</param>
    internal static string? CodexRefusal(IEnumerable<Budget.LoginLock> locks, OrgRouting orgs, QueueItem item, string? email)
    {
        if (email is not null && Budget.LoginLocks.Refusal(locks, email, email) is { } locked) return $"{item.Id} isn't started: {locked}.";
        if (orgs.MayTake(item, email)) return null;
        return $"{item.Id} is {orgs.NameOf(orgs.OrgOf(item))}'s: it starts only on its members' logins, not {email ?? "the global login"} " +
            $"({orgs.NameOf(orgs.OrgOfLogin(email))}). orchestrator orgs repo moves a repo to another org.";
    }

    /// <summary>Seam: the emails of the logins signed in here, the global one first; null reads the real ones.</summary>
    internal Func<IReadOnlyList<string>>? SignedInLogins { get; init; }

    /// <summary>The login a Codex ticket opens under: <paramref name="chosen"/>, else the first signed in here that may work it, else the
    /// global login. With none allowed, why the first one isn't.</summary>
    private (TabLogin? Login, string? Refusal) CodexLogin(QueueItem item, OrgRouting orgs, TabLogin? chosen)
    {
        var locks = Budget.LoginLocks.Load(store);
        IEnumerable<string?> emails = chosen is not null ? [chosen.Email ?? (chosen.ConfigDir is null ? GlobalEmail() : null)]
            : (SignedInLogins ?? SignedInHere)().DefaultIfEmpty();
        string? why = null;
        foreach (var email in emails)
        {
            if (CodexRefusal(locks, orgs, item, email) is not { } refusal) return (new TabLogin(chosen?.ConfigDir, email), null);
            why ??= refusal;
        }
        return (null, why);
    }

    private static IReadOnlyList<string> SignedInHere()
    {
        try
        {
            // Locked ones too: when every login is locked the ticket is refused, not opened under a signed-out global login.
            var own = new AccountDirs().All().Where(a => a.SignedIn && a.BorrowedFrom is null).Select(a => a.Email);
            return [.. (GlobalEmail() is { } global ? own.Prepend(global) : own).Distinct(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Seam: opens the agent's tab (title, directory, provider, prompt, submit) and returns the error, or the
    /// task that says whether it came up. Tests swap it so no Windows Terminal tab opens.</summary>
    internal Func<string, string, string, string, bool, (string? Error, Task<bool>? CameUp)>? OpenTab { get; init; }

    /// <summary>Opens a ticket's Claude CLI as a chat in ChatHost and gives its chat id (M.ORCH-T4860): set only where a ChatHost link
    /// is (UiHost, <see cref="Ui.Dashboard.NewCli.TryChatOpener"/>) or can be opened (the daemon, <c>orchestrator dispatch</c> for
    /// Codex). Unset, every ticket opens in a CliHost.</summary>
    public Func<Ui.Dashboard.ChatOpenRequest, string>? OpenChat { get; init; }

    /// <summary>Where <see cref="Open"/> writes a dispatched ticket's <see cref="TermPaneFile"/> sidecar; null is its default
    /// (<see cref="TermSessions.DefaultDirectory"/>), as <c>TerminalsViewModel.PaneDirectory</c> is. Tests point this at a temp
    /// folder so a run never touches the real one.</summary>
    internal string? PaneDirectory { get; init; }

    /// <summary>Seam: whether the owner has API billing on (M.ORCH-T706); null reads the billing mode in force.</summary>
    internal Func<bool>? ApiBilling { get; init; }

    private bool ApiBillingOn() => ApiBilling is { } seam ? seam() : ApiBillingInForce();

    /// <summary>Seam: the API key person's login, prepared and ready for a tab (M.ORCH-T906); null prepares it for real.
    /// Tests fake this rather than let <see cref="Open"/> touch the real Vault/account folders.</summary>
    internal Func<TabLogin?>? ApiKeyLogin { get; init; }

    private TabLogin? ApiKeyLoginNow() => ApiKeyLogin is { } seam ? seam() : PreparedApiKeyLogin();

    /// <summary>The API key's login folder, made ready for a CLI (M.ORCH-T906); null while the Vault holds no key or it
    /// couldn't be prepared.</summary>
    private static TabLogin? PreparedApiKeyLogin()
    {
        var dirs = new AccountDirs();
        return Billing.ApiKeyPerson.Prepare(dirs, new Billing.BillingSwitch()) is null
            ? new TabLogin(Billing.ApiKeyPerson.Dir(dirs).Directory, Billing.ApiKeyPerson.Email) : null;
    }

    /// <summary>Whether the owner has API billing on (M.ORCH-T706): the mode in force is the API key; a mode that can't be read counts as off.</summary>
    public static bool ApiBillingInForce()
    {
        try { return new Billing.BillingSwitch().Mode(out _) == Billing.BillingModes.Api; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }

    /// <summary>Seam: the Auto login picker a Claude tab's login comes from (M.ORCH-T605); null uses the real per-CLI logins.</summary>
    internal LoginPicker? Logins { get; init; }

    /// <summary>Seam: the login a ticket assigned to a user (by email) opens on when nothing was chosen (M.ORCH-T668); null uses
    /// <see cref="LoginOf"/>.</summary>
    internal Func<string, TabLogin?>? PinnedLogin { get; init; }

    /// <summary>The login of the user signed in as <paramref name="email"/> on this machine: their per-CLI login, made ready for a
    /// CLI, else the global login when it's signed in as them; null when neither is.</summary>
    internal static TabLogin? LoginOf(string email)
    {
        var dirs = new AccountDirs();
        try
        {
            // The API key's person (M.ORCH-T906): its own login folder, made ready (the Vault key approved there) for a CLI that
            // bills API credits; null while the Vault holds no key.
            if (Billing.ApiKeyPerson.Is(email))
                return PreparedApiKeyLogin();
            if (AccountDirs.Normalize(email) is { } e && dirs.For(e) is { SignedIn: true } own)
            {
                dirs.Prepare(own);
                return new TabLogin(own.Directory, e);
            }
            return TicketPins.Same(Budget.AccountProfile.Read(dirs.HomeConfigPath)?.Email, email) ? new TabLogin(null, email) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Seam: the mesh pin governing a ticket and this machine's mesh name (M.ORCH-T2624); null reads the shared database.</summary>
    internal Func<QueueItem, (Mesh.MeshPins.Pin Pin, string Machine)?>? MeshPin { get; init; }

    private (Mesh.MeshPins.Pin Pin, string Machine)? MeshPinNow(QueueItem item) => Mesh.MeshPins.PinOf(store.LoadSettings(), item.Id, item.Repo);

    /// <summary>Seam: the orgs and the repos' orgs (M.ORCH-T753); null reads them from the store.</summary>
    internal Func<OrgRouting>? Orgs { get; init; }

    private OrgRouting OrgsNow()
    {
        return Orgs is { } seam ? seam() : OrgsOf(store);
    }

    /// <summary>The orgs in <paramref name="store"/> and its repos' orgs, with the global login's email where it matters.</summary>
    internal static OrgRouting OrgsOf(JsonStore store)
    {
        var routing = OrgRouting.Load(store, store.LoadSettings());
        if (!routing.Active) return routing;
        // The global login's email only matters once there's more than one org.
        return routing with { GlobalEmail = GlobalEmail() };
    }

    internal static string? GlobalEmail()
    {
        try { return Budget.AccountProfile.Read(new AccountDirs().HomeConfigPath)?.Email; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private (string? Error, Task<bool>? CameUp) Open(string title, string directory, string provider, string prompt, bool submit, TabLogin? login, Func<string, bool>? eligible,
        string? agentId, out string? pickedEmail, out bool asChat)
    {
        asChat = false;
        var noLogin = false;
        var apiBillingOn = false;
        string? picked = null;
        var configDir = ConfigDirFor(provider, login, () =>
        {
            // One CLI per account (M.ORCH-T605): a Claude tab goes on a free per-CLI login. With none free it never lands on the
            // global login, a member's own seat (M.ORCH-T747): the API key when the owner has API billing on (M.ORCH-T706), else it waits.
            var loaded = store.LoadSettings();
            var chosen = (Logins ?? new LoginPicker { Settings = loaded, Allowances = () => Budget.WeeklyAllowances.Active(store, DateTime.UtcNow), Cutoffs = () => Budget.UsageCutoffs.Load(store) }).ForNewTab(provider, loaded.AutoLogin, DateTime.UtcNow, out _, loaded.WeeklyStopPercent, eligible);
            var dir = chosen?.Directory;
            picked = chosen?.Email;
            apiBillingOn = ApiBillingOn();
            if (dir is null && apiBillingOn && ApiKeyLoginNow() is { } apiLogin) { dir = apiLogin.ConfigDir; picked = apiLogin.Email; }
            noLogin = dir is null;
            return dir;
        });
        pickedEmail = picked;
        if (noLogin) return (apiBillingOn
            ? "no login of its own has room and the API key's login isn't ready to take it (no key in the Vault?): it waits for a login with room, or for the Vault's API key to be ready"
            : "no login of its own has room and API billing is off: it waits for a login with room, or for API billing to be switched on (the API key is the only fallback, never a member's seat)", null);
        if (Activity.NodeAdmission.StartHeld(store.LoadSettings()) is { } low) return (low, null);
        // Nor under the disk floor (M.ORCH-T1679): a new CLI's transcript, scratch and builds are what fill the last few GB.
        if (Activity.DiskGuard.StartHeld(store.LoadSettings()) is { } full) return ($"{full}; no new CLI starts until then.", null);
        // A CliHost-hosted session (M.ORCH-T2411), not a standalone wt.exe tab (M.ORCH-T2403): registered under the claim's
        // agent id and the assignee's login, so the dashboard's TerminalsViewModel docks it under them the same way a
        // manually-opened Terminals tab already is.
        // A Claude ticket on a login of its own opens as a chat where ChatHost is linked (M.ORCH-T4860): headless, its output formatted
        // on the page. Titled for the ticket and running as the claim's agent, so the orphan watch and the claim see it (M.ORCH-T4861).
        // The API key's login opens as a chat too, its launch billing the Vault key (M.ORCH-T4880). Only ChatHost being down or
        // refusing falls back to a CliHost, which runs headless and becomes a chat once a frontend links ChatHost (M.ORCH-T4881).
        // Codex's chat (M.ORCH-T5629) needs no Claude login ("" is the global one) and runs unsandboxed: its sandbox can't push or close.
        var codex = provider == Providers.Codex;
        if (OpenChat is { } openChat && Ui.Dashboard.NewCli.IsChatProvider(provider) && (login?.Email ?? pickedEmail ?? (codex ? "" : null)) is { } chatLogin
            && (codex || chatLogin.Length > 0))
        {
            Sessions.ProviderCredentials.Prepare(Ui.Dashboard.NewCli.ChatProviderOf(provider));
            try
            {
                var chatId = openChat(new(chatLogin, directory)
                {
                    Title = title, Prompt = string.IsNullOrWhiteSpace(prompt) ? null : prompt, AgentId = agentId,
                    Provider = Ui.Dashboard.NewCli.ChatProviderOf(provider),
                    PermissionMode = codex ? Ui.Dashboard.ChatOpenRequest.BypassPermissions : null,
                });
                asChat = true;
                OrchestratorLog.For("Dispatch").Information("{Title:l}: opened as chat {ChatId:l}", title, chatId);
                return (null, Task.FromResult(true));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                OrchestratorLog.For("Dispatch").Warning("{Title:l}: the chat didn't open ({Why:l}); it opens in a terminal", title, ex.Message);
            }
        }
        var (id, request, spec) = sessions.TicketLaunch(title, directory, provider, prompt, configDir, login?.Email ?? pickedEmail, agentId);
        // Written before the host starts (TerminalsViewModel.StartHostedAsync's own order), so a dashboard that restarts
        // meanwhile reattaches the tab with its title, badge and login rather than whatever a bare record would guess.
        TermPaneFile.Write(id, request, PaneDirectory);
        try { StartHost(spec); }
        catch (InvalidOperationException ex)
        {
            TermPaneFile.Delete(id, PaneDirectory);
            return (ex.Message, null);
        }
        // Every tab is checked: one whose agent never starts would otherwise look like a free slot.
        return (null, submit
            ? TermSessionReadiness.SubmitWhenReadyAsync(id, SubmitSettle, SubmitTimeout)
            : TermSessionReadiness.WaitUpAsync(id, SubmitTimeout));
    }

    /// <summary>Seam: starts <paramref name="spec"/>'s CLI under a CliHost and returns its session record; the real
    /// implementation mirrors <c>TerminalsViewModel</c>'s own Launch (<see cref="TermLauncher.StartElevated"/> for an elevated
    /// spec, which dispatch never builds today, else <see cref="TermLauncher.Start(TermLaunchSpec, TimeSpan?)"/>). Throws
    /// <see cref="InvalidOperationException"/> when the host can't be found or fails to launch; <see cref="Open"/> turns that
    /// into the dispatch error, so <c>Dispatch</c>'s claim rolls back exactly as it did for "Launcher not found". Tests fake
    /// this so no real CliHost starts.</summary>
    internal Func<TermLaunchSpec, TermSessionRecord> StartHost { get; init; } =
        spec => spec.Elevated ? TermLauncher.StartElevated(spec, TermLauncher.DefaultElevatedWait) : TermLauncher.Start(spec);

    /// <summary>The config folder a new tab's CLI runs under: none for a provider with no Claude login; the chosen
    /// <paramref name="login"/>'s; else what <paramref name="picked"/> picks.</summary>
    internal static string? ConfigDirFor(string provider, TabLogin? login, Func<string?> picked) =>
        provider != "Claude" ? null : login is not null ? login.ConfigDir : picked();

    /// <summary>Drops an assignment (the ticket returns to the queue). Never touches the worktree. With
    /// <paramref name="workspaceRoot"/>, nobody is recorded working it in the ticket database any more (M.ORCH-T766); without, the
    /// daemon's sync clears it next tick.</summary>
    public void Release(string ticketId, string? workspaceRoot = null)
    {
        store.UpdateAssignments(all => all.RemoveAll(a => a.TicketId == ticketId));
        if (workspaceRoot is not null) Tickets.TicketWorking.Clear(workspaceRoot, ticketId);
    }

    /// <summary>Removes a finished assignment's worktree: only one made before M.ORCH-T1122 has one (any other is just released).
    /// git refuses if it has uncommitted changes, and the branch is kept, so nothing unmerged is lost.</summary>
    public Result RemoveWorktree(Assignment a, string repoPath)
    {
        if (!a.InOwnWorktree(repoPath)) { Release(a.TicketId); return new Result(true, $"{a.TicketId} released.", null); }
        var (code, output) = Git(repoPath, "worktree", "remove", a.Directory);
        if (code != 0 && IsWorktree(repoPath, a.Directory))
            return new Result(false, output.Contains("Permission denied", StringComparison.OrdinalIgnoreCase)
                ? $"Something still has {a.Directory} open, most likely the agent's tab: close it, then remove the worktree."
                : $"git kept the worktree: {output.Trim()}", a);

        // git unregisters the worktree and deletes its files even when Windows won't let it delete the
        // folder itself (a tab still open in it): that's removed, not failed. The empty folder goes
        // when the tab closes, or on the next removal.
        var leftover = code != 0;
        if (leftover)
            try { Directory.Delete(a.Directory); leftover = false; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Release(a.TicketId);
        return new Result(true, $"Removed {a.Directory}; branch {BranchFor(a.TicketId)} is kept." +
            (leftover ? " Its empty folder stays until the tab open in it closes." : ""), null);
    }

    /// <summary>Whether git still lists <paramref name="directory"/> as one of the repo's worktrees.</summary>
    private static bool IsWorktree(string repoPath, string directory)
    {
        var (code, list) = Git(repoPath, "worktree", "list", "--porcelain");
        if (code != 0) return true; // can't tell: don't claim it's gone
        var target = Path.GetFullPath(directory).TrimEnd('\\', '/');
        return list.Split('\n').Any(l => l.StartsWith("worktree ", StringComparison.Ordinal) &&
            string.Equals(Path.GetFullPath(l[9..].Trim()).TrimEnd('\\', '/'), target, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The branch a ticket's worktree was on before M.ORCH-T1122 (orch/&lt;id&gt;). Nothing makes one now; landing and the
    /// sweep still recognize an old one, and delete it once it's fully merged.</summary>
    public static string BranchFor(string ticketId) => "orch/" + ticketId.ToLowerInvariant();

    internal static readonly TimeSpan GitTimeout = TimeSpan.FromMinutes(2);

    /// <summary>git log/rev-list arguments selecting the commits that name <paramref name="ticketId"/> as a whole id: an extended
    /// regex, so M.ORCH-T12 never matches a commit naming M.ORCH-T123 (a --fixed-strings grep is a substring match), as
    /// TicketActivity.NamesTicket already guards.</summary>
    internal static string[] TicketGrep(string ticketId)
    {
        var escaped = string.Concat(ticketId.Select(c => @".[]()*+?{}|^$\".Contains(c) ? "\\" + c : c.ToString()));
        return ["--extended-regexp", $"--grep=(^|[^A-Za-z0-9]){escaped}([^0-9]|$)"];
    }

    /// <summary>The branch <paramref name="repoPath"/>'s work lands on: what origin/HEAD points at (main or master), else
    /// whichever of main and master origin has, else main.</summary>
    public static string Mainline(string repoPath)
    {
        if (GitRefs.TryMainline(repoPath, out var mainline)) return mainline;
        var (code, head) = Git(repoPath, "symbolic-ref", "--short", "refs/remotes/origin/HEAD");
        if (code == 0 && head.Trim() is var h && h.StartsWith("origin/", StringComparison.Ordinal) && h.Length > "origin/".Length)
            return h["origin/".Length..];
        foreach (var name in new[] { "main", "master" })
            if (Git(repoPath, "rev-parse", "--verify", "--quiet", "refs/remotes/origin/" + name).Code == 0) return name;
        return "main";
    }

    internal static (int Code, string Output) Git(string repoPath, params string[] args) => Git(GitTimeout, repoPath, args);

    /// <param name="timeout">How long git gets before it's killed with its whole process tree (seam: tests pass a short one).</param>
    internal static (int Code, string Output) Git(TimeSpan timeout, string repoPath, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(repoPath);
        foreach (var a in args) psi.ArgumentList.Add(a);
        // Never wait on a credential prompt: this runs inside the daemon's tick, and nobody is there to answer it.
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        try
        {
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            var started = Stopwatch.StartNew();
            var tookTooLong = (-1, $"git {string.Join(' ', args)} took over {timeout.TotalSeconds:0}s; stopped it");
            if (!p.WaitForExit(timeout))
            {
                try { p.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or AggregateException) { } // exited meanwhile, or part of the tree couldn't be ended
                return tookTooLong;
            }
            // The output ends at the pipes' EOF, not git's exit: a helper it started that outlives it (a credential
            // helper during fetch) would hold the daemon's tick forever, so that wait counts against the timeout too.
            var left = timeout - started.Elapsed;
            if (!Task.WaitAll([stdout, stderr], left > TimeSpan.Zero ? left : TimeSpan.Zero)) return tookTooLong;
            return (p.ExitCode, stdout.Result + stderr.Result);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
