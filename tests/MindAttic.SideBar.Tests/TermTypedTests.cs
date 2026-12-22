using System.Text;
using MindAttic.SideBar.CliHost;
using MindAttic.SideBar.Term;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5550: a CliHost says when a person last typed in its CLI and whether that text is unsent, and a host that
/// can't say reads as unknown.</summary>
public sealed class TermTypedTests
{
    private const string Esc = "\u001b";
    private static readonly DateTime Now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

    private static bool Unsent(params string[] frames)
    {
        var draft = new TypedDraft();
        foreach (var f in frames) draft.Feed(Encoding.UTF8.GetBytes(f), Now);
        return draft.Unsent;
    }

    [TestCase(true, "h", "i")]
    [TestCase(false, "h", "i", "\r")]
    [TestCase(true, "h", "i", Esc)]
    [TestCase(false, "h", "i", Esc, Esc)]
    [TestCase(false, "h", "i", Esc + Esc)]
    [TestCase(true, "h", "i", Esc, "x", Esc)]
    [TestCase(true, "h", "i", Esc, Esc + "[D", Esc)]
    [TestCase(false, "h", Esc + "[27;1;27;1;0;1_", Esc + "[27;1;27;0;0;1_", Esc + "[27;1;27;1;0;1_")]
    [TestCase(true, "h", Esc + "[27u")]
    [TestCase(false, Esc)]
    [TestCase(true, Esc, Esc)]
    [TestCase(true, Esc, Esc, "k", "\r", "\r")]
    [TestCase(false, Esc, Esc, "\u0003")]
    [TestCase(false, Esc, Esc, "h", "i", "\r")]
    [TestCase(false, "h", "i", "\u0003")]
    [TestCase(false, "h", "i", "\u0015")]
    [TestCase(false, "h", "i", "\u007f", "\u007f")]
    [TestCase(true, "h", "i", "\u007f")]
    [TestCase(true, "h", "i", Esc + "[D", "\u007f", "\u007f")]
    [TestCase(true, "h", "\\", "\r")]
    [TestCase(true, "h", Esc + "\r")]
    [TestCase(true, Esc + "[200~line one\rline two", "\r" + Esc + "[201~")]
    [TestCase(false, Esc + "[200~line one\rline two" + Esc + "[201~", "\r")]
    [TestCase(true, Esc + "[A")]
    [TestCase(false, Esc + "[C", Esc + "[Z", Esc + "[<35;10;10M")]
    [TestCase(true, Esc + "[72;35;104;1;0;1_", Esc + "[72;35;104;0;0;1_")]
    [TestCase(false, Esc + "[72;35;104;1;0;1_", Esc + "[13;28;13;1;0;1_", Esc + "[13;28;13;0;0;1_")]
    [TestCase(true, Esc + "[72;35;104;1;0;1_", Esc + "[13;28;13;1;16;1_")]
    [TestCase(false, Esc + "[16;42;0;1;16;1_")]
    [TestCase(false, "h", Esc + "[13u")]
    [TestCase(true, "h", Esc + "[13;2u")]
    public void It_is_unsent_until_sent_or_cleared(bool unsent, params string[] frames) => Assert.That(Unsent(frames), Is.EqualTo(unsent));

    [Test]
    public void Two_escapes_too_far_apart_clear_nothing()
    {
        var draft = new TypedDraft();
        draft.Feed("hi\u001b"u8, Now);
        draft.Feed("\u001b"u8, Now + TypedDraft.EscapePair + TimeSpan.FromMilliseconds(1));
        Assert.That(draft.Unsent, Is.True);
        draft.Feed("\u001b"u8, Now + TypedDraft.EscapePair + TimeSpan.FromMilliseconds(2));
        Assert.That(draft.Unsent, Is.False, "the second and third are a pair");
    }

    [Test]
    public void Only_a_persons_viewer_counts_and_send_keys_enter_sends_the_line()
    {
        var policy = new ViewerPolicy();
        policy.Join(1, interactive: true, 80, 24);
        policy.Join(2, interactive: true, 0, 0, person: !TermProtocol.IsSendKeys("PC/send-keys-42"));
        policy.Keys(2, "from the orchestrator"u8, Now);
        Assert.That(policy.Typed, Is.EqualTo(new TermTyped(null, false)));

        policy.Keys(1, "x"u8, Now);
        Assert.That(policy.Typed, Is.EqualTo(new TermTyped(Now, true)));
        policy.Keys(1, "\u001b[<35;10;10M"u8, Now.AddSeconds(5));
        Assert.That(policy.Typed.AtUtc, Is.EqualTo(Now), "the mouse isn't typing");

        policy.Keys(2, "\r"u8, Now.AddSeconds(9));
        policy.Leave(1);
        Assert.That(policy.Typed, Is.EqualTo(new TermTyped(Now, false)));
    }

    [TestCase("PC/send-keys-42", true)]
    [TestCase("send-keys-42", true)]
    [TestCase("PC/attach-42", false)]
    [TestCase("", false)]
    public void A_send_keys_viewer_is_told_by_its_id(string id, bool sendKeys) => Assert.That(TermProtocol.IsSendKeys(id), Is.EqualTo(sendKeys));

    [Test]
    public async Task A_host_answers_and_an_older_one_is_unknown()
    {
        static Task<TermTyped?> Ask(params byte[][] frames) => TermTyped.RequestAsync(new Reply(frames.SelectMany(f => f).ToArray()), "PC/foreman");
        var hello = TermProtocol.Frame(TermFrameKind.Hello, TermProtocol.Hello(3, 80, 24));

        var typed = new TermTyped(Now, true);
        Assert.That(await Ask(hello, TermProtocol.Frame(TermFrameKind.Typed, typed.Payload())), Is.EqualTo(typed));
        Assert.That(TermTyped.Read(new TermTyped(null, false).Payload()), Is.EqualTo(new TermTyped(null, false)));
        Assert.That(await Ask(hello, TermProtocol.Frame(TermFrameKind.Screen, new TermScreenText(false, 80, 24, []).Payload())), Is.Null, "protocol 3 from before it: its screen");
        Assert.That(await Ask(TermProtocol.Frame(TermFrameKind.Hello, TermProtocol.Hello(2, 80, 24))), Is.Null);

        var asked = TermProtocol.ReadViewerHello(TermTyped.Hello("PC/foreman"))!;
        Assert.That((asked.Typed, asked.ScreenText, asked.Interactive), Is.EqualTo((true, true, false)));
    }

    /// <summary>A host's side of the pipe: what it answers; what's written to it is dropped.</summary>
    private sealed class Reply(byte[] frames) : MemoryStream(frames)
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }
}
