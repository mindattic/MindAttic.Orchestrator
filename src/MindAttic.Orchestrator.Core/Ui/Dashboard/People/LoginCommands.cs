using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard.Sessions;

namespace MindAttic.Orchestrator.Ui.Dashboard.People;

/// <summary>
/// The login commands without a window (M.ORCH-T4036), on the code WPF's host ran for them: add a login and sign one in
/// (<see cref="OwnLogins.SignIn"/>, its own browser sign-in, or <see cref="AccountSwitch.Login"/> for the global login), sign every
/// login in (<see cref="OwnLogins.SignInAll"/>), sign one out (<see cref="AccountDirs.SignOut"/>, or the global login's
/// <see cref="AccountDirs.SignOutGlobal"/>), rename one (<see cref="LoginLook.Rename"/>) and write the usage report; lock, unlock and
/// delete a login and save or delete a member's stored password (M.ORCH-T4037), which is never logged or handed back. Sign-ins run
/// one at a time; no credential passes through the caller. The API key is never signed in, out or renamed here, and nothing
/// here changes billing. The WPF host replaces these handlers with its own.
/// </summary>
public sealed class LoginCommands(DashboardModel model, Func<AccountDirs>? dirs = null)
{
    private readonly Func<AccountDirs> dirs = dirs ?? (() => new AccountDirs());
    private int signingIn;

    /// <summary>Signs a per-CLI login in; <see cref="OwnLogins.SignIn"/> by default.</summary>
    public Func<AccountDirs, string, OwnLoginResult> SignInOwn { get; init; } =
        (d, email) => OwnLogins.SignIn(d, email, sso: false, minting: new TokenMinting(LoginTokens.Default));

    /// <summary>Signs every roster login in; <see cref="OwnLogins.SignInAll"/> by default.</summary>
    public Func<AccountDirs, IReadOnlyList<AccountRow>, IReadOnlyList<OwnLoginResult>> SignInEvery { get; init; } =
        (d, rows) => OwnLogins.SignInAll(d, rows, minting: new TokenMinting(LoginTokens.Default));

    /// <summary>Opens the global login's browser sign-in; its exit code. <see cref="AccountSwitch.Login"/> by default.</summary>
    public Func<string, int> SignInGlobal { get; init; } = email => AccountSwitch.Login(email, false);

    /// <summary>The roster rows Sign in all goes through; <see cref="AccountRoster.Load"/> by default.</summary>
    public Func<IReadOnlyList<AccountRow>> Rows { get; init; } = () => AccountRoster.Load(model.Aggregator.Db, null);

    /// <summary>Where members' passwords are kept; <see cref="RosterCredentialStore.Default"/> when null.</summary>
    public RosterCredentialStore? CredentialStore { get; init; }

    /// <summary>Handles the login commands and the usage report on <paramref name="commands"/>.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        var logins = new LoginCommands(model);
        commands.Handle<AddLoginCommand, bool>(AddLoginCommand.Name, (p, ct) => Task.Run(() => logins.Add(p.Email, p.DisplayName), ct));
        commands.Handle<SignInCommand, bool>(SignInCommand.Name, (p, ct) => Task.Run(() => logins.SignIn(p.Email), ct));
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
                var results = SignInEvery(d, Rows());
                log.Information("Sign in all: {Summary:l}", OwnLogins.Summary(results));
                return true;
            }
            if (IsGlobal(d, email))
            {
                var code = SignInGlobal(email);
                if (code != 0) return No(email, $"{AccountSwitch.LoginCommand(email, false)} ended with exit code {code}");
                return Refreshed(true);
            }
            var result = SignInOwn(d, email);
            if (!result.Ok) return No(email, result.Message);
            return Refreshed(true);
        }
        finally { Volatile.Write(ref signingIn, 0); }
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
