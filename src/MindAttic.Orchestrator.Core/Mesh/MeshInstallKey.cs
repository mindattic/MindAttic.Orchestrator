using System.Diagnostics;
using System.Text;
using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>The mesh install key (M.ORCH-T2628): one ed25519 pair made on the first machine by <c>orchestrator node install-key</c>.
/// Its private half is kept DPAPI-sealed to this Windows user in %APPDATA%\MindAttic\Mesh; its public half sits beside it and
/// the gateway serves it at /mesh/install-key, where enable-mesh-install.ps1 on a new machine fetches it. A machine that holds
/// the public key in administrators_authorized_keys lets whoever holds the private key in as an administrator over Tailscale.</summary>
public static class MeshInstallKey
{
    private const string Entropy = "MindAttic.Mesh.InstallKey";
    public const string Comment = "mindattic-mesh-install";

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MindAttic", "Mesh");
    public static string PublicKeyPath => Path.Combine(Folder, "install-key.pub");
    public static string SealedKeyPath => Path.Combine(Folder, "install-key.dpapi");

    public static bool Exists => File.Exists(PublicKeyPath) && File.Exists(SealedKeyPath);

    /// <summary>The public key line (<c>ssh-ed25519 AAAA… mindattic-mesh-install</c>), or null when this machine has none.</summary>
    public static string? PublicKey() =>
        File.Exists(PublicKeyPath) && File.ReadAllText(PublicKeyPath).Trim() is { Length: > 0 } key ? key : null;

    /// <summary>Whether <paramref name="line"/> is one ed25519 public key line, the only shape the bootstrap accepts.</summary>
    public static bool IsPublicKey(string? line) =>
        line is not null && System.Text.RegularExpressions.Regex.IsMatch(line.Trim(), @"^ssh-ed25519 [A-Za-z0-9+/]+={0,2}( [\w.@-]+)?$");

    /// <summary>Makes the pair with <paramref name="sshKeygen"/> unless it exists; returns the public key line.</summary>
    public static string Create(string sshKeygen)
    {
        if (Exists && PublicKey() is { } existing) return existing;
        Directory.CreateDirectory(Folder);
        var temp = Path.Combine(Path.GetTempPath(), "mindattic-install-key-" + Guid.NewGuid().ToString("N"));
        try
        {
            var psi = new ProcessStartInfo(sshKeygen) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "-q", "-t", "ed25519", "-N", "", "-C", Comment, "-f", temp }) psi.ArgumentList.Add(a);
            using (var p = Process.Start(psi) ?? throw new InvalidOperationException("ssh-keygen didn't start."))
            {
                var error = p.StandardError.ReadToEnd();
                p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0) throw new InvalidOperationException($"ssh-keygen failed (exit {p.ExitCode}): {error.Trim()}");
            }
            var sealedKey = LoginTokens.Dpapi.Protect(File.ReadAllBytes(temp), Encoding.UTF8.GetBytes(Entropy));
            File.WriteAllBytes(SealedKeyPath, sealedKey);
            var publicKey = File.ReadAllText(temp + ".pub").Trim();
            File.WriteAllText(PublicKeyPath, publicKey + "\n");
            return publicKey;
        }
        finally
        {
            File.Delete(temp);
            File.Delete(temp + ".pub");
        }
    }

    /// <summary>Writes the private key, unsealed, to a new file whose ACL lets only this user read it; the caller deletes it
    /// when ssh is done. Null when this machine has no install key or it won't unseal (another user's).</summary>
    public static string? UnsealToTempFile()
    {
        if (!File.Exists(SealedKeyPath)) return null;
        var key = LoginTokens.Dpapi.Unprotect(File.ReadAllBytes(SealedKeyPath), Encoding.UTF8.GetBytes(Entropy));
        if (key is null) return null;
        var path = Path.Combine(Path.GetTempPath(), "mindattic-install-key-" + Guid.NewGuid().ToString("N"));
        // ssh ignores a key any other account can read, and a mapped or shared temp folder (R:\Temp) grants Authenticated Users.
        var security = new System.Security.AccessControl.FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
        security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
            me.User!,
            System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        using (var stream = System.IO.FileSystemAclExtensions.Create(new FileInfo(path), FileMode.CreateNew,
            System.Security.AccessControl.FileSystemRights.FullControl, FileShare.None, 4096, FileOptions.None, security))
            stream.Write(key);
        return path;
    }
}
