using System.IO.Pipes;
using System.Text;
using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary><c>orchestrator clis send-keys</c> (M.ORCH-T2262): resolving TARGET to one open, hosted CLI, and the frames sent
/// over its TermHost pipe.</summary>
public sealed class SendKeysCommandTests
{
    private static CliRow Row(int pid, string repo) => new(pid, "s-" + pid, repo, @"D:\Repo", BillingModes.Team, true, true, ["*"], false, null);

    // ── Resolving TARGET to a roster row ────────────────────────────────

    [Test]
    public void A_pid_or_an_exact_repo_resolves_to_its_one_cli()
    {
        var clis = new[] { Row(100, "MindAttic.Orchestrator"), Row(200, "Prose") };
        Assert.That(SendKeysTarget.ResolveCli(clis, "200").Row, Is.EqualTo(clis[1]));
        Assert.That(SendKeysTarget.ResolveCli(clis, "prose").Row, Is.EqualTo(clis[1]), "case-insensitive");
    }

    [Test]
    public void An_empty_target_a_miss_or_several_matches_is_an_error_not_a_guess()
    {
        var clis = new[] { Row(100, "MindAttic.Orchestrator"), Row(200, "MindAttic.Orchestrator") };
        Assert.That(SendKeysTarget.ResolveCli(clis, "  ").Error, Does.Contain("Name a target"));
        Assert.That(SendKeysTarget.ResolveCli(clis, "999").Error, Does.Contain("No open CLI"));
        Assert.That(SendKeysTarget.ResolveCli(clis, "MindAttic.Orchestrator").Error, Does.Contain("matches 2"));
    }

    // ── Resolving a roster row to its hosted TermHost session ───────────

    [Test]
    public void A_clis_pid_resolves_to_the_hosted_session_whose_host_started_it()
    {
        // 500 (the TermHost) started 600 (a shell) started 700 (claude.exe), the roster's pid.
        var parents = new Dictionary<int, int> { [700] = 600, [600] = 500 };
        var sessions = new[] { new TermSessionRecord { Id = "abc", HostPid = 500 }, new TermSessionRecord { Id = "other", HostPid = 999 } };

        var (session, error) = SendKeysTarget.ResolveSession(Row(700, "Prose"), sessions, parents);

        Assert.That(error, Is.Null);
        Assert.That(session!.Id, Is.EqualTo("abc"));
    }

    [Test]
    public void A_pid_no_hosted_session_claims_is_an_error()
    {
        var (session, error) = SendKeysTarget.ResolveSession(Row(700, "Prose"), [new TermSessionRecord { Id = "abc", HostPid = 1 }],
            new Dictionary<int, int>());

        Assert.That(session, Is.Null);
        Assert.That(error, Does.Contain("isn't running under a TermHost"));
    }

    // ── Mesh-wide (M.ORCH-T2809) ────────────────────────────────────────

    private static RemoteSessionInfo Remote(string id, string repo, string? login, int? cliPid = null, string? agent = null, string state = "running",
        string? activity = null) =>
        new() { Id = id, Repo = repo, Login = login, CliPid = cliPid, Agent = agent, State = state, Activity = activity };

    private static MeshAgents.Row MeshRow(string machine, string session, string? agent, int? pid) =>
        new(machine, session, agent, pid, "claude", "ThinkTank", "ohleo199@mindattic.com", null, DateTime.UtcNow);

    [Test]
    public void A_machine_who_repo_target_parses_and_anything_else_does_not()
    {
        Assert.That(SendKeysRemote.ParsePath(@"SnowCrash\Erin\ThinkTank"), Is.EqualTo(("SnowCrash", "Erin", "ThinkTank")));
        Assert.That(SendKeysRemote.ParsePath("omni/ryandebraal@mindattic.com/MindAttic.Orchestrator"),
            Is.EqualTo(("omni", "ryandebraal@mindattic.com", "MindAttic.Orchestrator")));
        Assert.That(SendKeysRemote.ParsePath("MindAttic.Orchestrator"), Is.Null, "a plain repo stays local");
        Assert.That(SendKeysRemote.ParsePath("1234"), Is.Null);
        Assert.That(SendKeysRemote.ParsePath(@"SnowCrash\\ThinkTank"), Is.Null, "an empty part");
        Assert.That(SendKeysRemote.ParsePath(@"a\b\c\d"), Is.Null);
    }

