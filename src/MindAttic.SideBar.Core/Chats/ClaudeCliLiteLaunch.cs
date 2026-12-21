using System.Diagnostics;

namespace MindAttic.SideBar.Chats;

/// <summary>
/// ClaudeCliLite (M.ORCH-T5529, repo ClaudeCliLite): the light Claude Code window, its own program now. SideBar starts it with
/// startup flags, one window per session; its engine speaks ChatHost's protocol from <c>claudeclilite.json</c> in
/// <see cref="DiscoveryFolder"/>, which UiHost's second <c>ChatHostLink</c> follows, so its sessions are listed under their login
/// and repo, and focus and Arrange find each window by the <c>[chat:&lt;id&gt;]</c> marker in its title.
/// </summary>
public static class ClaudeCliLiteLaunch
{
    /// <summary>Overrides where ClaudeCliLite.exe is: a full path.</summary>
    public const string ExeEnvVar = "MINDATTIC_CLAUDECLILITE_EXE";

    public const string ExeName = "ClaudeCliLite.exe";

    /// <summary>Its install folder's name under the release folder (<c>/release</c> puts it at <c>R:\Apps\ClaudeCliLite</c>).</summary>
    public const string InstallFolder = "ClaudeCliLite";

    /// <summary>Where its engine writes <c>claudeclilite.json</c> and <c>claudeclilite.token</c>: <c>%LOCALAPPDATA%\MindAttic\ClaudeCliLite</c>.</summary>
    public static string DiscoveryFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MindAttic", "ClaudeCliLite");

    /// <summary>ClaudeCliLite.exe: <see cref="ExeEnvVar"/>, else the release folder's install; null when neither is there.</summary>
    public static string? Exe(Func<string, string?>? env = null, Func<string, bool>? exists = null, string? releaseFolder = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        exists ??= File.Exists;
        if (env(ExeEnvVar) is { Length: > 0 } set && exists(set)) return set;
        var release = releaseFolder ?? Term.SetupConfig.Current.ReleaseFolder;
        var installed = Path.Combine(release, InstallFolder, ExeName);
        return exists(installed) ? installed : null;
    }

    /// <summary>The flags that open a window on <paramref name="login"/> ("" for the global one) in <paramref name="repo"/>.</summary>
    public static IReadOnlyList<string> Arguments(string login, string repo, string? model = null, string? prompt = null)
    {
        List<string> args = ["--repo", repo];
        if (!string.IsNullOrWhiteSpace(login)) args.AddRange(["--login", login]);
        if (!string.IsNullOrWhiteSpace(model)) args.AddRange(["--model", model.Trim()]);
        if (!string.IsNullOrWhiteSpace(prompt)) args.AddRange(["--prompt", prompt]);
        return args;
    }

    /// <summary>Starts <paramref name="exe"/> with <paramref name="arguments"/>: a running ClaudeCliLite opens the window itself.</summary>
    public static void Start(string exe, IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var _ = Process.Start(start);
    }
}
