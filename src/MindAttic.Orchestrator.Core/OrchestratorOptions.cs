namespace MindAttic.Orchestrator;

/// <summary>Where the orchestrator looks for things, and how it classifies activity.</summary>
public sealed record OrchestratorOptions
{
    /// <summary>The defaults with your saved settings applied (the workspace picked on first run).</summary>
    public static OrchestratorOptions Load(Settings.JsonStore? store = null)
    {
        var s = (store ?? new Settings.JsonStore()).LoadSettings();
        var options = s.WorkspaceRoot is { Length: > 0 } root
            ? new OrchestratorOptions { WorkspaceRoot = root, ExtraWorkspaceRoots = DefaultExtraWorkspaceRoots }
            : new OrchestratorOptions { ExtraWorkspaceRoots = DefaultExtraWorkspaceRoots };
        return options;
    }

    /// <summary>Like <see cref="Load"/>, but false when <c>settings.json</c> is there and can't be read (a typo from a hand
    /// edit, held past the retries): its defaults aren't the workspace you picked, so nothing should switch to them.</summary>
    public static bool TryLoad(Settings.JsonStore store, out OrchestratorOptions options)
    {
        var read = store.TryLoad<Settings.OrchestratorSettings>("settings", out var s);
        options = (read && s.WorkspaceRoot is { Length: > 0 } root ? new OrchestratorOptions { WorkspaceRoot = root } : new OrchestratorOptions())
            with
        { ExtraWorkspaceRoots = DefaultExtraWorkspaceRoots };
        return read;
    }

    /// <summary>Other workspace roots whose repos become tiles too (M.ORCH-T1752), selectable and CLI-openable just like
    /// <see cref="WorkspaceRoot"/>'s: a repo there just won't have any tickets/budget history (no ticket database, no
    /// USER_STORIES.md) unless it's brought into one. Set by <see cref="Load"/>/<see cref="TryLoad"/>, not defaulted on the
    /// record itself, so a test building its own <see cref="OrchestratorOptions"/> around a scratch <see cref="WorkspaceRoot"/>
    /// doesn't also pick up whatever's really sitting in <see cref="DefaultExtraWorkspaceRoots"/> on this machine. The GunGreenEyes workspace sits beside the setup's workspace
    /// (<c>D:\Projects\GunGreenEyes</c> on the rig).</summary>
    public static readonly IReadOnlyList<string> DefaultExtraWorkspaceRoots =
        [Path.Combine(Path.GetDirectoryName(Term.SetupConfig.Current.Workspace) ?? Term.SetupConfig.Current.Workspace, "GunGreenEyes")];

    /// <summary>The folder whose repos are watched; the setup's workspace (<see cref="Term.SetupConfig"/>) unless set.</summary>
    public string WorkspaceRoot { get; init; } = Term.SetupConfig.Current.Workspace;

    /// <summary>See <see cref="DefaultExtraWorkspaceRoots"/>. Empty unless <see cref="Load"/>/<see cref="TryLoad"/> set it.</summary>
    public IReadOnlyList<string> ExtraWorkspaceRoots { get; init; } = [];

    /// <summary>Claude Code's per-project transcript store (one folder per working directory).</summary>
    public string ClaudeProjectsDir { get; init; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");

    /// <summary>What the transcript reader has already parsed, so a new process only reads what's new.
    /// Machine-local (it's megabytes and rebuildable), unlike settings. Null turns it off.</summary>
    public string? TranscriptCache { get; init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MindAttic", "MindAttic.Orchestrator", "transcripts.cache.json");

    /// <summary>The deployed Tickets Desktop (see MindAttic.Tickets/run.ps1), where a ticket id the dashboard lists opens (M.ORCH-T500).</summary>
    public string TicketsDesktopExe { get; init; } = Term.SetupConfig.Current.ReleaseExe("MindAttic.Tickets", Platform.Paths.PlatformPaths.Current.ExeName("MindAttic.Tickets.Desktop"));

    /// <summary>A transcript written this recently means the agent is mid-turn.</summary>
    public TimeSpan WorkingWindow { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>A transcript written this recently (but not within <see cref="WorkingWindow"/>) means
    /// the session is still open and most likely waiting on the user.</summary>
    public TimeSpan WaitingWindow { get; init; } = TimeSpan.FromMinutes(30);
}
