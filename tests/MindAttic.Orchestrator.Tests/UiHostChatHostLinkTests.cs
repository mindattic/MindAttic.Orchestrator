using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using MindAttic.Orchestrator.Chats;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard.Chats;
using MindAttic.Orchestrator.UiHost.Chats;
using MindAttic.Tickets.Log;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// UiHost's ChatHostLink (M.ORCH-T3663, M.ORCH-T4683): the chats slice ChatsModel publishes, and the link against a fake ChatHost
/// that answers session.hello, chat.list, chat.subscribe and chat.send.
/// </summary>
public sealed class UiHostChatHostLinkTests
{
    private static ChatInfo Chat(string id, string state = "idle") => new(id, "ann@x.com", @"D:\Repo", $"Chat {id}", state, null, null, null);

    [TestCase("running", ChatStatus.Busy)]
    [TestCase("waiting", ChatStatus.Asking)]
    [TestCase("idle", ChatStatus.Idle)]
    [TestCase("", ChatStatus.Idle)]
    [TestCase("something-new", ChatStatus.Idle)]
    public void A_chats_state_maps_to_its_status(string state, ChatStatus status) =>
        Assert.That(ChatsModel.StatusOf(state), Is.EqualTo(status));

    [Test]
    public void The_slice_publishes_on_listed_touched_and_lost()
    {
        var chats = new ChatsModel();
        var changes = 0;
        chats.Source.Changed += () => changes++;
        Assert.That(chats.Source.Value.Available, Is.False);

        chats.Listed([Chat("c-1", "running"), Chat("c-2", "waiting")]);
        Assert.That(changes, Is.EqualTo(1));
        Assert.That(chats.Source.Value.Available, Is.True);
        Assert.That(chats.Source.Value.Chats.Select(c => (c.ChatId, c.Status)),
            Is.EqualTo(new[] { ("c-1", ChatStatus.Busy), ("c-2", ChatStatus.Asking) }));

        chats.Touched("c-2", "2026-12-10T12:00:00Z");
        Assert.That(changes, Is.EqualTo(2));
        Assert.That(chats.Source.Value.Chats[1].LastActivityAt, Is.EqualTo("2026-12-10T12:00:00Z"));

        chats.Lost();
        Assert.That(changes, Is.EqualTo(3));
        Assert.That(chats.Source.Value.Available, Is.False);
        Assert.That(chats.Source.Value.Chats.Select(c => (c.ChatId, c.Status)),
            Is.EqualTo(new[] { ("c-1", ChatStatus.Unavailable), ("c-2", ChatStatus.Unavailable) }));
        Assert.That(chats.Source.Value.Chats[1].LastActivityAt, Is.EqualTo("2026-12-10T12:00:00Z"));

        chats.Lost();
        Assert.That(changes, Is.EqualTo(3), "an unchanged slice isn't published again");
    }

    [Test]
    public async Task Hello_carries_the_token_protocol_client_role_and_events_capability()
    {
        var host = new FakeChatHost();
        await using var run = await Run(host);

        await Until(() => host.Sent("session.hello").Any());

        var hello = host.Sent("session.hello").Single();
        Assert.That(hello["token"]!.GetValue<string>(), Is.EqualTo(FakeChatHost.Token));
        Assert.That(hello["protocolVersion"]!.GetValue<int>(), Is.EqualTo(1));
        Assert.That(hello["client"]!.GetValue<string>(), Is.EqualTo("MindAttic.Orchestrator.UiHost"));
        Assert.That(hello["role"]!.GetValue<string>(), Is.EqualTo("uihost"));
        Assert.That(hello["capabilities"]!.AsArray().Select(c => c!.GetValue<string>()), Is.EqualTo(new[] { "events" }));
    }

    [Test]
    public async Task Chat_list_feeds_the_slice_and_each_chat_is_subscribed_once_new_ones_too()
    {
        var host = new FakeChatHost();
        host.SetChats(Chat("c-1", "running"));
        await using var run = await Run(host);

        await Until(() => run.Chats.Source.Value.Available && host.Sent("chat.subscribe").Any());
        Assert.That(run.Chats.Source.Value.Chats.Single().Status, Is.EqualTo(ChatStatus.Busy));

        host.SetChats(Chat("c-1", "running"), Chat("c-2"));
        host.Event("c-1", "2026-12-10T12:00:00Z");
        await Until(() => host.Sent("chat.subscribe").Count() == 2 && run.Chats.Source.Value.Chats.Count == 2);
        host.Event("c-2", "2026-12-10T12:00:01Z");
        await Until(() => host.Sent("chat.list").Count() >= 3);

        Assert.That(host.Sent("chat.subscribe").Select(p => p["chatId"]!.GetValue<string>()), Is.EqualTo(new[] { "c-1", "c-2" }));
    }

