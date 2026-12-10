using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using MindAttic.Orchestrator.Platform.Ipc;

namespace MindAttic.Orchestrator.Sessions;

/// <summary>
/// Starts agent sessions as dashboard panes that run each CLI's own exe directly (no Launcher), and talks to them:
/// text written to a host's input pipe (a trailing newline submits it).
/// </summary>
public sealed class SessionControl(OrchestratorOptions options)
{
    /// <summary>The agent providers a new tab can run.</summary>
    public static readonly IReadOnlyList<string> Providers = ["Claude", "Codex", "Gemini", "Kimi"];

    /// <summary>A repo (or the workspace root, for "General Prompt") CLI as a <see cref="PaneRequest"/> (M.ORCH-T1730), to open
    /// embedded as a Terminals panel tab for <paramref name="email"/>'s login: the CLI's own exe (claude.exe, or the provider's), with
    /// <paramref name="configDir"/> set as <c>CLAUDE_CONFIG_DIR</c> by the pane.
    /// Every CLI the login-tab's right-click menu opens (Open Project, General Prompt), the tile grid's Start and a dispatched
    /// ticket's claim (<see cref="TicketLaunch"/>) use this, so every one of them docks under its login in the dashboard
    /// (M.ORCH-T2410/M.ORCH-T2414) rather than opening outside it the way a wt.exe tab once did.</summary>
    /// <param name="agentId">The agent id (M.ORCH-T1743) to carry on the pane, when the caller already named one (a dispatched
    /// ticket's claim, <see cref="TicketLaunch"/>); null mints a new one, as every caller before had it.</param>
    /// <param name="resumeSession">orchestrator start's own <c>--resume</c> (M.ORCH-T2413): <c>host --resume &lt;session&gt;</c>
    /// instead of a fresh start, so a Claude conversation carries over; ignored alongside <paramref name="prompt"/>,
    /// which a resume never sets anyway.</param>
    /// <param name="model">Claude's <c>--model</c> (M.ORCH-T3321); null keeps its own default.</param>
    public PaneRequest RepoPaneRequest(string title, string directory, string provider, string? prompt, string? configDir, string? email, string? agentId = null,
        string? resumeSession = null, string? model = null)
    {
        // A non-Claude CLI starts authenticated (M.ORCH-T2042): Kimi's Vault key is synced into its config.toml now; Codex's and
        // Gemini's go on the hosted CLI's environment as it's launched (TermLaunchSpec.From, ProviderCredentials.EnvironmentFor).
        PrepareProvider(provider);
        var look = provider == "Claude" ? Look(configDir) : null;
        var tabTitle = TabTitle(title, provider, look, RepoNames);
        // Every repo CLI opened here is an agent with a stable id (M.ORCH-T1743), carried on the pane and its TermHost.
        var agent = Term.AgentIds.Normalize(agentId) ?? Term.AgentIds.New();
        // A Claude pane starts claude.exe itself (M.ORCH-T3321), so a node with no Launcher (Omni) opens CLIs too. The API key's
        // person is no exception (M.ORCH-T3431): the pane bills the Vault key, put on its TermHost's environment as it launches
        // (PaneRequest.UsesApiKey, TermLaunchSpec.From), never on the command line.
        var direct = provider == "Claude";
        // Codex, Gemini and Kimi start their own exe too (M.ORCH-T3322, ProviderCommands): no config folder or resume, their key
        // on the environment (TermLaunchSpec.From) or in Kimi's config.toml (PrepareProvider above), never on the command line.
        // A repo not on this machine yet is cloned by its pane before the CLI starts (M.ORCH-T3346, RepoCheckout), so these
        // start directly whether or not the folder exists yet. Any other provider starts its own configured run command (OtherProvider).
        var other = direct ? null : ProviderCommands.For(provider) ?? OtherProvider(provider);
        List<string> command;
        if (direct)
        {
            var spec = new CliLaunchSpec
            {
                ExePath = ClaudeExePath(), WorkingDirectory = directory, RepoFullName = title, ConfigDir = configDir,
                ResumeSession = resumeSession, SeedPrompt = prompt, Model = model,
            };
            command = [spec.ExePath, .. spec.CliArguments()];
        }
        else
        {
            var spec = new CliLaunchSpec
            {
                Provider = other!.Provider, ExePath = other.Exe, ProviderArguments = other.Arguments, WorkingDirectory = directory,
                RepoFullName = title, SeedPrompt = prompt, Model = model ?? ProviderModel(other.Provider),
            };
            command = [spec.ExePath, .. spec.CliArguments()];
        }
        return new PaneRequest(tabTitle, directory)
        {
            Command = command,
            Repo = title,
            Provider = provider,
            ConfigDir = configDir,
            Email = AccountDirs.Normalize(email),
            Initials = look?.Initials,
            Alias = look?.Alias,
            TabColor = look?.TabColor,
            AgentId = agent,
            DirectClaude = direct,
            DirectProvider = other is not null,
        };
    }

