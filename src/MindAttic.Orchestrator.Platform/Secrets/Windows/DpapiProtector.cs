using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace MindAttic.Orchestrator.Platform.Secrets.Windows;

/// <summary>
/// Windows DPAPI (M.ORCH-T3951): <c>CryptProtectData</c> with the UI forbidden, for the current user or (machine scope) the local
/// machine. The same blobs the Orchestrator wrote before the seam, through the managed wrapper or its own <c>crypt32</c> calls,
/// and PowerShell's <c>[ProtectedData]::Unprotect(…, 'CurrentUser')</c> opens, so nothing stored earlier needs resealing.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiProtector : ISecretProtector
{
    public byte[] Protect(byte[] data, byte[] entropy, SecretScope scope = SecretScope.CurrentUser) =>
        ProtectedData.Protect(data, entropy, Scope(scope));

    public byte[] Unprotect(byte[] sealedData, byte[] entropy, SecretScope scope = SecretScope.CurrentUser) =>
        ProtectedData.Unprotect(sealedData, entropy, Scope(scope));

    private static DataProtectionScope Scope(SecretScope scope) =>
        scope == SecretScope.Machine ? DataProtectionScope.LocalMachine : DataProtectionScope.CurrentUser;
}
