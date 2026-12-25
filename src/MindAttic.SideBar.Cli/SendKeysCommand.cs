using System.ComponentModel;
using System.IO;
using MindAttic.SideBar;
using MindAttic.SideBar.Billing;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator clis send-keys &lt;TARGET&gt; &lt;TEXT&gt;</c> (M.ORCH-T2262): types TEXT then presses Enter in an
/// already-open CLI's input, from outside it -- the way a person pasting TEXT and then pressing Enter would -- so any
/// automation (psst, a scheduled task, a UI button), not just someone at the keyboard, can hand a CLI a command. TARGET is a
/// pid or a repo name, matched against the same roster <c>orchestrator clis</c> lists; it must resolve to exactly one open
/// CLI running under a CliHost (a dashboard-hosted tab, M.ORCH-T924), or the command fails with a clear message rather than
/// guessing.
/// <para>Mesh-wide (M.ORCH-T2809): TARGET may also be <c>machine\who\repo</c> (e.g. <c>SnowCrash\Erin\ThinkTank</c>: the CLI on
/// that mesh machine running repo on who's login, who an email, the part before the @, or a member's name or alias), or a
/// session or agent id the mesh's agent directory (<c>mesh_agents</c>) places on another machine. Such keys go as the same frames
/// through that machine's gateway with this machine's peer key, attributed to this machine; exit 2 says why when the machine
/// can't be reached or the CLI isn't there.</para>
/// <para>Queued unless idle (M.ORCH-T3163): before typing it reads the target's badge -- a local CLI's from
/// <see cref="TermActivity"/> by its session id, a mesh one's from its gateway listing (<see cref="RemoteSessionInfo.Activity"/>).
/// Idle with nothing waiting in its queue types straight through; busy, asking, unknown, or a non-empty queue adds TEXT to the
/// CLI's prompt queue instead (<see cref="PromptQueue.Add"/> through this machine's <see cref="MeshUiReplica"/>, caught up and
/// flushed as <c>orchestrator ui set</c> does, keyed by the target's session id) and prints <c>queued #n for &lt;cli&gt;</c>, so the
/// text waits its turn rather than landing mid-turn. <c>--now</c> keeps the old immediate send, whatever the CLI is doing.</para>
/// <para>M.ORCH-T864 moved automated nudges away from typing straight into a CLI's input because that used to land mid-sentence
/// over whatever the user was live-typing; this command reintroduces direct injection by explicit design (confirmed with the
/// user, 2026-11-26) for intentional, caller-initiated use, never background nudging -- the same trust boundary the local pipe
/// itself already carries (HostPipes.cs, ElevatedPipeSecurity: same user, same session).</para>
/// </summary>
internal sealed class SendKeysCommand : AsyncCommand<SendKeysCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<TARGET>")]
        [Description("A CLI's pid or repo name (orchestrator clis lists both), MACHINE\\WHO\\REPO for one on any mesh machine, or a session or agent id the mesh places elsewhere; must match exactly one open, hosted CLI.")]
        public string Target { get; init; } = "";

        [CommandArgument(1, "<TEXT>")]
        [Description("Typed into the CLI's input, then Enter -- as if it were pasted and Enter pressed right after.")]
        public string Text { get; init; } = "";

        [CommandOption("--now")]
        [Description("Type it straight in whatever the CLI is doing (busy, asking, or with prompts queued), skipping its queue.")]
        public bool Now { get; init; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings)
    {
        var cycler = new ContextCycler();
        var now = DateTime.UtcNow;
        var roster = CliRoster.Read(Ctx.Store().Db) is { } r && now - r.WrittenUtc <= CliRoster.FreshFor
            ? r
            : new CliRosterFile(now, CliRoster.Build(cycler, new BillingSwitch(cycler.Directory), new HostSessionScanner(OrchestratorOptions.Load()).Scan(), now));

        MeshUiReplica? replica = null;
        MeshUiState? state = null;
        if (!settings.Now && MeshUiState.For(Ctx.Settings) is not null && (replica = UiCli.CaughtUp(out state, out var queueExit)) is null) return queueExit;
        var queue = settings.Now ? null : new SendKeysQueue(replica, state is { } shared ? r => Flush(r, shared) : null);

        var target = settings.Target;
        if (SendKeysRemote.ParsePath(target) is { } path)
        {
            if (!SendKeysRemote.IsHere(path.Machine)) return await SendToPeerAsync(path.Machine, $"{path.Who}\\{path.Repo}",
                sessions => SendKeysRemote.PickByPath(sessions, path.Repo, path.Who, MemberEmail(path.Who)), settings.Text, queue).ConfigureAwait(false);
            var (pid, localError) = SendKeysRemote.LocalPid(MailTargets.Live(cycler, new AccountDirs()), path.Repo, path.Who, MemberEmail(path.Who));
            if (pid is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(localError!)}[/]"); return 1; }
            target = pid.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var (row, cliError) = SendKeysTarget.ResolveCli(roster.Clis, target);
        // A hosted CLI by its CliHost id (orchestrator term list): the roster has no row for one before its first turn, such as one
        // just reopened after a crash.
        if (row is null && TermSessions.Enumerate().FirstOrDefault(s => !s.Exited && s.Id.Equals(target.Trim(), StringComparison.OrdinalIgnoreCase)) is { } hosted)
            return await TypeAsync(hosted.Id, $"{hosted.Repo ?? "CLI"} (session {hosted.Id})", settings.Text, queue).ConfigureAwait(false);
        if (row is null && !int.TryParse(target.Trim(), out _) && MeshRow(target) is { } elsewhere)
        {
            if (elsewhere.Row is not { } mesh) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(elsewhere.Error!)}[/]"); return 2; }
            return await SendToPeerAsync(mesh.Machine, target.Trim(), sessions => SendKeysRemote.PickByRow(sessions, mesh), settings.Text, queue).ConfigureAwait(false);
        }
        // A CLI that is a chat (M.ORCH-T4863) takes the text as a chat message: named by its chat id or folder, or the CLI the
        // target matched running as the chat's agent.
        if ((row is null || SendKeysTarget.ResolveSession(row, TermSessions.Enumerate()).Session is null)
            && SendKeysTarget.ResolveChat(MindAttic.SideBar.Chats.ChatIndexFile.Open(), target, row) is { } chat)
            return await SendKeysRemote.SendToChatAsync(chat, settings.Text).ConfigureAwait(false);
        if (row is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(cliError!)}[/]"); return 1; }

        var (session, sessionError) = SendKeysTarget.ResolveSession(row, TermSessions.Enumerate());
        if (session is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(sessionError!)}[/]"); return 1; }

        return await TypeAsync(session.Id, $"{row.Repo} (pid {row.Pid})", settings.Text, queue).ConfigureAwait(false);
    }

    /// <summary>Types <paramref name="text"/> into CliHost session <paramref name="id"/>, or leaves it in its prompt queue when that
    /// is where it belongs; <paramref name="who"/> names the CLI in what is printed.</summary>
    private static async Task<int> TypeAsync(string id, string who, string text, SendKeysQueue? queue)
    {
        var activity = TermActivity.Read(DateTime.UtcNow).TryGetValue(id, out var badge) ? badge.Activity : null;
        if (queue?.Route(id, activity, text, who) is { } queued) return Say(queued);

        try
        {
            await TermSendKeys.SendAsync(id, text).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException)
        {
            AnsiConsole.MarkupLine($"[red]Couldn't send to {Markup.Escape(who)}: {Markup.Escape(ex.Message)}.[/]");
            return 1;
        }
        AnsiConsole.MarkupLine($"[green]Sent to {Markup.Escape(who)}.[/]");
        return 0;
    }

    /// <summary>Sends this machine's pending shared UI edits (the queued prompt) and pokes the mesh peers, as <c>orchestrator ui
    /// set</c> does, so every node's queue shows it now.</summary>
    private static void Flush(MeshUiReplica replica, MeshUiState state)
    {
        if (MindAttic.SideBar.Mesh.Transport.SqlReplicaSync.For(replica, Ctx.Settings, state) is not { } store) return;
        var keys = replica.Outbox.Select(o => o.Key).ToList();
        store.Flush();
        UiCli.PokePeers(keys.Select(k => replica.Get(k)?.Rev ?? 0).DefaultIfEmpty(0).Max(), replica.Epoch);
    }

    /// <summary>Prints a result green (0) or red, and answers its code.</summary>
    private static int Say((int Code, string Message) result)
    {
        AnsiConsole.MarkupLine(result.Code == 0 ? $"[green]{Markup.Escape(result.Message)}[/]" : $"[red]{Markup.Escape(result.Message)}[/]");
        return result.Code;
    }

    /// <summary>The mesh's agent directory row for a session or agent id on another machine; null when this machine isn't in a
    /// mesh or the directory doesn't know it (or places it here), so the local error stands.</summary>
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

    /// <summary>Delivers the keys through mesh machine <paramref name="machine"/>'s gateway; 0 when sent, 2 (said in red) when not.</summary>
    private static async Task<int> SendToPeerAsync(string machine, string what,
        Func<IReadOnlyList<RemoteSessionInfo>, (RemoteSessionInfo? Session, string? Error)> pick, string text, SendKeysQueue? queue)
    {
        var store = Ctx.Store();
        var remote = GatewayRemotes.Find(store.LoadSettings().Gateway, machine.Trim());
        if (remote is null) { AnsiConsole.MarkupLine($"[red]No mesh machine named {Markup.Escape(machine.Trim())} is known here: orchestrator mesh join pairs this machine with the mesh's members.[/]"); return 2; }
        if (!GatewayRemotes.IsMeshPeer(remote)) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(remote.Name)} is a gateway remote here but not a paired mesh peer: run orchestrator mesh join (--again to pair anew).[/]"); return 2; }
        using var client = new GatewayClient(remote, () => GatewayRemotes.Find(store.LoadSettings().Gateway, remote.Name), () => MeshJoin.NoteRefused(store, remote.Name));
        return Say(await SendKeysRemote.DeliverAsync(new SendKeysRemote.GatewayPeer(client, store.LoadSettings().Gateway.MeshTransport), what, pick, text, CancellationToken.None, queue).ConfigureAwait(false));
    }
}

