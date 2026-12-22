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
