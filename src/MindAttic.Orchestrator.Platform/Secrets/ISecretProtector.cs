namespace MindAttic.Orchestrator.Platform.Secrets;

/// <summary>Who may unseal a secret (M.ORCH-T3951): only the account that sealed it, or any process on this machine running with
/// the machine's own rights (DPAPI machine scope on Windows; a root-owned key on Unix, M.ORCH-T3969).</summary>
public enum SecretScope
{
    CurrentUser,
    Machine,
}

/// <summary>
/// Seals and unseals small secrets (keys, tokens) for this account or this machine (M.ORCH-T3951; docs/electron/cross-platform.md,
/// section Plan). Windows uses DPAPI (<see cref="Windows.DpapiProtector"/>); macOS and Linux get theirs in M.ORCH-T3969. The
/// <paramref name="entropy"/> each caller passes keeps one caller's blobs from opening as another's.
/// </summary>
public interface ISecretProtector
{
    /// <summary>Seals <paramref name="data"/>. Throws <see cref="System.Security.Cryptography.CryptographicException"/> when it can't.</summary>
    byte[] Protect(byte[] data, byte[] entropy, SecretScope scope = SecretScope.CurrentUser);

    /// <summary>Unseals what <see cref="Protect"/> sealed with the same entropy and scope. Throws
    /// <see cref="System.Security.Cryptography.CryptographicException"/> when this account can't open it.</summary>
    byte[] Unprotect(byte[] sealedData, byte[] entropy, SecretScope scope = SecretScope.CurrentUser);
}

/// <summary>This OS's <see cref="ISecretProtector"/> (M.ORCH-T3951).</summary>
public static class SecretStore
{
    static SecretStore() => RegisterDefaults();

    /// <summary>The protector for this OS. On an OS with none yet it throws <see cref="PlatformNotSupportedException"/>.</summary>
    public static ISecretProtector Protector => Platform.Get<ISecretProtector>();

    /// <summary>Registers each OS's protector (tests call it again after <see cref="Platform.Reset"/>).</summary>
    internal static void RegisterDefaults()
    {
        if (OperatingSystem.IsWindows()) Platform.Register<ISecretProtector>(OsKind.Windows, CreateDpapi);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static ISecretProtector CreateDpapi() => new Windows.DpapiProtector();
}
