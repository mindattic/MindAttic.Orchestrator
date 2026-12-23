using System.Text.Json.Nodes;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>A peer's peek, answer and reply to this node's CLI (M.ORCH-T5480, <see cref="GatewayPeerCli"/>): refused before its host is
/// touched unless the session is shared and running and the CLI is asking (or, for a reply, idle).</summary>
public sealed partial class GatewayTests
{
    [TestCase("s2", PeerRpc.CliPeek, TermActivity.Asking, "it has no such CLI")]
    [TestCase("s1", PeerRpc.CliAnswer, TermActivity.Idle, "it isn't asking any more")]
    [TestCase("s1", PeerRpc.CliAnswer, TermActivity.Busy, "it isn't asking any more")]
    [TestCase("s1", PeerRpc.CliAnswer, TermActivity.Asking, "it asks something else now")]
    [TestCase("s1", PeerRpc.CliReply, TermActivity.Busy, "it isn't idle any more")]
    [TestCase("s1", PeerRpc.CliReply, TermActivity.Paced, "it isn't idle any more")]
    [TestCase("s1", PeerRpc.CliReply, TermActivity.Asking, "it started asking something")]
    [TestCase("s1", PeerRpc.CliReply, null, "its state isn't known")]
    public async Task A_peers_call_about_a_CLI_is_refused(string id, string method, string? activity, string why)
    {
        var pipes = new MemoryPipes();
        var answer = await GatewayPeerCli.AnswerAsync(PeerCliServices(pipes, new TermBroadcastSettings { ShareAll = true }, activity), "omni", method,
            new JsonObject { ["id"] = id, ["yes"] = true, ["text"] = "hello", ["promptId"] = "seen", ["state"] = TermActivity.Idle }, CancellationToken.None);

        Assert.That(answer?["error"]?.ToString(), Is.EqualTo(why));
        Assert.That(pipes.Connected, Is.Zero, "nothing reached the CLI's host");
    }

    [Test]
    public async Task An_older_peers_answer_names_no_question_and_is_refused()
    {
        var pipes = new MemoryPipes();
        var g = PeerCliServices(pipes, new TermBroadcastSettings { ShareAll = true }, TermActivity.Asking);
        foreach (var method in new[] { PeerRpc.CliAnswer, PeerRpc.CliReply })
        {
            var answer = await GatewayPeerCli.AnswerAsync(g, "omni", method, new JsonObject { ["id"] = "s1", ["yes"] = true, ["text"] = "hello" }, CancellationToken.None);
            Assert.That(answer?["error"]?.ToString(), Does.Contain("older"), method);
        }
        Assert.That(pipes.Connected, Is.Zero);
    }

    [Test]
    public async Task A_paused_CLI_tells_a_peer_nothing()
    {
        var pipes = new MemoryPipes();
        var paused = new TermBroadcastSettings { ShareAll = true }.Pause("s1", true, DateTime.UtcNow);
        var answer = await GatewayPeerCli.AnswerAsync(PeerCliServices(pipes, paused, TermActivity.Asking), "omni", PeerRpc.CliPeek,
            new JsonObject { ["id"] = "s1" }, CancellationToken.None);

        Assert.That(answer?["error"]?.ToString(), Is.EqualTo("sharing it is paused there"));
        Assert.That(pipes.Connected, Is.Zero);
    }

    [Test]
    public async Task A_CLI_that_was_paused_before_shows_a_peek_no_screen()
    {
        var pipes = new MemoryPipes();
        var resumed = new TermBroadcastSettings { ShareAll = true }.Pause("s1", true, DateTime.UtcNow).Pause("s1", false, DateTime.UtcNow);
        var answer = await GatewayPeerCli.AnswerAsync(PeerCliServices(pipes, resumed, TermActivity.Idle), "omni", PeerRpc.CliPeek,
            new JsonObject { ["id"] = "s1" }, CancellationToken.None);

        Assert.That(answer?["lines"]?.AsArray().Select(l => l!.ToString()), Is.EqualTo(new[] { GatewayPeerCli.FencedPeek }));
        Assert.That(pipes.Connected, Is.Zero);
    }

    [Test]
    public void A_secret_wrapped_over_rows_is_masked_on_each()
    {
        var token = "ghp_" + "a1B2c3D4e5F6g7H8i9J0k1L2m3N4o5P6q7R8";
        foreach (var (before, after) in new[] { ("", ""), ("  ", ""), ("│ ", " │") })
        {
            var rows = SecretMasker.ShapesOnly.MaskScreen([$"{before}token: {token[..14]}{after}", $"{before}{token[14..28]}{after}", $"{before}{token[28..]} and more{after}", "plain words here"]);
            Assert.That(rows[0], Is.EqualTo($"{before}token: {new string('•', 14)}{after}"));
            Assert.That(rows[1], Is.EqualTo($"{before}{new string('•', 14)}{after}"));
            Assert.That(rows[2], Is.EqualTo($"{before}{new string('•', token.Length - 28)} and more{after}"));
            Assert.That(rows[3], Is.EqualTo("plain words here"));
        }
    }

    [Test]
    public async Task A_node_the_roster_doesnt_name_gets_no_answer_about_a_CLI()
    {
        var asked = 0;
        var answer = await GatewayPeerRpc.CliAsync((_, _, _, _) => { asked++; return Task.FromResult<JsonNode?>(null); }, null, "stranger", PeerRpc.CliPeek, null, CancellationToken.None);

        Assert.That(answer?["error"], Is.Not.Null);
        Assert.That(asked, Is.Zero);
    }

    [Test]
    public void Only_a_gateway_slash_session_tab_is_a_peers_and_its_window_is_named_for_both()
    {
        Assert.That(PeerSession.OfTab("abc123"), Is.Null);
        Assert.That(PeerSession.OfTab("(local)/abc123"), Is.Null);
        Assert.That(PeerSession.OfTab("OMNI/abc123")?.Address, Is.EqualTo("omni:abc123"));
        Assert.That(PeerSession.SlotOf("abc123"), Is.EqualTo("abc123"));
        Assert.That(FallbackViewers.WindowName(PeerSession.SlotOf("OMNI/abc123")), Is.EqualTo("cli-omni-abc123"));
        Assert.That(FallbackViewers.WindowName("abc123"), Is.EqualTo("cli-abc123"));
    }

    private static GatewayServices PeerCliServices(MemoryPipes pipes, TermBroadcastSettings broadcast, string? activity) => new()
    {
        Options = new GatewayOptions { Owner = Owner },
        Tokens = new GatewayTokens(SigningKey),
        OwnerKey = OwnerKey,
        Grants = new OwnerOnlyGrants(Owner),
        Sessions = new FixedSessions(Session("s1")),
        Pipes = pipes,
        Log = new GatewayLog(null),
        Audit = NoAudit.Instance,
        Broadcast = new FixedBroadcast(broadcast),
        Watchers = new WatcherBoard(null, null),
        ReadActivity = () => activity is null ? new Dictionary<string, TermActivityEntry>()
            : new Dictionary<string, TermActivityEntry> { ["s1"] = new(activity, 0) { SessionId = "claude-1" } },
        ReadTurn = _ => new(activity is TermActivity.Busy or TermActivity.Paced, activity == TermActivity.Asking, null, activity == TermActivity.Asking ? "other" : null, DateTime.UtcNow),
        AnsweredDirectory = Path.Combine(Path.GetTempPath(), "MindAttic", "answered-tests"),
    };
}
