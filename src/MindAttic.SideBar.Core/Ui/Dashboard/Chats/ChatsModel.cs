using MindAttic.SideBar.Ui.Contract;

namespace MindAttic.SideBar.Ui.Dashboard.Chats;

/// <summary>One chat as ChatHost's <c>chat.list</c> gives it (docs/electron/protocol.md section 7); <see cref="State"/> is idle,
/// running or waiting; <see cref="Provider"/> is the engine it runs, null for Claude.</summary>
public sealed record ChatInfo(string ChatId, string Login, string Cwd, string Title, string State, string? SdkSessionId,
    string? Model, string? PermissionMode, string? Provider = null);

/// <summary>
/// The chats slice (M.ORCH-T3663): every open chat in ChatHost as a session of kind chat. Whoever talks to ChatHost hands it
/// each <c>chat.list</c> (<see cref="Listed"/>), each event's time (<see cref="Touched"/>) and the loss of ChatHost
/// (<see cref="Lost"/>), which keeps the chats last seen, each marked unavailable.
/// </summary>
public sealed class ChatsModel
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, string> lastActivity = [];
    private readonly Dictionary<string, DateTime> redundantSince = [];
    private readonly Dictionary<string, DateTime> firstSeen = [];
    private IReadOnlyList<ChatInfo> listed = [];
    /// <summary>The chats of the other chat hosts SideBar links to (M.ORCH-T5529: ClaudeCliLite), by host, each with whether it
    /// answers. They follow ChatHost's in the slice; <see cref="Stale"/> never sweeps them (each host manages its own).</summary>
    private readonly SortedDictionary<string, (IReadOnlyList<ChatInfo> Chats, bool Available)> others = new(StringComparer.Ordinal);
    private bool primaryAvailable;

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
            primaryAvailable = true;
            ForgetGone();
        }
        Publish();
    }

    /// <summary>Another chat host, <paramref name="host"/>, answered <c>chat.list</c> with <paramref name="chats"/> (M.ORCH-T5529).</summary>
    public void Listed(string host, IReadOnlyList<ChatInfo> chats)
    {
        lock (gate)
        {
            others[host] = (chats, true);
            ForgetGone();
        }
        Publish();
    }

    /// <summary>Another chat host, <paramref name="host"/>, stopped answering: its chats show unavailable until it lists again.</summary>
    public void Lost(string host)
    {
        lock (gate)
        {
            if (!others.TryGetValue(host, out var was)) return;
            others[host] = (was.Chats, false);
        }
        Publish();
    }

    /// <summary>Drops the activity of chats no host lists any more. Called under <see cref="gate"/>.</summary>
    private void ForgetGone()
    {
        foreach (var gone in lastActivity.Keys.Where(id => listed.All(c => c.ChatId != id) && others.Values.All(o => o.Chats.All(c => c.ChatId != id))).ToList())
            lastActivity.Remove(gone);
    }

    /// <summary>An event of <paramref name="chatId"/>'s happened at <paramref name="at"/> (ISO 8601 UTC).</summary>
    public void Touched(string chatId, string at)
    {
        lock (gate) lastActivity[chatId] = at;
        Publish();
    }

    /// <summary>ChatHost already held an event of <paramref name="chatId"/>'s at <paramref name="at"/> (ISO 8601 UTC), as its
    /// <c>chat.subscribe</c> answer gives them: kept unless a newer one is known.</summary>
    public void Seen(string chatId, string at)
    {
        lock (gate)
        {
            if (ChatSweep.At(lastActivity.GetValueOrDefault(chatId)) >= ChatSweep.At(at)) return;
            lastActivity[chatId] = at;
        }
        Publish();
    }

    /// <summary>The chats of the last <see cref="Listed"/> to close now (<see cref="ChatSweep"/>), each with why: idle twins of another
    /// open chat over the same Claude session, redundant for <paramref name="grace"/> (M.ORCH-T5146), and idle chats with nothing
    /// sent or done in them for <paramref name="idleAfter"/> (M.ORCH-T5215). Call it only right after a <see cref="Listed"/>, so it
    /// never acts on a list ChatHost didn't just give. The safety net behind <see cref="CliToChat"/>'s reuse of a session's open chat
    /// (M.ORCH-T5151), which keeps twins from being made.</summary>
    public IReadOnlyList<(string ChatId, string Reason)> Stale(DateTime nowUtc, TimeSpan grace, TimeSpan idleAfter = default)
    {
        lock (gate)
        {
            foreach (var gone in firstSeen.Keys.Where(id => listed.All(c => c.ChatId != id)).ToList()) firstSeen.Remove(gone);
            foreach (var chat in listed) firstSeen.TryAdd(chat.ChatId, nowUtc);
            var redundant = ChatSweep.Redundant(listed, lastActivity);
            var stale = ChatSweep.Due(redundant, redundantSince, nowUtc, grace).Select(id => (id, redundant[id])).ToList();
            foreach (var (id, reason) in ChatSweep.Unused(listed, lastActivity, firstSeen, nowUtc, idleAfter).Where(u => stale.All(s => s.id != u.Key)))
                stale.Add((id, reason));
            return stale;
        }
    }

    /// <summary>ChatHost stopped answering.</summary>
    public void Lost()
    {
        lock (gate) primaryAvailable = false;
        Publish();
    }

    private void Publish()
    {
        List<ChatRow> rows;
        bool available;
        lock (gate)
        {
            available = primaryAvailable;
            rows = [.. Rows(listed, available), .. others.SelectMany(o => Rows(o.Value.Chats, o.Value.Available, o.Key))];
        }
        var current = Source.Value;
        if (current.Available == available && current.Chats.SequenceEqual(rows)) return;
        Source.Set(new ChatsSlice(available, rows));
    }

    /// <summary><paramref name="chats"/> as the slice's rows, unavailable when their host doesn't answer. Another host's chats carry
    /// its name as their provider (M.ORCH-T5529: "ClaudeCliLite"), so SideBar never opens a window of its own for one: that program
    /// already shows each in its own window. Called under <see cref="gate"/>.</summary>
    private IEnumerable<ChatRow> Rows(IReadOnlyList<ChatInfo> chats, bool available, string? host = null) =>
        chats.Select(c => new ChatRow(c.ChatId, c.Login, c.Cwd, c.Title, available ? StatusOf(c.State) : ChatStatus.Unavailable,
            c.Model, c.PermissionMode, null, c.SdkSessionId, lastActivity.GetValueOrDefault(c.ChatId), host ?? c.Provider));
}
