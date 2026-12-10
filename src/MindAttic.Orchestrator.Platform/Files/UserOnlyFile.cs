using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace MindAttic.Orchestrator.Platform.Files;

/// <summary>
/// Files and folders only this account may read (M.ORCH-T3952; docs/electron/cross-platform.md, section Plan): on Windows a
/// protected ACL granting the current user alone full control, on macOS and Linux mode 0600 for a file and 0700 for a folder.
/// A file is written under a temp name that already has its mode or ACL and then renamed over the target, so it is never
/// readable by anyone else, not even for a moment.
/// </summary>
public static class UserOnlyFile
{
    /// <summary>Mode 0600: read and write for the owner only.</summary>
    public const UnixFileMode FileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>Mode 0700: the owner only, folders being entered as well as read.</summary>
    public const UnixFileMode DirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>Writes <paramref name="bytes"/> to <paramref name="path"/> readable by this account only, through a temp name
    /// restricted before any byte is written, then renamed over the target.</summary>
    public static void WriteAllBytes(string path, ReadOnlySpan<byte> bytes)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temp = full + ".tmp";
        File.Delete(temp);
        using (var stream = Create(temp)) stream.Write(bytes);
        File.Move(temp, full, overwrite: true);
    }

    /// <summary>A new file at <paramref name="path"/>, readable by this account only from the moment it exists. Throws
    /// <see cref="IOException"/> when the file already exists.</summary>
    public static FileStream Create(string path)
    {
        if (OperatingSystem.IsWindows()) return CreateWindows(path);
        return new FileStream(path, new FileStreamOptions
        {
            Mode = System.IO.FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            UnixCreateMode = FileMode,
        });
    }

    /// <summary>Restricts an existing file to this account.</summary>
    public static void Restrict(string path)
    {
        if (OperatingSystem.IsWindows()) new FileInfo(path).SetAccessControl(WindowsFileSecurity());
        else File.SetUnixFileMode(path, FileMode);
    }

    /// <summary>Makes <paramref name="path"/> (and its parents) and limits the folder itself to this account: 0700 on Unix. On
    /// Windows the folder keeps what it inherits, as today (the per-user profile folders are the user's already).</summary>
    public static void CreateDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, DirectoryMode);
    }

    [SupportedOSPlatform("windows")]
    private static FileStream CreateWindows(string path) =>
        FileSystemAclExtensions.Create(new FileInfo(path), System.IO.FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None,
            4096, FileOptions.None, WindowsFileSecurity());

    /// <summary>A protected ACL (nothing inherited) that lets the current Windows user alone in, with full control.</summary>
    [SupportedOSPlatform("windows")]
    internal static FileSecurity WindowsFileSecurity()
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        using var me = WindowsIdentity.GetCurrent();
        security.AddAccessRule(new FileSystemAccessRule(me.User!, FileSystemRights.FullControl, AccessControlType.Allow));
        return security;
    }
}
