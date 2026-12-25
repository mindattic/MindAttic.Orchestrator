using MindAttic.SideBar.Billing;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Ui.Dashboard.Tabs;
using MindAttic.SideBar.Ui.Dashboard.Sessions;
using MindAttic.SideBar.Ui.Dashboard.Sidebar;

namespace MindAttic.SideBar.Ui.Dashboard.People;

/// <summary>
/// The login commands without a window (M.ORCH-T4036), on the code WPF's host ran for them: add a login and sign one in
/// (its own browser sign-in, which the daemon runs in a CliHost, <see cref="Engine.EngineSignIns"/>, M.ORCH-T5057), sign every
/// login in, one after another, sign one out (<see cref="AccountDirs.SignOut"/>, or the global login's
/// <see cref="AccountDirs.SignOutGlobal"/>), rename one (<see cref="LoginLook.Rename"/>) and write the usage report; lock, unlock and
/// delete a login and save or delete a member's stored password (M.ORCH-T4037), which is never logged or handed back. Sign-ins run
/// one at a time; no credential passes through the caller. The API key is never signed in, out or renamed here, and nothing
/// here changes billing. The WPF host replaces these handlers with its own.
/// <para>A sign-in or add with a machine that isn't this one (M.ORCH-T4991) goes to that machine through its gateway and this
/// machine's peer key, as <see cref="PeerCommands"/>' + Add does (<see cref="GatewayClient.SignInOnPeerAsync"/>): the login's browser
/// sign-in opens there and the person signs in on that machine, so its credentials never leave it. "Opening the sign-in...", then
/// that machine's answer, stays under the login in <see cref="MeshFeed.Said"/>, and the mesh's next read shows it signed in.</para>
/// </summary>
public sealed class LoginCommands(DashboardModel model, Func<AccountDirs>? dirs = null)
{
    private readonly Func<AccountDirs> dirs = dirs ?? (() => new AccountDirs());
    private int signingIn;

    /// <summary>Raised as a sign-in opens in the browser (M.ORCH-T5057): the command answers then, and the users slice says how it goes on.</summary>
    private event Action? Opened;

    /// <summary>Signs a per-CLI login in; through the daemon (<see cref="SignInThroughDaemon"/>) when null.</summary>
    public Func<AccountDirs, string, OwnLoginResult>? SignInOwn { get; init; }

    /// <summary>Signs every roster login in; each one not signed in yet, in turn, as <see cref="SignInOwn"/> does, when null.</summary>
    public Func<AccountDirs, IReadOnlyList<AccountRow>, IReadOnlyList<OwnLoginResult>>? SignInEvery { get; init; }

    /// <summary>Clears a login's saved claude.ai session before its own sign-in, so it starts fresh (M.ORCH-T5244); null when cleared,
    /// else why not. <see cref="LoginBrowser.ForgetSession"/> by default.</summary>
    public Func<AccountDir, string?> ForgetBrowserSession { get; init; } = LoginBrowser.ForgetSession;

    /// <summary>Restarts one CLI tab onto its login's credentials as they are now, resuming its session; <see cref="TabActions.RestartTab"/>
    /// by default.</summary>
    public Func<string, Task<bool>>? RestartTab { get; init; }

    /// <summary>Opens the global login's browser sign-in; its exit code. Through the daemon (<see cref="SignInThroughDaemon"/>) when null.</summary>
    public Func<string, int>? SignInGlobal { get; init; }

    /// <summary>The roster rows Sign in all goes through; <see cref="AccountRoster.Load"/> by default.</summary>
    public Func<IReadOnlyList<AccountRow>> Rows { get; init; } = () => AccountRoster.Load(model.Aggregator.Db, null);

    /// <summary>Opens a login's sign-in on another mesh machine through its gateway; <see cref="GatewayClient.SignInOnPeerAsync"/> by default.</summary>
    public Func<GatewayRemote, string, CancellationToken, Task<(int ExitCode, string Output)>>? SignInPeer { get; init; }