/// <summary>
/// <c>send-keys</c> to a CLI hosted on another mesh machine (M.ORCH-T2809): parsing <c>machine\who\repo</c>, picking the session
/// from that machine's gateway listing, and sending the keys over its gateway stream.
/// </summary>
internal static class SendKeysRemote
{
    /// <summary>What delivery needs of a mesh machine's gateway, so tests run it against a fake.</summary>
    internal interface IPeer
    {
        string Name { get; }
        Task<GatewayListing> ListAsync(CancellationToken ct);
        Task<Stream> ConnectAsync(string sessionId, CancellationToken ct);
    }

    /// <summary>A real gateway, opened with this machine's peer key; its streams are interactive, over the way
    /// <paramref name="transport"/> (the <c>mesh.transport</c> setting) chooses (<see cref="PeerStreams"/>).</summary>
    internal sealed class GatewayPeer(GatewayClient client, string? transport) : IPeer
    {
        private readonly Func<string, bool, CancellationToken, Task<Stream>> connect = PeerStreams.For(client, transport);
        public string Name => client.Remote.Name;
        public Task<GatewayListing> ListAsync(CancellationToken ct) => client.ListAsync(ct);
        public Task<Stream> ConnectAsync(string sessionId, CancellationToken ct) => connect(sessionId, false, ct);
    }

