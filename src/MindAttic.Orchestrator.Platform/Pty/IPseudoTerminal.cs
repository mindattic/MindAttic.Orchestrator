namespace MindAttic.Orchestrator.Platform.Pty;

/// <summary>What a CLI is started on a pseudoterminal with (M.ORCH-T4639).</summary>
public sealed record PtyStartInfo
{
    /// <summary>The whole command line, already quoted for this OS.</summary>
    public required string CommandLine { get; init; }

    /// <summary>Variables set (or, with a null value, removed) on top of this process's environment; null inherits it as it is.</summary>
    public IReadOnlyDictionary<string, string?>? Environment { get; init; }

    /// <summary>Where the CLI starts; null or blank for this process's own.</summary>
    public string? WorkingDirectory { get; init; }

    public ushort Columns { get; init; } = 120;
    public ushort Rows { get; init; } = 30;

    /// <summary>Whether the CLI and everything it starts run in a tree that <see cref="IPseudoTerminal.KillTree"/> ends (a
    /// kill-on-close Job Object on Windows, its process group on Linux and macOS). A tree that can't be made is logged and the CLI starts without it.</summary>
    public bool ContainTree { get; init; } = true;

    /// <summary>Where the start's own log lines go (the tree it got, a retry without it, the pid).</summary>
    public Action<string>? Log { get; init; }
}

/// <summary>
/// A CLI running on a pseudoterminal (M.ORCH-T4639; docs/electron/cross-platform.md, section Plan): what TermHost drives, never
/// the OS's own calls. Windows is ConPTY (<see cref="Windows.ConPty"/>), Linux and macOS openpty (<see cref="Unix.UnixPty"/>, M.ORCH-T3968).
/// </summary>
public interface IPseudoTerminal : IDisposable
{
    int ProcessId { get; }

    /// <summary>What is typed to the CLI.</summary>
    Stream Input { get; }

    /// <summary>What the CLI draws; ends (reads 0) once the pseudoterminal is closed and its last output is read.</summary>
    Stream Output { get; }

    /// <summary>Resizes the pseudoterminal. False once it is closed; throws <see cref="System.ComponentModel.Win32Exception"/>
    /// carrying the OS's error (an HRESULT on Windows) when the resize fails.</summary>
    bool Resize(ushort columns, ushort rows);

    /// <summary>Blocks until the CLI exits and returns its exit code (-1 when it can't be read). Later calls return it again.</summary>
    int WaitForExit();

    /// <summary>Ends whatever is still in the CLI's tree (closes its job). Safe to call twice, and from any thread.</summary>
    void KillTree();

    /// <summary>Closes the pseudoterminal once, so its last output is flushed to <see cref="Output"/>; no resize reaches it after.
    /// May block while the output is drained, so never call it holding a lock the reader of <see cref="Output"/> needs.</summary>
    void Close();
}

/// <summary>Starts a CLI on this OS's pseudoterminal (M.ORCH-T4639).</summary>
public interface IPseudoTerminalLauncher
{
    /// <summary>Starts <see cref="PtyStartInfo.CommandLine"/>. Throws <see cref="System.ComponentModel.Win32Exception"/> when it
    /// can't (2 or 3: the command isn't there), having freed everything it made.</summary>
    IPseudoTerminal Start(PtyStartInfo info);
}

/// <summary>This OS's <see cref="IPseudoTerminalLauncher"/> (M.ORCH-T4639).</summary>
public static class PseudoTerminals
{
    static PseudoTerminals() => RegisterDefaults();

    /// <summary>The launcher for this OS. On an OS with none yet it throws <see cref="PlatformNotSupportedException"/>.</summary>
    public static IPseudoTerminalLauncher Launcher => Platform.Get<IPseudoTerminalLauncher>();

    /// <summary>Starts <paramref name="info"/> on this OS's pseudoterminal.</summary>
    public static IPseudoTerminal Start(PtyStartInfo info) => Launcher.Start(info);

    /// <summary>Registers each OS's launcher (tests call it again after <see cref="Platform.Reset"/>).</summary>
    internal static void RegisterDefaults()
    {
        if (OperatingSystem.IsWindows()) Platform.Register<IPseudoTerminalLauncher>(OsKind.Windows, CreateConPty);
        else
        {
            Platform.Register<IPseudoTerminalLauncher>(OsKind.Linux, CreateUnixPty);
            Platform.Register<IPseudoTerminalLauncher>(OsKind.MacOs, CreateUnixPty);
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static IPseudoTerminalLauncher CreateConPty() => new Windows.ConPtyLauncher();

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static IPseudoTerminalLauncher CreateUnixPty() => new Unix.UnixPtyLauncher();
}
