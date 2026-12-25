using MindAttic.SideBar.Billing;
using MindAttic.SideBar.Platform.Scripts;

namespace MindAttic.SideBar.Sessions;

/// <summary>How to start claude.exe for a login (M.ORCH-T3652, <see cref="ClaudeLaunchEnv.For"/>): the exe, the folder it runs in,
/// the variables to set on top of the starting process's environment (a null value removes one), what it bills
/// (<see cref="ClaudeLaunchEnv.Token"/>, <see cref="ClaudeLaunchEnv.Login"/> or <see cref="ClaudeLaunchEnv.Api"/>) and the setting
/// sources it reads. <see cref="Env"/> holds the login's token or the Vault key in plain text, so <see cref="ToString"/> names
/// the variables only: never log the values.</summary>
public sealed record ClaudeLaunch(string ClaudeExe, string? Cwd, IReadOnlyDictionary<string, string?> Env, string Billing, IReadOnlyList<string> SettingSources)
{
    /// <inheritdoc/>
    public override string ToString() =>
        $"ClaudeLaunch {{ ClaudeExe = {ClaudeExe}, Cwd = {Cwd}, Billing = {Billing}, Env = [{string.Join(", ", Env.Keys)}] }}";
}

/// <summary>
/// The credentials a claude.exe the Orchestrator starts gets for its login (M.ORCH-T3652), one set of rules for a dashboard Claude
/// pane (<see cref="PaneRequest.DirectClaudeSetup"/>, <see cref="TermLaunchSpec.From"/>) and a chat (<see cref="For"/>): its login
/// folder as <c>CLAUDE_CONFIG_DIR</c>; on a subscription login the login's long-lived token (<see cref="LoginTokens"/>) as
/// <c>CLAUDE_CODE_OAUTH_TOKEN</c> when one is kept and opens, else none, with <c>ANTHROPIC_API_KEY</c> and
/// <c>ANTHROPIC_AUTH_TOKEN</c> always removed (M.ORCH-T3550); the Vault's Claude key only when that billing destination was chosen
/// (the API key's person, or a pane restarted onto the key, M.ORCH-T3431), never otherwise; and
/// <see cref="PaneRequest.BillingVariable"/> recording which it started on (M.ORCH-T3553).
/// </summary>
public sealed class ClaudeLaunchEnv
{
    /// <summary>Started on the login's long-lived token.</summary>
    public const string Token = "token";

    /// <summary>Started on the login folder's own sign-in.</summary>
    public const string Login = "login";

    /// <summary>Started on the Vault's Claude API key.</summary>
    public const string Api = BillingModes.Api;

    /// <summary>The settings a pane's claude.exe reads, all of them: the user's, the project's and its local ones.</summary>
    public static readonly IReadOnlyList<string> SettingSources = ["user", "project", "local"];

    /// <summary>The real token store, Vault key, claude.exe lookup and environment.</summary>
    public static ClaudeLaunchEnv Default { get; } = new();

    /// <summary>Where the logins' long-lived tokens are kept; tests set a scratch store.</summary>
    internal LoginTokens Tokens { get; init; } = LoginTokens.Default;

    /// <summary>The Vault's Claude API key, or null; tests set their own.</summary>
    internal Func<string?> VaultKey { get; init; } = () => OrchestratorKeys.ForCurrentUser().ClaudeKey()?.Trim() is { Length: > 0 } key ? key : null;

    /// <summary>claude.exe's path (M.ORCH-T3320's lookup); the bare name when it isn't found.</summary>
    internal Func<string> ClaudeExePath { get; init; } = () => ClaudeExe.Resolve().Path ?? ClaudeExe.FileName;

    /// <summary>Where the per-CLI login folders are.</summary>
    internal AccountDirs Dirs { get; init; } = new();

