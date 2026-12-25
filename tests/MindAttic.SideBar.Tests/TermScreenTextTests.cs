using System.Text;
using System.Threading.Channels;
using MindAttic.SideBar.Term;
using MindAttic.SideBar.CliHost;
using MindAttic.SideBar.CliHost.Replay;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>A CliHost session's screen as text (M.ORCH-T4071): the visible rows of the headless emulator, what the host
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

    [Test]
    public void The_watch_hello_is_a_read_only_screen_request_with_its_rate_and_the_gateway_never_passes_it_on()
    {
        var payload = TermScreenText.WatchHello("PC/wall", 4);
        var hello = TermProtocol.ReadViewerHello(payload)!;

        Assert.That((hello.WatchScreen, hello.ScreenText, hello.Interactive, hello.Owner), Is.EqualTo((true, true, false, false)));
        Assert.That((hello.Protocol, hello.Cols, hello.Rows, hello.ViewerId), Is.EqualTo((TermProtocol.ScreenTextVersion, (ushort)4, (ushort)0, "PC/wall")));
        Assert.That(TermProtocol.ReadViewerHello(TermScreenText.Hello("PC/wall"))!.WatchScreen, Is.False);
        Assert.That(MindAttic.SideBar.Gateway.TermBridge.OwnerFlags(payload[6], owner: false), Is.EqualTo((byte)TermHelloFlags.ScreenText));
    }

    [Test]
    public async Task A_watch_gets_every_screen_until_the_host_closes()
    {
        var (viewer, _) = Host(TermProtocol.Frame(TermFrameKind.Hello, TermScreenText.WatchReply(3, 80, 24)),
            TermProtocol.Frame(TermFrameKind.Screen, new TermScreenText(false, 80, 24, ["one"]).Payload()),
            TermProtocol.Frame(TermFrameKind.Screen, new TermScreenText(true, 80, 24, ["two"]).Payload()));
        var got = new List<string>();

        Assert.That(await TermScreenText.WatchAsync(viewer, "PC/wall", 4, s => got.Add(s.Lines[0])), Is.True);
        Assert.That(got, Is.EqualTo(new[] { "one", "two" }));
    }

    [TestCase(3)]
    [TestCase(2)]
    public async Task A_host_from_before_the_watch_refuses_it(int protocol)
    {
        var hello = TermProtocol.Frame(TermFrameKind.Hello, TermProtocol.Hello((ushort)protocol, 80, 24));
        var screen = TermProtocol.Frame(TermFrameKind.Screen, new TermScreenText(false, 80, 24, ["once"]).Payload());
        var (viewer, _) = protocol == 3 ? Host(hello, screen) : Host(hello);

        Assert.That(await TermScreenText.WatchAsync(viewer, "PC/wall", 4, _ => Assert.Fail("no screen from a refused watch")), Is.False);
    }

    [Test]
    public async Task A_watch_sends_only_text_that_differs_and_no_faster_than_its_rate()
    {
        const int perSecond = 10;
        var watch = new ScreenWatch(perSecond);
        var text = "start";
        var reads = 0;
        var sent = Channel.CreateUnbounded<(string Text, long At)>();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var running = watch.RunAsync(() => { var now = Volatile.Read(ref text); Interlocked.Increment(ref reads); return new(false, 80, 24, [now]); },
            p => { sent.Writer.TryWrite((TermScreenText.Read(p)!.Lines[0], Environment.TickCount64)); return Task.CompletedTask; }, stop.Token);

        var first = await sent.Reader.ReadAsync(stop.Token);
        Assert.That(first.Text, Is.EqualTo("start"));
        await Task.Delay(300);
        Assert.That(Volatile.Read(ref reads), Is.EqualTo(1), "nothing is read while nothing changes");

        watch.Changed();
        while (Volatile.Read(ref reads) < 2) await Task.Delay(5, stop.Token);
        Assert.That(sent.Reader.TryRead(out _), Is.False, "the same text isn't sent again");

        Volatile.Write(ref text, "a");
        watch.Changed();
        var a = await sent.Reader.ReadAsync(stop.Token);
        foreach (var next in new[] { "b", "c", "d" }) { Volatile.Write(ref text, next); watch.Changed(); }
        var d = await sent.Reader.ReadAsync(stop.Token);
        Assert.That((a.Text, d.Text), Is.EqualTo(("a", "d")), "changes within one gap go as the newest");
        Assert.That(d.At - a.At, Is.GreaterThanOrEqualTo(1000 / perSecond - 20));

        await stop.CancelAsync();
        Assert.That(async () => await running, Throws.InstanceOf<OperationCanceledException>());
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
