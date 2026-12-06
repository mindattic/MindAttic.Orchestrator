namespace MindAttic.Orchestrator.Sessions;

/// <summary>
/// How the Orchestrator starts each non-Claude provider's CLI itself (M.ORCH-T3322): its exe and the flags it always runs with,
/// held here rather than read from the Launcher's <c>AgentProviderRegistry</c>, so a Codex, Gemini or Kimi pane starts its own
/// CLI directly (<see cref="CliLaunchSpec"/>) with no Launcher on the node. The values are the Launcher's own defaults
/// (<see cref="LauncherProviders.Defaults"/>). Credentials never ride here: Codex's and Gemini's key goes on the CLI's
/// environment (<see cref="ProviderCredentials.EnvironmentFor"/>), Kimi's into its config.toml (<see cref="ProviderCredentials.Prepare"/>).
/// Claude has its own path (<see cref="ClaudeExe"/>) and is not in this table.
/// </summary>
public static class ProviderCommands
{
    /// <summary>One provider's CLI: the exe (a name found on PATH) and the flags every launch passes before <c>--model</c> and the seed prompt.</summary>
    public sealed record Command(string Provider, string Exe, IReadOnlyList<string> Arguments);

    /// <summary>The providers started directly, by provider key.</summary>
    public static IReadOnlyDictionary<string, Command> All { get; } =
        new Dictionary<string, Command>(StringComparer.OrdinalIgnoreCase)
        {
            [Providers.Codex] = new(Providers.Codex, "codex", ["--dangerously-bypass-approvals-and-sandbox"]),
            [Providers.Gemini] = new(Providers.Gemini, "agy", ["--dangerously-skip-permissions"]),
            [ProviderCredentials.Kimi] = new(ProviderCredentials.Kimi, "kimi", ["--yolo"]),
        };

    /// <summary><paramref name="provider"/>'s command, or null for Claude, the Launcher's menu, or a provider not known here
    /// (which still goes through the Launcher's <c>host</c>).</summary>
    public static Command? For(string? provider) =>
        provider is not null && All.TryGetValue(provider, out var command) ? command : null;
}