    /// <summary><c>machine\who\repo</c> (backslashes or slashes, three non-empty parts); null for any other target.</summary>
    internal static (string Machine, string Who, string Repo)? ParsePath(string target)
    {
        var parts = target.Trim().Split('\\', '/');
        return parts.Length == 3 && parts.All(p => p.Trim().Length > 0) ? (parts[0].Trim(), parts[1].Trim(), parts[2].Trim()) : null;
    }

    /// <summary>Whether <paramref name="machine"/> names this machine.</summary>
    internal static bool IsHere(string machine) => string.Equals(machine.Trim(), Environment.MachineName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a CLI's <paramref name="login"/> is who's: the email <paramref name="email"/> who resolved to, who as an
    /// email, or who as the part before the @.</summary>
    internal static bool IsLogin(string? login, string who, string? email)
    {
        if (string.IsNullOrWhiteSpace(login)) return false;
        login = login.Trim();
        if (email is not null && login.Equals(email.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        if (login.Equals(who.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        var at = login.IndexOf('@');
        return at > 0 && login[..at].Equals(who.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The one live gateway session running <paramref name="repo"/> on who's login; null with why for none or several.</summary>
    internal static (RemoteSessionInfo? Session, string? Error) PickByPath(IReadOnlyList<RemoteSessionInfo> sessions, string repo, string who, string? email) =>
        Single([.. sessions.Where(s => string.Equals(s.Repo?.Trim(), repo.Trim(), StringComparison.OrdinalIgnoreCase)
            && !string.Equals(s.State, "exited", StringComparison.OrdinalIgnoreCase) && IsLogin(s.Login, who, email))],
            $"{repo.Trim()} on {who.Trim()}'s login");

    /// <summary>The gateway session of a directory row: the one whose CLI has the row's pid, else the one running its agent.</summary>
    internal static (RemoteSessionInfo? Session, string? Error) PickByRow(IReadOnlyList<RemoteSessionInfo> sessions, MeshAgents.Row row)
    {
        List<RemoteSessionInfo> matches = row.Pid is { } pid ? [.. sessions.Where(s => s.CliPid == pid)] : [];
        if (matches.Count == 0 && !string.IsNullOrWhiteSpace(row.AgentId))
            matches = [.. sessions.Where(s => string.Equals(s.Agent?.Trim(), row.AgentId.Trim(), StringComparison.OrdinalIgnoreCase))];
        return Single(matches, $"agent {row.AgentId ?? "?"} (pid {row.Pid?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"})");
    }

    internal static async Task<int> SendToChatAsync(MindAttic.SideBar.Chats.OpenChatEntry chat, string text)
    {
        try
        {
            await MindAttic.SideBar.Chats.ChatHostDirect.SendAsync(chat.ChatId, text).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AnsiConsole.MarkupLine($"[red]Couldn't send to chat {Markup.Escape(chat.Title)}: {Markup.Escape(ex.Message)}.[/]");
            return 1;
        }
        AnsiConsole.MarkupLine($"[green]Sent to chat {Markup.Escape(chat.Title)} ({Markup.Escape(chat.ChatId)}).[/]");
        return 0;
    }

    private static (RemoteSessionInfo? Session, string? Error) Single(List<RemoteSessionInfo> matches, string what) => matches.Count switch
    {
        0 => (null, $"no hosted CLI there runs {what}: it ended, or isn't a dashboard tab"),
        1 => (matches[0], null),
        _ => (null, $"{matches.Count} hosted CLIs there run {what}: name a session or agent id instead"),
    };

    /// <summary>The directory row TARGET names, by session id first, then agent id; (null, null) when it names none, an error
    /// when the agent runs in more than one CLI.</summary>
    internal static (MeshAgents.Row? Row, string? Error) PickRow(MeshAgents.Row? bySession, IReadOnlyList<MeshAgents.Row> byAgent, string target) =>
        bySession is not null ? (bySession, null) : byAgent.Count switch
        {
            0 => (null, null),
            1 => (byAgent[0], null),
            _ => (null, $"Agent {target.Trim()} runs in {byAgent.Count} CLIs ({string.Join(", ", byAgent.Select(r => r.Machine))}): name a session id instead."),
        };

    /// <summary>The pid of the one CLI on this machine running <paramref name="repo"/> on who's login; null with why otherwise.</summary>
    internal static (int? Pid, string? Error) LocalPid(IReadOnlyList<LiveCli> live, string repo, string who, string? email)
    {
        var matches = live.Where(c => string.Equals(c.Folder, repo.Trim(), StringComparison.OrdinalIgnoreCase) && IsLogin(c.Login, who, email))
            .Select(c => c.Pid).Distinct().ToList();
        return matches.Count switch
        {
            0 => (null, $"No open CLI here runs {repo.Trim()} on {who.Trim()}'s login (orchestrator clis lists them)."),
            1 => (matches[0], null),
            _ => (null, $"{matches.Count} open CLIs here run {repo.Trim()} on {who.Trim()}'s login: name the pid instead."),
        };
    }

    /// <summary>Lists <paramref name="peer"/>'s sessions, picks the target, and types the text then Enter over its gateway stream:
    /// (0, what was sent) or (2, why not): the machine unreachable, the CLI not there, or the stream failing. With a
    /// <paramref name="queue"/> (no <c>--now</c>, M.ORCH-T3163), a session the listing doesn't badge idle, or one with prompts
    /// waiting, gets the text queued under its session id instead, and nothing is opened.</summary>
    internal static async Task<(int Code, string Message)> DeliverAsync(IPeer peer, string what,
        Func<IReadOnlyList<RemoteSessionInfo>, (RemoteSessionInfo? Session, string? Error)> pick, string text, CancellationToken ct,
        SendKeysQueue? queue = null)
    {
        var listing = await peer.ListAsync(ct).ConfigureAwait(false);
        if (!listing.Online) return (2, $"Couldn't reach {peer.Name}: {listing.Problem ?? "no answer"}.");
        var (session, error) = pick(listing.Sessions);
        if (session is null) return (2, $"{peer.Name}: {error}.");
        if (queue?.Route(session.Id, session.Activity, text, $"{what} on {peer.Name}") is { } queued) return queued;
        try
        {
            await TermSendKeys.SendAsync(c => peer.ConnectAsync(session.Id, c), text).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or InvalidDataException or UnauthorizedAccessException
                                   or InvalidOperationException or System.Net.WebSockets.WebSocketException)
        {
            return (2, $"Couldn't send to {what} on {peer.Name}: {ex.Message}.");
        }
        return (0, $"Sent to {what} on {peer.Name} (session {session.Id}).");
    }
}

/// <summary>
/// <c>send-keys</c>'s queue-unless-idle rule (M.ORCH-T3163): whether TEXT goes straight in or waits in the target CLI's prompt
/// queue (<see cref="PromptQueue"/>, keyed by its CliHost session id), and the adding. Built only without <c>--now</c>;
/// <paramref name="replica"/> is null when this machine isn't in a mesh (no queue: an idle CLI is still typed into, any other is
/// refused), and <paramref name="flush"/> sends a new item to the shared database (null in tests).
/// </summary>
internal sealed class SendKeysQueue(MeshUiReplica? replica, Action<MeshUiReplica>? flush = null)
{
    /// <summary>Whether TEXT waits: unless <paramref name="now"/>, when the badge isn't idle (busy, asking, or unknown) or
    /// <paramref name="waiting"/> prompts are already queued ahead of it.</summary>
    internal static bool ShouldQueue(string? activity, int waiting, bool now = false) =>
        !now && (waiting > 0 || !string.Equals(activity?.Trim(), TermActivity.Idle, StringComparison.OrdinalIgnoreCase));

    /// <summary>Null when <paramref name="text"/> should be typed now (the CLI idle with an empty queue); otherwise the result:
    /// (0, <c>queued #n for &lt;cli&gt;</c>) once it is added at the end of <paramref name="sessionId"/>'s queue, as this machine, or
    /// (3, why) when there is no queue here to add it to.</summary>
    internal (int Code, string Message)? Route(string sessionId, string? activity, string text, string cli)
    {
        var waiting = replica is null ? 0 : PromptQueue.Items(replica, sessionId).Count;
        if (!ShouldQueue(activity, waiting)) return null;
        if (replica is null)
            return (3, $"{cli} is {activity ?? "in an unknown state"} and this machine isn't in a mesh, so it has no queue to wait in: pass --now to type it anyway.");
        var item = PromptQueue.Add(replica, sessionId, text, Environment.MachineName);
        var position = PromptQueue.Items(replica, sessionId).Select(i => i.Id).ToList().IndexOf(item.Id) + 1;
        flush?.Invoke(replica);
        return (0, $"queued #{position} for {cli}");
    }
}

/// <summary>Resolves <c>send-keys</c>'s TARGET to one open CLI and the hosted CliHost session it runs under (M.ORCH-T2262).</summary>
internal static class SendKeysTarget
{
    /// <summary>The roster row TARGET names: its pid when it parses as one, else its repo (case-insensitive, exact); null with
    /// why when it matches none or more than one open CLI.</summary>
    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>The one open chat <paramref name="target"/> names (M.ORCH-T4863): its chat id, else the one chat in
    /// <paramref name="row"/>'s folder, else the one chat in a folder of that name; null when none or more than one matches.</summary>
    internal static MindAttic.SideBar.Chats.OpenChatEntry? ResolveChat(IReadOnlyList<MindAttic.SideBar.Chats.OpenChatEntry> chats, string target, CliRow? row)
    {
        var key = target.Trim();
        if (chats.FirstOrDefault(c => string.Equals(c.ChatId, key, StringComparison.OrdinalIgnoreCase)) is { } byId) return byId;
        if (row?.Cwd is { Length: > 0 } cwd && chats.Where(c => SameFolder(c.Cwd, cwd)).ToList() is [var byCwd]) return byCwd;
        return chats.Where(c => string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(c.Cwd)), key, StringComparison.OrdinalIgnoreCase)).ToList()
            is [var byFolder] ? byFolder : null;
    }

    internal static (CliRow? Row, string? Error) ResolveCli(IReadOnlyList<CliRow> clis, string target)
    {
        target = target.Trim();
        if (target.Length == 0) return (null, "Name a target: a CLI's pid or repo (orchestrator clis lists them).");
        var matches = int.TryParse(target, out var pid)
            ? clis.Where(c => c.Pid == pid).ToList()
            : clis.Where(c => c.Repo.Equals(target, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count switch
        {
            0 => (null, $"No open CLI matches {target} (orchestrator clis lists them)."),
            1 => (matches[0], null),
            _ => (null, $"{target} matches {matches.Count} open CLIs: name the pid instead."),
        };
    }

    /// <summary>The hosted CliHost session <paramref name="row"/>'s CLI runs under: the one whose host started it, directly
    /// or through processes between (its CLI is the host's ConPTY child). Null with why when none or more than one hosted
    /// session claims that pid.</summary>
    internal static (TermSessionRecord? Session, string? Error) ResolveSession(CliRow row, IReadOnlyList<TermSessionRecord> sessions,
        IReadOnlyDictionary<int, int>? parents = null)
    {
        var map = parents ?? ProcessTree.ParentMap();
        var matches = sessions.Where(s => ProcessTree.IsAncestor(s.HostPid, row.Pid, map)).ToList();
        return matches.Count switch
        {
            0 => (null, $"{row.Repo} (pid {row.Pid}) isn't running under a CliHost: send-keys only reaches a hosted CLI (a dashboard tab)."),
            1 => (matches[0], null),
            _ => (null, $"pid {row.Pid} matches {matches.Count} hosted sessions."),
        };
    }
}