    /// <summary>A provider not in <see cref="ProviderCommands"/> (M.ORCH-T3431): its run command from the configured providers
    /// (<see cref="LauncherProviders.All"/>, without its <c>--model</c>, which <see cref="ProviderModel"/> adds back), else the
    /// provider's own name as the exe, so it starts directly like the rest.</summary>
    internal ProviderCommands.Command OtherProvider(string provider)
    {
        var run = LauncherProviders.All().FirstOrDefault(p => p.Key.Equals(provider, StringComparison.OrdinalIgnoreCase))?.RunCommand;
        var words = (run ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count == 0) return new ProviderCommands.Command(provider, provider.ToLowerInvariant(), []);
        var at = words.FindIndex(w => w.Equals("--model", StringComparison.OrdinalIgnoreCase));
        if (at >= 0) words.RemoveRange(at, Math.Min(2, words.Count - at));
        return new ProviderCommands.Command(provider, words[0], words.Skip(1).ToList());
    }

    /// <summary>The model a directly started provider runs when the caller names none (M.ORCH-T3322): the one the Settings menu's
    /// Model picker set for it (<see cref="LauncherProviders.SetModel"/>), else null for the CLI's own default. Tests set their own.</summary>
    internal Func<string, string?> ProviderModel { get; init; } = provider =>
        LauncherProviders.All().FirstOrDefault(p => p.Key.Equals(provider, StringComparison.OrdinalIgnoreCase))?.Model;

    /// <summary>claude.exe's path (M.ORCH-T3320's lookup); the bare name when it isn't found, so the pane itself says it can't be
    /// started. Tests set their own.</summary>
    internal Func<string> ClaudeExePath { get; init; } = () => ClaudeExe.Resolve().Path ?? ClaudeExe.FileName;

    /// <summary>The login a config folder is for (its folder name), or null.</summary>
    private static string? PaneLogin(string? configDir) =>
        configDir is null ? null : AccountDirs.Normalize(Path.GetFileName(Path.TrimEndingDirectorySeparator(configDir)));

    /// <summary>
    /// A dispatched ticket's CLI (M.ORCH-T2410), built the way <see cref="RepoPaneRequest"/> builds a login tab's: a pure
    /// builder (no process starts, no registry touched) that turns a ticket's dispatch parameters into the session id a
    /// TermHost will register under, its <see cref="PaneRequest"/>, and the <see cref="TermLaunchSpec"/> to start it with
    /// (<see cref="TermLaunchSpec.From(PaneRequest, string?)"/>, with <see cref="TermLaunchSpec.Id"/> set to that id up front
    /// so a caller can write the <c>.pane</c> sidecar before the launch, as <c>TerminalsViewModel.StartHostedAsync</c> does).
    /// <see cref="TermLaunchSpec.Login"/> comes from <see cref="PaneRequest.Login"/>: <paramref name="configDir"/>'s own login
    /// when it names one, else <paramref name="email"/> (the assignee's), so the dispatched CLI registers under them and docks
    /// in the dashboard the same way a manually-opened Terminals tab already does.
    /// </summary>
    /// <param name="title">The tab's title, "{Repo} {Id}" (<see cref="Scheduling.Dispatcher.Dispatch"/>'s own).</param>
    /// <param name="agentId">The claim's own agent id (M.ORCH-T1743, <see cref="Settings.Assignment.AgentId"/>), carried
    /// through rather than minted here, so the id a ticket's claim already recorded is the one its CLI runs as.</param>
    public (string Id, PaneRequest Request, TermLaunchSpec Spec) TicketLaunch(string title, string directory, string provider, string? prompt, string? configDir, string? email, string? agentId)
    {
        var request = RepoPaneRequest(title, directory, provider, prompt, configDir, email, agentId);
        var id = Term.TermProtocol.NewSessionId();
        var spec = TermLaunchSpec.From(request) with { Id = id };
        return (id, request, spec);
    }

    /// <summary>Readies a provider's credentials on disk before its CLI starts (M.ORCH-T2042, <see cref="ProviderCredentials.Prepare"/>);
    /// tests set their own, so a run never touches the real Vault or Kimi config.</summary>
    internal Action<string> PrepareProvider { get; init; } = provider => ProviderCredentials.Prepare(provider);

