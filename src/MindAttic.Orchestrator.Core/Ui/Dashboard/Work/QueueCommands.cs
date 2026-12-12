using System.Collections.Concurrent;
using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Dashboard.Logins;

namespace MindAttic.Orchestrator.Ui.Dashboard.Work;

/// <summary>A queue row's Start: opens a CLI on ticket <paramref name="Id"/>, on <paramref name="Login"/> when given (M.ORCH-T4047).</summary>
public sealed record StartQueueCommand(string Id, string? Login = null)
{
    public const string Name = "cmd.queue.start";
}

/// <summary>A queue row's Release: hands claimed ticket <paramref name="Id"/> back to the queue (M.ORCH-T4047).</summary>
public sealed record ReleaseQueueCommand(string Id)
{
    public const string Name = "cmd.queue.release";
}

/// <summary>What a queue row's Start or Release did, and the queue line saying so.</summary>
public sealed record QueueActed(bool Ok, string Message);

/// <summary>
/// The queue row's Start and Release without WPF (M.ORCH-T4047), as WPF's Dispatch and Release run them: Start finds the ticket in
/// the plan of the last login cards pass's snapshot (a fresh pass when that plan doesn't have it workable, as after an inbox approve)
/// and opens it through <see cref="Dispatcher"/> in its repo's own checkout on main; Release drops its claim. Both refuse a ticket a moving CLI holds, and re-run the login cards pass after a change so the
/// queue shows it.
/// </summary>
public static class QueueCommands
{
    private static readonly ConcurrentDictionary<string, byte> starting = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Handles <see cref="StartQueueCommand"/> and <see cref="ReleaseQueueCommand"/> on <paramref name="commands"/>.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        commands.Handle<StartQueueCommand, QueueActed>(StartQueueCommand.Name, (p, ct) => Task.Run(() => Start(model, p.Id, p.Login), ct));
        commands.Handle<ReleaseQueueCommand, QueueActed>(ReleaseQueueCommand.Name, (p, ct) => Task.Run(() => Release(model, p.Id), ct));
    }

    /// <summary>Starts ticket <paramref name="id"/> on <paramref name="login"/> (null: its assignee's, else the login a new tab
    /// gets). Refused for a ticket not in the queue, one already worked or not approved, one a moving CLI holds, the API key or a
    /// login not signed in here. <paramref name="dispatch"/> stands in for the dispatcher in tests.</summary>
    public static QueueActed Start(DashboardModel model, string id, string? login,
        Func<QueueItem, string, Dispatcher.TabLogin?, Dispatcher.Result>? dispatch = null, AccountDirs? dirs = null)
    {
        if (Held(model, id) is { } held) return held;
        if (!starting.TryAdd(id, 0)) return new(false, $"{id} is being started already.");
        try
        {
            var (cards, item) = Find(model, id);
            if (item is not { MayWork: true, IsAssigned: false })
            {
                model.LoginsFeed.Tick();
                (cards, item) = Find(model, id);
            }
            if (cards is null) return new(false, $"{id} isn't started: the queue couldn't be read.");
            if (item is null) return new(false, $"{id} isn't in the queue.");
            if (item.IsAssigned) return new(false, $"{item.Id} is being worked already.");
            if (!item.MayWork) return new(false, $"{item.Id} waits for approval (tickets ticket approve {item.Id}).");
            var provider = cards.Settings.DefaultProvider;
            Dispatcher.TabLogin? tab = null;
            if (login is not null)
            {
                if (ApiKeyPerson.Is(login)) return new(false, $"{item.Id} isn't started on the API key: choose a login.");
                dirs ??= new AccountDirs();
                var dir = dirs.For(login);
                if (!dir.SignedIn) return new(false, $"{item.Id} isn't started: {dir.Email} isn't signed in on this machine.");
                dirs.Prepare(dir);
                tab = new(dir.Directory, dir.Email);
            }
            // Where ChatHost is linked a ticket opens as a chat (M.ORCH-T4860), else in a terminal.
            Func<ChatOpenRequest, string>? openChat = NewCli.TryChatOpener(model, out var open)
                ? r => Task.Run(() => open(r, CancellationToken.None)).GetAwaiter().GetResult()
                : null;
            dispatch ??= (q, p, l) => new Dispatcher(new SessionControl(model.Aggregator.Options), model.Store) { OpenChat = openChat }.Dispatch(q, p, login: l);
            var r = dispatch(item, provider, tab);
            Record(r.Ok, "Dispatch", r.Message);
            model.LoginsFeed.Tick();
            return new(r.Ok, r.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Queue").Error(ex, "Dispatch failed");
            return new(false, $"Failed: {ex.Message}");
        }
        finally
        {
            starting.TryRemove(id, out _);
        }
    }

    /// <summary>Hands claimed ticket <paramref name="id"/> back to the queue; refused for a ticket nobody claims or a moving CLI
    /// holds.</summary>
    public static QueueActed Release(DashboardModel model, string id)
    {
        if (Held(model, id) is { } held) return held;
        try
        {
            if (!model.Store.LoadAssignments().Any(a => string.Equals(a.TicketId, id, StringComparison.OrdinalIgnoreCase)))
                return new(false, $"{id} isn't claimed.");
            new Dispatcher(new SessionControl(model.Aggregator.Options), model.Store).Release(id, model.Aggregator.Options.WorkspaceRoot);
            Record(true, "Release", id);
            model.LoginsFeed.Tick();
            return new(true, $"{id} is back in the queue.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                                       or System.Data.Common.DbException or KeyNotFoundException)
        {
            OrchestratorLog.For("Queue").Error(ex, "Release failed");
            return new(false, $"Release failed: {ex.Message}");
        }
    }

    private static (LoginCardsRead? Cards, QueueItem? Item) Find(DashboardModel model, string id)
    {
        if (model.LoginsFeed.Last is not { } cards) return (null, null);
        var plan = Scheduler.Plan(cards.Snapshot, cards.Settings, model.Store.LoadAssignments());
        return (cards, plan.Queue.FirstOrDefault(q => string.Equals(q.Id, id, StringComparison.OrdinalIgnoreCase)));
    }

    private static QueueActed? Held(DashboardModel model, string id) => model.Tabs.Moves.ForTicket(id) is { } m
        ? new(false, $"{id} is held by the CLI in {m.Repo}, which is moving to {m.ToName}: try again once it lands.")
        : null;

    private static void Record(bool ok, string action, string message)
    {
        var log = OrchestratorLog.For("Queue");
        if (ok) log.Information("{Action:l}: {Message:l}", action, message);
        else log.Error("{Action:l} failed: {Message:l}", action, message);
    }
}
