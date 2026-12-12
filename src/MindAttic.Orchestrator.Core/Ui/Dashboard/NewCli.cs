using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>
/// The New CLI dialog's start without a window (M.ORCH-T3741): <see cref="NewCliCommand"/> checked against the Launcher's
/// providers, and a terminal CLI started headless on this machine the way a dispatched ticket's is (its <c>.pane</c> sidecar
/// first, then its TermHost), so any dashboard docks it under its login once the host registers. Another mesh machine's start goes
/// to that machine's gateway (M.ORCH-T4038), whose own Core starts it with its own guards and lists it in its sidebar section. The
/// WPF host handles the same command with its own embedded tab instead. A chat page opens in ChatHost through the registered <see cref="ChatOpener"/> (M.ORCH-T4059).
/// </summary>
/// <summary>
/// A chat for ChatHost to open (<see cref="NewCli.ChatOpener"/>): its login email ("" the global login) and folder, with a model id,
/// a first prompt, a Claude session to resume, a title, and the claim's agent id its claude.exe runs as (M.ORCH-T4860), each
/// optional.
/// </summary>
public sealed record ChatOpenRequest(string Login, string Cwd)
{
    public string? Model { get; init; }
    public string? Prompt { get; init; }
    public string? Resume { get; init; }
    public string? Title { get; init; }
    public string? AgentId { get; init; }
}

public static class NewCli
{
    /// <summary>The page kinds a CLI opens as.</summary>
    public const string Terminal = "terminal", Chat = "chat";

    /// <summary>The Launcher's providers with the models each offers (<see cref="LauncherProviders.ModelsFor"/>).</summary>
    public static IReadOnlyList<CliProviderChoice> Providers(string? settingsPath = null) =>
        [.. LauncherProviders.All(settingsPath).Select(p => new CliProviderChoice(p.Key, p.Name, LauncherProviders.ModelsFor(p)))];

    /// <summary>What's wrong with <paramref name="p"/>'s provider, page kind and model, beside its login and repo.</summary>
    public static IEnumerable<string> Problems(NewCliCommand p, IReadOnlyList<CliProviderChoice>? providers = null)
    {
        var provider = p.Provider ?? Orchestrator.Providers.Claude;
        if (!(providers ?? Providers()).Any(c => c.Key.Equals(provider, StringComparison.OrdinalIgnoreCase)))
            yield return $"Not a provider: \"{provider}\".";
        if (p.Kind is { } kind && kind != Terminal && kind != Chat)
            yield return $"Not a page kind: \"{kind}\" (terminal or chat).";
        if (p.Kind == Chat && !provider.Equals(Orchestrator.Providers.Claude, StringComparison.OrdinalIgnoreCase))
            yield return "Only Claude opens as a chat.";
        if (p.Model is { } model && model.Any(char.IsWhiteSpace))
            yield return $"Not a model id: \"{model}\".";
        if (p.CommandLine is null)
        {
            if (p.Title is not null) yield return "A title goes with a command line.";
            yield break;
        }
        if (string.IsNullOrWhiteSpace(p.CommandLine)) yield return "The command line is blank.";
        if (p.Title is not null && string.IsNullOrWhiteSpace(p.Title)) yield return "The title is blank.";
        if (p.Machine is not null) yield return "A command line starts on this machine only.";
        if (p.Kind == Chat) yield return "A command line opens as a terminal.";
        if (p.Elevated) yield return "A command line doesn't run elevated.";
    }

