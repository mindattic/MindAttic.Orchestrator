using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Contract;
using DiscoveredRepo = MindAttic.Orchestrator.Sessions.DiscoveredRepo;

namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>
/// The project roster and Open Project without WPF (M.ORCH-T4053): <see cref="Source"/> publishes the projects slice from
/// <see cref="ProjectRoster.LoadTaggedAsync"/> (each repo's name, folder and whether it's cloned here, or why the roster is empty),
/// read once when the host starts and again by <see cref="RefreshProjectsCommand"/>, as WPF's RefreshProjectListAsync does.
/// <see cref="OpenProjectCommand"/> starts a CLI headless in a roster repo's folder, or with no repo the General Prompt at the
/// workspace root, through <see cref="NewCli.Start"/> with the command's provider, as WPF's OpenProjectAsync and
/// OpenGeneralPromptAsync do. A repo not cloned here is refused (WPF clones it through the Launcher first). Discover Projects
/// (M.ORCH-T4054) lists the git repos under the workspace root not on the roster (<see cref="ProjectDiscovery.FindUnregistered"/>)
/// through <see cref="DiscoverProjectsCommand"/> and appends the picked ones (<see cref="ProjectDiscovery.Append"/>, then a read)
/// through <see cref="AddProjectsCommand"/>, as WPF's DiscoverProjectsAsync does.
/// </summary>
/// <summary>A login's Discover projects…: the git repos under the workspace root not on the roster (M.ORCH-T4054).</summary>
public sealed record DiscoverProjectsCommand
{
    public const string Name = "cmd.projects.discover";
}

/// <summary>Discover Projects' Add: the picked repos' folders (M.ORCH-T4054).</summary>
public sealed record AddProjectsCommand(IReadOnlyList<string> Paths)
{
    public const string Name = "cmd.projects.add";
}

public sealed class ProjectsModel(Func<CancellationToken, Task<IReadOnlyList<RosterProject>>> load, Func<string> emptyReason)
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DashboardModel, ProjectsModel> Owned = [];

    private readonly SemaphoreSlim reading = new(1, 1);

    /// <summary><paramref name="model"/>'s one projects model over the tagged roster; made on first use.</summary>
    public static ProjectsModel For(DashboardModel model) =>
        Owned.GetValue(model, _ => new(ct => ProjectRoster.LoadTaggedAsync(ct), ProjectRoster.EmptyReason));

    /// <summary>The projects slice; not loaded until the first read is done.</summary>
    public UiSliceValue<ProjectsSlice> Source { get; } = new(OrchestratorStatePaths.Projects, new([], false, null));

    /// <summary>Handles <see cref="OpenProjectCommand"/> and <see cref="RefreshProjectsCommand"/> on <paramref name="commands"/>.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        var projects = For(model);
        commands.Handle<RefreshProjectsCommand, bool>(RefreshProjectsCommand.Name, async (_, ct) =>
        {
            await projects.RefreshAsync(ct).ConfigureAwait(false);
            return true;
        });
        var root = model.Aggregator.Options.WorkspaceRoot;
        commands.Declare<DiscoverProjectsCommand, IReadOnlyList<DiscoveredRepo>>(DiscoverProjectsCommand.Name, "a login's Discover projects… (DiscoverProjectsAsync)");
        commands.Handle<DiscoverProjectsCommand, IReadOnlyList<DiscoveredRepo>>(DiscoverProjectsCommand.Name, (_, ct) => Task.Run(() => Discover(root), ct));
        commands.Declare<AddProjectsCommand, int>(AddProjectsCommand.Name, "Discover Projects' Add (DiscoverProjectsWindow)",
            p => p.Paths is { Count: > 0 } ? [] : ["Pick a repo to add."]);
        commands.Handle<AddProjectsCommand, int>(AddProjectsCommand.Name, async (p, ct) =>
        {
            var added = await Task.Run(() => Add(root, p.Paths), ct).ConfigureAwait(false);
            if (added > 0) await projects.RefreshAsync(ct).ConfigureAwait(false);
            return added;
        });
        commands.Handle<OpenProjectCommand, bool>(OpenProjectCommand.Name, async (p, ct) =>
        {
            if (!projects.Source.Value.Loaded) await projects.RefreshAsync(ct).ConfigureAwait(false);
            return projects.Target(p, model.Aggregator.Options.WorkspaceRoot) is { } folder
                && await Task.Run(() => NewCli.Start(model, new NewCliCommand(p.Login, folder) { Provider = p.Kind }), ct).ConfigureAwait(false);
        });
    }

    /// <summary>Reads the roster again and publishes it; a read that fails keeps the last list. Never throws but for cancelling.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        await reading.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var roster = await load(ct).ConfigureAwait(false);
            Source.Set(new([.. roster.Select(r => new ProjectEntry(r.Name, r.Path, r.NotCloned))], true, roster.Count == 0 ? emptyReason() : null));
            OrchestratorLog.For("Dashboard").Information("Project list refreshed: {Count} projects", roster.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The project list couldn't be read");
        }
        finally { reading.Release(); }
    }

    /// <summary>The git repos under <paramref name="root"/> not on the roster; <paramref name="roster"/> reads it (the agent-settings
    /// file by default).</summary>
    public static IReadOnlyList<DiscoveredRepo> Discover(string root, Func<IReadOnlyList<RosterProject>>? roster = null) =>
        ProjectDiscovery.FindUnregistered((roster ?? (() => ProjectRoster.Load()))(), root);

    /// <summary>Appends the repos at <paramref name="paths"/> that <see cref="Discover"/> lists now to the roster; how many were added.
    /// <paramref name="append"/> stands in for <see cref="ProjectDiscovery.Append"/> in tests.</summary>
    public static int Add(string root, IReadOnlyList<string> paths, Func<IReadOnlyList<RosterProject>>? roster = null,
        Func<IReadOnlyList<DiscoveredRepo>, int>? append = null)
    {
        var wanted = new HashSet<string>(paths.Select(PathKey), StringComparer.OrdinalIgnoreCase);
        var picked = Discover(root, roster).Where(r => wanted.Contains(PathKey(r.Path))).ToList();
        if (picked.Count == 0) return 0;
        var added = (append ?? (r => ProjectDiscovery.Append(r)))(picked);
        OrchestratorLog.For("Dashboard").Information("Discover projects: added {Count} to the roster", added);
        return added;
    }

    private static string PathKey(string path)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return path; }
    }

    /// <summary>The folder <paramref name="p"/> opens in: <paramref name="workspaceRoot"/> with no repo, else the roster repo's of that
    /// name; null, with why logged, for a repo not on the roster or not cloned here.</summary>
    public string? Target(OpenProjectCommand p, string workspaceRoot)
    {
        if (p.Repo is null) return workspaceRoot;
        var log = OrchestratorLog.For("Dashboard");
        if (Source.Value.Projects.FirstOrDefault(r => r.Name.Equals(p.Repo.Trim(), StringComparison.OrdinalIgnoreCase)) is not { } project)
        {
            log.Warning("Open Project: {Repo:l} isn't on the roster", p.Repo);
            return null;
        }
        if (project.NotCloned)
        {
            log.Warning("Open Project: {Repo:l} isn't cloned on this machine yet", p.Repo);
            return null;
        }
        return project.Path;
    }
}
