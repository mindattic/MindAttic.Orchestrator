using System.Text;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.TermHost;
using MindAttic.Orchestrator.TermHost.Replay;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>A TermHost session's screen as text (M.ORCH-T4071): the visible rows of the headless emulator, what the host
/// answers a protocol 3 screen text request with, and a host of protocol 2 refusing it cleanly.</summary>
public sealed class TermScreenTextTests
{
    private const string Esc = "\u001b";

    private static HeadlessScreen Fed(int cols, int rows, string text)
    {
        var screen = new HeadlessScreen(cols, rows);
        screen.Feed(Encoding.UTF8.GetBytes(text));
        return screen;
    }

    /// <summary>A host's side of the pipe: the frames it already wrote, and whatever the viewer writes.</summary>
    private static (Stream Viewer, MemoryStream Written) Host(params byte[][] frames)
    {
        var written = new MemoryStream();
        return (new Duplex(new MemoryStream(frames.SelectMany(f => f).ToArray()), written), written);
    }

    [Test]
    public void The_visible_rows_leave_out_scrollback_styles_and_trailing_blanks()
    {
        var lines = string.Join("\r\n", Enumerable.Range(1, 12).Select(i => $"line {i}"));
        using var screen = Fed(20, 5, lines + $"\r\n{Esc}[31mred{Esc}[0m   ");

        Assert.That(screen.VisibleLines(), Is.EqualTo(new[] { "line 9", "line 10", "line 11", "line 12", "red" }));
    }

    [Test]
    public void A_short_screen_has_no_blank_rows_at_the_bottom()
    {
        using var screen = Fed(20, 6, "one\r\n\r\nthree");

        Assert.That(screen.VisibleLines(), Is.EqualTo(new[] { "one", "", "three" }));
    }

    [Test]
    public void The_alternate_screen_is_what_shows()
    {
        using var screen = Fed(20, 4, $"prompt> top\r\n{Esc}[?1049h{Esc}[H{Esc}[2Jheader{Esc}[3;1Hrow three");

        Assert.That(screen.VisibleLines(), Is.EqualTo(new[] { "header", "", "row three" }));
    }

    [Test]
    public void The_payload_round_trips()
    {
        var sent = new TermScreenText(true, 120, 30, ["╭─ claude", "", "> 中文 ok"]);

        var read = TermScreenText.Read(sent.Payload());

        Assert.That(read, Is.Not.Null);
        Assert.That((read!.Asking, read.Cols, read.Rows), Is.EqualTo((true, (ushort)120, (ushort)30)));
        Assert.That(read.Lines, Is.EqualTo(sent.Lines));
        Assert.That(TermScreenText.Read(new TermScreenText(false, 80, 24, []).Payload())!.Lines, Is.Empty);
        Assert.That(TermScreenText.Read([1, 2]), Is.Null);
    }

    [Test]
    public void The_request_hello_asks_for_the_screen_read_only_at_protocol_3()
    {
        var hello = TermProtocol.ReadViewerHello(TermScreenText.Hello("PC/wall"));

        Assert.That(hello, Is.Not.Null);
        Assert.That(hello!.Protocol, Is.EqualTo(TermProtocol.ScreenTextVersion));
        Assert.That((hello.ScreenText, hello.Interactive, hello.Owner, hello.Cols, hello.Rows), Is.EqualTo((true, false, false, (ushort)0, (ushort)0)));
        Assert.That(hello.ViewerId, Is.EqualTo("PC/wall"));
        Assert.That(TermProtocol.Negotiate(TermProtocol.ScreenTextVersion), Is.EqualTo(TermProtocol.ScreenTextVersion));
        Assert.That(TermProtocol.ReadViewerHello(TermProtocol.Hello(TermProtocol.MultiViewer, 80, 24, true, "PC/x"))!.ScreenText, Is.False);
    }

    [Test]
    public async Task The_host_answers_with_its_fed_screen_and_whether_its_CLI_asks()
    {
        using var screen = Fed(30, 4, "Do you want to proceed?\r\n> 1. Yes\r\n  2. No");
        var reply = TermSession.ScreenText(screen, asking: true, _ => Assert.Fail("the emulator failed"));
        var (viewer, written) = Host(TermProtocol.Frame(TermFrameKind.Hello, TermProtocol.Hello(3, 30, 4)),
            TermProtocol.Frame(TermFrameKind.Screen, reply!.Payload()));

        var got = await TermScreenText.RequestAsync(viewer, "PC/wall");

        Assert.That(got, Is.Not.Null);
        Assert.That(got!.Asking, Is.True);
        Assert.That((got.Cols, got.Rows), Is.EqualTo(((ushort)30, (ushort)4)));
        Assert.That(got.Lines, Is.EqualTo(new[] { "Do you want to proceed?", "> 1. Yes", "  2. No" }));
        var hello = await TermProtocol.ReadFrameAsync(new MemoryStream(written.ToArray()));
        Assert.That(hello.Kind, Is.EqualTo(TermFrameKind.Hello));
        Assert.That(TermProtocol.ReadViewerHello(hello.Payload)!.ScreenText, Is.True);
    }

    [Test]
    public async Task A_protocol_2_host_answers_its_own_hello_and_closes_so_the_request_gets_nothing()
    {
        var (viewer, _) = Host(TermProtocol.Frame(TermFrameKind.Hello, TermProtocol.Hello(2, 120, 30)));

        Assert.That(await TermScreenText.RequestAsync(viewer, "PC/wall"), Is.Null);
    }

    [Test]
    public async Task A_host_with_no_emulator_sends_only_its_hello()
    {
        Assert.That(TermSession.ScreenText(null, asking: false, _ => { }), Is.Null);
        var (viewer, _) = Host(TermProtocol.Frame(TermFrameKind.Hello, TermProtocol.Hello(3, 120, 30)));

        Assert.That(await TermScreenText.RequestAsync(viewer, "PC/wall"), Is.Null);
    }

    private sealed class Duplex(Stream input, Stream output) : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => input.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default) => input.ReadAsync(buffer, cancel);
        public override void Write(byte[] buffer, int offset, int count) => output.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancel = default) => output.WriteAsync(buffer, cancel);
        public override void Flush() => output.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
