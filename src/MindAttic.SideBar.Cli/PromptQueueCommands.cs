using System.ComponentModel;
using System.Text.Json;
using MindAttic.SideBar;
using MindAttic.SideBar.Billing;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator clis queue list|add|move|edit|cancel &lt;TARGET&gt; ...</c> (M.ORCH-T3153, docs/MESH_ARCHITECTURE.md j.5; <c>move
/// --to</c> carries items to another CLI's queue, M.ORCH-T5330): a CLI's
/// prompt queue (<see cref="PromptQueue"/>) read and changed through this machine's <see cref="MeshUiReplica"/>, caught up from the
/// shared database first and flushed to it after, the way <c>orchestrator ui</c> does. <c>orchestrator queue</c> is the ticket queue,
/// so these live under <c>clis</c>. TARGET names one CLI the way <c>send-keys</c> does (a pid or repo here, <c>machine\who\repo</c>,
/// or a session or agent id the mesh places elsewhere), or a session id outright; ITEM is an item's id or a unique start of it.
/// Exit codes as <c>ui</c>'s: 1 not in a mesh; 2 TARGET names no single CLI; 3 the shared database didn't answer (or didn't take the
/// edit) or its schema is behind; 4 ITEM isn't in that queue (or is already being sent).
/// </summary>
internal static class PromptQueueCli
{
    /// <summary>What a verb did: its exit code, what to say, the row it wrote (null when nothing) and the item.</summary>
    internal sealed record Outcome(int Exit, string Message, string? Key = null, QueuedPrompt? Item = null)
    {
        /// <summary>Every row it wrote when it wrote more than <see cref="Key"/> (a transfer, M.ORCH-T5330).</summary>
        public IReadOnlyList<string> Keys { get; init; } = [];

        /// <summary>Every item it changed when it changed more than <see cref="Item"/> (a transfer).</summary>
        public IReadOnlyList<QueuedPrompt>? Items { get; init; }

        /// <summary><see cref="Key"/> and <see cref="Keys"/> together.</summary>
        public IEnumerable<string> Written => Key is null ? Keys : Keys.Prepend(Key);
    }

    /// <summary>Where <c>move</c> puts an item: before or after another, first, or last (exactly one).</summary>
    internal sealed record MoveTo(string? Before = null, string? After = null, bool First = false, bool Last = false);

    /// <summary>The queue item ITEM names among <paramref name="items"/>: its exact id, else the one id starting with it; null with
    /// why for none or several.</summary>
    internal static (QueuedPrompt? Item, string? Error) Find(IReadOnlyList<QueuedPrompt> items, string sessionId, string item)
    {
        item = item.Trim();
        if (item.Length == 0) return (null, "Name an item: its id (orchestrator clis queue list shows them).");
        if (items.FirstOrDefault(i => i.Id.Equals(item, StringComparison.OrdinalIgnoreCase)) is { } exact) return (exact, null);
        var matches = items.Where(i => i.Id.StartsWith(item, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count switch
        {
            0 => (null, $"No item {item} is queued for {sessionId} (orchestrator clis queue list shows them)."),
            1 => (matches[0], null),
            _ => (null, $"{item} starts {matches.Count} items' ids in {sessionId}'s queue: give more of the id."),
        };
    }

    /// <summary><c>list</c>'s lines: position (from 1), id, state, who queued it and its text, one item per line.</summary>
    internal static IEnumerable<string> ListLines(IReadOnlyList<QueuedPrompt> items) =>
        items.Select((p, i) => $"{i + 1}  {p.Id}  {p.State}  {(p.By.Length > 0 ? p.By : "?")}  {OneLine(p.Text)}");

    /// <summary><c>list --json</c>: the session id and its items in order, each with its position.</summary>
    internal static string ListJson(string sessionId, IReadOnlyList<QueuedPrompt> items) => JsonSerializer.Serialize(new
    {
        Session = sessionId,
        Items = items.Select((p, i) => new { Position = i + 1, p.Id, p.State, p.By, p.At, p.Order, p.Text }).ToList(),
    }, UiCli.Indented);

    /// <summary>Queues <paramref name="text"/> at the end of <paramref name="sessionId"/>'s queue as <paramref name="by"/>.</summary>
    internal static Outcome Add(MeshUiReplica replica, string sessionId, string text, string by)
    {
        var item = PromptQueue.Add(replica, sessionId, text, by);
        var position = PromptQueue.Items(replica, sessionId).Count;
        return new(0, $"Queued {item.Id} at position {position} for {sessionId}.", MeshUiKeys.QueueItem(sessionId, item.Id), item);
    }

    /// <summary>Moves ITEM to where <paramref name="to"/> says, among the others.</summary>
    internal static Outcome Move(MeshUiReplica replica, string sessionId, string item, MoveTo to)
    {
        var picks = (to.Before is not null ? 1 : 0) + (to.After is not null ? 1 : 0) + (to.First ? 1 : 0) + (to.Last ? 1 : 0);
        if (picks != 1) return new(4, "Say where it goes: exactly one of --before ITEM, --after ITEM, --first or --last.");
        var items = PromptQueue.Items(replica, sessionId);
        var (found, error) = Find(items, sessionId, item);
        if (found is null) return new(4, error!);
        var others = items.Where(i => i.Id != found.Id).ToList();
        int index;
        if (to.First) index = 0;
        else if (to.Last) index = others.Count;
        else
        {
            var (anchor, anchorError) = Find(items, sessionId, to.Before ?? to.After!);
            if (anchor is null) return new(4, anchorError!);
            if (anchor.Id == found.Id) return new(4, $"{found.Id} can't go {(to.Before is not null ? "before" : "after")} itself.");
            index = others.FindIndex(o => o.Id == anchor.Id) + (to.After is not null ? 1 : 0);
        }
        if (PromptQueue.Move(replica, sessionId, found.Id, index) is not { } moved) return new(4, $"No item {found.Id} is queued for {sessionId}.");
        var position = PromptQueue.Items(replica, sessionId).ToList().FindIndex(p => p.Id == moved.Id) + 1;
        return new(0, $"Moved {moved.Id} to position {position} in {sessionId}'s queue.", MeshUiKeys.QueueItem(sessionId, moved.Id), moved);
    }

    /// <summary>Replaces ITEM's text, keeping its place; refused once it is being sent.</summary>
    internal static Outcome Edit(MeshUiReplica replica, string sessionId, string item, string text)
    {
        var (found, error) = Find(PromptQueue.Items(replica, sessionId), sessionId, item);
        if (found is null) return new(4, error!);
        if (found.IsSending) return new(4, $"{found.Id} is already being sent to {sessionId}: it can't be edited.");
        if (PromptQueue.Edit(replica, sessionId, found.Id, text) is not { } edited) return new(4, $"No item {found.Id} is queued for {sessionId}.");
        return new(0, $"Edited {edited.Id} in {sessionId}'s queue.", MeshUiKeys.QueueItem(sessionId, edited.Id), edited);
    }

    /// <summary>Cancels ITEM before it is sent; refused once it is being sent.</summary>
    internal static Outcome Cancel(MeshUiReplica replica, string sessionId, string item)
    {
        var (found, error) = Find(PromptQueue.Items(replica, sessionId), sessionId, item);
        if (found is null) return new(4, error!);
        if (found.IsSending) return new(4, $"{found.Id} is already being sent to {sessionId}: it can't be cancelled.");
        if (!PromptQueue.Cancel(replica, sessionId, found.Id)) return new(4, $"No item {found.Id} is queued for {sessionId}.");
        return new(0, $"Cancelled {found.Id} in {sessionId}'s queue.", MeshUiKeys.QueueItem(sessionId, found.Id), found);
    }

    /// <summary>Whether <paramref name="text"/> names <paramref name="repo"/> as a word of its own (M.ORCH-T5330): case ignored, not
    /// as part of a longer name (MindAttic.Orchestrator doesn't match MindAttic.Orchestrator.Legacy or Old.MindAttic.Orchestrator).</summary>
    internal static bool NamesRepo(string text, string repo)
    {
        repo = repo.Trim();
        if (repo.Length == 0) return false;
        var pattern = $@"(?<![\w.\\/-]){System.Text.RegularExpressions.Regex.Escape(repo)}(?![\w-]|\.\w)";
        return System.Text.RegularExpressions.Regex.IsMatch(text, pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    /// <summary>Moves queued items of <paramref name="fromSession"/>'s queue to the end of <paramref name="toSession"/>'s
    /// (M.ORCH-T5330), keeping their order and images: the items <paramref name="ids"/> name (an id or a unique start of one each),
    /// else those whose text names <paramref name="repo"/> (<see cref="NamesRepo"/>), else every queued item. Items already being
    /// sent stay. Nothing to move is not an error.</summary>
    internal static Outcome Transfer(MeshUiReplica replica, string fromSession, string toSession, IReadOnlyList<string> ids, string? repo)
    {
        if (string.Equals(fromSession, toSession, StringComparison.Ordinal)) return new(4, $"{fromSession} is both ends of the move: --to names the same CLI.");
        var items = PromptQueue.Items(replica, fromSession);
        List<QueuedPrompt> picked;
        if (ids.Count > 0)
        {
            picked = [];
            foreach (var id in ids)
            {
                var (found, error) = Find(items, fromSession, id);
                if (found is null) return new(4, error!);
                if (found.IsSending) return new(4, $"{found.Id} is already being sent to {fromSession}: it can't be moved.");
                if (repo is not null && !NamesRepo(found.Text, repo)) return new(4, $"{found.Id} doesn't name {repo.Trim()}.");
                if (!picked.Contains(found)) picked.Add(found);
            }
        }
        else picked = [.. items.Where(i => !i.IsSending && (repo is null || NamesRepo(i.Text, repo)))];
        var what = ids.Count > 0 ? "those items" : repo is not null ? $"queued prompts naming {repo.Trim()}" : "queued prompts";
        if (picked.Count == 0) return new(0, $"No {what} in {fromSession}'s queue: nothing moved.");
        var moved = PromptQueue.Transfer(replica, fromSession, toSession, picked.Select(p => p.Id));
        if (moved.Count == 0) return new(4, $"None of {what} is still queued for {fromSession}.");
        var keys = picked.Select(p => MeshUiKeys.QueueItem(fromSession, p.Id)).Concat(moved.Select(m => MeshUiKeys.QueueItem(toSession, m.Id))).ToList();
        return new(0, $"Moved {moved.Count} item{(moved.Count == 1 ? "" : "s")} from {fromSession}'s queue to the end of {toSession}'s, in order.")
        {
            Keys = keys,
            Items = moved,
        };
    }

    /// <summary>Flushes the rows <paramref name="outcome"/> wrote to the shared database and pokes the peers; false (exit 3, said in
    /// red) when the database didn't take them. Shared by every <c>clis queue</c> verb and <c>orchestrator split</c> (M.ORCH-T5331).</summary>
    internal static bool Publish(MeshUiReplica replica, MeshUiState? state, Outcome outcome, out int exit)
    {
        exit = 0;
        var written = outcome.Written.ToList();
        if (written.Count == 0 || MindAttic.SideBar.Mesh.Transport.SqlReplicaSync.For(replica, Ctx.Settings, state) is not { } store) return true;
        if (!UiCli.Guard(() => store.Flush(), out exit)) return false;
        if (written.Any(k => replica.Pending(k) is not null))
        {
            AnsiConsole.MarkupLine($"[red]The shared database didn't take the edit yet; it waits in this machine's outbox and goes with the next flush.[/]");
            exit = 3;
            return false;
        }
        UiCli.PokePeers(written.Max(k => replica.Get(k)?.Rev ?? 0), replica.Epoch);
        return true;
    }

    private static string OneLine(string text) => text.ReplaceLineEndings(" ");
}

/// <summary>
/// Resolves <c>clis queue</c>'s TARGET to the one session id its queue is kept under (M.ORCH-T3153): the CliHost session (a
/// dashboard tab) of the CLI <c>send-keys</c> would reach, here or on another mesh machine.
/// </summary>
internal static class PromptQueueTarget
{
    /// <summary>TARGET resolved on this machine: a hosted session's id or a session id that already has a queue in
    /// <paramref name="rows"/> as itself, else the hosted session of the one CLI its pid or repo names
    /// (<see cref="SendKeysTarget"/>). Null with why otherwise.</summary>
    internal static (string? SessionId, string? Error) Local(IReadOnlyList<CliRow> clis, IReadOnlyList<TermSessionRecord> sessions,
        IReadOnlyDictionary<string, MeshUiState.Row> rows, string target, IReadOnlyDictionary<int, int>? parents = null)
    {
        var trimmed = target.Trim();
        if (trimmed.Length > 0 && !int.TryParse(trimmed, out _))
        {
            if (sessions.FirstOrDefault(s => s.Id.Equals(trimmed, StringComparison.OrdinalIgnoreCase)) is { } named) return (named.Id, null);
            if (HasQueue(rows, trimmed)) return (trimmed, null);
        }
        var (row, cliError) = SendKeysTarget.ResolveCli(clis, trimmed);
        if (row is null) return (null, cliError);
        var (session, sessionError) = SendKeysTarget.ResolveSession(row, sessions, parents);
        return session is null ? (null, sessionError) : (session.Id, null);
    }

    /// <summary>Whether <paramref name="rows"/> hold a live item of <paramref name="sessionId"/>'s queue.</summary>
    internal static bool HasQueue(IReadOnlyDictionary<string, MeshUiState.Row> rows, string sessionId) =>
        MeshUiKeys.IsShared(MeshUiKeys.QueueItem(sessionId, "x")) && PromptQueue.Items(rows, sessionId).Count > 0;

    /// <summary>TARGET resolved for real: <c>machine\who\repo</c> on its machine, a pid, repo or session id here, else a session or
    /// agent id the mesh's agent directory places on another machine (listed through that machine's gateway).</summary>
    internal static async Task<(string? SessionId, string? Error)> ResolveAsync(MeshUiReplica replica, string target)
    {
        var cycler = new ContextCycler();
        if (SendKeysRemote.ParsePath(target) is { } path)
        {
            if (!SendKeysRemote.IsHere(path.Machine))
                return await PeerSessionAsync(path.Machine, sessions => SendKeysRemote.PickByPath(sessions, path.Repo, path.Who, MemberEmail(path.Who))).ConfigureAwait(false);
            var (pid, localError) = SendKeysRemote.LocalPid(MailTargets.Live(cycler, new AccountDirs()), path.Repo, path.Who, MemberEmail(path.Who));
            if (pid is null) return (null, localError);
            target = pid.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var now = DateTime.UtcNow;
        var roster = CliRoster.Read(Ctx.Store().Db) is { } r && now - r.WrittenUtc <= CliRoster.FreshFor
            ? r
            : new CliRosterFile(now, CliRoster.Build(cycler, new BillingSwitch(cycler.Directory), new HostSessionScanner(OrchestratorOptions.Load()).Scan(), now));
        var (id, error) = Local(roster.Clis, TermSessions.Enumerate(), replica.Rows, target);
        if (id is not null || int.TryParse(target.Trim(), out _) || target.Trim().Length == 0) return (id, error);

        if (MeshRow(target) is not { } elsewhere) return (null, error);
        if (elsewhere.Row is not { } mesh) return (null, elsewhere.Error);
        return await PeerSessionAsync(mesh.Machine, sessions => SendKeysRemote.PickByRow(sessions, mesh)).ConfigureAwait(false);
    }

    /// <summary>The mesh's agent directory row for a session or agent id on another machine; null when this machine isn't in a mesh
    /// or the directory doesn't know it (or places it here), so the local error stands.</summary>
    private static (MeshAgents.Row? Row, string? Error)? MeshRow(string target)
    {
        if (MeshAgents.For(Ctx.Settings) is not { } agents) return null;
        try
        {
            var (row, error) = SendKeysRemote.PickRow(agents.BySession(target), agents.ByAgent(target), target);
            return (row is null && error is null) || (row is not null && SendKeysRemote.IsHere(row.Machine)) ? null : (row, error);
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException or TimeoutException or MeshStoreException)
        {
            return (null, $"No open CLI here matches {target.Trim()}, and the mesh's agent directory can't be read: {ex.Message}");
        }
    }

    /// <summary>The login email a member's name or alias resolves to; null when it names none (an email is itself).</summary>
    private static string? MemberEmail(string who) =>
        who.Contains('@', StringComparison.Ordinal) ? who.Trim()
            : OrgChoice.Resolve(null) is { } scope && OrgHelpCommand.Resolve(who, scope) is { } person ? person.Email : null;

    /// <summary>The id of the session <paramref name="pick"/> chooses from mesh machine <paramref name="machine"/>'s gateway listing.</summary>
    private static async Task<(string? SessionId, string? Error)> PeerSessionAsync(string machine,
        Func<IReadOnlyList<RemoteSessionInfo>, (RemoteSessionInfo? Session, string? Error)> pick)
    {
        var store = Ctx.Store();
        var remote = GatewayRemotes.Find(store.LoadSettings().Gateway, machine.Trim());
        if (remote is null) return (null, $"No mesh machine named {machine.Trim()} is known here: orchestrator mesh join pairs this machine with the mesh's members.");
        if (!GatewayRemotes.IsMeshPeer(remote)) return (null, $"{remote.Name} is a gateway remote here but not a paired mesh peer: run orchestrator mesh join (--again to pair anew).");
        using var client = new GatewayClient(remote, () => GatewayRemotes.Find(store.LoadSettings().Gateway, remote.Name), () => MeshJoin.NoteRefused(store, remote.Name));
        var listing = await client.ListAsync(CancellationToken.None).ConfigureAwait(false);
        if (!listing.Online) return (null, $"Couldn't reach {remote.Name}: {listing.Problem ?? "no answer"}.");
        var (session, error) = pick(listing.Sessions);
        return session is null ? (null, $"{remote.Name}: {error}.") : (session.Id, null);
    }
}

/// <summary>What every <c>clis queue</c> verb takes first: TARGET.</summary>
internal abstract class PromptQueueSettings : CommandSettings
{
    [CommandArgument(0, "<TARGET>")]
    [Description("The CLI whose queue it is: a pid or repo (orchestrator clis lists both), MACHINE\\WHO\\REPO on any mesh machine, or a session or agent id.")]
    public string Target { get; init; } = "";

    [CommandOption("--json")]
    [Description("Print the result as JSON.")]
    public bool Json { get; init; }
}

/// <summary>The shared run of a <c>clis queue</c> verb: catch up, resolve TARGET, do it, flush the edit and poke the peers.</summary>
internal abstract class PromptQueueVerb<TSettings> : AsyncCommand<TSettings> where TSettings : PromptQueueSettings
{
    protected abstract PromptQueueCli.Outcome Run(MeshUiReplica replica, string sessionId, TSettings settings);

    /// <summary><see cref="Run"/>, for a verb that must resolve more first (a second TARGET).</summary>
    protected virtual Task<PromptQueueCli.Outcome> RunAsync(MeshUiReplica replica, string sessionId, TSettings settings) =>
        Task.FromResult(Run(replica, sessionId, settings));

    public override async Task<int> ExecuteAsync(CommandContext context, TSettings settings)
    {
        if (UiCli.CaughtUp(out var state, out var exit) is not { } replica) return exit;
        var (sessionId, error) = await PromptQueueTarget.ResolveAsync(replica, settings.Target).ConfigureAwait(false);
        if (sessionId is null)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(error ?? $"No open CLI matches {settings.Target.Trim()}.")}[/]");
            return 2;
        }
        var outcome = await RunAsync(replica, sessionId, settings).ConfigureAwait(false);
        if (outcome.Exit != 0)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(outcome.Message)}[/]");
            return outcome.Exit;
        }
        if (!PromptQueueCli.Publish(replica, state, outcome, out exit)) return exit;
        if (settings.Json && outcome.Items is { } changed)
            Console.WriteLine(JsonSerializer.Serialize(new { Session = sessionId, outcome.Message, Items = changed }, UiCli.Indented));
        else if (settings.Json)
            Console.WriteLine(JsonSerializer.Serialize(new { Session = sessionId, outcome.Message, outcome.Item }, UiCli.Indented));
        else
            AnsiConsole.MarkupLine($"[green]{Markup.Escape(outcome.Message)}[/]");
        return 0;
    }
}

internal sealed class PromptQueueListCommand : AsyncCommand<PromptQueueListCommand.Settings>
{
    public sealed class Settings : PromptQueueSettings;

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        if (UiCli.CaughtUp(out _, out var exit) is not { } replica) return exit;
        var (sessionId, error) = await PromptQueueTarget.ResolveAsync(replica, settings.Target).ConfigureAwait(false);
        if (sessionId is null)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(error ?? $"No open CLI matches {settings.Target.Trim()}.")}[/]");
            return 2;
        }
        var items = PromptQueue.Items(replica, sessionId);
        if (settings.Json) Console.WriteLine(PromptQueueCli.ListJson(sessionId, items));
        else if (items.Count == 0) AnsiConsole.MarkupLine($"[grey]Nothing is queued for {Markup.Escape(sessionId)}.[/]");
        else foreach (var line in PromptQueueCli.ListLines(items)) Console.WriteLine(line);
        return 0;
    }
}