    /// <summary>Where members' passwords are kept; <see cref="RosterCredentialStore.Default"/> when null.</summary>
    public RosterCredentialStore? CredentialStore { get; init; }

    /// <summary>Handles the login commands and the usage report on <paramref name="commands"/>.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        var logins = new LoginCommands(model);
        commands.Handle<AddLoginCommand, bool>(AddLoginCommand.Name, (p, ct) => logins.IsPeer(p.Machine)
            ? logins.SignInOnPeerAsync(p.Machine!, p.Email, p.DisplayName, ct)
            : logins.UntilOpenedAsync(() => logins.Add(p.Email, p.DisplayName)));
        commands.Handle<SignInCommand, bool>(SignInCommand.Name, (p, ct) => logins.IsPeer(p.Machine)
            ? logins.SignInOnPeerAsync(p.Machine!, p.Email, null, ct)
            : logins.UntilOpenedAsync(() => logins.SignIn(p.Email)));
        commands.Handle<SignOutCommand, bool>(SignOutCommand.Name, (p, ct) => Task.Run(() => logins.SignOut(p.Email), ct));
        commands.Handle<RenameLoginCommand, bool>(RenameLoginCommand.Name, (p, ct) => Task.Run(() => logins.Rename(p.Email, p.NewName), ct));
        commands.Handle<WriteUsageReportCommand, HostInstruction>(WriteUsageReportCommand.Name, (_, ct) => Task.Run(logins.WriteUsageReport, ct));
        commands.Handle<LockLoginCommand, bool>(LockLoginCommand.Name, (p, ct) => Task.Run(() => logins.Lock(p.Email, p.Locked), ct));
        commands.Handle<DeleteLoginCommand, bool>(DeleteLoginCommand.Name, (p, ct) => Task.Run(() => logins.Delete(p.Email), ct));
        commands.Handle<SaveCredentialCommand, bool>(SaveCredentialCommand.Name, (p, ct) => Task.Run(() => logins.SaveCredential(p.Email, p.Password), ct));
        commands.Handle<DeleteCredentialCommand, bool>(DeleteCredentialCommand.Name, (p, ct) => Task.Run(() => logins.DeleteCredential(p.Email), ct));
    }

    /// <summary>Signs a new per-CLI login in for <paramref name="email"/>, then names it <paramref name="displayName"/> when one is
    /// given; true when it signed in.</summary>
    public bool Add(string email, string? displayName)
    {
        if (ApiKeyPerson.Is(email)) return No(email, "the API key isn't a login");
        if (!SignIn(email)) return false;
        if (!string.IsNullOrWhiteSpace(displayName)) Rename(email, displayName);
        return true;
    }

    /// <summary>Signs <paramref name="email"/> in, the global login through its own browser login and any other through its own
    /// folder's; null signs every roster login in. False while another sign-in runs, for the API key, or when it didn't sign in.</summary>
    public bool SignIn(string? email)
    {
        if (email is not null && ApiKeyPerson.Is(email)) return No(email, "the API key isn't a login");
        if (Interlocked.Exchange(ref signingIn, 1) == 1) return No(email ?? "every login", "another sign-in is running");
        try
        {
            var d = dirs();
            var log = OrchestratorLog.For("Dashboard");
            if (email is null)
            {
                var results = SignInEvery is { } every ? every(d, Rows()) : SignInRows(d, Rows());
                log.Information("Sign in all: {Summary:l}", OwnLogins.Summary(results));
                return true;
            }
            if (IsGlobal(d, email))
            {
                if (SignInGlobal is not { } signInGlobal)
                {
                    if (SignInThroughDaemon(d, email) is { Ok: false } not) return No(email, not.Message);
                }
                else if (signInGlobal(email) is var code && code != 0) return No(email, $"{AccountSwitch.LoginCommand(email, false)} ended with exit code {code}");
                RestartClisOf(email);
                return Refreshed(true);
            }
            // One login's Login (M.ORCH-T5244) never takes whoever its browser profile last signed in: the saved claude.ai session is
            // cleared first, so the page starts fresh with this login's email filled in (the sign-in URL's login_hint).
            if (ForgetBrowserSession(d.For(email)) is { } kept)
                log.Warning("Login {Email:l}: its saved claude.ai session couldn't be cleared ({Why:l}); close its sign-in window first", email, kept);
            var result = (SignInOwn ?? SignInThroughDaemon)(d, email);
            if (!result.Ok) return No(email, result.Message);
            RestartClisOf(email);
            return Refreshed(true);
        }
        finally { Volatile.Write(ref signingIn, 0); }
    }

    /// <summary>Runs <paramref name="signIn"/> in the background and answers once its browser step is open, true, or it ended first, as
    /// it did (M.ORCH-T5057): a person takes longer to sign in than a caller waits for an answer.</summary>
    private async Task<bool> UntilOpenedAsync(Func<bool> signIn)
    {
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Open() => opened.TrySetResult();
        Opened += Open;
        try
        {
            var run = Task.Run(signIn);
            if (await Task.WhenAny(run, opened.Task).ConfigureAwait(false) == run) return await run.ConfigureAwait(false);
            _ = run.ContinueWith(t => OrchestratorLog.For("Dashboard").Error(t.Exception, "A sign-in failed; contained"),
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return true;
        }
        finally { Opened -= Open; }
    }

    /// <summary>Every roster row whose own folder isn't signed in yet, in turn, each through <see cref="SignInOwn"/>; an email once.</summary>
    private List<OwnLoginResult> SignInRows(AccountDirs d, IReadOnlyList<AccountRow> rows) =>
        [.. rows.Select(r => AccountDirs.Normalize(r.Email)).OfType<string>().Where(e => !ApiKeyPerson.Is(e)).Distinct(StringComparer.Ordinal)
            .Where(e => !d.For(e).SignedIn).Select(e => (SignInOwn ?? SignInThroughDaemon)(d, e))];

    /// <summary>
    /// Has the daemon sign <paramref name="email"/> in (engine.logins.signIn, M.ORCH-T5057) in a CliHost of its own, and waits for it to end.
    /// Meanwhile the users slice's sign-in says what to do in the browser and the sign-in's own window is open, for a page that gives a
    /// code to paste; a failure stays in the slice until the next sign-in. The daemon decides how it went and when it has waited enough.
    /// </summary>
    private OwnLoginResult SignInThroughDaemon(AccountDirs d, string email)
    {
        var settings = model.Store.LoadSettings();
        var wait = TimeSpan.FromSeconds(settings.EngineCliStartWaitSeconds);
        var poll = TimeSpan.FromSeconds(settings.SignInPollSeconds);
        OwnLoginResult Failed(string why)
        {
            model.Users.SetSignIn(new(email, why, false, null));
            return new(email, email, null, OwnLoginOutcome.Failed, why, []);
        }
        model.Users.SetSignIn(new(email, $"Opening {email}'s sign-in...", true, null));
        if (Engine.EngineDirect.SignIn(email, wait) is var started && started is not { Ok: true, Id: { } id }) return Failed(started.Message);
        model.Users.SetSignIn(new(email, started.Message, true, id));
        Opened?.Invoke();
        model.TabsFeed.PassNow();
        _ = Task.Run(() => NewCli.OpenOwnWindow(model, id));
        // A daemon that restarts answers again soon; one that stays silent past the start wait, or the sign-in's own time, is given up.
        var heard = DateTime.UtcNow;
        while (true)
        {
            Thread.Sleep(poll);
            if (Engine.EngineDirect.SignInState(id, TimeSpan.FromSeconds(settings.EngineCliListWaitSeconds)) is { } state)
            {
                heard = DateTime.UtcNow;
                if (state.State == Engine.Contract.EngineSignInPhase.Waiting) continue;
                if (state.State == Engine.Contract.EngineSignInPhase.Failed) return Failed(state.Message);
                model.Users.SetSignIn(null);
                return new(email, email, d.For(email).Directory, OwnLoginOutcome.SignedIn, state.Message, []);
            }
            if (DateTime.UtcNow - heard > wait) return Failed("the daemon (MindAttic.Orchestrator.Daemon.exe) stopped answering during the sign-in");
        }
    }

    /// <summary>Whether <paramref name="machine"/> names another mesh machine than this one (M.ORCH-T4991): blank, or this machine's
    /// own name as the mesh or Windows knows it, is this one.</summary>
    public bool IsPeer(string? machine) =>
        !string.IsNullOrWhiteSpace(machine)
        && !string.Equals(machine.Trim(), model.MeshFeed.Last?.Machine, StringComparison.OrdinalIgnoreCase)
        && !string.Equals(machine.Trim(), Environment.MachineName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Opens <paramref name="email"/>'s browser sign-in on mesh machine <paramref name="machine"/> through its gateway
    /// (M.ORCH-T4991), as <see cref="PeerCommands"/>' + Add starts a CLI there: the person signs in on that machine and its credentials
    /// never come here. True when that machine opened it. Never every login at once, never the API key; a display name is set on
    /// that machine once it's signed in, from its own Users settings, so it isn't sent.</summary>
    public async Task<bool> SignInOnPeerAsync(string machine, string? email, string? displayName, CancellationToken ct)
    {
        machine = machine.Trim();
        if (string.IsNullOrWhiteSpace(email)) return No(machine, "signing every login in at once runs on that machine's own dashboard");
        if (AccountDirs.Normalize(email) is not { } login) return No(email, "that isn't a login's whole email");
        if (ApiKeyPerson.Is(login)) return No(login, "the API key isn't a login");
        var key = SidebarRules.SaidKey(machine, login);
        var pending = $"Opening the sign-in on {machine}...";
        model.MeshFeed.Said[key] = pending;
        (int ExitCode, string Output) answer;
        try
        {
            if (GatewayRemotes.Find(model.Store.LoadSettings().Gateway, machine) is not { } remote)
                answer = (1, $"no gateway to {machine} is paired here");
            else if (SignInPeer is { } seam)
                answer = await seam(remote, login, ct).ConfigureAwait(false);
            else
            {
                using var client = new GatewayClient(remote, () => GatewayRemotes.Find(model.Store.LoadSettings().Gateway, remote.Name),
                    () => Mesh.MeshJoin.NoteRefused(model.Store, remote.Name));
                answer = await client.SignInOnPeerAsync(login, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The call went away (M.ORCH-T5326, as M.ORCH-T5014 did for PeerCommands): nothing else clears the line, so take our own down (not a newer one) and let it through.
            model.MeshFeed.Said.TryRemove(new KeyValuePair<string, string>(key, pending));
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException) { answer = (1, ex.Message); }
        var why = string.Join(" ", (answer.Output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        model.MeshFeed.Said[key] = answer.ExitCode == 0
            ? $"Sign in as {login} in the browser on {machine}." + (string.IsNullOrWhiteSpace(displayName) ? "" : $" Name it {displayName.Trim()} there once it's in.")
            : $"Couldn't open the sign-in on {machine}" + (why.Length > 0 ? ": " + why : ".");
        _ = Task.Run(model.MeshFeed.Tick, CancellationToken.None);
        var log = OrchestratorLog.For("Dashboard");
        if (answer.ExitCode == 0) log.Information("Opened {Login:l}'s sign-in on {Machine:l}", login, machine);
        else log.Warning("{Login:l}'s sign-in on {Machine:l} not opened: {Why:l}", login, machine, why);
        return answer.ExitCode == 0;
    }

    /// <summary>Signs <paramref name="email"/> out: its CLIs are inaccessible until it signs back in. False for the API key or when
    /// it couldn't.</summary>
    public bool SignOut(string email)
    {
        if (ApiKeyPerson.Is(email)) return No(email, "the API key isn't a login");
        var d = dirs();
        var error = IsGlobal(d, email) ? AccountDirs.SignOutGlobal(d.ClaudeDir, d.HomeConfigPath) : AccountDirs.SignOut(d.For(email));
        return error is null ? Refreshed(true) : No(email, error);
    }

    /// <summary>Names <paramref name="email"/>'s logins <paramref name="name"/>, and its member's name in step. False for the API key
    /// or when it couldn't.</summary>
    public bool Rename(string email, string name)
    {
        if (ApiKeyPerson.Is(email)) return No(email, "the API key isn't renamed here");
        var d = dirs();
        try
        {
            LoginLook.Rename(d, IsGlobal(d, email) ? d.ClaudeDir : d.For(email).Directory, email, name.Trim(), null, model.Aggregator.Db);
            return Refreshed(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Data.Common.DbException)
        {
            return No(email, ex.Message);
        }
    }

    /// <summary>Locks <paramref name="email"/>'s login, or unlocks it (M.ORCH-T4037): a locked login opens no CLI and takes no work.
    /// False for the API key or when the lock book couldn't be written.</summary>
    public bool Lock(string email, bool locked)
    {
        if (ApiKeyPerson.Is(email)) return No(email, "the API key is never locked");
        try
        {
            var title = TitleOf(email);
            if (locked) LoginLocks.Lock(model.Store, email, title, LoginLocks.ReasonManual, "you", null, DateTime.UtcNow);
            else LoginLocks.Unlock(model.Store, email, title, "you", DateTime.UtcNow);
            LoginLocks.InvalidateLiveCache();
            return Refreshed(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Data.Common.DbException)
        {
            return No(email, ex.Message);
        }
    }

    /// <summary>Why <paramref name="email"/> can't be deleted: the API key, the global login, or a login running CLIs.</summary>
    public static IEnumerable<string> DeleteProblems(DashboardModel model, string? email)
    {
        if (ApiKeyPerson.Is(email)) return ["The API key isn't a login."];
        if (email is not null && IsGlobal(new AccountDirs(), email)) return ["The global login isn't deleted here."];
        var running = model.Users.Source.Value.Users
            .FirstOrDefault(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase))?.RunningClis.Count ?? 0;
        return running > 0 ? [$"{email} runs {running} CLI{(running == 1 ? "" : "s")}: close {(running == 1 ? "it" : "them")} first."] : [];
    }

    /// <summary>Deletes <paramref name="email"/>'s per-CLI login for good, as WPF's Users window does: its folder moves to
    /// <c>.claude-accounts\.deleted\&lt;email&gt;-yyyyMMddHHmmss</c> (so it can be restored), then it leaves the member roster. A folder
    /// that can't be moved stops it there, the roster untouched.</summary>
    public bool Delete(string email)
    {
        if (DeleteProblems(model, email).FirstOrDefault() is { } problem) return No(email, problem);
        var d = dirs();
        var folder = d.For(email).Directory;
        var backup = Path.Combine(d.Root, ".deleted", $"{AccountDirs.Normalize(email)}-{DateTime.Now:yyyyMMddHHmmss}");
        if (MoveToBackup(folder, backup) is { } error) return No(email, $"its folder couldn't be moved to {backup} ({error})");
        try { MemberRoster.Remove(model.Aggregator.Db, email); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            return No(email, $"its folder moved to {backup}, but the roster couldn't be changed: {ex.Message}");
        }
        return Refreshed(true);
    }

    /// <summary>Saves <paramref name="email"/>'s email-account password in MindAttic Vault; the password is never logged or kept here.</summary>
    public bool SaveCredential(string email, string password)
    {
        var credential = new UserCredential(email, CredentialName(email), CredentialStore) { Password = password };
        credential.Save();
        return Credential(credential);
    }

    /// <summary>Deletes <paramref name="email"/>'s stored email-account password.</summary>
    public bool DeleteCredential(string email)
    {
        var credential = new UserCredential(email, CredentialName(email), CredentialStore);
        credential.Delete();
        return Credential(credential);
    }

    private bool Credential(UserCredential credential)
    {
        var row = credential.Row;
        var rows = model.Users.Source.Value.Credentials;
        model.Users.SetCredentials(rows.Any(r => string.Equals(r.Email, row.Email, StringComparison.OrdinalIgnoreCase))
            ? rows.Select(r => string.Equals(r.Email, row.Email, StringComparison.OrdinalIgnoreCase) ? row : r)
            : [.. rows, row]);
        var ok = row.Message is "Saved." or "Deleted.";
        if (!ok) No(row.Email, row.Message);
        return ok;
    }

    private string CredentialName(string email) =>
        model.Users.Source.Value.Credentials.FirstOrDefault(r => string.Equals(r.Email, email, StringComparison.OrdinalIgnoreCase))?.Name ?? email;

    private string TitleOf(string email) =>
        model.Users.Source.Value.Users.FirstOrDefault(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase))?.Title ?? email;

    /// <summary>Moves <paramref name="folder"/> to <paramref name="backup"/>, retrying briefly while a just-ended CLI still holds a
    /// file in it; null when moved (or there was no folder), else why not.</summary>
    private static string? MoveToBackup(string folder, string backup)
    {
        if (!Directory.Exists(folder)) return null;
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        for (var attempt = 1; ; attempt++)
        {
            try { Directory.Move(folder, backup); return null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 10) return ex.Message;
                Thread.Sleep(500);
            }
        }
    }

    /// <summary>Writes the usage report into the store's reports folder and hands back its page to open; throws saying why it couldn't.</summary>
    public HostInstruction WriteUsageReport()
    {
        try
        {
            var settings = model.Store.TryLoadSettings(out var s) ? s : new OrchestratorSettings();
            var now = DateTime.UtcNow;
            var report = UsageReport.Gather(model.Aggregator.Db, model.Aggregator.Refresh(), dirs(), settings, now, null, ReportedUsage.Load(now),
                ReportedUsage.DefaultDb, WeeklyAllowances.Active(model.Store, now));
            return new(HostInstruction.OpenFile, UsageReportFiles.Write(report, UsageReport.DefaultFolder(model.Store.Directory)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException or ArgumentException)
        {
            throw new InvalidOperationException($"Couldn't write the usage report: {ex.Message}", ex);
        }
    }

    private static bool IsGlobal(AccountDirs d, string email) =>
        AccountDirs.Normalize(email) is { } e && string.Equals(AccountDirs.Normalize(LoginLook.GlobalEmail(d)), e, StringComparison.Ordinal);

    /// <summary>
    /// Gets a new sign-in to <paramref name="email"/>'s running CLIs (M.ORCH-T5244): each CLI read its login's token from its
    /// environment when it started, which nothing can change from outside, so each of its terminal CLIs on this machine restarts
    /// at its next idle point (as a terminal page's Restart session does), onto the credentials as they are now, resuming its
    /// conversation. In the background; what each came to is logged.
    /// </summary>
    private void RestartClisOf(string email)
    {
        var tabs = model.Tabs.TabsFor(email.Trim().ToLowerInvariant())
            .Concat(model.Tabs.TabsFor(email.Trim()))
            .Where(t => t.Kind == TabKind.Terminal && t.Node is null && t.Provider != TabsFeed.ShellProvider)
            .Select(t => t.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (tabs.Count == 0) return;
        var restart = RestartTab ?? (id => TabActions.RestartTab(model, id));
        _ = Task.Run(async () =>
        {
            var done = 0;
            foreach (var id in tabs)
                if (await restart(id).ConfigureAwait(false)) done++;
            OrchestratorLog.For("Dashboard").Information("Login {Email:l}: {Done} of {Count} CLI(s) restart onto the new sign-in", email, done, tabs.Count);
        });
    }

    private bool Refreshed(bool result)
    {
        model.LoginsFeed.Tick();
        return result;
    }

    private static bool No(string who, string why)
    {
        OrchestratorLog.For("Dashboard").Warning("{Who:l}: not done: {Why:l}", who, why);
        return false;
    }
}
