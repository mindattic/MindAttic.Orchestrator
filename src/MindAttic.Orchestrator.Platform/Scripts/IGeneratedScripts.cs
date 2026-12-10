namespace MindAttic.Orchestrator.Platform.Scripts;

/// <summary>What a login's statusline script is written from (M.ORCH-T4260): the login's email, its usage file, the daemon's
/// status inbox (the line's kind and the pipe's name as this OS opens it), the login's default name and its look file (whose
/// alias, when it's for this email, names the login instead), and the shared statusline's command to hand the rest on to.</summary>
public sealed record StatuslineInputs(
    string Email, string UsagePath, string InboxKind, string InboxPipe, string Name, string LookPath, string? SharedCommand);

/// <summary>
/// The scripts and links Core writes into a login's folder for a CLI (M.ORCH-T4260; docs/electron/cross-platform.md, section
/// Plan): the sign-in opener <c>claude</c> runs through <c>BROWSER</c>, the statusline, and the folder links to <c>~/.claude</c>'s
/// shared parts. Windows writes cmd and PowerShell and links with a junction (<see cref="WindowsScripts"/>); macOS and Linux
/// write <c>sh</c>, made runnable, and link with a symbolic link (<see cref="UnixScripts"/>). No secret is ever written into one.
/// </summary>
public interface IGeneratedScripts
{
    /// <summary>The sign-in opener's file name in a login's folder.</summary>
    string LoginOpenerName { get; }

    /// <summary>The sign-in opener for <paramref name="email"/>: <c>claude</c> runs it with the sign-in URL as its one argument,
    /// and it starts <paramref name="browserExe"/> on the login's own profile, <paramref name="profileDirectory"/>.</summary>
    string LoginOpener(string email, string browserExe, string profileDirectory);

    /// <summary>The statusline script's file name in a login's folder.</summary>
    string StatuslineName { get; }

    /// <summary>The <c>statusLine</c> command in a login's settings.json that runs the script at <paramref name="scriptPath"/>.</summary>
    string StatuslineCommand(string scriptPath);

    /// <summary>The login's statusline: records Claude's 5-hour and weekly percent in its own usage file (only ever up within a
    /// window), tells the daemon's status inbox, hands the rest of the status to the shared statusline without
    /// <c>rate_limits</c>, and tags the line with the login's name.</summary>
    string Statusline(StatuslineInputs inputs);

    /// <summary>Links folder <paramref name="link"/> (absent) to <paramref name="target"/>. Null when it's linked; otherwise why not.</summary>
    string? LinkFolder(string link, string target);

    /// <summary>Makes the script at <paramref name="path"/> runnable by its owner (0755 on Unix; nothing to do on Windows).</summary>
    void MakeRunnable(string path);

    /// <summary>The statements a pane's shell runs first to remove the environment variables <paramref name="names"/>
    /// (M.ORCH-T4764). Ends in "; ".</summary>
    string UnsetEnv(IReadOnlyCollection<string> names);

    /// <summary>The statements that set <paramref name="variable"/> to the secret sealed as <paramref name="sealedBase64"/> with
    /// <paramref name="entropy"/>, unsealed by the pane's own shell for the current user, running <paramref name="onFailure"/> when
    /// it won't open (M.ORCH-T4764). Ends in "; ". Null where a script can't unseal: there the caller unseals it in .NET and hands
    /// it to the pane through its process environment, never a command line, a script or a log.</summary>
    string? UnsealEnv(string variable, string sealedBase64, string entropy, string onFailure);
}

/// <summary>This OS's <see cref="IGeneratedScripts"/>.</summary>
public static class GeneratedScripts
{
    static GeneratedScripts() => RegisterDefaults();

    public static IGeneratedScripts Current => Platform.Get<IGeneratedScripts>();

    internal static void RegisterDefaults()
    {
        Platform.Register<IGeneratedScripts>(OsKind.Windows, () => new WindowsScripts());
        Platform.Register<IGeneratedScripts>(OsKind.Linux, () => new UnixScripts());
        Platform.Register<IGeneratedScripts>(OsKind.MacOs, () => new UnixScripts());
    }
}
