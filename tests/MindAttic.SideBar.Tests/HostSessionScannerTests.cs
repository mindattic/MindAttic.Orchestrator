using MindAttic.SideBar.Sessions;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

public sealed class HostSessionScannerTests
{
    [TestCase("mindattic-host-claude-12", "Claude")]
    [TestCase("mindattic-host-CODEX-7", "Codex")]
    [TestCase("MindAttic-Host-gemini-3", "Gemini")]
    [TestCase("mindattic-host-kimi-99", "Kimi")]
    public void A_known_provider_gets_the_launchers_spelling_back(string pipe, string provider) =>
        Assert.That(HostSessionScanner.ParsePipeName(pipe)?.Provider, Is.EqualTo(provider));

    [TestCase("mindattic-host-newthing-5", "newthing")]
    [TestCase("mindattic-host-my-agent-9", "my-agent")]
    public void An_unknown_provider_is_kept_as_written(string pipe, string provider)
    {
        var parsed = HostSessionScanner.ParsePipeName(pipe);
        Assert.That(parsed?.Provider, Is.EqualTo(provider));
        Assert.That(parsed?.Name, Is.EqualTo(pipe));
    }

    [TestCase("mindattic-host-claude-abc")]
    [TestCase("mindattic-host-claude-")]
    [TestCase("mindattic-host-claude-12x")]
    [TestCase("mindattic-host-claude-99999999999")]
    [TestCase("mindattic-host--5")]
    [TestCase("mindattic-host-")]
    [TestCase(@"\\.\pipe\other-claude-5")]
    public void A_name_without_a_numeric_pid_or_provider_is_not_a_host(string pipe) =>
        Assert.That(HostSessionScanner.ParsePipeName(pipe), Is.Null);

    [Test]
    public void A_full_pipe_path_parses_to_its_bare_name()
    {
        var parsed = HostSessionScanner.ParsePipeName(@"\\.\pipe\mindattic-host-claude-4321");
        Assert.That(parsed, Is.EqualTo(("Claude", 4321, "mindattic-host-claude-4321")));
    }

    private static readonly HostSessionScanner Scanner = new(new OrchestratorOptions { WorkspaceRoot = @"D:\W" });

    private static readonly Dictionary<string, string> Roster =
        new(StringComparer.OrdinalIgnoreCase) { ["Vault"] = @"E:\Elsewhere\Vault" };

    [TestCase(@"L.exe host --path ""D:\My Repo"" --name Vault", @"D:\My Repo")]
    [TestCase(@"L.exe host --name Vault --path D:\First", @"D:\First")]
    [TestCase(@"L.exe host --PATH D:\Loud", @"D:\Loud")]
    public void Path_wins_over_name(string commandLine, string expected) =>
        Assert.That(Scanner.WorkingDirectoryOf(commandLine, Roster), Is.EqualTo(expected));

    [TestCase(@"""C:\Program Files\L.exe"" host --name Vault --provider Claude")]
    [TestCase(@"L.exe host --name vault")]
    [TestCase(@"L.exe host --path """" --name Vault")]
    public void A_name_is_looked_up_in_the_roster(string commandLine) =>
        Assert.That(Scanner.WorkingDirectoryOf(commandLine, Roster), Is.EqualTo(@"E:\Elsewhere\Vault"));

    [Test]
    public void A_name_missing_from_the_roster_falls_back_to_a_workspace_folder()
    {
        Assert.That(Scanner.WorkingDirectoryOf(@"L.exe host --name Unknown", Roster), Is.EqualTo(@"D:\W\Unknown"));
        Assert.That(Scanner.WorkingDirectoryOf(@"L.exe host --name ""Two Words""", new Dictionary<string, string>()),
            Is.EqualTo(@"D:\W\Two Words"));
    }

    [TestCase(@"L.exe host --provider Claude")]
    [TestCase(@"L.exe host --path")]
    [TestCase(@"L.exe host --name")]
    [TestCase(@"L.exe host --name ""  """)]
    public void Without_a_usable_path_or_name_there_is_no_directory(string commandLine) =>
        Assert.That(Scanner.WorkingDirectoryOf(commandLine, Roster), Is.Null);

