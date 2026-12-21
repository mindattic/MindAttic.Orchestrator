using MindAttic.SideBar.Activity;
using MindAttic.SideBar.Billing;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Ui.Contract;

namespace MindAttic.SideBar.Ui.Dashboard;

/// <summary>
/// The New CLI dialog's start without a window (M.ORCH-T3741): <see cref="NewCliCommand"/> checked against the Launcher's
/// providers, and a terminal CLI started headless on this machine the way a dispatched ticket's is (its <c>.pane</c> sidecar
/// first, then its CliHost), so any dashboard docks it under its login once the host registers. Another mesh machine's start goes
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
    /// <summary>The CLI the chat runs (M.ORCH-T4883): null for Claude, else a provider ChatHost has an engine for (<see cref="NewCli.ChatProviders"/>).</summary>
    public string? Provider { get; init; }
    /// <summary>Whether its claude.exe runs elevated (M.ORCH-T4886): ChatHost starts it through a UAC prompt when the chat's
    /// first message goes. Claude only.</summary>
    public bool Elevated { get; init; }
}

public static class NewCli
{
    /// <summary>The page kinds a CLI opens as.</summary>
    public const string Terminal = "terminal", Chat = "chat";

    /// <summary>The providers ChatHost runs headless as chats: Claude (M.ORCH-T4853), Codex (M.ORCH-T4883), Gemini, which runs
    /// Antigravity (M.ORCH-T4887), and Kimi (M.ORCH-T4888), the last two over the Agent Client Protocol; and Lite (M.ORCH-T5344).</summary>
    public static readonly IReadOnlyList<string> ChatProviders =
        [SideBar.Providers.Claude, SideBar.Providers.Codex, SideBar.Providers.Gemini, ProviderCredentials.Kimi, SideBar.Providers.Lite];

    /// <summary>Whether <paramref name="provider"/> is <see cref="SideBar.Providers.Lite"/>: a CliLite, no Launcher CLI, a chat on any
    /// member's login or the API key's (M.ORCH-T5490).</summary>
    public static bool IsLite(string? provider) => SideBar.Providers.Lite.Equals(provider, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="provider"/> (null for Claude) opens as a chat.</summary>
    public static bool IsChatProvider(string? provider) =>
        ChatProviders.Contains(provider ?? SideBar.Providers.Claude, StringComparer.OrdinalIgnoreCase);

    /// <summary><paramref name="provider"/> as chat.create names it: null for Claude, else the provider's own key.</summary>
    public static string? ChatProviderOf(string? provider) =>
        provider is null || provider.Equals(SideBar.Providers.Claude, StringComparison.OrdinalIgnoreCase) ? null
        : ChatProviders.FirstOrDefault(p => p.Equals(provider, StringComparison.OrdinalIgnoreCase)) ?? provider;

    /// <summary>The Launcher's providers with the models each offers (<see cref="LauncherProviders.ModelsFor"/>).</summary>
    public static IReadOnlyList<CliProviderChoice> Providers(string? settingsPath = null) =>
        [.. LauncherProviders.All(settingsPath).Select(p => new CliProviderChoice(p.Key, p.Name, LauncherProviders.ModelsFor(p)))];

    /// <summary>ClaudeCliLite.exe when it is installed (seam; M.ORCH-T5529), else null and a CliLite opens in ChatHost as before.</summary>
    internal static Func<string?> ClaudeCliLiteExe { get; set; } = () => MindAttic.SideBar.Chats.ClaudeCliLiteLaunch.Exe();

    /// <summary>The Vault's Claude API key (seam), read when a Lite CLI is asked for so a missing one is refused with its reason.</summary>
    internal static Func<string?> LiteKey { get; set; } = () => OrchestratorKeys.ForCurrentUser().ClaudeKey();

    /// <summary>What's wrong with <paramref name="p"/>'s provider, page kind and model, beside its login and repo.</summary>
    public static IEnumerable<string> Problems(NewCliCommand p, IReadOnlyList<CliProviderChoice>? providers = null)
    {
        var provider = p.Provider ?? SideBar.Providers.Claude;
        if (IsLite(provider))
        {
            if (p.Kind == Terminal || p.CommandLine is not null || p.Elevated) yield return "A Lite CLI opens as a chat only.";
            // A CliLite runs on any member's login (Team or Ultra, through Claude Code on that login's plan) or on the API key's,
            // which bills the Vault key per token and so needs one (M.ORCH-T5490).
            if (ApiKeyPerson.Is(p.Login) && string.IsNullOrWhiteSpace(LiteKey())) yield return "A CliLite on the API key bills the Vault's Claude API key, and none is set: add it in MindAttic.Vault, then start it again.";
        }
        else if (!(providers ?? Providers()).Any(c => c.Key.Equals(provider, StringComparison.OrdinalIgnoreCase)))
            yield return $"Not a provider: \"{provider}\".";
        if (p.Kind is { } kind && kind != Terminal && kind != Chat)
            yield return $"Not a page kind: \"{kind}\" (terminal or chat).";
        if (p.Kind == Chat && !IsChatProvider(provider))
            yield return $"Only {string.Join(", ", ChatProviders)} open as chats.";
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
            IsPeer(model, p.Machine) ? Task.FromResult(RefusePeer(p))
            : KindOf(model, p) == Chat ? OpenChatAsync(model, p with { Machine = null, Kind = Chat }, ct)
            : Task.Run(() => Start(model, p with { Machine = null }), ct));
        commands.Handle<CliProvidersCommand, IReadOnlyList<CliProviderChoice>>(CliProvidersCommand.Name, _ => Providers());
    }

