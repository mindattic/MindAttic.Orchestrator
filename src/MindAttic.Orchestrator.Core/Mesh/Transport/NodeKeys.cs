using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using MindAttic.Orchestrator.Platform.Secrets;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>
/// A node's mesh key pair (M.ORCH-T3694, docs/electron/mesh-transport.md section 3): ECDSA P-256, which SChannel and MsQuic
/// accept for TLS 1.3 client and server auth. The private key lives only in a PKCS#8 file sealed with DPAPI and readable only by
/// the Windows user that wrote it; it is never logged, backed up, put in the shared database or sent over the mesh. A node's
/// <see cref="NodeId"/> is the hash of its public key, so a NodeId names a key, not a machine.
/// </summary>
public static class NodeKeys
{
    private static readonly byte[] entropy = Encoding.UTF8.GetBytes("MindAttic.Orchestrator.Mesh.Key");

    /// <summary>The folder that holds this machine's mesh keys and certificates.</summary>
    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MindAttic", "Orchestrator", "mesh");

    /// <summary>This node's own key, sealed for the current Windows user.</summary>
    public static string NodeKeyFile => Path.Combine(Dir, "node.key.dpapi");

    /// <summary>A new P-256 key pair.</summary>
    public static ECDsa Create() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>The key sealed in <paramref name="file"/>, made and sealed there first when there is none.</summary>
    public static ECDsa LoadOrCreate(string file, SecretScope scope = SecretScope.CurrentUser)
    {
        if (Load(file, scope) is { } existing) return existing;
        var key = Create();
        Save(key, file, scope);
        return key;
    }

    /// <summary>The key sealed in <paramref name="file"/>; null when there is no file. A file this user can't unseal throws.</summary>
    public static ECDsa? Load(string file, SecretScope scope = SecretScope.CurrentUser)
    {
        if (!File.Exists(file)) return null;
        var pkcs8 = SecretStore.Protector.Unprotect(File.ReadAllBytes(file), entropy, scope);
        try
        {
            var key = ECDsa.Create();
            key.ImportPkcs8PrivateKey(pkcs8, out _);
            return key;
        }
        finally { CryptographicOperations.ZeroMemory(pkcs8); }
    }

    /// <summary>Seals <paramref name="key"/>'s private half into <paramref name="file"/> with DPAPI and limits the file to the
    /// current Windows user. The unsealed bytes are wiped before returning.</summary>
    public static void Save(ECDsa key, string file, SecretScope scope = SecretScope.CurrentUser)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var pkcs8 = key.ExportPkcs8PrivateKey();
        try
        {
            var temp = file + ".tmp";
            File.WriteAllBytes(temp, SecretStore.Protector.Protect(pkcs8, entropy, scope));
            OnlyCurrentUser(temp);
            File.Move(temp, file, overwrite: true);
        }
        finally { CryptographicOperations.ZeroMemory(pkcs8); }
    }

    /// <summary>The NodeId of a public key: lowercase base32 of the first 20 bytes of SHA-256 over its SubjectPublicKeyInfo, 32 characters.</summary>
    public static string NodeId(ReadOnlySpan<byte> subjectPublicKeyInfo) => Base32(SHA256.HashData(subjectPublicKeyInfo).AsSpan(0, 20));

    /// <summary>The NodeId of <paramref name="key"/>'s public half.</summary>
    public static string NodeId(ECDsa key) => NodeId(key.ExportSubjectPublicKeyInfo());

    /// <summary>The NodeId of the key <paramref name="cert"/> certifies.</summary>
    public static string NodeId(X509Certificate2 cert) => NodeId(cert.PublicKey.ExportSubjectPublicKeyInfo());

    private static string Base32(ReadOnlySpan<byte> bytes)
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyz234567";
        var text = new StringBuilder((bytes.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5) text.Append(alphabet[(buffer >> (bits -= 5)) & 31]);
        }
        if (bits > 0) text.Append(alphabet[(buffer << (5 - bits)) & 31]);
        return text.ToString();
    }

    private static void OnlyCurrentUser(string file)
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl, AccessControlType.Allow));
        new FileInfo(file).SetAccessControl(security);
    }
}
