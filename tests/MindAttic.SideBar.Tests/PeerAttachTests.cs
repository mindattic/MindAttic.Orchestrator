using NUnit.Framework;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Tests;

/// <summary><c>orchestrator attach machine:session</c> (M.ORCH-T5479): naming a peer's CLI, finding it over the link and how an
/// attach whose link can't be had ends.</summary>
public class PeerAttachTests
{
    [Test]
    public void Machine_colon_session_names_a_peers_cli()
    {
        Assert.That(PeerSession.Parse("Omni:s1"), Is.EqualTo(new PeerSession("Omni", "s1")));
        Assert.That(PeerSession.Parse("Omni:s1")!.Address, Is.EqualTo("omni:s1"), "every way of naming it takes the same slot");
        foreach (var text in new[] { null, "", "s1", ":s1", "omni:", "omni: " })
            Assert.That(PeerSession.Parse(text), Is.Null, text ?? "null");
        Assert.That(PeerSession.Parse(Environment.MachineName.ToLowerInvariant() + ":s1")!.IsHere, Is.True);
    }

    [TestCase("x;cmd /c calc")]
    [TestCase("x\\;calc")]
    [TestCase("a b")]
    [TestCase("-w")]
    [TestCase("a\"b")]
    [TestCase("a\nb")]
    [TestCase("a%PATH%")]
    [TestCase("a/b")]
    [TestCase("a:b")]
    [TestCase("\u0430bc")]
    [TestCase("")]
    [TestCase(null)]
    public void An_id_that_could_reach_a_command_line_as_more_than_a_name_is_refused(string? id)
    {
        Assert.That(PeerSession.IsSafeName(id), Is.False);
        Assert.That(GatewayClient.Takes("omni", id), Is.False, "left out of the listing");
        Assert.That(PeerSession.Parse("omni:" + id), Is.Null);
        Assert.That(PeerSession.Parse(id + ":s1"), Is.Null);
        Assert.That(PeerSession.OfTab("omni/" + id), Is.Null);
        Assert.That(() => FallbackViewers.WindowName("omni:" + id), Throws.ArgumentException);
        Assert.That(() => FallbackViewers.AttachTabArgs(new LoginLook("w", "RD", "#112233"), "t", "orchestrator", "omni:" + id), Throws.ArgumentException);
    }

    [Test]
    public void An_id_of_plain_name_characters_is_taken_up_to_a_length()
    {
        Assert.That(PeerSession.IsSafeName("0a1b2c.d_e-f"), Is.True);
        Assert.That(PeerSession.IsSafeName(new string('a', PeerSession.MaxNameLength)), Is.True);
        Assert.That(PeerSession.IsSafeName(new string('a', PeerSession.MaxNameLength + 1)), Is.False);
    }

    [Test]
    public void A_window_title_never_starts_a_second_wt_command() =>
        Assert.That(FallbackViewers.WtTitle("OMNI RD: x;calc\r\n\u001b]"), Is.EqualTo("OMNI RD: x,calc]"));

    [Test]
    public async Task A_peers_cli_is_found_by_id_or_the_start_of_one()
    {
        Assert.That((await Find("abc")).Session?.Id, Is.EqualTo("abc"), "an exact id wins over one it starts");
        Assert.That((await Find("abcd")).Session?.Id, Is.EqualTo("abcdef"));
        Assert.That((await Find("ab")).State, Is.EqualTo(PeerSessionState.Gone), "two match");
        Assert.That((await Find("x")).State, Is.EqualTo(PeerSessionState.Gone), "exited");
        Assert.That((await Find("none")).State, Is.EqualTo(PeerSessionState.Gone));
    }

    [Test]
    public async Task A_machine_that_cant_be_asked_is_unreachable_not_gone()
    {
        var found = await PeerAttach.FindAsync(new PeerSession("omni", "abc"), CancellationToken.None,
            (_, _) => Task.FromResult(GatewayListing.Offline("there is no link to it now")));
        Assert.That(found.State, Is.EqualTo(PeerSessionState.Unreachable));
        Assert.That(found.Problem, Does.Contain("no link"));
    }

