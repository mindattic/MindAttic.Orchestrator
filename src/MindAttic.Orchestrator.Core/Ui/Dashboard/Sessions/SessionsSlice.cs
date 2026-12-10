using System.Text.Json.Serialization;

namespace MindAttic.Orchestrator.Ui.Dashboard.Sessions;

/// <summary>The sessions slice (M.ORCH-T3690): whether a Quick Save All or a Quick Load All is running, the tab a window last
/// had on screen and, by login, the tab each last had there (M.ORCH-T4349), and the page this machine's main window last showed
/// (M.ORCH-T4668), so every frontend on it opens there.</summary>
public sealed record SessionsSlice(bool Saving, bool Loading, string? Shown, IReadOnlyDictionary<string, string> Chosen,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SessionPage? Page = null)
{
    public static SessionsSlice Empty { get; } = new(false, false, null, new Dictionary<string, string>());
}

/// <summary>A main window's page: its route and, for a CLI's page, that CLI's login, so a CLI gone since lands on its login's
/// page (M.ORCH-T4668).</summary>
public sealed record SessionPage(string Path, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Login = null);

/// <summary>The main window shows page <see cref="Path"/> (with <see cref="Login"/> for a CLI's): kept as this machine's page.</summary>
public sealed record SessionsPageCommand(string Path, string? Login)
{
    public const string Name = "cmd.sessions.page";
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