    [Test]
    public void A_login_matches_by_email_by_member_email_or_by_the_part_before_the_at()
    {
        Assert.That(SendKeysRemote.IsLogin("ohleo199@mindattic.com", "Erin", "ohleo199@mindattic.com"), Is.True, "a member's name resolved to the email");
        Assert.That(SendKeysRemote.IsLogin("ohleo199@mindattic.com", "ohleo199", null), Is.True);
        Assert.That(SendKeysRemote.IsLogin("OHLEO199@mindattic.com", "ohleo199@mindattic.com", null), Is.True);
        Assert.That(SendKeysRemote.IsLogin("shampoo1232@mindattic.com", "Erin", "ohleo199@mindattic.com"), Is.False);
        Assert.That(SendKeysRemote.IsLogin(null, "Erin", "ohleo199@mindattic.com"), Is.False);
    }

    [Test]
    public void A_path_picks_the_one_live_session_running_that_repo_on_that_login()
    {
        var sessions = new[]
        {
            Remote("a", "ThinkTank", "ohleo199@mindattic.com"),
            Remote("b", "ThinkTank", "shampoo1232@mindattic.com"),
            Remote("c", "ThinkTank", "ohleo199@mindattic.com", state: "exited"),
            Remote("d", "Prose", "ohleo199@mindattic.com"),
        };
        Assert.That(SendKeysRemote.PickByPath(sessions, "thinktank", "Erin", "ohleo199@mindattic.com").Session!.Id, Is.EqualTo("a"));
        Assert.That(SendKeysRemote.PickByPath(sessions, "Gadfly", "Erin", "ohleo199@mindattic.com").Error, Does.Contain("no hosted CLI"));
        Assert.That(SendKeysRemote.PickByPath([.. sessions, Remote("e", "ThinkTank", "ohleo199@mindattic.com")], "ThinkTank", "Erin", "ohleo199@mindattic.com").Error,
            Does.Contain("2 hosted CLIs"));
    }

    [Test]
    public void A_directory_row_picks_its_session_by_cli_pid_then_by_agent()
    {
        var sessions = new[] { Remote("a", "ThinkTank", null, cliPid: 700, agent: "agt-1"), Remote("b", "ThinkTank", null, cliPid: 800, agent: "agt-2") };
        Assert.That(SendKeysRemote.PickByRow(sessions, MeshRow("snowcrash", "s1", "agt-2", 700)).Session!.Id, Is.EqualTo("a"), "the pid first");
        Assert.That(SendKeysRemote.PickByRow(sessions, MeshRow("snowcrash", "s1", "agt-2", 999)).Session!.Id, Is.EqualTo("b"), "then the agent");
        Assert.That(SendKeysRemote.PickByRow(sessions, MeshRow("snowcrash", "s1", "agt-9", 999)).Error, Does.Contain("no hosted CLI"));
    }

    [Test]
    public void The_directory_finds_a_target_by_session_then_by_agent_and_refuses_an_agent_in_two_clis()
    {
        var one = MeshRow("snowcrash", "s1", "agt-1", 700);
        var two = MeshRow("omni", "s2", "agt-1", 800);
        Assert.That(SendKeysRemote.PickRow(one, [two], "s1").Row, Is.EqualTo(one));
        Assert.That(SendKeysRemote.PickRow(null, [two], "agt-1").Row, Is.EqualTo(two));
        Assert.That(SendKeysRemote.PickRow(null, [], "nope"), Is.EqualTo(((MeshAgents.Row?)null, (string?)null)), "unknown: the local error stands");
        Assert.That(SendKeysRemote.PickRow(null, [one, two], "agt-1").Error, Does.Contain("runs in 2 CLIs"));
    }

    [Test]
    public void A_path_naming_this_machine_resolves_to_the_local_clis_pid()
    {
        var live = new[]
        {
            new LiveCli(700, "agt-1", "s1", "ohleo199@mindattic.com", @"D:\Projects\MindAttic\ThinkTank", false, DateTime.UtcNow),
            new LiveCli(800, "agt-2", "s2", "shampoo1232@mindattic.com", @"D:\Projects\MindAttic\ThinkTank", false, DateTime.UtcNow),
        };
        Assert.That(SendKeysRemote.LocalPid(live, "ThinkTank", "Erin", "ohleo199@mindattic.com").Pid, Is.EqualTo(700));
        Assert.That(SendKeysRemote.LocalPid(live, "ThinkTank", "Jordan", "pdftransferjr@mindattic.com").Error, Does.Contain("No open CLI here"));
        Assert.That(SendKeysRemote.IsHere(Environment.MachineName.ToLowerInvariant()), Is.True);
    }