    [Test]
    public async Task A_machine_the_mesh_doesnt_let_in_is_refused()
    {
        var found = await PeerAttach.FindAsync(new PeerSession("omni", "abc"), CancellationToken.None,
            (_, _) => Task.FromResult(GatewayListing.Offline("it refuses this machine") with { Refused = true }));
        Assert.That(found.State, Is.EqualTo(PeerSessionState.Refused));
    }

    [Test]
    public void A_lost_link_is_waited_for_longer_each_time_then_given_up()
    {
        var at = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);
        var lost = new PeerReattach(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(10));
        Assert.That(new[] { 0, 1, 2 }.Select(_ => lost.Next(PeerSessionState.Unreachable, at).Wait.TotalSeconds), Is.EqualTo(new[] { 5d, 10d, 15d }));
        lost.Ended(TimeSpan.FromSeconds(2));
        Assert.That(lost.Next(PeerSessionState.Running, at).Wait.TotalSeconds, Is.EqualTo(15), "an attach that failed at once doesn't start the waits over");
        Assert.That(lost.Next(PeerSessionState.Unreachable, at.AddMinutes(10)).Stop, Does.Contain("10 min"));
        lost.Ended(TimeSpan.FromMinutes(5));
        Assert.That(lost.Next(PeerSessionState.Unreachable, at.AddMinutes(20)).Wait.TotalSeconds, Is.EqualTo(5));
    }

    [Test]
    public void A_machine_refused_twice_running_ends_the_wait()
    {
        var lost = new PeerReattach(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(10));
        Assert.That(lost.Next(PeerSessionState.Refused, DateTime.UtcNow).Stop, Is.Null);
        Assert.That(lost.Next(PeerSessionState.Unreachable, DateTime.UtcNow).Stop, Is.Null);
        Assert.That(lost.Next(PeerSessionState.Refused, DateTime.UtcNow).Stop, Is.Null);
        Assert.That(lost.Next(PeerSessionState.Refused, DateTime.UtcNow).Stop, Does.Contain("mesh"));
    }

    [Test]
    public async Task A_link_that_cant_be_opened_ends_the_attach_without_an_exit_code()
    {
        var ended = await PeerAttach.AttachAsync(new PeerSession("omni", "abc"), Stream.Null, Stream.Null, () => (80, 24), null,
            CancellationToken.None, (_, _) => throw new InvalidOperationException("no mesh link"));
        Assert.That(ended.ExitCode, Is.Null);
        Assert.That(ended.Message, Does.Contain("no mesh link"));
    }

    [Test]
    public async Task The_clis_exit_code_comes_over_the_link()
    {
        var frames = new MemoryStream();
        var ended = await PeerAttach.AttachAsync(new PeerSession("omni", "abc"), Stream.Null, Stream.Null, () => (80, 24), null,
            CancellationToken.None, (_, _) => Task.FromResult<Stream>(new Duplex([.. TermProtocol.Frame(TermFrameKind.Exit, TermProtocol.Exit(3))], frames)));
        Assert.That(ended.ExitCode, Is.EqualTo(3));
        Assert.That(frames.ToArray()[0], Is.EqualTo((byte)TermFrameKind.Hello), "it opens as a local attach does");
    }

    private static Task<PeerAttach.Found> Find(string id) => PeerAttach.FindAsync(new PeerSession("omni", id), CancellationToken.None,
        (_, _) => Task.FromResult(new GatewayListing(true,
        [
            new RemoteSessionInfo { Id = "abc", State = TermSessionStates.Running },
            new RemoteSessionInfo { Id = "abcdef", State = TermSessionStates.Running },
            new RemoteSessionInfo { Id = "xyz", State = TermSessionStates.Exited },
        ], null)));

    /// <summary>A stream that reads <paramref name="input"/> and writes to <paramref name="output"/>.</summary>
    private sealed class Duplex(byte[] input, Stream output) : MemoryStream(input)
    {
        public override void Write(ReadOnlySpan<byte> buffer) => output.Write(buffer);
        public override void Write(byte[] buffer, int offset, int count) => output.Write(buffer, offset, count);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => output.WriteAsync(buffer, offset, count, ct);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => output.WriteAsync(buffer, ct);
    }
}
