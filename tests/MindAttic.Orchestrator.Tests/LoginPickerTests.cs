using System.Text.Json;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;
using Spectre.Console;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The Auto login (M.ORCH-T605): one CLI per account, most headroom first, no login at all (never the global one, a member's seat) when every account has
/// a CLI or none is signed in (the API key when API billing is on, else it waits, M.ORCH-T747/T749), and <c>orchestrator accounts pick</c>'s one-line contract. Scratch folders only, never ~/.claude*.</summary>
[NonParallelizable] // the CLI tests swap Ctx.StoreDirectory, the console and the commands' overrides, which are process-wide
public sealed class LoginPickerTests
{
    private static readonly DateTime Now = new(2026, 10, 22, 12, 0, 0, DateTimeKind.Utc);
    private readonly TempDirs temps = new();
    private string dir = "";
    private AccountDirs dirs = null!;
    private List<string?> live = [];

    [SetUp]
    public void SetUp()
    {
        dir = temps.New();
        dirs = new AccountDirs(Path.Combine(dir, ".claude-accounts"), Path.Combine(dir, ".claude"), Path.Combine(dir, ".claude.json"));
        live = [];
    }

    [TearDown]
    public void TearDown()
    {
        AccountsCommand.LoginsOverride = null;
        StartCommand.LiveOverride = null;
        StartCommand.DirsOverride = null;
        StartCommand.BillingOverride = null;
        temps.DeleteAll();
    }

    private bool apiBilling;
    private string consoleText = "";

    private LoginPicker Picker => new(dirs, () => live) { ApiBilling = () => apiBilling };

    private AccountDir Account(string email, double? fiveHour = null, double? week = null, bool signedIn = true)
    {
        var a = dirs.For(email);
        Directory.CreateDirectory(a.Directory);
        if (signedIn)
            File.WriteAllText(a.ConfigPath, JsonSerializer.Serialize(new { oauthAccount = new { accountUuid = "id-" + email, emailAddress = email } }));
        if (fiveHour is not null || week is not null)
        {
            var limits = new Dictionary<string, object>();
            var reset = new DateTimeOffset(Now.AddHours(2)).ToUnixTimeSeconds();
            if (fiveHour is { } f) limits["five_hour"] = new { used_percentage = f, resets_at = reset };
            if (week is { } w) limits["seven_day"] = new { used_percentage = w, resets_at = new DateTimeOffset(Now.AddDays(3)).ToUnixTimeSeconds() };
            File.WriteAllText(a.UsagePath, JsonSerializer.Serialize(new { rate_limits = limits, at = Now.AddMinutes(-5).ToString("yyyy-MM-ddTHH:mm:ssZ") }));
        }
        return a;
    }

    [Test]
    public void No_signed_in_account_gets_no_login_of_its_own()
    {
        Account("a@example.com", signedIn: false);
        var pick = Picker.Pick(Now);
        Assert.That(pick.Account, Is.Null);
        Assert.That(pick.ConfigDir, Is.Empty);
    }

    [Test]
    public void The_free_account_with_the_most_headroom_is_picked()
    {
        Account("a@example.com", fiveHour: 60, week: 10);
        Account("b@example.com", fiveHour: 10, week: 30);
        Account("c@example.com", fiveHour: 20, week: 50);
        // Headroom is the tighter limit's room: a 40, b 70, c 50.
        Assert.That(Picker.Pick(Now).Account?.Email, Is.EqualTo("b@example.com"));
    }

    /// <summary>M.ORCH-T2115: a locked login (<see cref="MindAttic.Orchestrator.Budget.LoginLocks"/>, M.ORCH-T2108) is left out of <see cref="AccountDirs.SignedIn"/>
    /// so neither <see cref="LoginPicker.Pick"/> nor <see cref="LoginPicker.ForNewTab"/> ever
    /// picks it, even with the most headroom.</summary>
    [Test]
    public void A_locked_login_is_never_picked_even_with_the_most_headroom()
    {
        Account("a@example.com", fiveHour: 60, week: 10);
        Account("b@example.com", fiveHour: 10, week: 30);
        var locked = new AccountDirs(Path.Combine(dir, ".claude-accounts"), Path.Combine(dir, ".claude"), Path.Combine(dir, ".claude.json"))
            { Locked = () => new HashSet<string> { "b@example.com" } };
        var picker = new LoginPicker(locked, () => live) { ApiBilling = () => apiBilling };
        Assert.That(picker.Pick(Now).Account?.Email, Is.EqualTo("a@example.com"), "b has far more headroom but is locked out");
        Assert.That(picker.ForNewTab("Claude", autoLogin: true, Now, out _)?.Email, Is.EqualTo("a@example.com"));
    }

    [Test]
    public void An_orgs_tab_is_picked_only_among_its_own_members_logins_else_it_waits()
    {
        // M.ORCH-T753: another org's login, however roomy, is never a fallback for this org's work (M.ORCH-T747/T749).
        Account("a@example.com", fiveHour: 0, week: 0);
        Account("s@example.com", fiveHour: 50, week: 10);
        Assert.That(Picker.Pick(Now, eligible: e => e == "s@example.com").Account?.Email, Is.EqualTo("s@example.com"));
        var none = Picker.Pick(Now, eligible: e => e == "x@example.com");
        Assert.That(none.Account, Is.Null);
        Assert.That(none.Reason, Does.Contain("no per-CLI login of its org").And.Contain("it waits"));
        Assert.That(Picker.Pick(Now).Account?.Email, Is.EqualTo("a@example.com"), "no org filter: every login, as before");
    }

    [Test]
    public void An_account_never_read_counts_as_untouched()
    {
        Account("a@example.com", fiveHour: 5, week: 5);
        Account("b@example.com");
        Assert.That(Picker.Pick(Now).Account?.Email, Is.EqualTo("b@example.com"));
    }

    [Test]
    public void An_account_with_a_live_CLI_is_skipped()
    {
        var a = Account("a@example.com");
        Account("b@example.com", fiveHour: 50);
        live.Add(a.Directory + Path.DirectorySeparatorChar);
        Assert.That(Picker.Pick(Now).Account?.Email, Is.EqualTo("b@example.com"));
    }

    [Test]
    public void Every_account_busy_gets_no_login_never_the_global_one()
    {
        var a = Account("a@example.com");
        var b = Account("b@example.com");
        live.AddRange([a.Directory, b.Directory, null, Path.Combine(dir, ".claude")]);
        var pick = Picker.Pick(Now);
        Assert.That(pick.Account, Is.Null);
        Assert.That(pick.Reason, Does.Contain("already has a CLI"));
        Assert.That(pick.Reason, Does.Not.Contain("global login"));
        Assert.That(pick.Reason, Does.Contain("it waits"), "API billing is off: nothing is picked and the work waits");
    }

    [Test]
    public void With_API_billing_on_the_fallback_is_the_API_key_not_the_global_login()
    {
        var a = Account("a@example.com");
        live.Add(a.Directory);
        apiBilling = true;
        var pick = Picker.Pick(Now);
        Assert.That(pick.Account, Is.Null);
        Assert.That(pick.Reason, Does.Contain("the API key"));
        Assert.That(pick.Reason, Does.Not.Contain("global login"));
        Account("b@example.com", signedIn: false);
        Assert.That(new LoginPicker(new AccountDirs(Path.Combine(dir, "none"), Path.Combine(dir, ".claude"), Path.Combine(dir, ".claude.json")), () => []) { ApiBilling = () => true }.Pick(Now).Reason,
            Does.Contain("the API key"), "no per-CLI login signed in at all");
    }

    [Test]
    public void An_exhausted_account_is_not_picked()
    {
        Account("a@example.com", fiveHour: 100, week: 20);
        Assert.That(Picker.Pick(Now).Account, Is.Null);
    }

    [Test]
    public void An_account_at_its_weekly_stop_line_is_not_picked()
    {
        // M.ORCH-T609: its CLIs stop at 100 minus the weekly reserve (95% by default), so it has nothing left to give a new CLI.
        Account("a@example.com", fiveHour: 5, week: 95);
        Account("b@example.com", fiveHour: 70, week: 10);
        Assert.That(Picker.Pick(Now).Account?.Email, Is.EqualTo("b@example.com"), "a at 95% of its week is at the default line");
        Assert.That(LoginPicker.Headroom(Budget.ReportedUsage.Load(Now, dirs.For("a@example.com").UsagePath), Now), Is.Zero);
        live.Add(dirs.For("b@example.com").Directory);
        Assert.That(Picker.Pick(Now).Account, Is.Null, "with b busy, nothing is free below its line: no login");
        Assert.That(Picker.Pick(Now, weeklyStopPercent: 98).Account?.Email, Is.EqualTo("a@example.com"), "a 2% reserve leaves a 3% of its week");
    }

    [Test]
    public void A_claimed_pick_holds_its_account_until_the_hold_runs_out()
    {
        Account("a@example.com");
        Account("b@example.com", fiveHour: 30);
        Assert.That(Picker.Pick(Now, claim: true).Account?.Email, Is.EqualTo("a@example.com"));
        Assert.That(Picker.Pick(Now.AddSeconds(5), claim: true).Account?.Email, Is.EqualTo("b@example.com"), "tabs started back to back spread");
        Assert.That(Picker.Pick(Now.AddSeconds(10)).Account, Is.Null, "both held");
        Assert.That(Picker.Pick(Now + LoginPicker.ClaimFor(null) + TimeSpan.FromSeconds(1)).Account?.Email, Is.EqualTo("a@example.com"));
    }

    [Test]
    public void The_claim_hold_follows_LoginClaimMinutes_kept_within_its_bounds()
    {
        Account("a@example.com");
        var ten = new Settings.OrchestratorSettings { LoginClaimMinutes = 10 };
        var picker = new LoginPicker(dirs, () => live) { ApiBilling = () => apiBilling, Settings = ten };
        Assert.That(picker.Pick(Now, claim: true).Account?.Email, Is.EqualTo("a@example.com"));
        Assert.That(picker.Pick(Now.AddMinutes(5)).Account, Is.Null, "still held past the default 3 minutes");
        Assert.That(picker.Pick(Now.AddMinutes(10).AddSeconds(1)).Account?.Email, Is.EqualTo("a@example.com"));
        Assert.That(LoginPicker.ClaimFor(new Settings.OrchestratorSettings { LoginClaimMinutes = 999 }), Is.EqualTo(TimeSpan.FromMinutes(Settings.OrchestratorSettings.MaxLoginClaimMinutes)));
        Assert.That(LoginPicker.ClaimFor(new Settings.OrchestratorSettings { LoginClaimMinutes = -4 }), Is.EqualTo(TimeSpan.Zero));
    }

    [Test]
    public void An_unclaimed_pick_holds_nothing()
    {
        Account("a@example.com");
        Assert.That(Picker.Pick(Now).Account?.Email, Is.EqualTo("a@example.com"));
        Assert.That(Picker.Pick(Now).Account?.Email, Is.EqualTo("a@example.com"));
    }

    [Test]
    public void A_new_tab_uses_Auto_only_for_Claude_and_only_while_it_is_on()
    {
        Account("a@example.com");
        Assert.That(Picker.ForNewTab("Codex", autoLogin: true, Now, out _), Is.Null);
        Assert.That(Picker.ForNewTab("Claude", autoLogin: false, Now, out _), Is.Null);
        var picked = Picker.ForNewTab("Claude", autoLogin: true, Now, out var note);
        Assert.That(picked?.Email, Is.EqualTo("a@example.com"), note);
        Assert.That(File.Exists(picked!.SettingsPath), Is.True, "the login is prepared as a Claude home");
    }

    [Test]
    public void Accounts_pick_prints_the_chosen_config_dir_then_an_empty_line_once_every_account_is_taken()
    {
        var a = Account("a@example.com");
        AccountsCommand.LoginsOverride = () => dirs;
        StartCommand.LiveOverride = () => live;
        var (code, text) = RunCli("accounts", "pick");
        Assert.That(code, Is.Zero);
        Assert.That(text, Is.EqualTo(a.Directory + Environment.NewLine), "exactly one line: the folder");

        (code, text) = RunCli("accounts", "pick");
        Assert.That(code, Is.Zero);
        Assert.That(text, Is.EqualTo(Environment.NewLine), "held for the CLI just started: no login of its own");

        (code, text) = RunCli("accounts", "pick", "--json");
        using var doc = JsonDocument.Parse(text);
        Assert.That(doc.RootElement.GetProperty("configDir").GetString(), Is.Empty);
    }

    [Test]
    public void Accounts_pick_is_no_per_CLI_login_while_Auto_is_off()
    {
        Account("a@example.com");
        AccountsCommand.LoginsOverride = () => dirs;
        StartCommand.LiveOverride = () => live;
        var (code, text) = RunCli(store => store.SaveSettings(store.LoadSettings() with { AutoLogin = false }), "accounts", "pick");
        Assert.That((code, text), Is.EqualTo((0, Environment.NewLine)));
    }

    [Test]
    public void Start_without_a_free_login_waits_when_API_billing_is_off()
    {
        // M.ORCH-T747/T749 (the billing-on path would start a real launcher tab, so the Dispatcher test covers it): no login of its own has room, so the CLI never starts on the global login (a member's seat).
        var root = Path.Combine(temps.New(), "ws");
        Directory.CreateDirectory(Path.Combine(root, "Repo", ".git"));
        StartCommand.DirsOverride = () => dirs;
        StartCommand.LiveOverride = () => live;
        void Setup(JsonStore store) => store.SaveSettings(store.LoadSettings() with { WorkspaceRoot = root });

        StartCommand.BillingOverride = () => false;
        Assert.That(RunCli(Setup, "start", "Repo").Code, Is.EqualTo(1));
        Assert.That(consoleText, Does.Contain("API billing is off"), "it waits: nothing was started");
    }

    [Test]
    public void Accounts_alias_names_a_login_and_says_its_name()
    {
        var a = Account("a@example.com");
        AccountsCommand.LoginsOverride = () => dirs;
        Assert.That(RunCli("accounts", "alias", "a@example.com"), Is.EqualTo((0, "a" + Environment.NewLine)), "the email's default until it's named");
        Assert.That(RunCli("accounts", "alias", "A@example.com", "Amy Reed").Code, Is.Zero);
        Assert.That(LoginLook.For(a.Directory, a.Email).Alias, Is.EqualTo("Amy Reed"));
        Assert.That(RunCli("accounts", "alias", "a@example.com").Text.Trim(), Is.EqualTo("Amy Reed"));
        Assert.That(RunCli("accounts", "alias", "a@example.com", "--reset").Code, Is.Zero);
        Assert.That(LoginLook.For(a.Directory, a.Email).Alias, Is.EqualTo("a"));
        Assert.That(RunCli("accounts", "alias", "nobody@example.com", "X").Code, Is.EqualTo(1), "no login of its own here, nor the global one");
        Assert.That(RunCli("accounts", "alias", "not-an-email", "X").Code, Is.EqualTo(1));
    }

    [Test]
    public void Accounts_alias_keeps_the_members_name_in_step_as_the_dashboards_Rename_does()
    {
        // M.ORCH-T698: the CLI goes through the same LoginLook.Rename as the Accounts view.
        var a = Account("a@example.com");
        AccountsCommand.LoginsOverride = () => dirs;
        MindAttic.Orchestrator.Settings.OrchestratorDb? db = null;
        Action<JsonStore> setup = store =>
        {
            db = store.Db;
            MindAttic.Orchestrator.Budget.MemberRoster.Add(db, a.Email, "Old", "member", "standard", null, DateTime.UtcNow);
        };
        Assert.That(RunCli(setup, "accounts", "alias", "a@example.com", "Amy Reed").Code, Is.Zero);
        Assert.That(LoginLook.For(a.Directory, a.Email).Alias, Is.EqualTo("Amy Reed"));
        Assert.That(MindAttic.Orchestrator.Budget.MemberRoster.Find(db!, a.Email)!.Name, Is.EqualTo("Amy Reed"));
        Assert.That(RunCli(_ => { }, "accounts", "alias", "a@example.com", "--reset").Code, Is.Zero, "a new store: no member there, still fine");
    }

    [Test]
    public void The_accounts_branch_still_takes_its_own_options_and_help()
    {
        Assert.That(RunCli("accounts", "alias", "--help").Code, Is.Zero);
        Assert.That(RunCli("accounts", "--help").Code, Is.Zero);
        Assert.That(RunCli("accounts", "pick", "--help").Code, Is.Zero);
    }

    private (int Code, string Text) RunCli(params string[] args) => RunCli(null, args);

    private (int Code, string Text) RunCli(Action<JsonStore>? setup, params string[] args)
    {
        var store = temps.New();
        var previousStore = Ctx.StoreDirectory;
        var previousConsole = AnsiConsole.Console;
        var previousOut = Console.Out;
        var output = new StringWriter();
        try
        {
            Ctx.StoreDirectory = store;
            setup?.Invoke(new JsonStore(store));
            var markup = new StringWriter();
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Out = new AnsiConsoleOutput(markup),
                Ansi = AnsiSupport.No,
                ColorSystem = ColorSystemSupport.NoColors,
                Interactive = InteractionSupport.No,
            });
            Console.SetOut(output);
            var code = CliApp.Create().Run(args);
            consoleText = markup.ToString();
            return (code, output.ToString());
        }
        finally
        {
            Console.SetOut(previousOut);
            AnsiConsole.Console = previousConsole;
            Ctx.StoreDirectory = previousStore;
        }
    }
}
