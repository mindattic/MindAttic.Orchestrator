using System.Globalization;
using System.Runtime.CompilerServices;
using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard.Tabs;

namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>Turns terminal CLI tab <paramref name="TabId"/> into a chat (M.ORCH-T4857); answers the chat's id, or null.</summary>
public sealed record CliToChatCommand(string TabId)
{
    public const string Name = "cmd.cli.toChat";
}

/// <summary>Turns every idle local Claude terminal CLI into a chat (M.ORCH-T4865); answers what it did.</summary>
public sealed record CliAllToChatCommand
{
    public const string Name = "cmd.cli.allToChat";
}

/// <summary>
/// A terminal CLI out of xterm (M.ORCH-T4857): an idle Claude CLI in a TermHost on this machine is closed and its Claude session
/// reopened in ChatHost on the same login and folder (<c>chat.create</c>'s resume, M.ORCH-T4855), whose page shows its earlier
/// turns (M.ORCH-T4856) and takes its next messages from the composer. Its session id, folder and login come from the live CLI
/// roster (<see cref="AccountMove.Live"/>), found by its TermHost's pid as a restart finds it.
/// </summary>
public static class CliToChat
{
    /// <summary>Per model, the terminal tabs Open every CLI as a chat found working or asking, turned once idle (M.ORCH-T4868).</summary>
    private static readonly ConditionalWeakTable<DashboardModel, HashSet<string>> waiting = new();

    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        commands.Handle<CliToChatCommand, string?>(CliToChatCommand.Name, (p, ct) => ConvertAsync(model, p.TabId, ct));
        commands.Handle<CliAllToChatCommand, string>(CliAllToChatCommand.Name, (_, ct) => ConvertAllAsync(model, ct));
    }

    /// <summary>Every local terminal CLI, one at a time, as <see cref="ConvertAsync"/> turns one: what turned, and how many stayed busy
    /// or couldn't (another provider, no live CLI found; the log says which).</summary>
    public static async Task<string> ConvertAllAsync(DashboardModel model, CancellationToken ct)
    {
        var terminals = model.Tabs.Slice().Logins.SelectMany(l => l.Tabs).Where(t => t.Node is null && t.Kind == TabKind.Terminal).ToList();
        int turned = 0, busy = 0, stayed = 0;
        foreach (var tab in terminals)
        {
            if (tab.Status != TabState.Idle) { busy++; WhenIdle(model, tab.Id); continue; }
            if (await ConvertAsync(model, tab.Id, ct).ConfigureAwait(false) is not null) turned++;
            else stayed++;
        }
        var said = terminals.Count == 0 ? "No terminal CLIs are open here." : $"{turned} of {terminals.Count} terminal CLI(s) are chats now."
            + (busy > 0 ? $" {busy} were working or asking: each turns into a chat as soon as it's idle." : "")
            + (stayed > 0 ? $" {stayed} stayed terminals (another provider, or no live Claude CLI found; the log says which)." : "");
        OrchestratorLog.For("Dashboard").Information("Open every CLI as a chat: {Said:l}", said);
        return said;
    }

    /// <summary>Turns tab <paramref name="tabId"/> into a chat the first time the tabs show it idle (M.ORCH-T4868); a tab that
    /// closes first is forgotten. One watcher per model, on <see cref="TabsModel.Changed"/>; the turn runs off that event, since
    /// it closes the tab and so changes the tabs again.</summary>
    private static void WhenIdle(DashboardModel model, string tabId)
    {
        var watched = true;
        var tabs = waiting.GetValue(model, _ => { watched = false; return new HashSet<string>(StringComparer.OrdinalIgnoreCase); });
        lock (tabs) tabs.Add(tabId);
        if (watched) return;
        model.Tabs.Changed += () =>
        {
            List<string> ready;
            lock (tabs)
            {
                if (tabs.Count == 0) return;
                ready = [];
                foreach (var id in tabs.ToList())
                {
                    var tab = model.Tabs.Get(id);
                    if (tab is null || tab.Kind != TabKind.Terminal) tabs.Remove(id);
                    else if (tab.Status == TabState.Idle) { tabs.Remove(id); ready.Add(id); }
                }
            }
            foreach (var id in ready)
                _ = Task.Run(async () =>
                {
                    try { await ConvertAsync(model, id, CancellationToken.None).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        OrchestratorLog.For("Dashboard").Warning("CLI to chat {Tab:l}: turning it once idle failed: {Error:l}", id, ex.Message);
                    }
                });
        };
    }

    /// <summary>The chat id tab <paramref name="tabId"/> became; null, with why logged, for no such tab, another machine's, a chat
    /// already, one working or asking, no live Claude CLI found for it, or a close or open that failed.</summary>
    public static async Task<string?> ConvertAsync(DashboardModel model, string tabId, CancellationToken ct)
    {
        var log = OrchestratorLog.For("Dashboard");
        string? No(string why)
        {
            log.Warning("CLI to chat {Tab:l}: not turned: {Why:l}", tabId, why);
            return null;
        }
        if (!NewCli.TryChatOpener(model, out var open)) return No("this process has no link to ChatHost");
        if (model.Tabs.Get(tabId) is not { } tab) return No("no such tab");
        if (tab.Node is not null) return No($"it runs on {tab.Node}");
        if (tab.Kind != TabKind.Terminal) return No("it is a chat already");
        if (tab.Status != TabState.Idle) return No("it is working or waiting on a question; turn it when it is idle");
        if (TermSessions.Get(tabId) is not { HostPid: > 0 } running) return No("its session isn't running here");
        var move = AccountMove.Default(store: model.Store);
        var found = AccountMove.Find(move.Live(new HostSessionScanner(model.Aggregator.Options).Scan(), DateTime.UtcNow),
            running.HostPid.ToString(CultureInfo.InvariantCulture));
        if (found.Count != 1) return No(found.Count == 0 ? "no live Claude CLI runs in it" : $"{found.Count} Claude CLIs run in it");
        var cli = found[0];
        var cwd = string.IsNullOrWhiteSpace(cli.Cwd) ? running.Cwd : cli.Cwd;
        if (string.IsNullOrWhiteSpace(cwd)) return No("its folder isn't known");
        // Closed first, so two Claude processes never write the one session.
        if (!TabActions.Close(model.Tabs, tabId)) return No("its terminal couldn't be closed");
        try
        {
            var chatId = await open(new(cli.Account ?? "", cwd.Trim()) { Resume = cli.SessionId, Title = tab.Title }, ct).ConfigureAwait(false);
            log.Information("CLI to chat {Tab:l}: session reopened as chat {ChatId:l}", tabId, chatId);
            return chatId;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            return No($"its terminal closed, but the chat didn't open ({ex.Message}); claude --resume {cli.SessionId} reopens it");
        }
    }
}
