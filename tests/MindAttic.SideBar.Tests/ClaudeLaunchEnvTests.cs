using System.Text.RegularExpressions;
using MindAttic.SideBar.Sessions;
using MindAttic.Vault.Credentials;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>
/// One set of launch credentials for a Claude pane and a chat (M.ORCH-T3652): <see cref="ClaudeLaunchEnv.For"/> ends with exactly
/// the environment a dashboard pane's claude.exe has once its CliHost environment and its PowerShell setup have run, for a token
/// login, a folder login and an explicit API-key choice. Scratch token store and login folders; a fake Vault key and inherited
/// environment; no process starts.
/// </summary>
public sealed class ClaudeLaunchEnvTests
{
    private const string Email = "someone@example.com";
    private const string Token = "sk-ant-oat01-AbCdEfGhIjKlMnOpQrStUvWxYz0123456789_-abcdefXYZ";
    private const string VaultKey = "sk-ant-api03-vault-key-for-tests";
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>The variables any of the rules touch.</summary>
    private static readonly string[] Watched =
        [AccountDirs.EnvVar, LoginTokens.EnvVar, "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", PaneRequest.BillingVariable];

    private readonly TempDirs temps = new();
    private LoginTokens tokens = null!;
    private AccountDirs dirs = null!;

    /// <summary>What the dashboard itself carries, which a pane and a chat both inherit: a stray token and a gateway key.</summary>
    private Dictionary<string, string?> inherited = null!;

    [SetUp]
    public void SetUp()
    {
        tokens = new LoginTokens(new TokenStore(temps.New()));
        var root = temps.New();
        dirs = new AccountDirs(Path.Combine(root, ".claude-accounts"), Path.Combine(root, ".claude"), Path.Combine(root, ".claude.json"));
        inherited = new(StringComparer.OrdinalIgnoreCase)
        {
            [LoginTokens.EnvVar] = "stray-token", ["ANTHROPIC_API_KEY"] = "inherited-key", ["ANTHROPIC_AUTH_TOKEN"] = "gateway",
        };
    }

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private ClaudeLaunchEnv Env(string? vaultKey = VaultKey) => new()
    {
        Tokens = tokens, Dirs = dirs, VaultKey = () => vaultKey, ClaudeExePath = () => @"C:\bin\claude.exe",
        UtcNow = () => Now,
    };

    private string ConfigDir => dirs.For(Email).Directory;

    [Test]
    public void A_token_login_gets_its_token_and_no_API_key_as_its_pane_does()
    {
        tokens.Save(Email, Token, Now.AddDays(-1));
        var env = Env();

        var launch = env.For(Email, @"C:\repo", null);

        Assert.That(Final(launch.Env), Is.EqualTo(Pane(env, usesApiKey: false)));
        Assert.That(launch.Env[LoginTokens.EnvVar], Is.EqualTo(Token));
        Assert.That(launch.Env["ANTHROPIC_API_KEY"], Is.Null, "a subscription login never bills a key");
        Assert.That(launch.Env["ANTHROPIC_AUTH_TOKEN"], Is.Null);
        Assert.That(launch.Billing, Is.EqualTo(ClaudeLaunchEnv.Token));
        Assert.That(launch.Env[AccountDirs.EnvVar], Is.EqualTo(ConfigDir));
        Assert.That(launch.ClaudeExe, Is.EqualTo(@"C:\bin\claude.exe"));
        Assert.That(launch.Cwd, Is.EqualTo(@"C:\repo"));
        Assert.That(launch.SettingSources, Is.EqualTo(new[] { "user", "project", "local" }));
    }

    [Test]
    public void A_folder_login_clears_every_inherited_credential_as_its_pane_does()
    {
        var env = Env();

        var launch = env.For(Email, null, "team");

        Assert.That(Final(launch.Env), Is.EqualTo(Pane(env, usesApiKey: false)));
        Assert.That(launch.Env[LoginTokens.EnvVar], Is.Null, "a stray token never picks the account");
        Assert.That(launch.Env["ANTHROPIC_API_KEY"], Is.Null);
        Assert.That(launch.Billing, Is.EqualTo(ClaudeLaunchEnv.Login));
    }

    [Test]
    public void An_expired_token_falls_back_to_the_folder_sign_in()
    {
        tokens.Save(Email, Token, Now.AddDays(-400));

        var launch = Env().For(Email, null, null);

        Assert.That(launch.Env[LoginTokens.EnvVar], Is.Null);
        Assert.That(launch.Billing, Is.EqualTo(ClaudeLaunchEnv.Login));
    }

    [Test]
    public void An_explicit_API_key_choice_gets_the_Vault_key_and_no_login_token_as_its_pane_does()
    {
        tokens.Save(Email, Token, Now.AddDays(-1));
        var env = Env();

        var launch = env.For(Email, null, "api");

        Assert.That(Final(launch.Env), Is.EqualTo(Pane(env, usesApiKey: true)));
        Assert.That(launch.Env["ANTHROPIC_API_KEY"], Is.EqualTo(VaultKey));
        Assert.That(launch.Env[LoginTokens.EnvVar], Is.Null);
        Assert.That(launch.Billing, Is.EqualTo(ClaudeLaunchEnv.Api));
    }

