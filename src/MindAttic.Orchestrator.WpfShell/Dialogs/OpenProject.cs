using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Shell;
using MindAttic.Orchestrator.WpfShell.Shell.Commands;

namespace MindAttic.Orchestrator.WpfShell.Dialogs;

/// <summary>
/// The Open Project dialog's rules (M.ORCH-T4507), as Electron's dialogs\openProject.ts: the filter, the General Prompt row,
/// why Add can't run, cmd.project.open's params and the texts. Core checks its guards again.
/// </summary>
public static class OpenProject
{
    /// <summary>The provider Open Project starts until cmd.providers.list says the default (OpenProjectWindow.ProviderKey's own default).</summary>
    public const string DefaultProvider = "Claude";

    /// <summary>How the picker marks a roster repo with no folder here yet (ProjectRoster.NotClonedNote).</summary>
    public const string NotClonedNote = "not on this machine yet";

    /// <summary>The General Prompt row's key: tickable like a project, never one itself.</summary>
    public const string GeneralPromptKey = "general-prompt";

    /// <summary>What General Prompt opens (OpenGeneralPromptAsync).</summary>
    public const string GeneralPromptTip = "A CLI at the workspace root, not in any one project";

    /// <summary>What Refresh does (RefreshProjectListAsync).</summary>
    public const string RefreshTip = "Read the project roster from GitHub again";

    /// <summary>The filter's tip.</summary>
    public const string FilterTip = "3 or more characters narrows the list to repos whose name contains it (case-insensitive)";

    /// <summary>A filter narrows the list from this many characters (OpenProjectWindow.FillProjects).</summary>
    public const int FilterMin = 3;

    /// <summary>The repos <paramref name="filter"/> keeps: 3+ characters is a case-insensitive Contains on the name; fewer keeps them all.</summary>
    public static IReadOnlyList<ProjectEntry> Filter(IReadOnlyList<ProjectEntry> repos, string filter)
    {
        var text = filter.Trim();
        return text.Length >= FilterMin ? [.. repos.Where(r => r.Name.Contains(text, StringComparison.OrdinalIgnoreCase))] : repos;
    }

    /// <summary>Why Open Project can't open on <paramref name="login"/>, or null when it can (signed in and not locked).</summary>
    public static string? OpenProblem(LoginCard? login) => login is null ? "No login is signed in on this machine." : NewCli.LoginProblem(login);

    /// <summary>cmd.project.open's params for each pick on <paramref name="login"/>, the General Prompt first when ticked, on provider <paramref name="kind"/>.</summary>
    public static IReadOnlyList<CmdProjectOpenParams> Calls(string login, IEnumerable<ProjectEntry> repos, bool generalPrompt, string kind) =>
        [.. generalPrompt ? [new CmdProjectOpenParams(login, kind)] : Array.Empty<CmdProjectOpenParams>(), .. repos.Select(r => new CmdProjectOpenParams(login, kind, r.Name))];

    /// <summary>A project's tip: its folder, and that it isn't cloned here yet.</summary>
    public static string Tip(ProjectEntry project) => project.NotCloned ? $"{project.Path} ({NotClonedNote})" : project.Path;

    /// <summary>The dialog's hint (OpenProjectWindow), naming the login when known.</summary>
    public static string Hint(string? name) => $"Tick what to open for {name ?? "this login"}, then Add.";

    /// <summary>What the list says when it shows nothing (ProjectRoster.EmptyReason, else the filter's miss); still loading says so.</summary>
    public static string EmptyText(int all, string? reason, bool loaded) =>
        !loaded ? "Reading the project roster…" : all == 0 ? reason ?? "No repos are known yet." : "No repo matches that filter";

    /// <summary>
    /// A cloned project's right-click Commit… asks this with the project's name; the commit dialogs (M.ORCH-T4511) answer it.
    /// While nothing does, Commit… shows disabled.
    /// </summary>
    public static event Action<string>? CommitRequested;

    internal static bool CanCommit => CommitRequested is not null;

    internal static void Commit(string project) => CommitRequested?.Invoke(project);
}

/// <summary>Registers Open Project… under Electron's id, orchestrator.project.open (M.ORCH-T4507).</summary>
public sealed class OpenProjectModule : IShellModule
{
    public void Register(ShellRegistry registry) =>
        registry.Command(new ShellCommand("orchestrator.project.open", "Open Project…", () => OpenProjectDialog.Open()));
}
