using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard.Chats;

namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>
/// The team wall's chat tiles (M.ORCH-T4073): a watched tab that is a chat in the chats slice is read as the last lines of its
/// own assistant text, from ChatHost's <c>chat.history</c> (docs/electron/protocol.md section 7), and is asking while the chat
/// waits on a permission or a question. A chat is asked for its history again only once the chats slice shows a newer event
/// than the last read saw. Its text is never logged.
/// </summary>
public sealed class WallChats(ChatsModel chats, Func<string, int, CancellationToken, Task<JsonNode?>> history)
{
    /// <summary>How many of a chat's newest transcript records one read asks for.</summary>
    public const int HistoryLimit = 200;

    /// <summary>How many lines a chat tile holds at most.</summary>
    public const int MaxLines = 40;

    private readonly Lock gate = new();
    private readonly Dictionary<string, (string? At, IReadOnlyList<string> Lines)> read = new(StringComparer.OrdinalIgnoreCase);

    /// <summary><paramref name="tabId"/>'s tile text when it names a chat in the chats slice; null for any other tab, or when
    /// ChatHost can't give its history.</summary>
    public async Task<TermScreenText?> ReadAsync(string tabId, CancellationToken ct)
    {
        if (chats.Source.Value.Chats.FirstOrDefault(c => string.Equals(c.ChatId, tabId, StringComparison.OrdinalIgnoreCase)) is not { } chat)
            return null;
        var asking = chat.Status == ChatStatus.Asking;
        lock (gate)
            if (read.TryGetValue(chat.ChatId, out var last) && last.At == chat.LastActivityAt) return Tile(asking, last.Lines);
        JsonNode? answer;
        try
        {
            answer = await history(chat.ChatId, HistoryLimit, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
        var lines = LastAssistantLines(answer, MaxLines);
        lock (gate)
        {
            foreach (var gone in read.Keys.Where(id => chats.Source.Value.Chats.All(c => !string.Equals(c.ChatId, id, StringComparison.OrdinalIgnoreCase))).ToList())
                read.Remove(gone);
            read[chat.ChatId] = (chat.LastActivityAt, lines);
        }
        return Tile(asking, lines);
    }

    /// <summary>The last <paramref name="max"/> lines of the chat's own assistant text in a <c>chat.history</c> answer: its
    /// <c>text.block</c> records that belong to no subagent's tool call, oldest first, each block's trailing blank lines
    /// dropped.</summary>
    public static IReadOnlyList<string> LastAssistantLines(JsonNode? history, int max)
    {
        if (history?["events"] is not JsonArray events) return [];
        List<string> lines = [];
        foreach (var record in events.OfType<JsonObject>())
        {
            if (record["kind"]?.GetValue<string>() != "text.block" || record["parentToolUseId"] is JsonValue) continue;
            if (record["text"]?.GetValue<string>() is not { Length: > 0 } text) continue;
            var block = TermScreenText.Trim(text.Replace("\r\n", "\n").Split('\n'));
            if (block.Count == 0) continue;
            if (lines.Count > 0) lines.Add("");
            lines.AddRange(block);
        }
        return lines.Count <= max ? lines : lines.GetRange(lines.Count - max, max);
    }

    private static TermScreenText Tile(bool asking, IReadOnlyList<string> lines) =>
        new(asking, 0, (ushort)Math.Min(lines.Count, ushort.MaxValue), lines);
}