    [Test]
    public async Task A_chat_event_touches_its_last_activity_and_lists_again()
    {
        var host = new FakeChatHost();
        host.SetChats(Chat("c-1"));
        await using var run = await Run(host);
        await Until(() => run.Chats.Source.Value.Available);
        var lists = host.Sent("chat.list").Count();

        host.Event("c-1", "2026-12-10T12:00:00Z");

        await Until(() => host.Sent("chat.list").Count() > lists);
        Assert.That(run.Chats.Source.Value.Chats.Single().LastActivityAt, Is.EqualTo("2026-12-10T12:00:00Z"));
    }

    [Test]
    public async Task A_close_marks_the_chats_unavailable_and_reconnects_with_doubling_backoff()
    {
        var host = new FakeChatHost { FailAfter = 1 };
        host.SetChats(Chat("c-1"));
        var min = TimeSpan.FromMilliseconds(40);
        var max = TimeSpan.FromMilliseconds(160);
        await using var run = await Run(host, min, max);
        await Until(() => run.Chats.Source.Value.Available);

        host.Close();

        await Until(() => !run.Chats.Source.Value.Available);
        Assert.That(run.Chats.Source.Value.Chats.Single().Status, Is.EqualTo(ChatStatus.Unavailable));
        await Until(() => host.Attempts.Count >= 5);
        var at = host.Attempts.ToArray();
        var gaps = at.Zip(at.Skip(1), (a, b) => b - a).ToArray();
        Assert.That(gaps[0], Is.GreaterThanOrEqualTo(min - Slack), "after a connection that said hello, the wait starts at the minimum");
        Assert.That(gaps[1], Is.GreaterThanOrEqualTo(min * 2 - Slack), "each failure doubles the wait");
        Assert.That(gaps[2], Is.GreaterThanOrEqualTo(max - Slack));
        Assert.That(gaps[3], Is.LessThan(max * 2), "the wait stops at the maximum");
    }

    [Test]
    public async Task SendAsync_sends_chat_send_and_answers_the_message_id()
    {
        var host = new FakeChatHost();
        await using var run = await Run(host);
        await Until(() => run.Chats.Source.Value.Available);

        var messageId = await run.Link.SendAsync("c-1", "hello there");

        Assert.That(messageId, Is.EqualTo("m-1"));
        var send = host.Sent("chat.send").Single();
        Assert.That(send["chatId"]!.GetValue<string>(), Is.EqualTo("c-1"));
        Assert.That(send["text"]!.GetValue<string>(), Is.EqualTo("hello there"));
    }

    [Test]
    public void SendAsync_without_ChatHost_throws()
    {
        var link = new ChatHostLink(new FakeChatHost(), new ChatsModel(), () => Options(), NullLogger<ChatHostLink>.Instance);
        Assert.ThrowsAsync<InvalidOperationException>(() => link.SendAsync("c-1", "hi"));
    }