    /// <summary>A mesh machine's gateway: a listing, and streams to a named pipe the test serves as the host.</summary>
    private sealed class FakePeer(GatewayListing listing, string pipe) : SendKeysRemote.IPeer
    {
        public string Name => "snowcrash";
        public List<string> Connected { get; } = [];
        public Task<GatewayListing> ListAsync(CancellationToken ct) => Task.FromResult(listing);
        public async Task<Stream> ConnectAsync(string sessionId, CancellationToken ct)
        {
            Connected.Add(sessionId);
            var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(ct).ConfigureAwait(false);
            return client;
        }
    }

    [Test]
    public async Task A_remote_target_gets_its_keys_as_input_frames_over_the_right_gateway_session()
    {
        var name = "mindattic-test-meshkeys-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var accept = server.WaitForConnectionAsync();
        var peer = new FakePeer(new GatewayListing(true, [Remote("other", "Prose", "ohleo199@mindattic.com"), Remote("think", "ThinkTank", "ohleo199@mindattic.com")], null), name);

        var deliver = SendKeysRemote.DeliverAsync(peer, @"Erin\ThinkTank",
            s => SendKeysRemote.PickByPath(s, "ThinkTank", "Erin", "ohleo199@mindattic.com"), "go", CancellationToken.None);
        await accept;

        var hello = TermProtocol.ReadViewerHello((await TermProtocol.ReadFrameAsync(server)).Payload)!;
        Assert.That(hello.Interactive, Is.True);
        Assert.That(TermProtocol.MachineOf(hello.ViewerId, "elsewhere"), Is.EqualTo(Environment.MachineName), "attributed to the sending machine");
        await server.WriteAsync(TermProtocol.Frame(TermFrameKind.Hello, TermProtocol.Hello(TermProtocol.Version, 120, 30)));
        await server.WriteAsync(TermProtocol.Frame(TermFrameKind.Replay, TermProtocol.Replay(120, 30, TermModes.None, [], [])));
        await server.WriteAsync(TermProtocol.Frame(TermFrameKind.Live, []));

        var text = await TermProtocol.ReadFrameAsync(server);
        Assert.That((text.Kind, Encoding.UTF8.GetString(text.Payload)), Is.EqualTo((TermFrameKind.Input, "go")));
        var enter = await TermProtocol.ReadFrameAsync(server);
        Assert.That(enter.Payload, Is.EqualTo("\r"u8.ToArray()));

        var (code, message) = await deliver;
        Assert.That(code, Is.EqualTo(0));
        Assert.That(message, Does.Contain("snowcrash"));
        Assert.That(peer.Connected, Is.EqualTo(new[] { "think" }), "the stream of the session the path names");
    }

    [Test]
    public async Task An_unreachable_machine_or_a_gone_target_exits_2_with_the_reason()
    {
        var offline = new FakePeer(GatewayListing.Offline("it can't be reached"), "unused");
        var (code, message) = await SendKeysRemote.DeliverAsync(offline, "x", s => (s.FirstOrDefault(), "none"), "go", CancellationToken.None);
        Assert.That(code, Is.EqualTo(2));
        Assert.That(message, Does.Contain("Couldn't reach snowcrash: it can't be reached"));

        var gone = new FakePeer(new GatewayListing(true, [Remote("a", "Prose", "ohleo199@mindattic.com")], null), "unused");
        (code, message) = await SendKeysRemote.DeliverAsync(gone, "x", s => SendKeysRemote.PickByPath(s, "ThinkTank", "Erin", "ohleo199@mindattic.com"), "go", CancellationToken.None);
        Assert.That(code, Is.EqualTo(2));
        Assert.That(message, Does.Contain("no hosted CLI there runs ThinkTank"));
        Assert.That(gone.Connected, Is.Empty, "nothing is opened for a target that isn't there");
    }

    // ── Queued unless idle (M.ORCH-T3163) ───────────────────────────────

    [Test]
    public void An_idle_cli_with_an_empty_queue_is_typed_into_directly()
    {
        var replica = new MeshUiReplica(null);
        var flushed = 0;
        var queue = new SendKeysQueue(replica, _ => flushed++);

        Assert.That(queue.Route("s1", TermActivity.Idle, "go", "Prose (pid 700)"), Is.Null, "typed now");
        Assert.That(PromptQueue.Items(replica, "s1"), Is.Empty);
        Assert.That(flushed, Is.Zero, "nothing to send to the shared database");
    }

