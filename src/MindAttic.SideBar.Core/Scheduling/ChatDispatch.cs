using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Scheduling;

/// <summary>
/// Starts a queued ticket in a chat (M.ORCH-T3663, M.ORCH-T4679): where <see cref="Dispatcher"/> opens a tab and types the prompt
/// into its pane, a target of kind chat is sent the ticket's prompt with ChatHost's <c>chat.send</c> through <paramref name="send"/>
/// (chat id, text; answers the message id). The claim is recorded first, on the chat's login with the chat as its session, and
/// rolled back when the send fails. A Codex chat (M.ORCH-T5629) gets a ticket only unsandboxed and past the checks
/// <see cref="Dispatcher"/> makes for Codex, and its claim says Codex.
/// </summary>
public sealed class ChatDispatch(JsonStore store, Func<string, string, CancellationToken, Task<string>> send)
{
    /// <param name="prompt">The prompt sent; null is <see cref="Dispatcher.BriefFor"/>'s.</param>
    public async Task<Dispatcher.Result> DispatchAsync(QueueItem item, ChatSession chat, string? prompt = null, CancellationToken cancel = default)
    {
        if (!chat.Idle)
            return new Dispatcher.Result(false, $"{item.Id} isn't sent to chat {chat.Title}: it is {chat.Status.ToString().ToLowerInvariant()}.", null);
        if (item.Assignee is { } who && !TicketPins.Same(chat.Login, who))
            return new Dispatcher.Result(false, $"{item.Id} is assigned to {who}: it starts only on {who}'s login, not chat {chat.Title} on {chat.Login}.", null);
        if (chat.IsCodex)
        {
            if (item.Assignee is { } assignee)
                return new Dispatcher.Result(false, $"{item.Id} is assigned to {assignee}: it starts only on {assignee}'s Claude login, not in Codex chat {chat.Title}.", null);
            if (chat.Sandboxed)
                return new Dispatcher.Result(false, $"{item.Id} isn't sent to Codex chat {chat.Title}: it runs in Codex's sandbox, where a ticket can't be landed.", null);
            if (Dispatcher.CodexRefusal(Budget.LoginLocks.Load(store), Dispatcher.OrgsOf(store), item, chat.Login.Length == 0 ? Dispatcher.GlobalEmail() : chat.Login) is { } refusal)
                return new Dispatcher.Result(false, refusal, null);
        }
        prompt ??= Dispatcher.BriefFor(item, chat.Provider);

        var assignment = new Assignment(item.Id, item.Repo, item.RepoPath, chat.Provider, DateTime.UtcNow, true)
        {
            Account = AccountDirs.Normalize(chat.Login), CliSession = chat.ChatId,
        };
        var raced = false;
        Assignment? replaced = null;
        store.UpdateAssignments(all =>
        {
            if (all.Any(a => a.TicketId == item.Id && a != item.Assignment)) { raced = true; return; }
            replaced = all.FirstOrDefault(a => a.TicketId == item.Id);
            all.RemoveAll(a => a.TicketId == item.Id);
            all.Add(assignment);
        });
        if (raced) return new Dispatcher.Result(false, $"{item.Id} was just claimed elsewhere; it isn't started twice.", null);

        try
        {
            await send(chat.ChatId, prompt, cancel);
        }
        catch (Exception ex)
        {
            store.UpdateAssignments(all =>
            {
                if (all.Remove(assignment) && replaced is not null && !all.Any(a => a.TicketId == item.Id)) all.Add(replaced);
            });
            return new Dispatcher.Result(false, $"{item.Id} isn't sent to chat {chat.Title}: {ex.Message}", null);
        }
        Tickets.TicketWorking.Set(Path.GetDirectoryName(item.RepoPath), item.Id, assignment.Account, chat.SdkSessionId);
        return new Dispatcher.Result(true, $"Sent {item.Id} to chat {chat.Title} in {item.Repo}'s checkout ({item.RepoPath}).", assignment);
    }
}
