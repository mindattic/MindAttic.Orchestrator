using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.Ui.Dashboard.Chats;

/// <summary>One chat as ChatHost's <c>chat.list</c> gives it (docs/electron/protocol.md section 7); <see cref="State"/> is idle,
/// running or waiting.</summary>
public sealed record ChatInfo(string ChatId, string Login, string Cwd, string Title, string State, string? SdkSessionId,
    string? Model, string? PermissionMode);

/// <summary>
/// The chats slice (M.ORCH-T3663): every open chat in ChatHost as a session of kind chat. Whoever talks to ChatHost hands it
/// each <c>chat.list</c> (<see cref="Listed"/>), each event's time (<see cref="Touched"/>) and the loss of ChatHost
/// (<see cref="Lost"/>), which keeps the chats last seen, each marked unavailable.
/// </summary>
public sealed class ChatsModel
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, string> lastActivity = [];
    private IReadOnlyList<ChatInfo> listed = [];

    /// <summary>The slice at <see cref="OrchestratorStatePaths.Chats"/>; ChatHost unavailable until the first list.</summary>
    public UiSliceValue<ChatsSlice> Source { get; } = new(OrchestratorStatePaths.Chats, new ChatsSlice(false, []));

    /// <summary>A chat's status from ChatHost's state: running is busy, waiting (a permission or question) is asking, else idle.</summary>
    public static ChatStatus StatusOf(string state) => state switch
    {
        "running" => ChatStatus.Busy,
        "waiting" => ChatStatus.Asking,
        _ => ChatStatus.Idle,
    };

    /// <summary>ChatHost answered <c>chat.list</c> with <paramref name="chats"/>.</summary>
    public void Listed(IReadOnlyList<ChatInfo> chats)
    {
        lock (gate)
        {
            listed = chats;
            foreach (var gone in lastActivity.Keys.Where(id => chats.All(c => c.ChatId != id)).ToList()) lastActivity.Remove(gone);
        }
        Publish(true);
    }

    /// <summary>An event of <paramref name="chatId"/>'s happened at <paramref name="at"/> (ISO 8601 UTC).</summary>
    public void Touched(string chatId, string at)
    {
        lock (gate) lastActivity[chatId] = at;
        Publish(true);
    }

    /// <summary>ChatHost stopped answering.</summary>
    public void Lost() => Publish(false);

    private void Publish(bool available)
    {
        List<ChatRow> rows;
        lock (gate)
            rows = [.. listed.Select(c => new ChatRow(c.ChatId, c.Login, c.Cwd, c.Title, available ? StatusOf(c.State) : ChatStatus.Unavailable,
                c.Model, c.PermissionMode, null, c.SdkSessionId, lastActivity.GetValueOrDefault(c.ChatId)))];
        var current = Source.Value;
        if (current.Available == available && current.Chats.SequenceEqual(rows)) return;
        Source.Set(new ChatsSlice(available, rows));
    }
}