    /// <summary>
    /// The page <paramref name="p"/> opens as on this machine. A CLI of a <see cref="ChatProviders"/> provider always opens as a
    /// chat where ChatHost is linked (M.ORCH-T4853, M.ORCH-T4880): headless in ChatHost, its output formatted on the page and
    /// answered from the composer; an elevated Claude one too, its claude.exe started through a UAC prompt (M.ORCH-T4886). A raw
    /// command line, an elevated start of another provider or a process with no link to ChatHost stays a terminal. An explicit
    /// <see cref="Terminal"/> is kept for every provider (owner, 2026-12-13, M.ORCH-T4929): the CLI itself runs under its own
    /// CliHost and shows in its CLIProxy, drawn as the terminal draws it.
    /// </summary>
    internal static string KindOf(DashboardModel model, NewCliCommand p) =>
        p.Kind == Terminal ? Terminal
            : p.CommandLine is null && (!p.Elevated || ChatProviderOf(p.Provider) is null) && IsChatProvider(p.Provider)
              && ChatOpeners.TryGetValue(model, out _) ? Chat : p.Kind ?? Terminal;

    /// <summary>Opens a just-started CLI's own window and brings it forward (M.ORCH-T5117); its session can take a moment to be
    /// listed, so a few tries over about five seconds. Whether its window is shown.</summary>
    private static bool OpenOwnWindow(DashboardModel model, string id)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (CliWindows.Focus(model, id)) return true;
            Thread.Sleep(500);
        }
        return false;
    }

    /// <summary>Starts <paramref name="p"/>'s CLI headless on this machine; false, with why logged, when it can't.</summary>
    public static bool Start(DashboardModel model, NewCliCommand p)
    {
        if (p.Machine is not null) return false;
        // Only the daemon starts a CLI (M.ORCH-T5045): it checks the start and is the CliHost's only parent.
        var started = Engine.EngineDirect.StartCli(new(p.Login, p.Repo, Engine.Contract.EngineCliMode.Terminal, p.Provider, p.Model, p.Prompt,
            p.Elevated ? true : null, p.CommandLine, p.Title), TimeSpan.FromSeconds(model.Store.LoadSettings().EngineCliStartWaitSeconds));
        if (started is { Ok: true, Id: { } added } && !p.OpenWindow) CliVisibility.KeepHeadless(added);
        if (started.Ok)
        {
            OrchestratorLog.For("Dashboard").Information("New CLI: the daemon started {Repo:l} on {Login:l} as {Id:l}", p.Repo, p.Login, started.Id);
            model.TabsFeed.PassNow();
            // The sidebar's + Add (M.ORCH-T5117): the new CLI's own window opens and comes forward at once, as a click on its row does.
            // In the background: the start answers at once, so a saved layout restoring several CLIs doesn't wait on each window.
            if (p.OpenWindow && started.Id is { } id)
                _ = Task.Run(() =>
                {
                    if (!OpenOwnWindow(model, id))
                        OrchestratorLog.For("Dashboard").Warning("New CLI: {Id:l} started but its window didn't open; a click on its row opens it", id);
                });
        }
        else OrchestratorLog.For("Dashboard").Warning("New CLI: {Repo:l} on {Login:l} not started: {Why:l}", p.Repo, p.Login, started.Message);
        return started.Ok;
    }

    /// <summary>Asks the daemon to start <paramref name="request"/>'s CLI exactly as given (a restored tab's, engine.cli.start with
    /// its <c>pane</c>); answers its session id, throwing <see cref="InvalidOperationException"/> with why when it didn't start.</summary>
    public static string StartPaneThroughEngine(JsonStore store, PaneRequest request)
    {
        var started = Engine.EngineDirect.StartCli(new(request.Email ?? "", request.Directory, Engine.Contract.EngineCliMode.Terminal,
            Pane: PaneBroker.Serialize(request)), TimeSpan.FromSeconds(store.LoadSettings().EngineCliStartWaitSeconds));
        return started is { Ok: true, Id: { } id } ? id : throw new InvalidOperationException(started.Message);
    }

    /// <summary>Starts <paramref name="p"/>'s CLI headless under its own CliHost in this process (the daemon's engine.cli.start,
    /// M.ORCH-T5044): its session id, or null with why (also logged).</summary>
    public static (string? Id, string Line) StartHere(JsonStore store, SessionControl control, NewCliCommand p, CancellationToken ct = default)
    {
        var log = OrchestratorLog.For("Dashboard");
        (string?, string) No(string why)
        {
            log.Warning("New CLI: {Repo:l} on {Login:l} not started: {Why:l}", p.Repo, p.Login, why);
            return (null, why);
        }
        if (p.Machine is not null) return No($"{p.Machine} is another machine, whose gateway starts it");
        if (p.Kind == Chat) return No("a chat page opens through ChatHost (OpenChatAsync)");
        if (Directory(p.Repo) is not { } target) return No($"{p.Repo} is neither a roster repo nor a folder");
        if (EnsureCheckoutAsync(p.Repo, target, ct).GetAwaiter().GetResult() is { } unusable) return No(unusable);
        var raw = p.CommandLine is not null;
        if (!raw && !ApiKeyPerson.Is(p.Login) && AccountDirs.Normalize(p.Login) is { } email && LoginLocks.IsLocked(LoginLocks.Load(store), email))
            return No($"{p.Login} is locked");
        var settings = store.LoadSettings();
        if ((NodeAdmission.StartHeld(settings) ?? DiskGuard.StartHeld(settings)) is { } held) return No(held);
        if (raw && p.Elevated) return No("a command line doesn't run elevated");
        if (raw)
        {
            if (string.IsNullOrWhiteSpace(p.CommandLine)) return No("the command line is blank");
            var title = p.Title?.Trim() ?? target.Title;
            try
            {
                var rawId = StartPane(store, new PaneRequest(title, target.Path) { CommandLine = p.CommandLine, Repo = title });
                log.Warning("New CLI: started a raw command line (cmd.cli.new's commandLine) as tab {Title:l} in {Folder:l} on no login", title, target.Path);
                return (rawId, $"{title}: started");
            }
            catch (InvalidOperationException ex) { return No(ex.Message); }
        }
        if (Dispatcher.LoginOf(p.Login) is not { } login) return No($"{p.Login} isn't signed in on this machine");

        var provider = p.Provider ?? SideBar.Providers.Claude;
        var request = control.RepoPaneRequest(target.Title, target.Path, provider, string.IsNullOrWhiteSpace(p.Prompt) ? null : p.Prompt,
            login.ConfigDir, login.Email, model: string.IsNullOrWhiteSpace(p.Model) ? null : p.Model.Trim()) with { Elevated = p.Elevated };
        string id;
        try { id = StartPane(store, request, checkGuards: false); }
        catch (InvalidOperationException ex) { return No(ex.Message); }
        log.Information("New CLI: started {Provider:l} in {Repo:l} on {Login:l}", provider, target.Title, p.Login);
        return (id, $"{target.Title}: started {provider} on {p.Login}");
    }

    /// <summary>Starts <paramref name="request"/>'s CLI headless in a new CliHost (its <c>.pane</c> sidecar first, so any
    /// dashboard docks it once the host registers): a new CLI's, or a restored tab's exactly as saved. Answers its session id;
    /// throws <see cref="InvalidOperationException"/> with why when the memory or disk guard holds new work or it couldn't start.</summary>
    public static string StartPane(JsonStore store, PaneRequest request, bool checkGuards = true)
    {
        var settings = store.LoadSettings();
        if (checkGuards && (NodeAdmission.StartHeld(settings) ?? DiskGuard.StartHeld(settings)) is { } held) throw new InvalidOperationException(held);
        var id = Term.TermProtocol.NewSessionId();
        var spec = TermLaunchSpec.From(request) with { Id = id };
        TermPaneFile.Write(id, request);
        try
        {
            if (spec.Elevated) TermLauncher.StartElevated(spec, TimeSpan.FromSeconds(settings.ElevatedTermWaitSeconds));
            else TermLauncher.Start(spec);
        }
        catch (InvalidOperationException)
        {
            TermPaneFile.Delete(id);
            throw;
        }
        return id;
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
        if (await EnsureCheckoutAsync(p.Repo, target, ct).ConfigureAwait(false) is { } unusable) return No(unusable);
        // The API key's person opens on its own login, whose launch bills the Vault key (ClaudeLaunchEnv.BillsApiKey), never on
        // the global login, which would bill that login's seat (M.ORCH-T4880).
        var apiKey = ApiKeyPerson.Is(p.Login);
        if (!apiKey && AccountDirs.Normalize(p.Login) is { } email && LoginLocks.IsLocked(LoginLocks.Load(model.Store), email))
            return No($"{p.Login} is locked");
        var settings = model.Store.LoadSettings();
        if ((NodeAdmission.StartHeld(settings) ?? DiskGuard.StartHeld(settings)) is { } held) return No(held);
        string login;
        if (apiKey) login = ApiKeyPerson.Email;
        else if (Dispatcher.LoginOf(p.Login) is { } signedIn) login = signedIn.Email ?? p.Login;
        else return No($"{p.Login} isn't signed in on this machine");
        // A CliLite on a member's login is ClaudeCliLite, its own program (M.ORCH-T5529), when it is installed: started with flags, it
        // opens the window itself, and UiHost's link to its engine lists the session here. The API key's CliLite stays ChatHost's.
        if (IsLite(p.Provider) && !apiKey && ClaudeCliLiteExe() is { } exe)
        {
            try
            {
                MindAttic.SideBar.Chats.ClaudeCliLiteLaunch.Start(exe, MindAttic.SideBar.Chats.ClaudeCliLiteLaunch.Arguments(login, target.Path, p.Model, p.Prompt));
                log.Information("New CLI: started ClaudeCliLite in {Repo:l} on {Login:l}", target.Title, p.Login);
                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return No($"ClaudeCliLite couldn't start: {ex.Message}"); }
        }
        // Kimi reads its key only from its config.toml, synced from the Vault before it starts, as for a terminal (M.ORCH-T2042).
        ProviderCredentials.Prepare(ChatProviderOf(p.Provider));
        try
        {
            var chatId = await open(new(login, target.Path)
            {
                Model = string.IsNullOrWhiteSpace(p.Model) ? null : p.Model.Trim(),
                Prompt = string.IsNullOrWhiteSpace(p.Prompt) ? null : p.Prompt,
                Provider = ChatProviderOf(p.Provider),
                Elevated = p.Elevated,
            }, ct).ConfigureAwait(false);
            log.Information("New CLI: opened chat {ChatId:l} in {Repo:l} on {Login:l}", chatId, target.Title, p.Login);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException) { return No(ex.Message); }
    }

    /// <summary>A CLI runs on the machine whose UI starts it (owner, 2026-12-12, M.ORCH-T4891): each mesh node bears its own UI's
    /// CLIs, so no UI starts one on another machine; that machine's own UI starts it there. Always false, logged.</summary>
    private static bool RefusePeer(NewCliCommand p)
    {
        OrchestratorLog.For("Dashboard").Warning("New CLI: {Repo:l} on {Machine:l} not started: a CLI runs on the machine whose UI starts it; start it from {Machine:l}'s own UI",
            p.Repo, p.Machine, p.Machine);
        return false;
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

    /// <summary>A roster repo's checkout, cloned when its folder is missing and fast-forwarded when clean, as orchestrator start and the
    /// WPF pane did (M.ORCH-T3524, M.ORCH-T5013); a dirty or diverged one is left as it is and the CLI starts in it all the same. A
    /// folder given by its full path is used as it is. Null when the folder is usable, else why it isn't.</summary>
    internal static async Task<string?> EnsureCheckoutAsync(string repo, (string Title, string Path) target, CancellationToken ct)
    {
        if (System.IO.Path.IsPathFullyQualified(repo.Trim())) return null;
        var result = await MindAttic.SideBar.Sessions.RepoCheckout.EnsureLatestAsync(target.Title, target.Path, MindAttic.SideBar.Sessions.RepoCheckout.RemoteFor(target.Title), ct: ct).ConfigureAwait(false);
        OrchestratorLog.For("Dashboard").Information("New CLI: {Summary:l}", result.Summary);
        return result.Usable && System.IO.Directory.Exists(target.Path) ? null : $"couldn't clone {target.Title}: {result.Reason ?? "unknown reason"}";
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
