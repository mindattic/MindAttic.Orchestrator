using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using MindAttic.SideBar.Platform.Secrets;
using NUnit.Framework;

namespace MindAttic.SideBar.Platform.Tests;

/// <summary>M.ORCH-T3951: secrets sealed through the seam, and blobs sealed before it still opening.</summary>
[NonParallelizable]
public partial class SecretStoreTests
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MindAttic.SideBar.Tests.Secret");

    [SetUp]
    public void SetUp()
    {
        Platform.Reset();
        SecretStore.RegisterDefaults();
    }

    [TearDown]
    public void TearDown()
    {
        Platform.Reset();
        SecretStore.RegisterDefaults();
    }

    [Test]
    public void Round_trip_through_the_interface()
    {
        if (!Platform.Supports<ISecretProtector>()) Assert.Ignore("No secret protector on this OS yet (M.ORCH-T3969).");
        var secret = Encoding.UTF8.GetBytes("a secret");
        var sealedData = SecretStore.Protector.Protect(secret, Entropy);
        Assert.That(sealedData, Is.Not.EqualTo(secret));
        Assert.That(SecretStore.Protector.Unprotect(sealedData, Entropy), Is.EqualTo(secret));
    }

    [Test]
    public void Other_entropy_does_not_open_it()
    {
        if (!Platform.Supports<ISecretProtector>()) Assert.Ignore("No secret protector on this OS yet (M.ORCH-T3969).");
        var sealedData = SecretStore.Protector.Protect([1, 2, 3], Entropy);
        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => SecretStore.Protector.Unprotect(sealedData, [9]));
    }

    [Test]
    [Platform("Win")]
    [SupportedOSPlatform("windows")]
    public void A_blob_written_by_the_old_code_path_reads()
    {
        // The old LoginTokens.Dpapi: crypt32 CryptProtectData for the current user with the UI forbidden.
        var secret = Encoding.UTF8.GetBytes("sealed before the seam");
        var old = OldDpapi.Protect(secret, Entropy);
        Assert.That(SecretStore.Protector.Unprotect(old, Entropy), Is.EqualTo(secret));
    }

    [Test]
    [Platform("Win")]
    [SupportedOSPlatform("windows")]
    public void Machine_scope_round_trips()
    {
        var sealedData = SecretStore.Protector.Protect([4, 5, 6], Entropy, SecretScope.Machine);
        Assert.That(SecretStore.Protector.Unprotect(sealedData, Entropy, SecretScope.Machine), Is.EqualTo(new byte[] { 4, 5, 6 }));
    }

    /// <summary>M.ORCH-T5180. Only root may make the machine key, so the test puts one in place first and runs as any account.</summary>
    [Test]
    [Platform("Linux")]
    [SupportedOSPlatform("linux")]
    public void Machine_scope_round_trips_on_the_Linux_protector()
    {
        var dir = Directory.CreateTempSubdirectory("machine-key-").FullName;
        try
        {
            var machineKey = Path.Combine(dir, "machine.key");
            File.WriteAllBytes(machineKey, System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            File.SetUnixFileMode(machineKey, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            LinuxKeyFileProtector Protector() => new(Path.Combine(dir, "user.key"), machineKey);

            var sealedData = Protector().Protect([4, 5, 6], Entropy, SecretScope.Machine);
            Assert.That(Protector().Unprotect(sealedData, Entropy, SecretScope.Machine), Is.EqualTo(new byte[] { 4, 5, 6 }));
            Assert.Throws<System.Security.Cryptography.AuthenticationTagMismatchException>(() => Protector().Unprotect(sealedData, Entropy));

            File.SetUnixFileMode(machineKey, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
            Assert.Throws<System.Security.Cryptography.CryptographicException>(() => Protector().Unprotect(sealedData, Entropy, SecretScope.Machine));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static partial class OldDpapi
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Blob { public int Size; public IntPtr Data; }

        [LibraryImport("crypt32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool CryptProtectData(ref Blob input, string? description, ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, ref Blob output);

        [LibraryImport("kernel32.dll")]
        private static partial IntPtr LocalFree(IntPtr memory);

        public static byte[] Protect(byte[] data, byte[] entropy)
        {
            var hData = GCHandle.Alloc(data, GCHandleType.Pinned);
            var hEntropy = GCHandle.Alloc(entropy, GCHandleType.Pinned);
            var output = default(Blob);
            try
            {
                var input = new Blob { Size = data.Length, Data = hData.AddrOfPinnedObject() };
                var extra = new Blob { Size = entropy.Length, Data = hEntropy.AddrOfPinnedObject() };
                if (!CryptProtectData(ref input, null, ref extra, IntPtr.Zero, IntPtr.Zero, 0x1, ref output))
                    throw new InvalidOperationException($"CryptProtectData failed ({Marshal.GetLastPInvokeError()}).");
                var result = new byte[output.Size];
                Marshal.Copy(output.Data, result, 0, output.Size);
                return result;
            }
            finally
            {
                if (output.Data != IntPtr.Zero) LocalFree(output.Data);
                hData.Free();
                hEntropy.Free();
            }
        }
    }
}
