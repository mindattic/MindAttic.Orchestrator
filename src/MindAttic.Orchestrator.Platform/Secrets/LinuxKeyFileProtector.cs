using System.Runtime.Versioning;
using MindAttic.Orchestrator.Platform.Files;
using MindAttic.Orchestrator.Platform.Paths;

namespace MindAttic.Orchestrator.Platform.Secrets;

/// <summary>
/// Linux with no keyring, such as a headless server (M.ORCH-T3969): the current user's key is a file only that user can read,
/// <c>secrets/user.key</c> (0600) in a 0700 folder under the data folder, refused when its mode lets anyone else in. Once the
/// file exists it stays the store, so blobs sealed under it keep opening when a keyring turns up later.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class LinuxKeyFileProtector(string? userKeyFile = null, string? machineKeyFile = null) : KeyedProtector(machineKeyFile)
{
    private readonly string file = userKeyFile ?? DefaultUserKeyFile();

    /// <summary><c>&lt;data folder&gt;/secrets/user.key</c>.</summary>
    public static string DefaultUserKeyFile() => Path.Combine(PlatformPaths.Current.DataFolder, "secrets", "user.key");

    public override string Store => $"the key file {file} (no keyring found; readable by this account only)";

    protected override byte[] UserKey()
    {
        if (File.Exists(file)) return ReadKeyFile(file);
        UserOnlyFile.CreateDirectory(Path.GetDirectoryName(file)!);
        return CreateKeyFile(file);
    }
}