    [Test]
    public void Splitting_keeps_quoted_spaces_inside_one_argument()
    {
        Assert.That(HostSessionScanner.SplitCommandLine(@"""C:\Program Files\L.exe"" host --path ""D:\My Repo"" --title ""A [Claude]"""),
            Is.EqualTo(new[] { @"C:\Program Files\L.exe", "host", "--path", @"D:\My Repo", "--title", "A [Claude]" }));
    }

    [Test]
    public void Splitting_follows_windows_rules_for_escaped_quotes_and_extra_spaces()
    {
        Assert.That(HostSessionScanner.SplitCommandLine(@"L.exe   --prompt ""say \""hi\"" now""  x"),
            Is.EqualTo(new[] { "L.exe", "--prompt", @"say ""hi"" now", "x" }));
    }

    [Test]
    public void Command_lines_are_queried_once_per_pid_and_start_time()
    {
        var cache = new Dictionary<int, (DateTime Started, string CommandLine)>();
        var asked = new List<int>();
        string? Query(int pid) { asked.Add(pid); return pid == 3 ? null : $"L.exe host {pid}"; }
        var t0 = new DateTime(2026, 11, 25, 10, 0, 0);

        HostSessionScanner.ResolveCommandLines(new Dictionary<int, DateTime> { [1] = t0, [2] = t0, [3] = t0 }, cache, Query);
        var second = HostSessionScanner.ResolveCommandLines(new Dictionary<int, DateTime> { [1] = t0, [2] = t0.AddMinutes(1), [3] = t0 }, cache, Query);

        Assert.That(asked, Is.EqualTo(new[] { 1, 2, 3, 2, 3 }), "a reused pid and a failed query are asked again, a known one is not");
        Assert.That(second, Is.EqualTo(new Dictionary<int, string> { [1] = "L.exe host 1", [2] = "L.exe host 2" }));

        HostSessionScanner.ResolveCommandLines(new Dictionary<int, DateTime> { [2] = t0.AddMinutes(1) }, cache, Query);
        Assert.That(cache.Keys, Is.EqualTo(new[] { 2 }), "a pid no longer running leaves the cache");
    }

    // M.ORCH-T3324: a claude.exe pane CliHost starts itself is found by its registry record and its CliHost pipe.
    [Test]
    public void A_clihost_claude_pane_is_a_host_session_on_its_clihost_pipe()
    {
        var claude = new Term.TermSessionRecord { Id = "abc", HostPid = 42, Pipe = "mindattic-term-u-abc", Cwd = @"D:\r", CommandLine = @"""C:\bin\claude.exe"" --model x" };
        var launcher = new Term.TermSessionRecord { Id = "def", HostPid = 43, CommandLine = @"MindAttic.Launcher.exe host --path D:\r" };
        var menu = new Term.TermSessionRecord { Id = "ghi", HostPid = 44, IsMenu = true, CommandLine = "claude.exe" };

        var found = HostSessionScanner.DirectClaudeSessions([claude, launcher, menu], _ => null).ToList();

        Assert.That(found, Has.Count.EqualTo(1));
        Assert.That((found[0].Provider, found[0].ProcessId, found[0].PipeName), Is.EqualTo(("Claude", 42, "mindattic-term-u-abc")));
        Assert.That(SessionControl.IsTermPipe(found[0].PipeName), Is.True);
        Assert.That(SessionControl.IsTermPipe("mindattic-host-claude-1"), Is.False);
    }

    [Test]
    public void A_pane_the_daemon_started_in_an_encoded_powershell_is_a_host_session_by_its_pane_file()
    {
        const string wrapped = "powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -EncodedCommand AAAA";
        var claude = new Term.TermSessionRecord { Id = "abc", HostPid = 42, Pipe = "mindattic-term-u-abc", CommandLine = wrapped };
        var codex = new Term.TermSessionRecord { Id = "def", HostPid = 43, Pipe = "mindattic-term-u-def", CommandLine = wrapped };

        var found = HostSessionScanner.DirectClaudeSessions([claude, codex],
            id => new PaneRequest("Repo", @"D:\r") { DirectClaude = id == "abc" }).ToList();

        Assert.That(found.Select(h => h.ProcessId), Is.EqualTo(new[] { 42 }));
        Assert.That(TermRelaunch.Hosts(found[0]), Is.True, "its restart goes to TermRelaunch, never a control pipe");
    }

    [Test]
    public void A_host_is_its_own_process_for_ancestry() =>
        Assert.That(ProcessTree.IsSelfOrAncestor(5, 5, new Dictionary<int, int>()), Is.True);
}
