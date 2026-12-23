using System.Text.Json;

namespace MindAttic.SideBar.Term;

/// <summary>
/// The folders and roster the machine's setup chose (M.ORCH-T2620, M.ORCH-T2623): the user environment variables
/// <c>MINDATTIC_WORKSPACE</c> / <c>MINDATTIC_TEMP</c> / <c>MINDATTIC_RELEASE</c> / <c>MINDATTIC_CACHE</c>, then
/// <c>%LOCALAPPDATA%\MindAttic\Setup\setup.json</c> <c>{GitHubOwner, Topic, Workspace, TempFolder, ReleaseFolder, CacheFolder}</c>,
/// then mindattic / wip / <c>C:\MindAttic\Projects</c> / <c>C:\MindAttic</c> / <c>&lt;TempFolder&gt;\Apps</c> /
/// <c>&lt;TempFolder&gt;\Cache</c> (M.ORCH-T2727: C:-only, so a machine without D: or R: needs no setup); the same
/// order as MindAttic.Agency's <c>shared\paths.ps1</c> and the Launcher's SetupConfig. Folders come back without a
/// trailing separator, except a drive root. Every default path the Orchestrator has (temp, backups, deployed apps, worktrees)
/// is built from these. The Cache folder holds persistent caches (NuGet packages, AVDs, Gradle, pip/npm), never inside the
/// TEMP root (M.ORCH-T2226). Lives in Term so the Gateway and CliHost, which never load Core, share it.
/// </summary>
public sealed record SetupConfig(string GitHubOwner, string Topic, string Workspace, string TempFolder, string ReleaseFolder, string CacheFolder)
{
    public const string DefaultOwner = "mindattic";
    public const string DefaultTopic = "wip";
    /// <summary>The workspace when setup chose none: <c>C:\MindAttic\Projects</c> on Windows, <c>~/MindAttic/Projects</c> elsewhere (M.ORCH-T3954).</summary>
    public static string DefaultWorkspace => MindAttic.SideBar.Platform.Paths.PlatformPaths.Current.DefaultWorkspace;

    /// <summary>The temp, release and cache parent when setup chose none: <c>C:\MindAttic\</c> on Windows, <c>~/MindAttic</c> elsewhere.</summary>
    public static string DefaultTempFolder => MindAttic.SideBar.Platform.Paths.PlatformPaths.Current.DefaultTempFolder;
    public const string WorkspaceVariable = "MINDATTIC_WORKSPACE";
    public const string TempVariable = "MINDATTIC_TEMP";
    public const string ReleaseVariable = "MINDATTIC_RELEASE";
    public const string CacheVariable = "MINDATTIC_CACHE";

    /// <summary><c>%LOCALAPPDATA%\MindAttic\Setup\setup.json</c>.</summary>
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MindAttic", "Setup", "setup.json");

    private static readonly Lazy<SetupConfig> current = new(() => Load());

    /// <summary>This machine's setup, read once per process.</summary>
    public static SetupConfig Current => current.Value;

    /// <summary>The deployed copy of <paramref name="repo"/>: one flat Release build, <c>&lt;ReleaseFolder&gt;\&lt;repo&gt;</c> (MAT-T550), except the SideBar repo, which installs the engine into <c>&lt;ReleaseFolder&gt;\MindAttic.Orchestrator</c> (M.ORCH-T4971, M.ORCH-T5012).</summary>
    public string AppDir(string repo) =>
        Path.Combine(ReleaseFolder, repo == MindAttic.SideBar.Platform.SideBarNames.Product ? MindAttic.SideBar.Platform.SideBarNames.Engine : repo);

    /// <summary><paramref name="repo"/>'s deployed <paramref name="exe"/>, in <see cref="AppDir"/>.</summary>
    public string ReleaseExe(string repo, string exe) => Path.Combine(AppDir(repo), exe);

    /// <summary>Where the Orchestrator installs itself, its side-by-side CliHost, Gateway and TermViewer versions and its
    /// <c>Cli\</c> included: <c>&lt;ReleaseFolder&gt;\MindAttic.Orchestrator</c> (M.ORCH-T2669; the engine's for good, M.ORCH-T4968).</summary>
    public string OrchestratorDir => AppDir(MindAttic.SideBar.Platform.SideBarNames.Engine);

    /// <summary>The folder SideBar's interim builds installed the engine in, <c>&lt;ReleaseFolder&gt;\MindAttic.SideBar</c> (M.ORCH-T4938):
    /// never <see cref="OrchestratorDir"/>, so whatever retires what ran from it can't touch the live engine.</summary>
    public string LegacyOrchestratorDir => Path.Combine(ReleaseFolder, MindAttic.SideBar.Platform.SideBarNames.Product);

    /// <summary>The installed CLI, <c>&lt;OrchestratorDir&gt;\Cli\orchestrator.exe</c> (a <c>sidebar.exe</c> copy sits beside it).</summary>
    public string OrchestratorCli => Path.Combine(OrchestratorDir, "Cli", AppExes.FileName(MindAttic.SideBar.Platform.SideBarNames.Cli));

    /// <summary>Where worktrees go: a sibling of the workspace named <c>&lt;workspace&gt;.worktrees</c>.</summary>
    public string WorktreeRoot => Workspace.TrimEnd('\\', '/') + ".worktrees";

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private sealed record Raw(string? GitHubOwner, string? Topic, string? Workspace, string? TempFolder, string? ReleaseFolder, string? CacheFolder);

    /// <summary>Reads <paramref name="path"/> (default <see cref="DefaultPath"/>); an unreadable or malformed file is the defaults.
    /// <paramref name="environment"/> looks up the environment variables (default: the process environment).</summary>
    public static SetupConfig Load(string? path = null, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        Raw? raw = null;
        try
        {
            var file = path ?? DefaultPath;
            if (File.Exists(file)) raw = JsonSerializer.Deserialize<Raw>(File.ReadAllText(file), JsonOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }

        var temp = NormalizeFolder(FirstSet(environment(TempVariable), raw?.TempFolder) ?? DefaultTempFolder);
        return new SetupConfig(
            OrDefault(raw?.GitHubOwner, DefaultOwner),
            OrDefault(raw?.Topic, DefaultTopic),
            NormalizeFolder(FirstSet(environment(WorkspaceVariable), raw?.Workspace) ?? DefaultWorkspace),
            temp,
            NormalizeFolder(FirstSet(environment(ReleaseVariable), raw?.ReleaseFolder) ?? Path.Combine(temp, "Apps")),
            NormalizeFolder(FirstSet(environment(CacheVariable), raw?.CacheFolder) ?? Path.Combine(temp, "Cache")));
    }

    /// <summary>Trims and drops the trailing separator, except on a drive root (<c>R:\</c>) or the Unix root (<c>/</c>).</summary>
    public static string NormalizeFolder(string folder)
    {
        var trimmed = folder.Trim().TrimEnd('\\', '/');
        if (trimmed.Length == 0 && folder.Trim().StartsWith('/')) return "/";
        return trimmed.Length == 2 && trimmed[1] == ':' ? trimmed + @"\" : trimmed;
    }

    private static string? FirstSet(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    private static string OrDefault(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}
