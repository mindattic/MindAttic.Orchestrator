namespace MindAttic.Orchestrator.Platform;

/// <summary>The operating systems a node can run on (M.ORCH-T3936).</summary>
public enum OsKind
{
    Windows,
    MacOs,
    Linux,
}

/// <summary>Which <see cref="OsKind"/> this process runs on.</summary>
public static class Os
{
    /// <summary>This process's OS. Anything that is neither Windows nor macOS is treated as Linux (FreeBSD and the like are
    /// not supported, and are closest to it).</summary>
    public static OsKind Current { get; } = Detect(OperatingSystem.IsWindows(), OperatingSystem.IsMacOS());

    public static bool IsWindows => Current == OsKind.Windows;

    public static bool IsUnix => Current != OsKind.Windows;

    /// <summary>The OS from the two checks (a seam for tests).</summary>
    internal static OsKind Detect(bool windows, bool macOs) => windows ? OsKind.Windows : macOs ? OsKind.MacOs : OsKind.Linux;

    /// <summary>The runtime identifier a build for <paramref name="os"/> on this CPU uses: win-x64, osx-arm64, linux-x64,
    /// linux-arm64 (the mesh deploy stages the folder of this name, M.ORCH-T3937).</summary>
    public static string RuntimeId(OsKind os, System.Runtime.InteropServices.Architecture cpu)
    {
        var prefix = os switch { OsKind.Windows => "win", OsKind.MacOs => "osx", _ => "linux" };
        var arch = cpu switch
        {
            System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
            System.Runtime.InteropServices.Architecture.X86 => "x86",
            System.Runtime.InteropServices.Architecture.Arm => "arm",
            _ => "x64",
        };
        return $"{prefix}-{arch}";
    }

    /// <summary>This process's runtime identifier.</summary>
    public static string CurrentRuntimeId => RuntimeId(Current, System.Runtime.InteropServices.RuntimeInformation.OSArchitecture);
}