    [Test]
    public void With_no_key_in_the_Vault_an_inherited_key_is_never_billed_as_its_pane_does()
    {
        var env = Env(vaultKey: null);

        foreach (var launch in new[] { env.For(Email, null, "api"), env.For(MindAttic.SideBar.Billing.ApiKeyPerson.Email, null, null) })
        {
            Assert.That(launch.Env["ANTHROPIC_API_KEY"], Is.Null, "the key comes from the Vault only");
            Assert.That(launch.Billing, Is.EqualTo(ClaudeLaunchEnv.Login));
        }
        Assert.That(Final(env.For(Email, null, "api").Env), Is.EqualTo(Pane(env, usesApiKey: true)));
    }

    [Test]
    public void The_Vault_key_is_never_used_without_the_choice()
    {
        foreach (var choice in new string?[] { null, "", "team", "login", "token" })
            Assert.That(Env().For(Email, null, choice).Env.Values, Has.None.EqualTo(VaultKey), choice ?? "null");
    }

    [Test]
    public void The_global_login_sets_no_folder()
    {
        var launch = Env().For(null, null, null);

        Assert.That(launch.Env.ContainsKey(AccountDirs.EnvVar), Is.False);
        Assert.That(launch.Billing, Is.EqualTo(ClaudeLaunchEnv.Login));
    }

    [Test]
    public void Its_text_names_the_variables_but_never_a_secret()
    {
        tokens.Save(Email, Token, Now.AddDays(-1));

        var text = Env().For(Email, null, null).ToString() + Env().For(Email, null, "api");

        Assert.That(text, Does.Not.Contain(Token).And.Not.Contain(VaultKey).And.Contain(LoginTokens.EnvVar));
    }

    /// <summary><paramref name="set"/> applied over <see cref="inherited"/>: what the CLI ends with, for the watched variables.</summary>
    private Dictionary<string, string?> Final(IReadOnlyDictionary<string, string?> set)
    {
        var final = new Dictionary<string, string?>(inherited, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in set) final[name] = value;
        return Watched.ToDictionary(n => n, n => final.GetValueOrDefault(n), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>What a direct claude.exe pane on the login ends with: its CliHost environment
    /// (<see cref="ClaudeLaunchEnv.HostEnvironment"/>, as <see cref="TermLaunchSpec.From"/> builds it) over <see cref="inherited"/>,
    /// then its PowerShell setup (<see cref="ClaudeLaunchEnv.PaneSetup"/>, as <see cref="PaneRequest.DirectClaudeSetup"/> runs it).</summary>
    private Dictionary<string, string?> Pane(ClaudeLaunchEnv env, bool usesApiKey)
    {
        var state = Final(env.HostEnvironment(new Dictionary<string, string?>(), directClaude: true, usesApiKey));
        Run(env.PaneSetup(ConfigDir, usesApiKey), state);
        return state;
    }

    private static readonly Regex Statement = new(
        @"try \{ .*?FromBase64String\('(?<sealed>[^']*)'\).*?\} catch \{ (?<catch>[^}]*) \}" +
        @"|Remove-Item (?<removed>Env:\w+(?:,Env:\w+)*) -ErrorAction SilentlyContinue" +
        @"|\$env:(?<name>\w+) = \$\(if \(\$env:(?<test>\w+)\) \{ '(?<yes>\w+)' \} else \{ '(?<no>\w+)' \}\)" +
        @"|\$env:(?<name>\w+) = '(?<literal>(?:[^']|'')*)'",
        RegexOptions.CultureInvariant);

    /// <summary>Runs the few PowerShell statements a pane's setup is made of against <paramref name="state"/>, in order; the token
    /// is unsealed as the pane's PowerShell would, with this Windows user's DPAPI.</summary>
    private static void Run(string script, Dictionary<string, string?> state)
    {
        foreach (Match m in Statement.Matches(script))
        {
            if (m.Groups["sealed"].Success)
            {
                var token = LoginTokens.Reveal(new LoginToken(Email, Now, Now, m.Groups["sealed"].Value));
                if (token is null) Run(m.Groups["catch"].Value, state);
                else state[LoginTokens.EnvVar] = token;
            }
            else if (m.Groups["removed"].Success)
                foreach (var name in m.Groups["removed"].Value.Split(',')) state[name["Env:".Length..]] = null;
            else if (m.Groups["test"].Success)
                state[m.Groups["name"].Value] = state.GetValueOrDefault(m.Groups["test"].Value) is { Length: > 0 } ? m.Groups["yes"].Value : m.Groups["no"].Value;
            else
                state[m.Groups["name"].Value] = m.Groups["literal"].Value.Replace("''", "'");
        }
    }
}
