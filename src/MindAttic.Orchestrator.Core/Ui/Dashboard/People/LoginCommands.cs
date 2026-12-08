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
/// <see cref="AccountDirs.SignOutGlobal"/>), rename one (<see cref="LoginLook.Rename"/>) and write the usage report. Sign-ins run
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

    /// <summary>Handles the login commands and the usage report on <paramref name="commands"/>.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        var logins = new LoginCommands(model);
        commands.Handle<AddLoginCommand, bool>(AddLoginCommand.Name, (p, ct) => Task.Run(() => logins.Add(p.Email, p.DisplayName), ct));
        commands.Handle<SignInCommand, bool>(SignInCommand.Name, (p, ct) => Task.Run(() => logins.SignIn(p.Email), ct));
        commands.Handle<SignOutCommand, bool>(SignOutCommand.Name, (p, ct) => Task.Run(() => logins.SignOut(p.Email), ct));
        commands.Handle<RenameLoginCommand, bool>(RenameLoginCommand.Name, (p, ct) => Task.Run(() => logins.Rename(p.Email, p.NewName), ct));
        commands.Handle<WriteUsageReportCommand, HostInstruction>(WriteUsageReportCommand.Name, (_, ct) => Task.Run(logins.WriteUsageReport, ct));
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
