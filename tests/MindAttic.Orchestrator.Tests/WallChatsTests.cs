using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Chats;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The team wall's chat tiles (M.ORCH-T4073): a watched chat's tile is the last lines of its own assistant text from a
/// <c>chat.history</c> answer, asking while it waits, and ChatHost is asked again only after a newer event.</summary>
public sealed class WallChatsTests
{
    private const string Fixture = """
        {
          "events": [
            { "chatId": "c1", "seq": 1, "at": "2026-12-10T10:00:00Z", "kind": "turn.start", "turnId": "t1", "userMessageId": "m1" },
            { "chatId": "c1", "seq": 4, "at": "2026-12-10T10:00:01Z", "kind": "thinking.block", "blockId": "b1", "text": "hidden thought", "parentToolUseId": null },
            { "chatId": "c1", "seq": 7, "at": "2026-12-10T10:00:02Z", "kind": "text.block", "blockId": "b2", "text": "First reply line\r\nSecond reply line\n\n", "parentToolUseId": null },
            { "chatId": "c1", "seq": 8, "at": "2026-12-10T10:00:03Z", "kind": "tool.use", "toolUseId": "u1", "name": "Task", "input": {} },
            { "chatId": "c1", "seq": 11, "at": "2026-12-10T10:00:04Z", "kind": "text.block", "blockId": "b3", "text": "subagent text", "parentToolUseId": "u1" },
            { "chatId": "c1", "seq": 12, "at": "2026-12-10T10:00:05Z", "kind": "tool.result", "toolUseId": "u1", "content": "tool output", "isError": false, "truncated": false },
            { "chatId": "c1", "seq": 15, "at": "2026-12-10T10:00:06Z", "kind": "text.block", "blockId": "b4", "text": "Done.   ", "parentToolUseId": null },
            { "chatId": "c1", "seq": 16, "at": "2026-12-10T10:00:07Z", "kind": "turn.end", "turnId": "t1" }
          ],
          "hasMore": false
        }
        """;

    private readonly ChatsModel chats = new();
    private readonly List<string> asked = [];

    private WallChats Reader(string fixture = Fixture) => new(chats, (chatId, limit, _) =>
    {
        asked.Add(chatId);
        Assert.That(limit, Is.EqualTo(WallChats.HistoryLimit));
        return Task.FromResult(JsonNode.Parse(fixture));
    });

    private void List(string state = "idle") =>
        chats.Listed([new ChatInfo("c1", "a@b.c", @"D:\Repo", "Chat", state, null, null, null)]);

    [Test]
    public void The_lines_are_the_chats_own_assistant_text()
    {
        Assert.That(WallChats.LastAssistantLines(JsonNode.Parse(Fixture), 40),
            Is.EqualTo(new[] { "First reply line", "Second reply line", "", "Done." }));
    }

    [Test]
    public void Only_the_last_lines_are_kept()
    {
        Assert.That(WallChats.LastAssistantLines(JsonNode.Parse(Fixture), 2), Is.EqualTo(new[] { "", "Done." }));
    }

    [Test]
    public void A_history_with_no_reply_has_no_lines()
    {
        Assert.That(WallChats.LastAssistantLines(JsonNode.Parse("""{ "events": [], "hasMore": false }"""), 40), Is.Empty);
        Assert.That(WallChats.LastAssistantLines(null, 40), Is.Empty);
    }

    [Test]
    public async Task A_tab_that_is_no_chat_is_not_read()
    {
        List();
        Assert.That(await Reader().ReadAsync("terminal-tab", default), Is.Null);
        Assert.That(asked, Is.Empty);
    }

    [Test]
    public async Task A_waiting_chat_is_asking()
    {
        List("waiting");
        var tile = await Reader().ReadAsync("c1", default);
        Assert.That(tile!.Asking, Is.True);
        Assert.That(tile.Lines[^1], Is.EqualTo("Done."));
    }

    [Test]
    public async Task History_is_asked_again_only_after_a_newer_event()
    {
        List();
        var reader = Reader();
        await reader.ReadAsync("c1", default);
        await reader.ReadAsync("c1", default);
        Assert.That(asked, Has.Count.EqualTo(1));

        chats.Touched("c1", "2026-12-10T10:01:00Z");
        await reader.ReadAsync("c1", default);
        Assert.That(asked, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task A_chathost_that_cannot_answer_gives_no_tile()
    {
        List();
        var reader = new WallChats(chats, (_, _, _) => throw new InvalidOperationException("ChatHost isn't connected."));
        Assert.That(await reader.ReadAsync("c1", default), Is.Null);
    }

    [Test]
    public async Task The_wall_shows_a_chat_tile_beside_a_terminal_tile()
    {
        List();
        var wall = new WallModel(new Inline(), () => 4,
            (id, _) => Task.FromResult(id == "t1" ? new TermScreenText(false, 80, 24, ["$ dotnet build"]) : null), timed: false)
        {
            Chats = Reader(),
        };
        wall.Watch(["t1", "c1"]);
        await wall.TickAsync(new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc));

        var tiles = wall.Source.Value.Tiles;
        Assert.That(tiles.Select(t => t.TabId), Is.EqualTo(new[] { "t1", "c1" }));
        Assert.That(tiles[1].Lines, Is.EqualTo(new[] { "First reply line", "Second reply line", "", "Done." }));
    }

    private sealed class Inline : IUiScheduler
    {
        public void Post(Action work) => work();

        public void PostIdle(Action work) => work();
    }
}
