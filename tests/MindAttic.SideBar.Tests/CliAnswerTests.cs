using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>An answer or reply is typed only into what it was written for (M.ORCH-T5571, <see cref="CliAnswer"/>).</summary>
[TestFixture]
public sealed class CliAnswerTests
{
    private const string Rule = "──────────";
    private static readonly string[] Choice = ["Do you want to proceed?", "❯ 1. Yes", "  2. No"];
    private static readonly string[] Box = [Rule, "❯ ", Rule];
    private static readonly TimeSpan Within = TimeSpan.FromSeconds(10);

    private string directory = "";

    [SetUp]
    public void SetUp() => directory = Directory.CreateTempSubdirectory("answered-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(directory, true);

    private static CliKeys Answer(bool yes = true, string? prompt = "q1") => new(false, yes, "", null, prompt);
    private static CliKeys Reply(string? state = TermActivity.Idle, string? prompt = null) => new(true, false, "go on", state, prompt);

    [Test]
    public async Task An_answer_presses_its_key_once_for_the_question_it_names()
    {
        var host = new Host { Screen = Choice };
        var cli = Cli(host, () => Asking("q1"));

        Assert.That((await cli.SendAsync(Answer(), Within, CancellationToken.None)).Outcome, Is.EqualTo(KeysOutcome.Sent));
        await host.TypedAsync("\r");
        var again = await cli.SendAsync(Answer(), Within, CancellationToken.None);

        Assert.That(again, Is.EqualTo(KeysSent.Not("that question was already answered")));
        Assert.That(host.Typed, Is.EqualTo("\r"), "a second press reached nothing");
    }

    [Test]
    public async Task An_answer_to_a_question_that_changed_while_it_was_sent_types_nothing()
    {
        var host = new Host { Screen = Choice };
        var reads = 0;
        var sent = await Cli(host, () => Asking(reads++ == 0 ? "q1" : "q2")).SendAsync(Answer(), Within, CancellationToken.None);

        Assert.That(sent, Is.EqualTo(KeysSent.Not("it asks something else now")));
        Assert.That(host.Typed, Is.Empty);
    }

    [Test]
    public async Task Two_answers_at_once_type_one()
    {
        var host = new Host { Screen = Choice };
        var cli = Cli(host, () => Asking("q1"));
        var both = await Task.WhenAll(cli.SendAsync(Answer(), Within, CancellationToken.None), cli.SendAsync(Answer(false), Within, CancellationToken.None));
        Assert.That(both.Count(s => s.Outcome == KeysOutcome.Sent), Is.EqualTo(1));
    }

    [Test]
    public async Task What_a_person_left_unsent_or_a_host_that_cant_say_stops_it()
    {
        var host = new Host { Screen = Choice, Unsent = true };
        Assert.That((await Cli(host, () => Asking("q1")).SendAsync(Answer(), Within, CancellationToken.None)).Why, Does.Contain("unsent text"));
        host = new Host { Screen = Choice, KnowsTyped = false };
        Assert.That((await Cli(host, () => Asking("q1")).SendAsync(Answer(), Within, CancellationToken.None)).Outcome, Is.EqualTo(KeysOutcome.NotSent));
        Assert.That(host.Typed, Is.Empty);
    }

    [Test]
    public async Task A_host_that_never_answers_is_not_sent_in_the_time_given_and_types_nothing_later()
    {
        var connects = 0;
        var cli = new CliAnswer("s1", async c => { connects++; await Task.Delay(Timeout.Infinite, c); return Stream.Null; }, () => Badge(TermActivity.Asking), _ => Asking("q1"), directory);
        Assert.That((await cli.SendAsync(Answer(), TimeSpan.FromMilliseconds(100), CancellationToken.None)).Outcome, Is.EqualTo(KeysOutcome.NotSent));
        Assert.That(connects, Is.EqualTo(1));
    }

    [Test]
    public void A_reply_never_ends_in_a_choice_and_a_yes_only_takes_the_first()
    {
        var nothing = new TermTyped(null, false);
        Assert.That(CliAnswer.ScreenRefusal(Reply(), nothing, Screen(Choice)), Does.Contain("shows a choice"));
        Assert.That(CliAnswer.ScreenRefusal(Reply(TermActivity.Asking, "q1"), nothing, Screen(Choice)), Does.Contain("shows a choice"));
        Assert.That(CliAnswer.ScreenRefusal(Reply(), nothing, Screen(Box)), Is.Null);
        Assert.That(CliAnswer.ScreenRefusal(Answer(), nothing, Screen(Choice)), Is.Null);
        Assert.That(CliAnswer.ScreenRefusal(Answer(), nothing, Screen(["  1. Yes", "❯ 2. No"])), Does.Contain("first choice"));
        Assert.That(CliAnswer.ScreenRefusal(Answer(false), nothing, Screen(["  1. Yes", "❯ 2. No"])), Is.Null);
        Assert.That(CliAnswer.ScreenRefusal(Answer(false), nothing, Screen(Box)), Is.EqualTo("it shows no question"), "Escape would interrupt its work");
        Assert.That(CliAnswer.ScreenRefusal(Answer(), nothing, Screen(["Working..."])), Is.Not.Null);
        Assert.That(CliAnswer.ScreenRefusal(Answer(), nothing, null), Is.Not.Null);
        Assert.That(CliAnswer.ScreenRefusal(Answer(), null, Screen(Choice)), Is.Not.Null);
    }

    [Test]
    public void A_reply_goes_only_to_the_state_it_was_written_for()
    {
        string? Why(CliKeys keys, string activity, SessionTurn? turn) =>
            new CliAnswer("s1", _ => throw new IOException(), () => Badge(activity), _ => turn, directory).StateRefusal(keys);
        Assert.That(Why(Reply(), TermActivity.Idle, new(false, false, null, null)), Is.Null);
        Assert.That(Why(Reply(), TermActivity.Asking, Asking("q1")), Is.EqualTo("it started asking something"));
        Assert.That(Why(Reply(), TermActivity.Busy, new(true, false, null, null)), Is.EqualTo("it isn't idle any more"));
        Assert.That(Why(Reply(TermActivity.Asking, "q1"), TermActivity.Idle, new(false, false, null, null)), Is.EqualTo("it isn't asking any more"));
        Assert.That(Why(Reply(TermActivity.Asking), TermActivity.Asking, Asking("q1")), Does.Contain("which question"));
        Assert.That(Why(Reply(null), TermActivity.Idle, new(false, false, null, null)), Does.Contain("older"));
        Assert.That(Why(Answer(), TermActivity.Asking, null), Is.EqualTo("its session's state can't be read"));
    }

    [Test]
    public void The_same_words_asked_again_are_another_question()
    {
        static string Id(string at, string text) => AskedPrompt.Of("s", JsonDocument.Parse($$"""{"asking":"{{at}}","asking_text":"{{text}}"}""").RootElement).Id;
        Assert.That(Id("2026-12-22T10:00:00Z", "Use Bash?"), Is.EqualTo(Id("2026-12-22T10:00:00Z", "Use Bash?")));
        Assert.That(Id("2026-12-22T10:00:00Z", "Use Bash?"), Is.Not.EqualTo(Id("2026-12-22T10:00:05Z", "Use Bash?")));
        Assert.That(Id("2026-12-22T10:00:00Z", "Use Bash?"), Is.Not.EqualTo(Id("2026-12-22T10:00:00Z", "Use Edit?")));
    }

    [Test]
    public async Task A_question_takes_no_keys_once_a_person_has_typed_since_it_asked()
    {
        var host = new Host { Screen = Choice, TypedAt = Asked.AddSeconds(3) };
        var sent = await Cli(host, () => Asking("q1")).SendAsync(Answer(), Within, CancellationToken.None);

        Assert.That(sent.Why, Does.Contain("typed in it since it asked"));
        Assert.That(host.Typed, Is.Empty);
        Assert.That(CliAnswer.PromptRefusal(Answer(), new(Asked.AddSeconds(-3), false), Screen(Choice), Asking("q1")), Is.Null);
        Assert.That(CliAnswer.PromptRefusal(Answer(), new(null, false), Screen(Choice), Asking("q1") with { AskedUtc = null }), Does.Contain("isn't known"));
    }

    [Test]
    public void An_answer_goes_only_to_the_prompt_on_the_screen()
    {
        static SessionTurn Permission(string tool) => Asking("q1") with { AskingText = "Claude needs your permission to use " + tool };
        var edit = Screen([Rule, " Edit file", " a.cs", " Do you want to proceed?", " ❯ 1. Yes", "   2. No"]);
        Assert.That(ShownPrompt.Refusal(Permission("Bash"), edit), Does.Contain("other than"));
        Assert.That(ShownPrompt.Refusal(Permission("Write"), edit), Is.Null);
        Assert.That(ShownPrompt.Refusal(Permission("mcp__x__y"), edit), Is.Null, "a tool whose dialog isn't known can't be compared");
        var asked = Asking("q1") with { Questions = ["Which drive should the build use?"] };
        Assert.That(ShownPrompt.Refusal(asked, edit), Does.Contain("other than"));
        Assert.That(ShownPrompt.Refusal(asked, Screen([Rule, " Which drive should the", " build use?", "❯ 1. D:", "  2. R:"])), Is.Null, "wrapped");
    }

    [Test]
    public async Task Each_of_several_questions_takes_one_answer()
    {
        SessionTurn turn = Asking("q1") with { Questions = ["Which drive?", "Which branch?"] };
        var first = new Host { Screen = [Rule, "Which drive?", "❯ 1. D:", "  2. R:"] };
        var second = new Host { Screen = [Rule, "Which branch?", "❯ 1. main", "  2. other"] };

        Assert.That((await Cli(first, () => turn).SendAsync(Answer(), Within, CancellationToken.None)).Outcome, Is.EqualTo(KeysOutcome.Sent));
        Assert.That((await Cli(first, () => turn).SendAsync(Answer(), Within, CancellationToken.None)).Why, Is.EqualTo("that question was already answered"));
        Assert.That((await Cli(second, () => turn).SendAsync(Answer(), Within, CancellationToken.None)).Outcome, Is.EqualTo(KeysOutcome.Sent));
        Assert.That((await Cli(first, () => turn).SendAsync(Answer(), Within, CancellationToken.None)).Why, Is.EqualTo("that question was already answered"));
        Assert.That(ShownPrompt.Part(turn, Screen([Rule, "● Which drive? → D:", "❯ 1. Submit answers", "  2. Cancel"])), Is.EqualTo("#submit"));
    }

    [Test]
    public void Keys_given_up_on_before_the_first_is_written_are_never_marked_writing()
    {
        var host = new Host();
        using var stop = new CancellationTokenSource();
        var writing = false;
        Assert.That(async () => await TermSendKeys.SendAsync(host.ConnectAsync, "go on", null, stop.Token,
            _ => { stop.Cancel(); return Task.FromResult(true); }, () => writing = true), Throws.InstanceOf<OperationCanceledException>());
        Assert.That((writing, host.Typed), Is.EqualTo((false, "")));
    }

    private static TermActivityEntry Badge(string activity) => new(activity, 0) { SessionId = "claude-1" };
    private static TermScreenText Screen(string[] lines) => new(false, 80, 24, lines);
    private static readonly DateTime Asked = new(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
    private static SessionTurn Asking(string prompt) => new(true, true, null, prompt, Asked);
    private CliAnswer Cli(Host host, Func<SessionTurn?> turn) => new("s1", host.ConnectAsync, () => Badge(TermActivity.Asking), _ => turn(), directory);

    /// <summary>A CLI's host in memory: answers a typed or a screen request, and takes an attached viewer's keys.</summary>
    private sealed class Host
    {
        private readonly StringBuilder typed = new();
        public string[] Screen { get; init; } = [];
        public bool Unsent { get; init; }
        public DateTime? TypedAt { get; init; }
        public bool KnowsTyped { get; init; } = true;
        public string Typed { get { lock (typed) return typed.ToString(); } }

        public Task<Stream> ConnectAsync(CancellationToken ct)
        {
            var (there, back) = (new Pipe(), new Pipe());
            _ = ServeAsync(there.Reader.AsStream(), back.Writer.AsStream());
            return Task.FromResult<Stream>(new Joined(back.Reader.AsStream(), there.Writer.AsStream()));
        }

        public async Task TypedAsync(string keys)
        {
            for (var i = 0; i < 100 && Typed != keys; i++) await Task.Delay(20);
            Assert.That(Typed, Is.EqualTo(keys));
        }

        private async Task ServeAsync(Stream input, Stream output)
        {
            await using (input)
            await using (output)
            {
                try
                {
                    var (_, hello) = await TermProtocol.ReadFrameAsync(input, CancellationToken.None);
                    var flags = (TermHelloFlags)hello[6];
                    async Task Say(TermFrameKind kind, byte[] payload) { await output.WriteAsync(TermProtocol.Frame(kind, payload)); await output.FlushAsync(); }
                    if (flags.HasFlag(TermHelloFlags.Typed) || flags.HasFlag(TermHelloFlags.ScreenText))
                    {
                        await Say(TermFrameKind.Hello, TermProtocol.Hello(TermProtocol.ScreenTextVersion, 80, 24, interactive: false, "host"));
                        if (!flags.HasFlag(TermHelloFlags.Typed)) await Say(TermFrameKind.Screen, new TermScreenText(true, 80, 24, Screen).Payload());
                        else if (KnowsTyped) await Say(TermFrameKind.Typed, new TermTyped(TypedAt, Unsent).Payload());
                        return;
                    }
                    await Say(TermFrameKind.Live, []);
                    while (true)
                    {
                        var (kind, payload) = await TermProtocol.ReadFrameAsync(input, CancellationToken.None);
                        if (kind == TermFrameKind.Input) lock (typed) typed.Append(Encoding.UTF8.GetString(payload));
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
            }
        }
    }

    /// <summary>One stream that reads one and writes another; disposing it ends both.</summary>
    private sealed class Joined(Stream input, Stream output) : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => input.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => input.ReadAsync(buffer, ct);
        public override void Write(byte[] buffer, int offset, int count) => output.Write(buffer, offset, count);
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) { await output.WriteAsync(buffer, ct); await output.FlushAsync(ct); }
        public override void Flush() => output.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) { input.Dispose(); output.Dispose(); } base.Dispose(disposing); }
    }
}