    [Test]
    public async Task Each_listed_chat_is_a_session_of_kind_chat_and_an_idle_one_in_the_repo_is_a_target()
    {
        var host = new FakeChatHost();
        host.SetChats(Chat("c-1"), Chat("c-2", "running"));
        await using var run = await Run(host);
        var sessions = new ChatSessions();
        sessions.Follow(run.Chats.Source);
        await Until(() => sessions.All.Count == 2);

        Assert.That(sessions.All.Select(s => s.Kind), Is.All.EqualTo(ChatSessions.Kind));
        Assert.That(sessions.Targets(@"D:\Repo\").Select(s => s.ChatId), Is.EqualTo(new[] { "c-1" }));
        Assert.That(sessions.Targets(@"D:\Other"), Is.Empty);

        host.Close();
        await Until(() => !run.Chats.Source.Value.Available);
        Assert.That(sessions.Targets(@"D:\Repo"), Is.Empty, "no chat is a target while ChatHost is down");
    }

    [Test]
    public async Task Dispatch_to_a_chat_sends_the_ticket_prompt_with_chat_send_and_claims_it()
    {
        var dir = Path.Combine(Path.GetTempPath(), "orch-chat-dispatch-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new JsonStore(Path.Combine(dir, "store"));
            var host = new FakeChatHost();
            host.SetChats(Chat("c-1"));
            await using var run = await Run(host);
            var sessions = new ChatSessions();
            sessions.Follow(run.Chats.Source);
            await Until(() => sessions.Find("c-1") is { Idle: true });
            var item = new QueueItem("Repo", Path.Combine(dir, "Repo"), new Ticket("R-T1", "2026-12-10", "chore", "open", "a chat ticket", ""), 0, null, false);

            var result = await new ChatDispatch(store, run.Link.SendAsync).DispatchAsync(item, sessions.Find("c-1")!);

            Assert.That(result.Ok, Is.True, result.Message);
            var send = host.Sent("chat.send").Single();
            Assert.That(send["chatId"]!.GetValue<string>(), Is.EqualTo("c-1"));
            Assert.That(send["text"]!.GetValue<string>(), Is.EqualTo(Scheduler.PromptFor(item)));
            var claim = store.LoadAssignments().Single();
            Assert.That((claim.TicketId, claim.CliSession, claim.Account), Is.EqualTo(("R-T1", "c-1", "ann@x.com")));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Test]
    public async Task Dispatch_to_a_chat_without_ChatHost_rolls_its_claim_back()
    {
        var dir = Path.Combine(Path.GetTempPath(), "orch-chat-dispatch-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new JsonStore(Path.Combine(dir, "store"));
            var link = new ChatHostLink(new FakeChatHost(), new ChatsModel(), () => Options(), NullLogger<ChatHostLink>.Instance);
            var chat = new ChatSession("c-1", "ann@x.com", Path.Combine(dir, "Repo"), "Chat c-1", ChatStatus.Idle, null);
            var item = new QueueItem("Repo", Path.Combine(dir, "Repo"), new Ticket("R-T1", "2026-12-10", "chore", "open", "a chat ticket", ""), 0, null, false);

            var result = await new ChatDispatch(store, link.SendAsync).DispatchAsync(item, chat);

            Assert.That(result.Ok, Is.False);
            Assert.That(store.LoadAssignments(), Is.Empty);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    private static readonly TimeSpan Slack = TimeSpan.FromMilliseconds(20);

    private static ChatHostLinkOptions Options(TimeSpan? min = null, TimeSpan? max = null) =>
        new(min ?? TimeSpan.FromMilliseconds(50), max ?? TimeSpan.FromMilliseconds(200), TimeSpan.FromMinutes(10));

    private static async Task<Running> Run(FakeChatHost host, TimeSpan? min = null, TimeSpan? max = null)
    {
        var chats = new ChatsModel();
        var link = new ChatHostLink(host, chats, () => Options(min, max), NullLogger<ChatHostLink>.Instance);
        await link.StartAsync(CancellationToken.None);
        return new Running(link, chats);
    }

    private static async Task Until(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(10)) Assert.Fail("Timed out waiting for the link.");
            await Task.Delay(10);
        }
    }

    private sealed record Running(ChatHostLink Link, ChatsModel Chats) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Link.StopAsync(CancellationToken.None);
            Link.Dispose();
        }
    }

    /// <summary>A ChatHost that answers every call at once; <see cref="FailAfter"/> connections in, it stops being reachable.</summary>
    private sealed class FakeChatHost : IChatHostConnector
    {
        public const string Token = "launch-token";

        private readonly ConcurrentQueue<(string Method, JsonObject Params)> sent = new();
        private readonly Lock gate = new();
        private List<ChatInfo> chats = [];
        private FakeChannel? open;

        public int? FailAfter { get; init; }
        public ConcurrentQueue<TimeSpan> Attempts { get; } = new();
        private readonly Stopwatch clock = Stopwatch.StartNew();

        public IEnumerable<JsonObject> Sent(string method) => sent.Where(s => s.Method == method).Select(s => s.Params);

        public void SetChats(params ChatInfo[] next)
        {
            lock (gate) chats = [.. next];
        }

        public void Event(string chatId, string at) =>
            open!.Push(new JsonObject
            {
                ["jsonrpc"] = "2.0", ["method"] = "event.chat.event",
                ["params"] = new JsonObject { ["chatId"] = chatId, ["seq"] = 1, ["at"] = at, ["event"] = new JsonObject() },
            });

        public void Close() => open!.Close();

        public Task<(IChatHostChannel Channel, string Token)> ConnectAsync(CancellationToken cancel)
        {
            Attempts.Enqueue(clock.Elapsed);
            if (Attempts.Count > FailAfter) throw new IOException("ChatHost isn't running.");
            open = new FakeChannel(this);
            return Task.FromResult<(IChatHostChannel, string)>((open, Token));
        }

        private JsonNode? Answer(string method, JsonObject parameters)
        {
            sent.Enqueue((method, parameters));
            return method switch
            {
                "chat.list" => Listed(),
                "chat.send" => new JsonObject { ["messageId"] = "m-1" },
                _ => new JsonObject(),
            };
        }

        private JsonArray Listed()
        {
            lock (gate)
                return new JsonArray([.. chats.Select(c => (JsonNode)new JsonObject
                {
                    ["chatId"] = c.ChatId, ["login"] = c.Login, ["cwd"] = c.Cwd, ["title"] = c.Title, ["state"] = c.State,
                })]);
        }

        private sealed class FakeChannel(FakeChatHost host) : IChatHostChannel
        {
            private readonly Channel<string> incoming = Channel.CreateUnbounded<string>();

            public void Push(JsonObject frame) => incoming.Writer.TryWrite(frame.ToJsonString());

            public void Close() => incoming.Writer.TryComplete();

            public Task SendAsync(string text, CancellationToken cancel)
            {
                var frame = JsonNode.Parse(text)!.AsObject();
                var result = host.Answer(frame["method"]!.GetValue<string>(), frame["params"]!.DeepClone().AsObject());
                Push(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = frame["id"]!.GetValue<long>(), ["result"] = result });
                return Task.CompletedTask;
            }

            public async Task<string?> ReceiveAsync(CancellationToken cancel) =>
                await incoming.Reader.WaitToReadAsync(cancel) && incoming.Reader.TryRead(out var text) ? text : null;

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