    /// <summary>Handles <see cref="NewCliCommand"/> and <see cref="CliProvidersCommand"/> on <paramref name="commands"/>.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        commands.Handle<NewCliCommand, bool>(NewCliCommand.Name, (p, ct) =>
            IsPeer(model, p.Machine) ? StartOnPeerAsync(model, p, ct)
            : KindOf(model, p) == Chat ? OpenChatAsync(model, p with { Machine = null, Kind = Chat }, ct)
            : Task.Run(() => Start(model, p with { Machine = null }), ct));
        commands.Handle<CliProvidersCommand, IReadOnlyList<CliProviderChoice>>(CliProvidersCommand.Name, _ => Providers());
    }

    /// <summary>
    /// The page <paramref name="p"/> opens as on this machine. A kind given is kept. With none, a Claude CLI opens as a chat
    /// (M.ORCH-T4853): headless in ChatHost, its output formatted on the page and answered from the composer, never a raw
    /// terminal. A raw command line, an elevated start, another provider, or a process with no link to ChatHost stays a terminal.
    /// </summary>
    internal static string KindOf(DashboardModel model, NewCliCommand p) =>
        p.Kind ?? (p.CommandLine is null && !p.Elevated
            && (p.Provider ?? Orchestrator.Providers.Claude).Equals(Orchestrator.Providers.Claude, StringComparison.OrdinalIgnoreCase)
            && ChatOpeners.TryGetValue(model, out _) ? Chat : Terminal);

    /// <summary>Starts <paramref name="p"/>'s CLI headless on this machine; false, with why logged, when it can't.</summary>
    public static bool Start(DashboardModel model, NewCliCommand p)
    {
        var log = OrchestratorLog.For("Dashboard");
        bool No(string why)
        {
            log.Warning("New CLI: {Repo:l} on {Login:l} not started: {Why:l}", p.Repo, p.Login, why);
            return false;
        }
        if (p.Machine is not null) return No($"{p.Machine} is another machine, whose gateway starts it");
        if (p.Kind == Chat) return No("a chat page opens through ChatHost (OpenChatAsync)");
        if (Directory(p.Repo) is not { } target) return No($"{p.Repo} is neither a roster repo nor a folder");
        var raw = p.CommandLine is not null;
        if (!raw && !ApiKeyPerson.Is(p.Login) && AccountDirs.Normalize(p.Login) is { } email && LoginLocks.IsLocked(LoginLocks.Load(model.Store), email))
            return No($"{p.Login} is locked");
        var settings = model.Store.LoadSettings();
        if ((NodeAdmission.StartHeld(settings) ?? DiskGuard.StartHeld(settings)) is { } held) return No(held);
        if (raw && p.Elevated) return No("a command line doesn't run elevated");
        if (raw) return StartRaw(target.Path, p.Title?.Trim() ?? target.Title, p.CommandLine!, No);
        if (Dispatcher.LoginOf(p.Login) is not { } login) return No($"{p.Login} isn't signed in on this machine");

        var provider = p.Provider ?? Orchestrator.Providers.Claude;
        var request = model.Control.RepoPaneRequest(target.Title, target.Path, provider, string.IsNullOrWhiteSpace(p.Prompt) ? null : p.Prompt,
            login.ConfigDir, login.Email, model: string.IsNullOrWhiteSpace(p.Model) ? null : p.Model.Trim()) with { Elevated = p.Elevated };
        var id = Term.TermProtocol.NewSessionId();
        var spec = TermLaunchSpec.From(request) with { Id = id };
        TermPaneFile.Write(id, request);
        try
        {
            if (spec.Elevated) TermLauncher.StartElevated(spec, TimeSpan.FromSeconds(settings.ElevatedTermWaitSeconds));
            else TermLauncher.Start(spec);
        }
        catch (InvalidOperationException ex)
        {
            TermPaneFile.Delete(id);
            return No(ex.Message);
        }
        log.Information("New CLI: started {Provider:l} in {Repo:l} on {Login:l}", provider, target.Title, p.Login);
        return true;
    }

    /// <summary>Opens chats in ChatHost for <paramref name="model"/>: login email ("" the global login), folder, model id (or null)
    /// a first prompt to send (or null) and a Claude session id to resume (or null) in, the new chat's id out. Registered by the process holding the ChatHost link (UiHost); none, and a chat page isn't opened.</summary>
    public delegate Task<string> ChatOpener(ChatOpenRequest request, CancellationToken ct);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DashboardModel, ChatOpener> ChatOpeners = [];

    /// <summary>Has <paramref name="model"/>'s chat New CLIs opened through <paramref name="open"/>.</summary>
    public static void OpenChatsWith(DashboardModel model, ChatOpener open) => ChatOpeners.AddOrUpdate(model, open);

    /// <summary>Sends <paramref name="text"/> to chat <paramref name="chatId"/> as a message; registered by the process holding the
    /// ChatHost link (UiHost) beside its <see cref="ChatOpener"/> (M.ORCH-T4859).</summary>
    public delegate Task SendChat(string chatId, string text, CancellationToken ct);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DashboardModel, SendChat> ChatSenders = [];

    /// <summary>Has <paramref name="model"/>'s chats take messages through <paramref name="send"/>.</summary>
    public static void SendChatsWith(DashboardModel model, SendChat send) => ChatSenders.AddOrUpdate(model, send);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DashboardModel, Func<IReadOnlyList<ChatRow>>> ChatListers = [];

    /// <summary>Has <paramref name="model"/>'s quick save see ChatHost's open chats through <paramref name="list"/> (the chats slice's).</summary>
    public static void ListChatsWith(DashboardModel model, Func<IReadOnlyList<ChatRow>> list) => ChatListers.AddOrUpdate(model, list);

    /// <summary>The chat lister registered for <paramref name="model"/>, if any.</summary>
    internal static bool TryChatLister(DashboardModel model, out Func<IReadOnlyList<ChatRow>> list) => ChatListers.TryGetValue(model, out list!);

    /// <summary>The chat sender registered for <paramref name="model"/>, if any.</summary>
    internal static bool TryChatSender(DashboardModel model, out SendChat send) => ChatSenders.TryGetValue(model, out send!);

    /// <summary>The chat opener registered for <paramref name="model"/>, if any.</summary>
    internal static bool TryChatOpener(DashboardModel model, out ChatOpener open) => ChatOpeners.TryGetValue(model, out open!);

    /// <summary>Opens <paramref name="p"/>'s chat in ChatHost on this machine with the same login, lock and guard checks as a
    /// terminal's (M.ORCH-T4059); ChatHost's <c>chat.launchEnv</c> trusts the folder and sets the login's environment. It shows as a
    /// chat tab under its login once listed. False, with why logged, when it can't.</summary>
    public static async Task<bool> OpenChatAsync(DashboardModel model, NewCliCommand p, CancellationToken ct)
    {
        var log = OrchestratorLog.For("Dashboard");
        bool No(string why)
        {
            log.Warning("New CLI: chat in {Repo:l} on {Login:l} not opened: {Why:l}", p.Repo, p.Login, why);
            return false;
        }
        if (!ChatOpeners.TryGetValue(model, out var open)) return No("this process has no link to ChatHost");
        if (Directory(p.Repo) is not { } target) return No($"{p.Repo} is neither a roster repo nor a folder");
        var global = ApiKeyPerson.Is(p.Login);
        if (!global && AccountDirs.Normalize(p.Login) is { } email && LoginLocks.IsLocked(LoginLocks.Load(model.Store), email))
            return No($"{p.Login} is locked");
        var settings = model.Store.LoadSettings();
        if ((NodeAdmission.StartHeld(settings) ?? DiskGuard.StartHeld(settings)) is { } held) return No(held);
        string login;
        if (global) login = "";
        else if (Dispatcher.LoginOf(p.Login) is { } signedIn) login = signedIn.Email ?? p.Login;
        else return No($"{p.Login} isn't signed in on this machine");
        try
        {
            var chatId = await open(new(login, target.Path)
            {
                Model = string.IsNullOrWhiteSpace(p.Model) ? null : p.Model.Trim(),
                Prompt = string.IsNullOrWhiteSpace(p.Prompt) ? null : p.Prompt,
            }, ct).ConfigureAwait(false);
            log.Information("New CLI: opened chat {ChatId:l} in {Repo:l} on {Login:l}", chatId, target.Title, p.Login);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException) { return No(ex.Message); }
    }

    /// <summary>Starts <paramref name="commandLine"/> as it is in <paramref name="folder"/> under a TermHost on no login
    /// (M.ORCH-T4304): no provider, agent id, config folder or key. The log names the tab and the folder, never the command line.</summary>
    private static bool StartRaw(string folder, string title, string commandLine, Func<string, bool> no)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return no("the command line is blank");
        var request = new PaneRequest(title, folder) { CommandLine = commandLine, Repo = title };
        var id = Term.TermProtocol.NewSessionId();
        TermPaneFile.Write(id, request);
        try { TermLauncher.Start(TermLaunchSpec.From(request) with { Id = id }); }
        catch (InvalidOperationException ex)
        {
            TermPaneFile.Delete(id);
            return no(ex.Message);
        }
        OrchestratorLog.For("Dashboard").Warning("New CLI: started a raw command line (cmd.cli.new's commandLine) as tab {Title:l} in {Folder:l} on no login", title, folder);
        return true;
    }

    /// <summary>Whether <paramref name="machine"/> names another mesh machine than this one (the sidebar's node ids).</summary>
    internal static bool IsPeer(DashboardModel model, string? machine) =>
        machine is not null && !model.Sidebar.Slice.Machines.Any(m => m.IsThis && string.Equals(m.NodeId, machine, StringComparison.OrdinalIgnoreCase));

    /// <summary>Starts <paramref name="p"/>'s CLI on mesh machine <see cref="NewCliCommand.Machine"/> through its gateway paired here,
    /// as WPF's StartOnPeerAsync does (<paramref name="client"/> makes the gateway's client; <see cref="GatewayClient"/> by default);
    /// that machine's Core checks its own lock, RAM, disk and pacing guards. False, with why logged, when no gateway to it is
    /// paired here, it's a chat, or the peer didn't start it.</summary>
    public static async Task<bool> StartOnPeerAsync(DashboardModel model, NewCliCommand p, CancellationToken ct,
        Func<GatewayRemote, IGatewayStarter>? client = null)
    {
        var log = OrchestratorLog.For("Dashboard");
        if (p.Kind == Chat)
        {
            log.Warning("New CLI: {Repo:l} on {Machine:l} not started: a chat page opens through ChatHost, which doesn't open chats yet", p.Repo, p.Machine);
            return false;
        }
        PeerStart answer;
        try
        {
            if (GatewayRemotes.Find(model.Store.LoadSettings().Gateway, p.Machine!) is not { } remote)
                answer = new(1, $"no gateway to {p.Machine} is paired here");
            else
            {
                using var starter = (client ?? (r => new GatewayStarter(model, r)))(remote);
                answer = await starter.StartAsync(p.Repo, p.Login, string.IsNullOrWhiteSpace(p.Prompt) ? null : p.Prompt, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException) { answer = new(1, ex.Message); }
        PeerCommands.Say(model, p.Machine!, p.Login, false, p.Repo, answer);
        if (answer.ExitCode != 0)
        {
            log.Warning("New CLI: {Repo:l} on {Machine:l} not started: {Why:l}", p.Repo, p.Machine, answer.Output);
            return false;
        }
        log.Information("New CLI: started {Repo:l} on {Login:l} on {Machine:l}", p.Repo, p.Login, p.Machine);
        return true;
    }

    /// <summary>A gateway that starts a CLI on its machine.</summary>
    public interface IGatewayStarter : IDisposable
    {
        Task<PeerStart> StartAsync(string repo, string login, string? prompt, CancellationToken ct);
    }

    private sealed class GatewayStarter(DashboardModel model, GatewayRemote remote) : IGatewayStarter
    {
        private readonly GatewayClient client = new(remote, () => GatewayRemotes.Find(model.Store.LoadSettings().Gateway, remote.Name),
            () => Mesh.MeshJoin.NoteRefused(model.Store, remote.Name));

        public Task<PeerStart> StartAsync(string repo, string login, string? prompt, CancellationToken ct) => client.StartOnPeerAsync(repo, login, prompt, ct);

        public void Dispose() => client.Dispose();
    }

    /// <summary>Where <paramref name="repo"/> runs: an existing folder's full path as itself, else the roster repo of that name.</summary>
    internal static (string Title, string Path)? Directory(string repo, Func<IReadOnlyList<RosterProject>>? roster = null)
    {
        var text = repo.Trim();
        if (System.IO.Path.IsPathFullyQualified(text) && System.IO.Directory.Exists(text))
            return (System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(text)) is { Length: > 0 } name ? name : text, text);
        return (roster ?? (() => ProjectRoster.Load()))().FirstOrDefault(r => r.Name.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } project
            ? (project.Name, project.Path) : null;
    }
}
