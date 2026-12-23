using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;
using MindAttic.SideBar.Ui.Dashboard.Tabs;

namespace MindAttic.SideBar.Ui.Dashboard;

/// <summary>Answers CLI tab <paramref name="TabId"/>'s question from the sidebar (M.ORCH-T5129): <paramref name="Yes"/> presses
/// Enter, taking the highlighted first choice (Yes); no presses Escape, declining. Refused unless the CLI still asks the question
/// <paramref name="PromptId"/> names (M.ORCH-T5571).</summary>
public sealed record CliAnswerCommand(string TabId, bool Yes, string? PromptId = null)
{
    public const string Name = "cmd.cli.answer";
}

/// <summary>A quick reply from the sidebar (M.ORCH-T5129): types <paramref name="Text"/> into CLI tab <paramref name="TabId"/>
/// and presses Enter, straight away, whether it is asking or idle (the prompt queue waits for idle and never answers a
/// question). Refused unless the CLI is still in the <paramref name="State"/> it was written for (idle, or asking
/// <paramref name="PromptId"/>, M.ORCH-T5571).</summary>
public sealed record CliReplyCommand(string TabId, string Text, string? State = null, string? PromptId = null)
{
    public const string Name = "cmd.cli.reply";
}

public static partial class CliWindows
{
    /// <summary>The longest quick reply, in characters.</summary>
    internal const int ReplyMaxLength = 4000;

    private static void AddInput(DashboardCommands commands, DashboardModel model)
    {
        commands.Declare<CliAnswerCommand, Contract.CliKeysSent>(CliAnswerCommand.Name, "A sidebar CLI's Yes or No: Enter or Escape to its question (M.ORCH-T5129)",
            p => string.IsNullOrWhiteSpace(p.TabId) ? ["A tab is needed."] : []);
        commands.Handle<CliAnswerCommand, Contract.CliKeysSent>(CliAnswerCommand.Name, async (p, ct) => Said(p.TabId, "answer", PeerSession.OfTab(p.TabId) is { } peer
            ? await PeerKeysAsync(peer, "answer", new() { ["yes"] = p.Yes, ["promptId"] = p.PromptId }, ct).ConfigureAwait(false)
            : await SendKeysAsync(p.TabId, AnswerRefusal(model.Tabs.Get(p.TabId)), new CliKeys(false, p.Yes, "", null, p.PromptId), ct).ConfigureAwait(false)));
        commands.Declare<CliReplyCommand, Contract.CliKeysSent>(CliReplyCommand.Name, "A sidebar CLI's quick reply: text then Enter (M.ORCH-T5129)",
            p => ReplyProblems(p.TabId, p.Text));
        commands.Handle<CliReplyCommand, Contract.CliKeysSent>(CliReplyCommand.Name, async (p, ct) => Said(p.TabId, "reply", PeerSession.OfTab(p.TabId) is { } peer
            ? await PeerKeysAsync(peer, "reply", new() { ["text"] = ReplyText(p.Text), ["state"] = p.State, ["promptId"] = p.PromptId }, ct).ConfigureAwait(false)
            : await SendKeysAsync(p.TabId, ReplyRefusal(model.Tabs.Get(p.TabId)), new CliKeys(true, false, ReplyText(p.Text), p.State, p.PromptId), ct).ConfigureAwait(false)));
    }

    /// <summary>Logs what became of the <paramref name="what"/> to <paramref name="tabId"/>, and says it as the page takes it.</summary>
    private static Contract.CliKeysSent Said(string tabId, string what, KeysSent sent)
    {
        var log = OrchestratorLog.For("Dashboard");
        if (sent.Outcome == KeysOutcome.Sent) log.Information("Keys to CLI {Tab:l}: {What:l} sent", tabId, what);
        else log.Warning("Keys to CLI {Tab:l}: {What:l} {Outcome:l}: {Why:l}", tabId, what, sent.Outcome == KeysOutcome.Unknown ? "may have been sent" : "not sent", TermProtocol.LogSafeId(sent.Why));
        return new(sent.Outcome switch
        {
            KeysOutcome.Sent => Contract.CliKeysOutcome.Sent,
            KeysOutcome.NotSent => Contract.CliKeysOutcome.NotSent,
            _ => Contract.CliKeysOutcome.Unknown,
        }, sent.Why);
    }

    /// <summary>The keys an answer presses: Enter takes the highlighted first choice, Escape declines.</summary>
    public static string AnswerKeys(bool yes) => yes ? "\r" : "\u001b";

    /// <summary>Why <paramref name="tab"/> can't be answered, or null when it can: it must be this machine's terminal CLI and
    /// asking. Anything else is refused, above all a busy CLI, which Escape would interrupt.</summary>
    internal static string? AnswerRefusal(TabEntry? tab) =>
        tab is null ? "no such tab"
        : tab.Node is not null ? $"it runs on {tab.Node}"
        : tab.Kind != TabKind.Terminal ? "it isn't a terminal CLI"
        : tab.Status != TabState.Asking ? "it isn't asking anything"
        : null;

    /// <summary>Why <paramref name="tab"/> can't take a quick reply, or null when it can: this machine's terminal CLI, asking or
    /// idle (typing into a busy one would land in the middle of its work).</summary>
    internal static string? ReplyRefusal(TabEntry? tab) =>
        tab is null ? "no such tab"
        : tab.Node is not null ? $"it runs on {tab.Node}"
        : tab.Kind != TabKind.Terminal ? "it isn't a terminal CLI"
        : tab.Status is TabState.Asking or TabState.Idle ? null
        : "it's working; reply once it's idle or asking";

    /// <summary>The checks a quick reply's parameters must pass.</summary>
    public static string[] ReplyProblems(string? tabId, string? text) =>
        string.IsNullOrWhiteSpace(tabId) ? ["A tab is needed."]
        : string.IsNullOrWhiteSpace(text) || ReplyText(text).Length == 0 ? ["Some text is needed."]
        : text.Length > ReplyMaxLength ? [$"At most {ReplyMaxLength} characters."]
        : [];

    /// <summary>A quick reply as it is typed: one line of printable text. Line breaks and every other control character (Escape,
    /// Ctrl+C, the end-of-paste marker's Escape) become spaces, so a reply can neither submit early, cancel the CLI's prompt nor
    /// break out of a bracketed paste; runs of space close up and the ends are trimmed.</summary>
    public static string ReplyText(string text) =>
        string.Join(' ', new string([.. text.Select(c => char.IsControl(c) ? ' ' : c)])
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static async Task<KeysSent> SendKeysAsync(string tabId, string? refusal, CliKeys keys, CancellationToken ct)
    {
        if (refusal is not null) return KeysSent.Not(refusal);
        if (TermSessions.Get(tabId) is not { } record) return KeysSent.Not("it has no host here");
        var pipe = string.IsNullOrWhiteSpace(record.Pipe) ? TermProtocol.PipeName(record.Id) : record.Pipe;
        return await new CliAnswer(record.Id, c => TermSendKeys.ConnectPipeAsync(pipe, c), () => TermActivity.Read(DateTime.UtcNow).GetValueOrDefault(record.Id),
            session => new ContextCycler().ReadTurn(session, DateTime.UtcNow)).SendAsync(keys, TermSendKeys.Timeout, ct).ConfigureAwait(false);
    }
}
