using MindAttic.Orchestrator.Platform.Paths;

namespace MindAttic.Orchestrator.Chats;

/// <summary>
/// Where ChatHost is started from, as Electron's <c>main/chatHost.ts</c> looks (M.ORCH-T4718): the one copy UiHost's start
/// (M.ORCH-T4720) and Client's <c>ChatHostFinder</c> both use. BCL and Platform only, so the Client project links this file
/// rather than referencing Core.
/// </summary>
public static class ChatHostLaunches
{
    public const string DiscoveryFileName = "chathost.json";
    public const string TokenFileName = "chathost.token";
    /// <summary>Where ChatHost writes its discovery and token files: <see cref="IPlatformPaths.DataFolder"/>, as ChatHost's
    /// <c>paths.ts</c> and Electron main's <c>dataFolder()</c> (M.ORCH-T4753).</summary>
    public static string DiscoveryFolder => PlatformPaths.Current.DataFolder;
    public const string ExeEnvVar = "MINDATTIC_CHATHOST_EXE";
    /// <summary>ChatHost's single executable; no <c>.exe</c> off Windows (M.ORCH-T4001).</summary>
    public static readonly string ExeName = OperatingSystem.IsWindows() ? "MindAttic.Orchestrator.ChatHost.exe" : "MindAttic.Orchestrator.ChatHost";
    public const string InstallFolder = "ChatHost";
    public const string DevProject = "MindAttic.Orchestrator.ChatHost";
    public const string DevScript = "chathost.cjs";

    /// <summary>One way to start ChatHost: <paramref name="File"/> must exist; <paramref name="Command"/> runs with <paramref name="Arguments"/>.</summary>
    public sealed record Launch(string File, string Command, string Arguments);

    /// <summary>
    /// The ways to start ChatHost, in chatHost.ts's order: <c>MINDATTIC_CHATHOST_EXE</c> alone when set; else the installed
    /// <c>..\ChatHost</c> beside the app's folder; then the ChatHost project's dev build above it, its exe and then
    /// <c>node dist\chathost.cjs</c>.
    /// </summary>
    public static IReadOnlyList<Launch> Of(string appFolder, string? fromEnvironment)
    {
        static Launch Exe(string file) => new(file, file, "");
        if (!string.IsNullOrWhiteSpace(fromEnvironment)) return [Exe(Path.GetFullPath(fromEnvironment, appFolder))];

        var launches = new List<Launch> { Exe(Path.GetFullPath(Path.Combine(appFolder, "..", InstallFolder, ExeName))) };
        for (var folder = Directory.GetParent(appFolder); folder is not null; folder = folder.Parent)
        {
            var dist = Path.Combine(folder.FullName, DevProject, "dist");
            if (!Directory.Exists(dist)) continue;
            launches.Add(Exe(Path.Combine(dist, ExeName)));
            var script = Path.Combine(dist, DevScript);
            launches.Add(new Launch(script, "node", $"\"{script}\""));
            break;
        }
        return launches;
    }

    /// <summary>The first of <see cref="Of"/> whose file exists for this process (its own folder and <c>MINDATTIC_CHATHOST_EXE</c>),
    /// with every place searched.</summary>
    public static (Launch? Found, IReadOnlyList<Launch> Searched) ForThisProcess()
    {
        var launches = Of(AppContext.BaseDirectory, Environment.GetEnvironmentVariable(ExeEnvVar));
        return (launches.FirstOrDefault(l => File.Exists(l.File)), launches);
    }
}
