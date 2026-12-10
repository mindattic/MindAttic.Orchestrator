using System.Security.Cryptography;
using System.Text;
using MindAttic.Orchestrator.Platform.Files;
using MindAttic.Orchestrator.Platform.Paths;

namespace MindAttic.Orchestrator.Platform.Ipc;

/// <summary>
/// Where a named pipe lives on this OS (M.ORCH-T3950; docs/electron/cross-platform.md, section Plan). On Windows a pipe name is
/// a name in the kernel's pipe namespace and stays exactly as it was. On macOS and Linux .NET's named pipes are Unix domain
/// sockets, which .NET would put in the shared temp folder for a bare name; a rooted path is used as is, so every pipe here is
/// a socket in <c>&lt;data folder&gt;/pipes</c>, a folder of mode 0700 that no other account can enter. What <see cref="Name"/>
/// returns is what both ends hand <c>NamedPipeServerStream</c> and <c>NamedPipeClientStream</c>.
/// </summary>
public static class IpcPipes
{
    /// <summary>The longest socket path every Unix takes: macOS's <c>sun_path</c> holds 104 bytes with its terminator,
    /// Linux's 108.</summary>
    public const int MaxSocketPath = 103;

    /// <summary>The folder a pipe's socket goes in on <paramref name="paths"/>'s OS; null on Windows, which has none.</summary>
    public static string? Folder(IPlatformPaths paths) =>
        paths.Os == OsKind.Windows ? null : UnixPaths.Join(paths.DataFolder, "pipes");

    /// <summary>The name to open pipe <paramref name="name"/> by on <paramref name="paths"/>'s OS: the name itself on Windows,
    /// the socket's path elsewhere. A path past <see cref="MaxSocketPath"/> (a long home folder) names the socket by a hash of
    /// the name instead, in the same folder, so both ends still agree on it.</summary>
    public static string PathFor(string name, IPlatformPaths paths)
    {
        if (Folder(paths) is not { } folder) return name;
        var path = UnixPaths.Join(folder, name);
        if (Encoding.UTF8.GetByteCount(path) <= MaxSocketPath) return path;
        return UnixPaths.Join(folder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..16]);
    }

    /// <summary>The name to open pipe <paramref name="name"/> by on this OS. On Unix it first makes the pipes folder, 0700, and
    /// takes it back to 0700 if something widened it, so the socket is never reachable by another account.</summary>
    public static string Name(string name)
    {
        var paths = PlatformPaths.Current;
        if (Folder(paths) is { } folder) EnsureFolder(folder);
        return PathFor(name, paths);
    }

    /// <summary>Makes <paramref name="folder"/> owner-only (0700) on Unix; nothing on Windows.</summary>
    public static void EnsureFolder(string folder)
    {
        if (OperatingSystem.IsWindows()) return;
        UserOnlyFile.CreateDirectory(folder);
        if (File.GetUnixFileMode(folder) != UserOnlyFile.DirectoryMode) File.SetUnixFileMode(folder, UserOnlyFile.DirectoryMode);
    }
}