    internal Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    /// <summary>Whether a claude.exe on <paramref name="login"/> bills the Vault key: the person chose it
    /// (<paramref name="billingChoice"/> is <see cref="Api"/>), or the login is the API key's person, whose every CLI does.</summary>
    public static bool BillsApiKey(string? login, string? billingChoice) =>
        string.Equals(billingChoice?.Trim(), Api, StringComparison.OrdinalIgnoreCase) || ApiKeyPerson.Is(login);

    /// <summary>
    /// claude.exe for <paramref name="login"/> (an email; null for the global login) in <paramref name="cwd"/>, set up exactly as a
    /// dashboard Claude pane on that login is: see <see cref="ClaudeLaunchEnv"/>. <paramref name="billingChoice"/> is
    /// <see cref="Api"/> only when the person chose the API key; anything else bills the login. Reads the token store and Vault.
    /// </summary>
    public ClaudeLaunch For(string? login, string? cwd, string? billingChoice)
    {
        var email = AccountDirs.Normalize(login);
        var configDir = email is null ? null : ConfigDirFor(email);
        var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (configDir is not null) env[AccountDirs.EnvVar] = configDir;
        string billing;
        if (BillsApiKey(email, billingChoice))
        {
            env[LoginTokens.EnvVar] = null;
            env["ANTHROPIC_AUTH_TOKEN"] = null;
            // From the Vault only (M.ORCH-T5058): with none there an inherited key is removed, never billed in its place.
            var key = VaultKey();
            env["ANTHROPIC_API_KEY"] = key;
            billing = key is { Length: > 0 } ? Api : Login;
        }
        else
        {
            foreach (var variable in LoginTokens.Outranking) env[variable] = null;
            var token = TokenFor(configDir);
            env[LoginTokens.EnvVar] = token;
            billing = token is null ? Login : Token;
        }
        env[PaneRequest.BillingVariable] = billing;
        return new ClaudeLaunch(ClaudeExePath(), cwd, env, billing, SettingSources);
    }

    /// <summary>
    /// The config folder a claude.exe on <paramref name="email"/> runs on: its own per-CLI folder, except when that folder was never
    /// signed in and the global login is signed in as the same account (M.ORCH-T4915), as <see cref="Scheduling.Dispatcher"/>'s
    /// LoginOf has it: then null, the global login. Otherwise its chat started "Not logged in" on a machine (Omni) whose only
    /// sign-in for that person was the global one.
    /// </summary>
    private string? ConfigDirFor(string email)
    {
        var own = Dirs.For(email);
        if (own.SignedIn) return own.Directory;
        return Budget.AccountProfile.Read(Dirs.HomeConfigPath)?.Email is { } global
            && string.Equals(global, email, StringComparison.OrdinalIgnoreCase) ? null : own.Directory;
    }

    /// <summary>The long-lived token of <paramref name="configDir"/>'s login, unsealed, as <see cref="LoginTokens.TabEnv"/> picks it:
    /// kept, not expired and opening for this Windows user; null otherwise.</summary>
    private string? TokenFor(string? configDir) =>
        PaneRequest.LoginOf(configDir) is { } email && Tokens.For(email) is { } token && token.Valid(UtcNow()) ? LoginTokens.Reveal(token) : null;

    /// <summary>The PowerShell a direct claude.exe pane on <paramref name="configDir"/> runs first (M.ORCH-T3321): the rules of
    /// <see cref="For"/>, with the token unsealed only inside that PowerShell (its sealed form is all a command line carries) and the
    /// key already on the host's environment (<see cref="HostEnvironment"/>). Ends in "; ".</summary>
    internal string PaneSetup(string? configDir, bool usesApiKey) => !OperatingSystem.IsWindows() ? PaneSetupSh(configDir, usesApiKey) :
        (configDir is { Length: > 0 } dir ? $"$env:{AccountDirs.EnvVar} = {AccountDirs.Ps(dir)}; " : "") +
        (usesApiKey
            ? $"Remove-Item Env:{LoginTokens.EnvVar},Env:ANTHROPIC_AUTH_TOKEN -ErrorAction SilentlyContinue; " +
              $"$env:{PaneRequest.BillingVariable} = $(if ($env:ANTHROPIC_API_KEY) {{ '{Api}' }} else {{ '{Login}' }}); "
            : Tokens.TabEnv(configDir, UtcNow()) +
              $"$env:{PaneRequest.BillingVariable} = $(if ($env:{LoginTokens.EnvVar}) {{ '{Token}' }} else {{ '{Login}' }}); ");

