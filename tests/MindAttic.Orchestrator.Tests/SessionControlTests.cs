using System.IO.Pipes;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

public sealed class SessionControlTests
{
    [Test, NonParallelizable] // SessionControl.KnownRepoNames is process-wide
    public void ShortName_strips_a_prefix_two_or_more_known_repos_share_and_keeps_a_unique_one_whole()
    {
        var saved = SessionControl.KnownRepoNames;
        try
        {
            SessionControl.KnownRepoNames = ["GTFO.EZ", "GTFO.Dust", "REA.Bloodlines"];
            Assert.That(SessionControl.ShortName("GTFO.EZ"), Is.EqualTo("EZ"), "GTFO. is shared by two known repos");
            Assert.That(SessionControl.ShortName("REA.Bloodlines"), Is.EqualTo("REA.Bloodlines"), "REA. is unique to one repo");
        }
        finally { SessionControl.KnownRepoNames = saved; }
    }

    [TestCase(true, "hello\n")]
    [TestCase(false, "hello")]
    public async Task SendAsync_delivers_the_text_with_one_newline_only_when_submitting(bool submit, string expected)
    {
        var pipe = "orch-sc-" + Guid.NewGuid().ToString("N");
        var server = Task.Run(async () =>
        {
            using var s = new NamedPipeServerStream(pipe, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            await s.WaitForConnectionAsync();
            using var r = new StreamReader(s);
            return await r.ReadToEndAsync();
        });
        Assert.That(await SessionControl.SendAsync(pipe, "hello\n\n", submit), Is.True);
        Assert.That(await server.WaitAsync(TimeSpan.FromSeconds(10)), Is.EqualTo(submit ? expected : "hello\n\n"),
            submit ? "trailing newlines collapse to one" : "sent as given");
    }

    [Test]
    public async Task Talking_to_a_tab_nobody_listens_on_is_false_not_an_exception()
    {
        Assert.That(await SessionControl.SendAsync("orch-nobody-" + Guid.NewGuid().ToString("N"), "x", submit: true), Is.False);
        Assert.That(await SessionControl.SubmitAsync("orch-nobody-" + Guid.NewGuid().ToString("N"), "x"), Is.False);
    }

    private static SessionControl Control() => new(new OrchestratorOptions { LauncherExe = @"C:\L\MindAttic.Launcher.exe" })
    {
        ProviderModel = _ => null,
        PrepareProvider = _ => { },
        Look = _ => new LoginLook("w", "RD", "#112233"),
        RepoNames = () => [],
        ClaudeExePath = () => @"C:in\claude.exe",
    };

    [TestCase("Codex", "codex", "--dangerously-bypass-approvals-and-sandbox")]
    [TestCase("Gemini", "agy", "--dangerously-skip-permissions")]
    [TestCase("Kimi", "kimi", "--yolo")]
    public void Other_providers_start_their_own_exe_with_no_launcher_and_no_key_on_the_command_line(string provider, string exe, string flag)
    {
        // M.ORCH-T3322: the checkout exists, so the provider's own CLI starts directly.
        var dir = Path.Combine(Path.GetTempPath(), $"repo-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var request = Control().RepoPaneRequest("Repo T1", dir, provider, "do the thing", null, "who@example.com", model: "m-1");
            Assert.That(request.Command, Is.EqualTo(new[] { exe, flag, "--model", "m-1", "do the thing" }));
            Assert.That(request.DirectProvider && !request.DirectClaude);

            var reopened = SessionRestoreStore.ReopenRequest(new RestoreTab { Request = request });
            Assert.That(reopened.Command, Is.EqualTo(new[] { exe, flag, "--model", "m-1" }), "a reopen never sends the seed prompt again");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public void A_repo_not_on_this_machine_starts_its_pane_in_the_workspace_and_still_passes_its_folder_to_host_path()
    {
        // M.ORCH-T2617: CreateProcess refuses a missing working directory, so the Launcher's clone-on-open never ran.
        var workspace = Path.Combine(Path.GetTempPath(), $"ws-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        try
        {
            var missing = Path.Combine(workspace, "NotHereYet");
            var control = new SessionControl(new OrchestratorOptions { LauncherExe = @"C:\L\MindAttic.Launcher.exe", WorkspaceRoot = workspace })
            {
                Look = _ => new LoginLook("w", "RD", "#112233"),
                RepoNames = () => [],
            };
            var request = control.RepoPaneRequest("NotHereYet", missing, "Claude", null, null, "who@example.com");
            Assert.That(request.Directory, Is.EqualTo(workspace));
            var codex = control.RepoPaneRequest("NotHereYet", missing, "Codex", null, null, "who@example.com").Command!.ToList();
            Assert.That(codex[codex.IndexOf("--path") + 1], Is.EqualTo(missing), "the Launcher clones it into the repo's own folder");

            Directory.CreateDirectory(missing);
            Assert.That(control.RepoPaneRequest("NotHereYet", missing, "Claude", null, null, null).Directory, Is.EqualTo(missing), "once cloned it starts there");
        }
        finally { Directory.Delete(workspace, recursive: true); }
    }

    [Test]
    public void With_no_workspace_a_missing_repo_folder_falls_back_to_its_nearest_existing_parent()
    {
        var parent = Path.Combine(Path.GetTempPath(), $"p-{Guid.NewGuid():N}");
        Directory.CreateDirectory(parent);
        try
        {
            var missing = Path.Combine(parent, "a", "b");
            Assert.That(SessionControl.PaneDirectory(missing, Path.Combine(parent, "no-workspace")), Is.EqualTo(parent));
            Assert.That(SessionControl.PaneDirectory(parent, null), Is.EqualTo(parent));
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Test]
    public void The_launchers_clone_failure_reads_as_that_on_an_ended_pane()
    {
        Assert.That(SessionControl.EndedText(SessionControl.CloneFailedExitCode), Does.Contain("couldn't clone"));
        Assert.That(SessionControl.EndedText(0), Is.EqualTo("ended"));
        Assert.That(SessionControl.EndedText(null), Is.EqualTo("ended"));
    }

    [Test]
    public void RepoPaneRequest_carries_the_callers_agent_id_instead_of_minting_one()
    {
        var request = Control().RepoPaneRequest("Repo T1", @"D:\Repo", "Claude", null, null, "who@example.com", "agt-given");
        Assert.That(request.AgentId, Is.EqualTo("agt-given"));
    }

    [Test]
    public void RepoPaneRequest_still_mints_a_new_agent_id_when_none_is_given()
    {
        var request = Control().RepoPaneRequest("Repo T1", @"D:\Repo", "Claude", null, null, "who@example.com");
        Assert.That(request.AgentId, Is.Not.Null.And.Not.Empty);
    }

    [Test]
    public void RepoPaneRequest_resume_session_adds_resume_and_drops_the_prompt()
    {
        var request = Control().RepoPaneRequest("Repo T1", @"D:\Repo", "Claude", "a prompt a resume never sends", null, "who@example.com",
            resumeSession: "sess-123");
        Assert.That(request.Command, Is.EqualTo(new[] { @"C:in\claude.exe", "--resume", "sess-123" }));
        Assert.That(request.DirectClaude);
    }

    [Test]
    public void RepoPaneRequest_with_no_resume_session_keeps_the_prompt()
    {
        var request = Control().RepoPaneRequest("Repo T1", @"D:\Repo", "Claude", "do the thing", null, "who@example.com");
        Assert.That(request.Command, Is.EqualTo(new[] { @"C:in\claude.exe", "do the thing" }));
    }

    [Test]
    public void RepoPaneRequest_titles_the_pane_with_the_logins_initials_and_makes_the_prompt_safe()
    {
        var request = Control().RepoPaneRequest("Repo T1", @"D:\Repo", "Claude", "it's \"quoted\"; with a semicolon", null, "who@example.com");
        Assert.That(request.Title, Is.EqualTo("RD: Repo T1"), "the login's own window, badged");
        Assert.That(request.Command, Does.Contain("it's 'quoted'; with a semicolon"), "a double quote never reaches the CLI as one");

        var codex = Control().RepoPaneRequest("Repo T1", @"D:\Repo", "Codex", null, null, "who@example.com");
        Assert.That(codex.Title, Is.EqualTo("Repo T1 [Codex]"), "no login of its own: no initials, just the provider tag");
    }

    [Test]
    public void TicketLaunch_builds_a_spec_pinning_Login_Repo_Title_the_prompt_and_config_dir_args_and_the_agent_id()
    {
        var (id, request, spec) = Control().TicketLaunch("Repo M.ORCH-T2410", @"D:\Repo", "Claude", "do the thing", @"C:\logins\who@example.com",
            "who@example.com", "agt-claim");

        Assert.That(id, Is.Not.Null.And.Not.Empty);
        Assert.That(request.AgentId, Is.EqualTo("agt-claim"));
        Assert.That(request.Repo, Is.EqualTo("Repo M.ORCH-T2410"));
        Assert.That(request.Command, Is.EqualTo(new[] { @"C:in\claude.exe", "do the thing" }), "claude.exe itself: no Launcher host");
        Assert.That(request.ConfigDir, Is.EqualTo(@"C:\logins\who@example.com"));
        Assert.That(request.DirectClaudeSetup(), Does.Contain("CLAUDE_CONFIG_DIR").And.Contain(@"C:\logins\who@example.com"));

        Assert.That(spec.Id, Is.EqualTo(id));
        Assert.That(spec.Login, Is.EqualTo("who@example.com"));
        Assert.That(spec.Repo, Is.EqualTo("Repo M.ORCH-T2410"));
        Assert.That(spec.Title, Is.EqualTo(request.Title));
        Assert.That(spec.CommandLine, Is.EqualTo(request.ProcessCommandLine()));
        Assert.That(spec.Environment[AgentIds.EnvVar], Is.EqualTo("agt-claim"));
    }

    [Test]
    public void TicketLaunch_two_calls_for_the_same_ticket_mint_different_session_ids()
    {
        var control = Control();
        var (first, _, _) = control.TicketLaunch("Repo T1", @"D:\Repo", "Claude", null, null, "who@example.com", "agt-claim");
        var (second, _, _) = control.TicketLaunch("Repo T1", @"D:\Repo", "Claude", null, null, "who@example.com", "agt-claim");
        Assert.That(second, Is.Not.EqualTo(first));
    }
}