    /// <summary>The look of a login's tabs (M.ORCH-T616); tests set their own rather than read the real ~/.claude.</summary>
    internal Func<string?, LoginLook> Look { get; init; } = LoginLook.ForConfigDir;

    /// <summary>The PowerShell a tab on a login (null: the global one) runs first for its long-lived token (M.ORCH-T696,
    /// <see cref="LoginTokens.TabEnv"/>): sets <c>CLAUDE_CODE_OAUTH_TOKEN</c> from the Vault, or clears one it would inherit.</summary>
    internal Func<string?, string> TokenEnv { get; init; } = configDir => LoginTokens.Default.TabEnv(configDir, DateTime.UtcNow);

    /// <summary>A tab's title (M.ORCH-T632): "JR: Repo", the login's initials (when it has one) then the repo's
    /// <see cref="ShortName(string, Func{IReadOnlyCollection{string}})"/> and, once there's more than one provider worth
    /// telling apart, its name ("JR: Repo [Codex]", <see cref="ProviderTag"/>). Internal rather than private so the tests can
    /// reach it.</summary>
    internal static string TabTitle(string title, string provider, LoginLook? look, Func<IReadOnlyCollection<string>> knownRepos) =>
        look is null ? $"{ShortName(title, knownRepos)}{ProviderTag(provider)}" : $"{look.Initials}: {ShortName(title, knownRepos)}{ProviderTag(provider)}";

    /// <summary>The " [Provider]" a tab's title ends with (M.ORCH-T1176): blank for Claude, since every tab was one until
    /// other providers are told apart some other way (icons, once they're further along); still shown for anything else, so
    /// a Codex or Gemini tab isn't mistaken for a Claude one. Public, like <see cref="ShortName(string)"/>, for the Wpf
    /// project's own tab labels (<c>TerminalPaneViewModel.Name</c>).</summary>
    public static string ProviderTag(string provider) => provider == "Claude" ? "" : $" [{provider}]";

    /// <summary>The repo names known right now, process-wide (M.ORCH-T632): every <see cref="StatusAggregator.Refresh"/>
    /// replaces this with the snapshot's own repos, so the single-argument <see cref="ShortName(string)"/> — the only form a
    /// call site with no workspace of its own (a tab-matching helper, a view model) can use — can tell a dot-prefix two or
    /// more repos share (worth stripping) from one unique to a single repo (kept whole, since stripping it would hide which
    /// org it's under). Tests set their own.</summary>
    public static IReadOnlyCollection<string> KnownRepoNames { get; set; } = [];

    /// <summary>A repo's name as a tab shows it (M.ORCH-T632): without its dot-prefix (up to and including the first '.')
    /// once two or more of <see cref="KnownRepoNames"/> share it ("GTFO.EZ" → "EZ" once another "GTFO." repo is known); a
    /// name whose prefix is unique, or that is only the prefix, stays whole. Generalized from a fixed
    /// "GTFO."/"MindAttic."/"Unity." list.</summary>
    public static string ShortName(string repo) => ShortName(repo, () => KnownRepoNames);

    /// <summary>Same as <see cref="ShortName(string)"/>, but checked against <paramref name="knownRepos"/> (not read until a
    /// dot-prefix is actually found, so a title with none never pays for it) instead of the process-wide
    /// <see cref="KnownRepoNames"/> — what a caller with its own live workspace (<see cref="RepoPaneRequest"/>) uses.</summary>
    internal static string ShortName(string repo, Func<IReadOnlyCollection<string>> knownRepos)
    {
        var dot = repo.IndexOf('.');
        if (dot <= 0 || dot >= repo.Length - 1) return repo;
        var prefix = repo[..(dot + 1)];
        return SharedPrefixes(knownRepos()).Contains(prefix) ? repo[(dot + 1)..] : repo;
    }

    private static HashSet<string> SharedPrefixes(IEnumerable<string> names) =>
        [.. names.Select(DotPrefix).OfType<string>().GroupBy(p => p, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key)];

    private static string? DotPrefix(string name)
    {
        var dot = name.IndexOf('.');
        return dot > 0 && dot < name.Length - 1 ? name[..(dot + 1)] : null;
    }