internal sealed class PromptQueueAddCommand : PromptQueueVerb<PromptQueueAddCommand.Settings>
{
    public sealed class Settings : PromptQueueSettings
    {
        [CommandArgument(1, "<TEXT>")]
        [Description("The prompt to queue; it goes last.")]
        public string Text { get; init; } = "";
    }

    protected override PromptQueueCli.Outcome Run(MeshUiReplica replica, string sessionId, Settings settings) =>
        PromptQueueCli.Add(replica, sessionId, settings.Text, Environment.MachineName);
}

internal sealed class PromptQueueMoveCommand : PromptQueueVerb<PromptQueueMoveCommand.Settings>
{
    public sealed class Settings : PromptQueueSettings
    {
        [CommandArgument(1, "[ITEM]")]
        [Description("The item to move: its id or a unique start of it. With --to it may be left out: every queued item moves (or those --repo names).")]
        public string? Item { get; init; }

        [CommandOption("--to <TARGET>")]
        [Description("Move to another CLI's queue instead (M.ORCH-T5330): its end, in order, images and all; TARGET as the first one.")]
        public string? To { get; init; }

        [CommandOption("--repo <REPO>")]
        [Description("With --to: move only the queued prompts whose text names this repo.")]
        public string? Repo { get; init; }

        [CommandOption("--id <ITEM>")]
        [Description("With --to: move this item too (repeatable), beside ITEM.")]
        public string[] Ids { get; init; } = [];