    /// <summary>Off Windows (M.ORCH-T4768): <see cref="PaneSetup"/> as sh, for the Unix pane's <c>/bin/sh -c</c>. The token is never
    /// in it: <see cref="HostEnvironment"/> puts it on CliHost's environment (M.ORCH-T4764), and this only clears what would outrank it
    /// and says which credential the pane started on. Ends in "; ".</summary>
    private string PaneSetupSh(string? configDir, bool usesApiKey) =>
        (configDir is { Length: > 0 } dir ? $"export {AccountDirs.EnvVar}={Platform.Scripts.UnixScripts.Sh(dir)}; " : "") +
        (usesApiKey
            ? $"unset {LoginTokens.EnvVar} ANTHROPIC_AUTH_TOKEN; " +
              $"if [ -n \"$ANTHROPIC_API_KEY\" ]; then export {PaneRequest.BillingVariable}={Api}; else export {PaneRequest.BillingVariable}={Login}; fi; "
            : Tokens.TabEnv(configDir, UtcNow()) +
              $"if [ -n \"${LoginTokens.EnvVar}\" ]; then export {PaneRequest.BillingVariable}={Token}; else export {PaneRequest.BillingVariable}={Login}; fi; ");

    /// <summary>A pane's CliHost environment (M.ORCH-T3431, M.ORCH-T3550): <paramref name="environment"/> with the Vault key as
    /// <c>ANTHROPIC_API_KEY</c> when the pane bills it (none in the Vault removes an inherited one, M.ORCH-T5058), and with every variable that outranks a
    /// Claude login removed when a direct claude.exe pane bills its login. Where the pane's shell can't unseal
    /// <paramref name="configDir"/>'s token itself (<see cref="IGeneratedScripts.UnsealEnv"/> null: macOS, Linux) it's unsealed
    /// here and set as <see cref="LoginTokens.EnvVar"/>, or that variable removed when there's none to bill (M.ORCH-T4764).</summary>
    internal IReadOnlyDictionary<string, string?> HostEnvironment(IReadOnlyDictionary<string, string?> environment, bool directClaude, bool usesApiKey, string? configDir = null)
    {
        if (directClaude && !usesApiKey) return WithToken(WithoutApiKey(environment), configDir);
        if (!usesApiKey) return environment;
        return new Dictionary<string, string?>(environment) { ["ANTHROPIC_API_KEY"] = VaultKey() };
    }

    /// <summary><paramref name="environment"/> as it is where the pane's script unseals the token; else with the token of
    /// <paramref name="configDir"/>'s login on it, or <see cref="LoginTokens.EnvVar"/> removed when it has none to bill.</summary>
    private IReadOnlyDictionary<string, string?> WithToken(IReadOnlyDictionary<string, string?> environment, string? configDir)
    {
        if (GeneratedScripts.Current.UnsealEnv(LoginTokens.EnvVar, "", LoginTokens.Entropy, "") is not null) return environment;
        return new Dictionary<string, string?>(environment) { [LoginTokens.EnvVar] = TokenFor(configDir) };
    }

    /// <summary><paramref name="environment"/> with every variable that outranks a Claude login removed (a null value).</summary>
    internal static IReadOnlyDictionary<string, string?> WithoutApiKey(IReadOnlyDictionary<string, string?> environment)
    {
        var without = new Dictionary<string, string?>(environment);
        foreach (var variable in LoginTokens.Outranking) without[variable] = null;
        return without;
    }
}