    [Test]
    public void A_busy_asking_or_unknown_cli_gets_the_text_queued_under_its_session_id()
    {
        var replica = new MeshUiReplica(null);
        var flushed = 0;
        var queue = new SendKeysQueue(replica, _ => flushed++);

        Assert.That(queue.Route("s1", TermActivity.Busy, "go", "Prose (pid 700)"), Is.EqualTo((0, "queued #1 for Prose (pid 700)")));
        Assert.That(queue.Route("s2", TermActivity.Asking, "yes", "Gadfly (pid 800)"), Is.EqualTo((0, "queued #1 for Gadfly (pid 800)")));
        Assert.That(queue.Route("s3", null, "hi", "Prose (pid 900)")?.Message, Is.EqualTo("queued #1 for Prose (pid 900)"), "unknown is never idle");

        var item = PromptQueue.Items(replica, "s1").Single();
        Assert.That((item.Text, item.State, item.By), Is.EqualTo(("go", PromptQueue.Queued, Environment.MachineName)));
        Assert.That(PromptQueue.Items(replica, "s2").Single().Text, Is.EqualTo("yes"));
        Assert.That(flushed, Is.EqualTo(3), "each queued item is flushed to the shared database");
    }

    [Test]
    public void An_idle_cli_with_prompts_already_queued_gets_the_text_queued_behind_them()
    {
        var replica = new MeshUiReplica(null);
        PromptQueue.Add(replica, "s1", "first", "elsewhere");
        var queue = new SendKeysQueue(replica);

        Assert.That(queue.Route("s1", TermActivity.Idle, "second", "Prose (pid 700)"), Is.EqualTo((0, "queued #2 for Prose (pid 700)")));
        Assert.That(PromptQueue.Items(replica, "s1").Select(i => i.Text), Is.EqualTo(new[] { "first", "second" }), "in order, after the first");
    }

    [Test]
    public void Now_types_straight_in_whatever_the_cli_is_doing()
    {
        Assert.That(SendKeysQueue.ShouldQueue(TermActivity.Busy, 3, now: true), Is.False);
        Assert.That(SendKeysQueue.ShouldQueue(null, 0, now: true), Is.False);
        Assert.That(SendKeysQueue.ShouldQueue(TermActivity.Busy, 0), Is.True, "without --now, busy queues");
        Assert.That(SendKeysQueue.ShouldQueue("IDLE", 0), Is.False, "idle, any case, with an empty queue types now");
        Assert.That(SendKeysQueue.ShouldQueue(TermActivity.Idle, 1), Is.True, "a non-empty queue queues");
    }

    [Test]
    public void Without_a_mesh_an_idle_cli_is_still_typed_into_and_a_busy_one_is_refused_with_a_hint_at_now()
    {
        var queue = new SendKeysQueue(null);
        Assert.That(queue.Route("s1", TermActivity.Idle, "go", "Prose (pid 700)"), Is.Null);
        var refused = queue.Route("s1", TermActivity.Busy, "go", "Prose (pid 700)");
        Assert.That(refused?.Code, Is.EqualTo(3));
        Assert.That(refused?.Message, Does.Contain("--now"));
    }

    [Test]
    public async Task A_busy_remote_target_is_queued_under_the_remote_session_id_and_nothing_is_opened()
    {
        var replica = new MeshUiReplica(null);
        var peer = new FakePeer(new GatewayListing(true,
            [Remote("other", "Prose", "ohleo199@mindattic.com", activity: TermActivity.Idle),
             Remote("think", "ThinkTank", "ohleo199@mindattic.com", activity: TermActivity.Busy)], null), "unused");

        var (code, message) = await SendKeysRemote.DeliverAsync(peer, @"Erin\ThinkTank",
            s => SendKeysRemote.PickByPath(s, "ThinkTank", "Erin", "ohleo199@mindattic.com"), "go", CancellationToken.None, new SendKeysQueue(replica));

        Assert.That(code, Is.EqualTo(0));
        Assert.That(message, Is.EqualTo(@"queued #1 for Erin\ThinkTank on snowcrash"));
        Assert.That(PromptQueue.Items(replica, "think").Single().Text, Is.EqualTo("go"), "keyed by the remote session id");
        Assert.That(PromptQueue.Items(replica, "other"), Is.Empty);
        Assert.That(peer.Connected, Is.Empty, "queued, not typed");
    }
}