        [CommandOption("--before <ITEM>")]
        [Description("Put it just before this item.")]
        public string? Before { get; init; }

        [CommandOption("--after <ITEM>")]
        [Description("Put it just after this item.")]
        public string? After { get; init; }

        [CommandOption("--first")]
        [Description("Put it first.")]
        public bool First { get; init; }

        [CommandOption("--last")]
        [Description("Put it last.")]
        public bool Last { get; init; }
    }

    protected override PromptQueueCli.Outcome Run(MeshUiReplica replica, string sessionId, Settings settings) =>
        settings.To is not null || settings.Repo is not null || settings.Ids.Length > 0
            ? new(4, "--repo and --id go with --to.")
            : string.IsNullOrWhiteSpace(settings.Item)
                ? new(4, "Name the item to move, or give --to TARGET to move the queue to another CLI.")
                : PromptQueueCli.Move(replica, sessionId, settings.Item, new(settings.Before, settings.After, settings.First, settings.Last));

    protected override async Task<PromptQueueCli.Outcome> RunAsync(MeshUiReplica replica, string sessionId, Settings settings)
    {
        if (settings.To is null) return Run(replica, sessionId, settings);
        if (settings.Before is not null || settings.After is not null || settings.First || settings.Last)
            return new(4, "--to moves items to the end of the other queue: leave out --before, --after, --first and --last.");
        var (to, error) = await PromptQueueTarget.ResolveAsync(replica, settings.To).ConfigureAwait(false);
        if (to is null) return new(2, error ?? $"No open CLI matches {settings.To.Trim()}.");
        var ids = new List<string>();
        if (!string.IsNullOrWhiteSpace(settings.Item)) ids.Add(settings.Item);
        ids.AddRange(settings.Ids.Where(i => !string.IsNullOrWhiteSpace(i)));
        return PromptQueueCli.Transfer(replica, sessionId, to, ids, string.IsNullOrWhiteSpace(settings.Repo) ? null : settings.Repo);
    }
}

internal sealed class PromptQueueEditCommand : PromptQueueVerb<PromptQueueEditCommand.Settings>
{
    public sealed class Settings : PromptQueueSettings
    {
        [CommandArgument(1, "<ITEM>")]
        [Description("The item to edit: its id or a unique start of it.")]
        public string Item { get; init; } = "";

        [CommandArgument(2, "<TEXT>")]
        [Description("Its new text; it keeps its place.")]
        public string Text { get; init; } = "";
    }

    protected override PromptQueueCli.Outcome Run(MeshUiReplica replica, string sessionId, Settings settings) =>
        PromptQueueCli.Edit(replica, sessionId, settings.Item, settings.Text);
}

internal sealed class PromptQueueCancelCommand : PromptQueueVerb<PromptQueueCancelCommand.Settings>
{
    public sealed class Settings : PromptQueueSettings
    {
        [CommandArgument(1, "<ITEM>")]
        [Description("The item to cancel: its id or a unique start of it.")]
        public string Item { get; init; } = "";
    }

    protected override PromptQueueCli.Outcome Run(MeshUiReplica replica, string sessionId, Settings settings) =>
        PromptQueueCli.Cancel(replica, sessionId, settings.Item);
}
