using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Sessions;

/// <summary>Where a hosted CLI is shown once it runs (the CLI hosting decision, M.ORCH-T3310). Its TermHost is the same in every
/// mode: only the viewer differs.</summary>
public enum CliHostMode
{
    /// <summary>Its own top-level TermViewer window (<c>--own</c>, M.ORCH-T3329): the default while the machine's CliWindows
    /// setting is on (M.ORCH-T3331); the dashboard keeps a headless tap on it (M.ORCH-T3330).</summary>
    Window,

    /// <summary>A tab of its login's Terminals panel on the dashboard: CliWindows off, the phone/RDP layout, or a host too old to
    /// serve several viewers.</summary>
    Tab,

    /// <summary>No viewer: it runs undocked (M.ORCH-T1448) until something docks it.</summary>
    Headless,
}

/// <summary>
/// Everything needed to start a vanilla CLI (claude.exe, or another provider's) for a login in a repo (M.ORCH-T3316): the
/// contract every launcher takes (a Claude pane, another provider's, clone-on-open, start-on-a-peer's POST /sessions), with
/// what each field becomes on its command line written down in docs/contracts/CLI_LAUNCH.md.
/// <para>The CLI starts under its own TermHost through <see cref="TermLauncher"/>, never a parallel path:
/// <see cref="ToTermLaunchSpec"/> turns this into a <see cref="TermLaunchSpec"/>, whose host gets <c>--cwd</c>, <c>--title</c>,
/// <c>--login</c>, <c>--repo</c> and the variables (<c>CLAUDE_CONFIG_DIR</c>, the agent id) on its environment.</para>
/// <para>Precondition: <see cref="WorkingDirectory"/> is the repo's checkout, already ensured (cloned and current) before launch.
/// Nothing here clones or pulls.</para>
/// </summary>
public sealed record CliLaunchSpec
{
    /// <summary>Which CLI provider it runs (<see cref="Providers.Claude"/>, <see cref="Providers.Codex"/>,
    /// <see cref="Providers.Gemini"/> or <c>Kimi</c>).</summary>
    public string Provider { get; init; } = Providers.Claude;

    /// <summary>The CLI's executable: a full path, or a program name found on PATH (<c>claude</c>).</summary>
    public required string ExePath { get; init; }

    /// <summary>The repo's checkout it runs in: the host's <c>--cwd</c>.</summary>
    public required string WorkingDirectory { get; init; }

    /// <summary>The repo's full name ("MindAttic.Orchestrator"): the host's <c>--repo</c>, for its registry record.</summary>
    public required string RepoFullName { get; init; }

    /// <summary>The login (an email) it runs on: the host's <c>--login</c>, for its registry record; null for the global login.</summary>
    public string? LoginEmail { get; init; }

    /// <summary>The login's own folder (Claude only): <c>CLAUDE_CONFIG_DIR</c> on the CLI's environment; null for the global login.</summary>
    public string? ConfigDir { get; init; }

    /// <summary>A Claude session to carry over (Claude only): <c>--resume &lt;id&gt;</c>, and <see cref="SeedPrompt"/> is then not sent.</summary>
    public string? ResumeSession { get; init; }

    /// <summary>The first prompt, as the CLI's last argument; null starts it idle.</summary>
    public string? SeedPrompt { get; init; }

    /// <summary>The flags the provider's CLI always runs with, first after <see cref="ExePath"/> (M.ORCH-T3322,
    /// <see cref="ProviderCommands"/>: Codex's <c>--dangerously-bypass-approvals-and-sandbox</c>, Kimi's <c>--yolo</c>); empty for none.</summary>
    public IReadOnlyList<string> ProviderArguments { get; init; } = [];

    /// <summary>The model: <c>--model &lt;id&gt;</c>; null for the CLI's own default.</summary>
    public string? Model { get; init; }

    /// <summary>The agent it runs as (M.ORCH-T1743): <see cref="AgentIds.EnvVar"/> on its environment; null for none.</summary>
    public string? AgentId { get; init; }

    /// <summary>The window and tab title until the CLI sets its own: the host's <c>--title</c>; null for <see cref="RepoFullName"/>.</summary>
    public string? Title { get; init; }

    /// <summary>Where it is shown once it runs. Chooses the viewer only; the host's command line is the same in every mode.</summary>
    public CliHostMode HostMode { get; init; } = CliHostMode.Window;

    private bool IsClaude => string.Equals(Provider, Providers.Claude, StringComparison.OrdinalIgnoreCase);

    /// <summary>The CLI's own arguments after <see cref="ExePath"/>: <see cref="ProviderArguments"/>, <c>--resume &lt;id&gt;</c>,
    /// <c>--model &lt;id&gt;</c>, then the seed prompt. Throws <see cref="InvalidOperationException"/> for a <see cref="ConfigDir"/> or <see cref="ResumeSession"/>
    /// on a provider other than Claude, which has neither.</summary>
    public IReadOnlyList<string> CliArguments()
    {
        if (!IsClaude && (ConfigDir is { Length: > 0 } || ResumeSession is { Length: > 0 }))
            throw new InvalidOperationException($"{Provider} takes no config dir or resume session; only Claude does.");
        var args = new List<string>(ProviderArguments);
        if (ResumeSession is { Length: > 0 } session) args.AddRange(["--resume", session]);
        if (Model is { Length: > 0 } model) args.AddRange(["--model", model]);
        if (ResumeSession is not { Length: > 0 } && !string.IsNullOrWhiteSpace(SeedPrompt)) args.Add(SessionControl.SafePrompt(SeedPrompt));
        return args;
    }

    /// <summary>This CLI as a <see cref="TermLaunchSpec"/> for <see cref="TermLauncher.Start(TermLaunchSpec, TimeSpan?)"/>.</summary>
    public TermLaunchSpec ToTermLaunchSpec()
    {
        var environment = new Dictionary<string, string?>(IsClaude
            ? ClaudeLaunchEnv.WithoutApiKey(ProviderCredentials.EnvironmentFor(Provider))
            : ProviderCredentials.EnvironmentFor(Provider));
        if (IsClaude && ConfigDir is { Length: > 0 } dir) environment["CLAUDE_CONFIG_DIR"] = dir;
        if (AgentIds.Normalize(AgentId) is { } agent) environment[AgentIds.EnvVar] = agent;
        return new TermLaunchSpec
        {
            CommandLine = Breakaway.CommandLine(ExePath, CliArguments()),
            Directory = WorkingDirectory,
            Title = Title ?? RepoFullName,
            Login = AccountDirs.Normalize(LoginEmail),
            Repo = RepoFullName,
            Environment = environment,
            ClaudeConfigPath = IsClaude ? ClaudeFolderTrust.ConfigPathFor(ConfigDir) : null,
        };
    }
}