    /// <summary>The repo names known right now, from the live workspace at <see cref="OrchestratorOptions.WorkspaceRoot"/>
    /// (M.ORCH-T632): what a newly opened tab's title checks its repo's dot-prefix against. Tests set their own rather than
    /// read the real workspace.</summary>
    internal Func<IReadOnlyCollection<string>> RepoNames { get; init; } =
        () => [.. new MindAttic.Tickets.Workspace(options.WorkspaceRoot).Repos().Select(r => r.Name)];

    internal static string SafePrompt(string prompt) =>
        string.Join(' ', prompt.Replace('"', '\'').Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));

    /// <summary>Types <paramref name="text"/> into a hosted session; <paramref name="submit"/> presses Enter after it.</summary>
    public static async Task<bool> SendAsync(string pipeName, string text, bool submit, CancellationToken ct = default)
    {
        if (IsTermPipe(pipeName)) return await TermHostInput.SendAsync(pipeName, text, submit, ct).ConfigureAwait(false);
        var payload = submit ? text.TrimEnd('\r', '\n') + "\n" : text;
        try
        {
            using var client = new NamedPipeClientStream(".", IpcPipes.Name(pipeName), PipeDirection.Out, PipeOptions.Asynchronous);
            await client.ConnectAsync(1000, ct).ConfigureAwait(false);
            await client.WriteAsync(Encoding.UTF8.GetBytes(payload), ct).ConfigureAwait(false);
            await client.FlushAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Whether <paramref name="pipeName"/> is a TermHost session's pipe (<see cref="Term.TermProtocol.PipePrefix"/>), not a
    /// Launcher host's raw input pipe.</summary>
    internal static bool IsTermPipe(string pipeName) => pipeName.StartsWith(Term.TermProtocol.PipePrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>A Launcher tab's control pipe (M.LNCH-T38): requests to the host itself, never typed into the CLI. Apart from
    /// the input pipe, so a Launcher without one (from before it) is simply not there, rather than typing a request into the
    /// prompt box; and named outside <see cref="HostSessionScanner.PipeNamePrefix"/>, so it's never taken for a tab of its own.</summary>
    public const string ControlPipePrefix = "mindattic-control-";

    /// <summary>Sends a restart-resume request (docs/ORCHESTRATION.md's control pipe message) for the CLI <paramref name="host"/> hosts: a
    /// claude.exe pane TermHost hosts itself keeps it for <see cref="TermRelaunch.Tick"/> to carry out at the CLI's idle point
    /// (M.ORCH-T3325); a Launcher tab gets it on its control pipe. True when it took it.</summary>
    public static Task<bool> SendRestartAsync(HostSession host, string message) =>
        TermRelaunch.Hosts(host) ? TermRelaunch.Default.RequestAsync(host, message) : SendAsync(ControlPipeName(host), message, submit: true);

    /// <summary>The control pipe of <paramref name="host"/>: <c>mindattic-control-{provider}-{host pid}</c>.</summary>
    public static string ControlPipeName(HostSession host) => $"{ControlPipePrefix}{host.Provider.ToLowerInvariant()}-{host.ProcessId}";

    /// <summary>How long typed text settles before Enter is pressed on its own.</summary>
    public static readonly TimeSpan EnterAfter = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Types <paramref name="text"/> into a hosted session, then presses Enter as a keystroke of its own.
    /// Claude Code reads a burst of keys as a paste, and a line break inside a paste is just a new line,
    /// so text and Enter sent together leave a long prompt sitting unsent in the box.
    /// </summary>
    public static async Task<bool> SubmitAsync(string pipeName, string text, CancellationToken ct = default)
    {
        // A TermHost pane (M.ORCH-T3324) speaks the framed protocol: its send pastes the text and presses Enter on its own.
        if (IsTermPipe(pipeName)) return await TermHostInput.SendAsync(pipeName, text.TrimEnd('\r', '\n'), submit: true, ct).ConfigureAwait(false);
        if (!await SendAsync(pipeName, text.TrimEnd('\r', '\n'), submit: false, ct).ConfigureAwait(false)) return false;
        await Task.Delay(EnterAfter, ct).ConfigureAwait(false);
        return await SendAsync(pipeName, "", submit: true, ct).ConfigureAwait(false);
    }

    /// <summary>Opens <paramref name="directory"/> in Explorer (elsewhere the desktop's file manager, through <c>open</c> or
    /// <c>xdg-open</c>, M.ORCH-T4646); nothing when it doesn't exist.</summary>
    public static void OpenFolder(string directory)
    {
        if (!Directory.Exists(directory)) return;
        if (OperatingSystem.IsWindows())
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{directory}\"") { UseShellExecute = false })?.Dispose();
        else
            Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true })?.Dispose();
    }
}
