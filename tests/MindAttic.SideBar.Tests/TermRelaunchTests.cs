using System.Text;
using MindAttic.SideBar.Billing;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>
/// The restart gate for claude.exe panes CliHost hosts itself (M.ORCH-T3325), and the review fixes to it (M.ORCH-T3428): the
/// API key outranking the login token, a request merged in while a tick works, a billing switch inherited across reasons, the
/// pane's --model, the session after /clear, and a reused pid. Every process, Vault and host call goes through a fake.
/// </summary>
public sealed class TermRelaunchTests
{
    private const string Id = "term1";
    private const int HostPid = 100;
    private const int CliPid = 200;
    private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime CliStart = new(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc);

    private string dir = "";
    private string cwd = "";

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), "termrelaunch-" + Guid.NewGuid().ToString("N")[..8]);
        cwd = Path.Combine(dir, "Repo");
        Directory.CreateDirectory(cwd);
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private TermSessionRecord Record => new() { Id = Id, HostPid = HostPid, Pipe = "pipe-" + Id, Cwd = cwd, Repo = "Repo" };

    private HostSession Host => new("Claude", HostPid, "pipe-" + Id, cwd);

    private sealed class Calls
    {
        public List<TermLaunchSpec> Started { get; } = [];
        public List<int> Ended { get; } = [];
    }

    private TermRelaunch Make(Calls calls, Func<string?>? mode = null, Func<int, DateTime?>? startOf = null, Func<int, string?>? sessionOf = null,
        Func<DateTime, IReadOnlyDictionary<string, TermActivityEntry>>? activity = null, Func<int, int, bool>? cliOf = null, string? key = null) => new()
    {
        Directory = dir,
        Records = () => [Record],
        Activity = activity ?? (_ => new Dictionary<string, TermActivityEntry> { [Id] = new(TermActivity.Idle, 0) { CliPid = CliPid } }),
        CliOf = cliOf ?? ((pid, host) => pid == CliPid && host == HostPid),
        StartOf = startOf ?? (_ => CliStart),
        EndCli = (pid, _) => { calls.Ended.Add(pid); return true; },
        SessionOf = sessionOf ?? (_ => null),
        Mode = mode ?? (() => null),
        VaultKey = () => key,
        ClaudeExePath = () => "claude.exe",
        StartHost = spec => { calls.Started.Add(spec); return new TermSessionRecord { Id = spec.Id ?? "" }; },
        LoginOf = _ => null,
        Look = _ => new LoginLook("Repo", "GL", "#336699"),
    };

    private void WritePane(params string[] command) =>
        TermPaneFile.Write(Id, new PaneRequest("Repo [Claude]", cwd) { Command = command, Repo = "Repo", DirectClaude = true }, dir);

    private static string Message(string reason, string? billing = null, string? configDir = null, string session = "s1") =>
        new RelaunchRequest(Id, session, CliPid, reason, Now) { Billing = billing, ConfigDir = configDir }.ToJson();

    private static string Script(TermLaunchSpec spec)
    {
        var encoded = spec.CommandLine.Split(' ')[^1];
        return Encoding.Unicode.GetString(Convert.FromBase64String(encoded));
    }

    private string RequestFile => Path.Combine(dir, Id + TermRelaunch.Extension);

    // ── 4. --model ─────────────────────────────────────────────

    [Test]
    public void The_relaunched_CLI_keeps_the_panes_model()
    {
        WritePane("claude.exe", "--model", "opus", "--resume", "s0");
        var calls = new Calls();
        var relaunch = Make(calls);

        Assert.That(relaunch.RequestAsync(Host, Message("restart")).Result, Is.True);
        relaunch.Tick(Now);

        Assert.That(calls.Started, Has.Count.EqualTo(1));
        var pane = TermPaneFile.Read(calls.Started[0].Id!, dir);
        Assert.That(pane?.Command, Is.EqualTo(new[] { "claude.exe", "--resume", "s1", "--model", "opus" }));
    }

    [Test]
    public void ModelOf_reads_the_command_or_the_command_line()
    {
        Assert.That(TermRelaunch.ModelOf(new PaneRequest("t", cwd) { Command = ["claude.exe", "--model", "sonnet"] }), Is.EqualTo("sonnet"));
        Assert.That(TermRelaunch.ModelOf(new PaneRequest("t", cwd) { CommandLine = "claude.exe --model haiku --resume x" }), Is.EqualTo("haiku"));
        Assert.That(TermRelaunch.ModelOf(new PaneRequest("t", cwd) { Command = ["claude.exe", "--resume", "x"] }), Is.Null);
    }

    // ── 5. /clear ──────────────────────────────────────────────

    [Test]
    public void The_session_the_CLI_is_in_now_is_resumed_after_a_clear()
    {
        WritePane("claude.exe");
        var calls = new Calls();
        var relaunch = Make(calls, sessionOf: pid => pid == CliPid ? "s2" : null);

        relaunch.RequestAsync(Host, Message("restart", session: "s1")).Wait();
        relaunch.Tick(Now);

        var pane = TermPaneFile.Read(calls.Started.Single().Id!, dir);
        Assert.That(pane?.Command, Does.Contain("s2").And.Not.Contain("s1"));
    }

    // ── 1. API key ─────────────────────────────────────────────

    [Test]
    public void An_API_key_pane_sets_no_login_token_and_keeps_the_key()
    {
        var setup = new PaneRequest("t", cwd) { DirectClaude = true, BillsApiKey = true, ConfigDir = Path.Combine(dir, "someone@example.com") }.DirectClaudeSetup();

        Assert.That(setup, Does.Contain("Remove-Item Env:" + LoginTokens.EnvVar));
        Assert.That(setup, Does.Not.Match(@"Remove-Item[^;]*ANTHROPIC_API_KEY").And.Not.Contain("$env:ANTHROPIC_API_KEY ="));
        Assert.That(setup, Does.Not.Contain("$env:" + LoginTokens.EnvVar));
        Assert.That(setup, Does.Contain($"$env:{PaneRequest.BillingVariable} = $(if ($env:ANTHROPIC_API_KEY) {{ 'api' }} else {{ 'login' }})"),
            "says it bills the key when the key reached it (M.ORCH-T3553)");
    }

    [Test]
    public void A_login_pane_records_whether_it_started_on_the_token_or_the_folder_sign_in()
    {
        var setup = new PaneRequest("t", cwd) { DirectClaude = true, ConfigDir = Path.Combine(dir, "someone@example.com") }.DirectClaudeSetup();

        Assert.That(setup, Does.EndWith($"$env:{PaneRequest.BillingVariable} = $(if ($env:{LoginTokens.EnvVar}) {{ 'token' }} else {{ 'login' }}); "));
        Assert.That(new PaneRequest("t", cwd) { Command = ["claude"] }.DirectClaudeSetup(), Is.Empty, "only a pane that starts claude.exe itself");
    }

    [Test]
    public void A_relaunch_onto_the_API_key_puts_the_key_on_the_environment_and_never_removes_it()
    {
        WritePane("claude.exe");
        var calls = new Calls();
        var relaunch = Make(calls, mode: () => BillingModes.Api, key: "test-key");

        relaunch.RequestAsync(Host, Message("billing", billing: BillingModes.Api)).Wait();
        relaunch.Tick(Now);

        var spec = calls.Started.Single();
        Assert.That(spec.Environment["ANTHROPIC_API_KEY"], Is.EqualTo("test-key"));
        Assert.That(spec.CommandLine, Does.Not.Contain("test-key"));
        Assert.That(Script(spec), Does.Not.Match(@"Remove-Item[^;]*ANTHROPIC_API_KEY").And.Not.Contain("$env:ANTHROPIC_API_KEY =").And.Not.Contain("test-key"),
            "the script only reads the key, for the billing record (M.ORCH-T3553)");
    }

    [TestCase("someone@example.com", null)]
    [TestCase(ApiKeyPerson.Email, "test-key")]
    public void A_restart_on_a_per_CLI_login_bills_that_login_whatever_the_mode(string email, string? expected)
    {
        TermPaneFile.Write(Id, new PaneRequest("Repo [Claude]", cwd) { Command = ["claude.exe"], Repo = "Repo", DirectClaude = true, ConfigDir = Path.Combine(dir, email), Email = email }, dir);
        var calls = new Calls();
        var relaunch = Make(calls, mode: () => expected is null ? BillingModes.Api : BillingModes.Team, key: "test-key");

        relaunch.RequestAsync(Host, Message("restart")).Wait();
        relaunch.Tick(Now);

        Assert.That(calls.Started.Single().Environment["ANTHROPIC_API_KEY"], Is.EqualTo(expected));
    }

    // ── 3. A billing switch inherited across reasons ─────────────

    [Test]
    public void A_billing_switch_switched_back_is_not_applied_to_a_later_move()
    {
        WritePane("claude.exe");
        var calls = new Calls();
        var relaunch = Make(calls, mode: () => BillingModes.Team, key: "test-key");

        relaunch.RequestAsync(Host, Message("billing", billing: BillingModes.Api)).Wait();
        relaunch.RequestAsync(Host, Message("account", configDir: "")).Wait();
        var lines = relaunch.Tick(Now);

        var spec = calls.Started.Single();
        Assert.That(spec.Environment["ANTHROPIC_API_KEY"], Is.Null, "team: no key");
        Assert.That(lines.Single(), Does.Not.Contain("API key"));
    }

    [Test]
    public void A_failovers_billing_is_kept_whatever_the_mode()
    {
        WritePane("claude.exe");
        var calls = new Calls();
        var relaunch = Make(calls, mode: () => BillingModes.Team, key: "test-key");

        relaunch.RequestAsync(Host, Message("failover", billing: BillingModes.Api)).Wait();
        relaunch.Tick(Now);

        Assert.That(calls.Started.Single().Environment["ANTHROPIC_API_KEY"], Is.EqualTo("test-key"));
    }

    // ── 2. A request merged in while a tick works ───────────────

    [Test]
    public void A_request_merged_in_while_a_tick_drops_the_older_one_is_kept()
    {
        WritePane("claude.exe");
        var calls = new Calls();
        TermRelaunch? relaunch = null;
        var merged = false;
        relaunch = Make(calls, key: "test-key", mode: () =>
        {
            // The mode is read after the request was: a move arrives in between, and the mode was switched back.
            if (!merged) { merged = true; relaunch!.RequestAsync(Host, Message("account", configDir: "")).Wait(); }
            return BillingModes.Team;
        });

        relaunch.RequestAsync(Host, Message("billing", billing: BillingModes.Api)).Wait();
        relaunch.Tick(Now);

        Assert.That(calls.Started, Is.Empty);
        Assert.That(File.Exists(RequestFile), Is.True, "the merged request is kept for the next tick");
        Assert.That(File.ReadAllText(RequestFile), Does.Contain("\"account\""));
    }

    [Test]
    public void A_request_merged_in_before_the_kill_is_carried_out_next_tick_instead()
    {
        WritePane("claude.exe");
        var calls = new Calls();
        TermRelaunch? relaunch = null;
        var merged = false;
        relaunch = Make(calls, activity: _ =>
        {
            if (!merged) { merged = true; relaunch!.RequestAsync(Host, Message("account", configDir: "")).Wait(); }
            return new Dictionary<string, TermActivityEntry> { [Id] = new(TermActivity.Idle, 0) { CliPid = CliPid } };
        });

        relaunch.RequestAsync(Host, Message("restart")).Wait();
        relaunch.Tick(Now);
        Assert.That(calls.Ended, Is.Empty, "nothing is ended for a request that changed under the tick");
        Assert.That(File.Exists(RequestFile), Is.True);

        var lines = relaunch.Tick(Now);
        Assert.That(calls.Started, Has.Count.EqualTo(1));
        Assert.That(File.Exists(RequestFile), Is.False);
        Assert.That(lines.Single(), Does.Contain("on global login"));
    }

    [Test]
    public void A_request_for_a_CLI_that_is_no_longer_the_panes_is_refused()
    {
        var calls = new Calls();
        var relaunch = Make(calls, cliOf: (_, _) => false);

        Assert.That(relaunch.RequestAsync(Host, Message("restart")).Result, Is.False);
        Assert.That(File.Exists(RequestFile), Is.False);
    }

    // ── 6. A reused pid ───────────────────────────────────────

    [Test]
    public void A_pid_reused_before_the_kill_is_never_killed()
    {
        WritePane("claude.exe");
        var calls = new Calls();
        var reads = 0;
        var relaunch = Make(calls, startOf: _ => ++reads == 1 ? CliStart : CliStart.AddHours(1));

        relaunch.RequestAsync(Host, Message("restart")).Wait();
        relaunch.Tick(Now);

        Assert.That(calls.Ended, Is.Empty);
        Assert.That(calls.Started, Is.Empty);
        Assert.That(File.Exists(RequestFile), Is.False, "its CLI is gone: the request is dropped");
    }

    [Test]
    public void A_CLI_gone_before_the_kill_is_never_killed()
    {
        WritePane("claude.exe");
        var calls = new Calls();
        var checks = 0;
        var relaunch = Make(calls, cliOf: (_, _) => ++checks <= 2);

        relaunch.RequestAsync(Host, Message("restart")).Wait();
        relaunch.Tick(Now);

        Assert.That(calls.Ended, Is.Empty);
        Assert.That(calls.Started, Is.Empty);
    }

    // ── Minor: an unreadable request ───────────────────────────

    [Test]
    public void A_request_file_that_does_not_parse_is_dropped()
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(RequestFile, "not json");
        var relaunch = Make(new Calls());

        relaunch.Tick(Now);

        Assert.That(File.Exists(RequestFile), Is.False);
    }
}
