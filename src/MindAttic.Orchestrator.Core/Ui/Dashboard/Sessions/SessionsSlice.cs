namespace MindAttic.Orchestrator.Ui.Dashboard.Sessions;

/// <summary>The sessions slice (M.ORCH-T3690): whether a Quick Save All or a Quick Load All is running, the tab a window last
/// had on screen and, by login, the tab each last had there (M.ORCH-T4349).</summary>
public sealed record SessionsSlice(bool Saving, bool Loading, string? Shown, IReadOnlyDictionary<string, string> Chosen)
{
    public static SessionsSlice Empty { get; } = new(false, false, null, new Dictionary<string, string>());
}

/// <summary>Force-quicksaves the shown CLI alone; its handoff code is kept on its tab.</summary>
public sealed record SessionsQuicksaveShownCommand(string? SessionId)
{
    public const string Name = "cmd.sessions.quicksaveShown";
}

/// <summary>Quick Save All: /allocate off everywhere, every open CLI quicksaved, every tab written to a save state.</summary>
public sealed record SessionsQuickSaveAllCommand
{
    public const string Name = "cmd.sessions.quickSaveAll";
}

/// <summary>Quick Load All: the newer of the last save state and the autosave, restored.</summary>
public sealed record SessionsQuickLoadAllCommand
{
    public const string Name = "cmd.sessions.quickLoadAll";
}

/// <summary>Writes the usage report (HTML and Markdown) from the last refresh.</summary>
public sealed record WriteUsageReportCommand
{
    public const string Name = "cmd.report.usage";
}
