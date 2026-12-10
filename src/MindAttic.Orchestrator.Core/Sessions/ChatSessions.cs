using MindAttic.Orchestrator.Ui;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.Sessions;

/// <summary>One chat in ChatHost as an Orchestrator session (M.ORCH-T3663): <see cref="Kind"/> is always <see cref="ChatSessions.Kind"/>,
/// its <see cref="Status"/> busy, asking or idle as a terminal CLI's is.</summary>
public sealed record ChatSession(string ChatId, string Login, string Cwd, string Title, ChatStatus Status, string? SdkSessionId)
{
    public string Kind => ChatSessions.Kind;

    /// <summary>Whether a ticket's prompt can be sent to it now: ChatHost is up and the chat isn't running a turn or asking.</summary>
    public bool Idle => Status == ChatStatus.Idle;
}

/// <summary>
/// The sessions of kind chat (M.ORCH-T3663, M.ORCH-T4679): every chat the chats slice lists, kept as it changes, so presence and
/// /allocate targeting see a chat as they see a terminal CLI. While ChatHost is down the slice marks each chat unavailable and none
/// is a target.
/// </summary>
public sealed class ChatSessions
{
    public const string Kind = "chat";

    private IReadOnlyList<ChatSession> sessions = [];

    /// <summary>Every chat session, unavailable ones included.</summary>
    public IReadOnlyList<ChatSession> All => Volatile.Read(ref sessions);

    /// <summary>Takes <paramref name="slice"/> as the chats there are now.</summary>
    public void Sync(ChatsSlice slice) => Volatile.Write(ref sessions,
        [.. slice.Chats.Select(c => new ChatSession(c.ChatId, c.Login, c.Cwd, c.Title, slice.Available ? c.Status : ChatStatus.Unavailable, c.SdkSessionId))]);

    /// <summary>Keeps in step with <paramref name="source"/> from now on.</summary>
    public void Follow(UiSliceValue<ChatsSlice> source)
    {
        source.Changed += () => Sync(source.Value);
        Sync(source.Value);
    }

    /// <summary>The chat <paramref name="chatId"/>, or null when no chat has that id.</summary>
    public ChatSession? Find(string chatId) => All.FirstOrDefault(c => c.ChatId == chatId);

    /// <summary>The idle chats open in <paramref name="repoPath"/>'s checkout, which a ticket of that repo can be sent to.</summary>
    public IReadOnlyList<ChatSession> Targets(string repoPath) =>
        [.. All.Where(c => c.Idle && SamePath(c.Cwd, repoPath))];

    private static bool SamePath(string a, string b) =>
        a.Length > 0 && b.Length > 0 && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            StringComparison.OrdinalIgnoreCase);
}
