using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using MindAttic.SideBar.Platform.Files;
using MindAttic.SideBar.Platform.Paths;

namespace MindAttic.SideBar.Platform.Secrets;

/// <summary>
/// The macOS and Linux protectors' common half (M.ORCH-T3969): AES-256-GCM under a random per-install key, the caller's entropy
/// and the scope bound in as associated data so one caller's blob never opens as another's. Each OS keeps the current user's key
/// in its own store (<see cref="UserKey"/>); the machine key is a root-owned 0600 file under the machine data folder, so only
/// root makes or reads it. A blob is a version byte, the 12-byte nonce, the 16-byte tag and the ciphertext.
/// </summary>
[UnsupportedOSPlatform("windows")]
public abstract class KeyedProtector : ISecretProtector
{
    private const byte Version = 1;
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly object gate = new();
    private readonly string machineKeyFile;
    private byte[]? userKey;
    private byte[]? machineKey;

    protected KeyedProtector(string? machineKeyFile = null) =>
        this.machineKeyFile = machineKeyFile ?? Path.Combine(PlatformPaths.Current.MachineDataFolder, "secrets", "machine.key");

    /// <summary>Where this protector keeps the current user's key, for <c>orchestrator doctor</c> and errors.</summary>
    public abstract string Store { get; }

    /// <summary>The current user's key from this OS's store, made and stored there first when it has none.</summary>
    protected abstract byte[] UserKey();

    public byte[] Protect(byte[] data, byte[] entropy, SecretScope scope = SecretScope.CurrentUser)
    {
        var blob = new byte[1 + NonceSize + TagSize + data.Length];
        blob[0] = Version;
        var nonce = blob.AsSpan(1, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(Key(scope), TagSize);
        aes.Encrypt(nonce, data, blob.AsSpan(1 + NonceSize + TagSize), blob.AsSpan(1 + NonceSize, TagSize), Associated(entropy, scope));
        return blob;
    }

    public byte[] Unprotect(byte[] sealedData, byte[] entropy, SecretScope scope = SecretScope.CurrentUser)
    {
        if (sealedData.Length < 1 + NonceSize + TagSize || sealedData[0] != Version)
            throw new CryptographicException("Not a sealed secret this protector wrote.");
        var data = new byte[sealedData.Length - 1 - NonceSize - TagSize];
        using var aes = new AesGcm(Key(scope), TagSize);
        aes.Decrypt(sealedData.AsSpan(1, NonceSize), sealedData.AsSpan(1 + NonceSize + TagSize), sealedData.AsSpan(1 + NonceSize, TagSize),
            data, Associated(entropy, scope));
        return data;
    }

    private byte[] Key(SecretScope scope)
    {
        lock (gate)
        {
            return scope == SecretScope.Machine
                ? machineKey ??= MachineKey()
                : userKey ??= Checked(UserKey(), Store);
        }
    }

    private static byte[] Associated(byte[] entropy, SecretScope scope) => [(byte)scope, .. entropy];

    private byte[] MachineKey()
    {
        try
        {
            if (File.Exists(machineKeyFile)) return ReadKeyFile(machineKeyFile);
            if (geteuid() != 0)
                throw new CryptographicException($"Machine-scope secrets need the machine key {machineKeyFile}; only root can make it.");
            var dir = Path.GetDirectoryName(machineKeyFile)!;
            UserOnlyFile.CreateDirectory(dir);
            return CreateKeyFile(machineKeyFile);
        }
        catch (UnauthorizedAccessException)
        {
            throw new CryptographicException($"This account can't read the machine key {machineKeyFile}; machine-scope secrets need root.");
        }
    }

    /// <summary>A new random key written to <paramref name="path"/> readable by this account only, or the key another process
    /// wrote there first. The key goes to a temp name and is then moved into place, so <paramref name="path"/> never exists
    /// with less than the whole key in it.</summary>
    protected static byte[] CreateKeyFile(string path)
    {
        var key = NewKey();
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = UserOnlyFile.Create(temp)) stream.Write(key);
            File.Move(temp, path, overwrite: false);
            return key;
        }
        catch (IOException) when (File.Exists(path))
        {
            return ReadKeyFile(path);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>The key in <paramref name="path"/>, refused when anyone but its owner may read or write the file.</summary>
    protected static byte[] ReadKeyFile(string path)
    {
        var mode = File.GetUnixFileMode(path);
        if ((mode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite)) != 0)
            throw new CryptographicException($"The key file {path} is open to other accounts (mode {Convert.ToString((int)mode, 8)}); it must be 0600.");
        return Checked(File.ReadAllBytes(path), path);
    }

    /// <summary>A fresh random 256-bit key.</summary>
    protected static byte[] NewKey() => RandomNumberGenerator.GetBytes(KeySize);

    private static byte[] Checked(byte[] key, string where) =>
        key.Length == KeySize ? key : throw new CryptographicException($"The key in {where} is not a {KeySize * 8}-bit key.");

    [DllImport("libc")]
    private static extern uint geteuid();
}
