using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.UiHost;

/// <summary>
/// What Orchestrator sets on the kit's Electron host (M.ORCH-T3643, docs/electron/architecture.md): its app name (the
/// discovery folder <c>%LOCALAPPDATA%\MindAttic\Orchestrator</c>), the <c>/ui</c> socket path, the one-per-machine mutex, the
/// log component and how long it stays up with no client.
/// </summary>
public sealed record UiHostOptions(TimeSpan IdleExit)
{
    /// <summary>The kit's app name: the discovery file is <c>%LOCALAPPDATA%\MindAttic\Orchestrator\uihost.json</c>.</summary>
    public const string AppName = "Orchestrator";

    /// <summary>The WebSocket path the dashboard's renderer talks to.</summary>
    public const string SocketPath = "/ui";

    /// <summary>The OrchestratorLog component every UiHost entry is tagged with.</summary>
    public const string Component = "UiHost";

    /// <summary>Held for the process's life, so a second start on this machine and Windows user exits at once.</summary>
    public const string MutexName = @"Local\MindAttic.Orchestrator.UiHost";

    /// <summary>The idle exit from <see cref="OrchestratorSettings.UiHostIdleExitMinutes"/>, kept within its setting's range.</summary>
    public static UiHostOptions From(OrchestratorSettings settings) =>
        new(TimeSpan.FromMinutes(Math.Clamp(settings.UiHostIdleExitMinutes, 1, 1440)));

    /// <summary>The options from this machine's settings, or the defaults when they can't be read.</summary>
    public static UiHostOptions Load() => From(new JsonStore().TryLoadSettings(out var settings) ? settings : new OrchestratorSettings());
}
