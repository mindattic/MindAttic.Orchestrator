using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace MindAttic.Orchestrator.Platform.Secrets;

/// <summary>
/// macOS (M.ORCH-T3969): the current user's key is a generic password in the user's default Keychain, service
/// <see cref="Service"/>, account <see cref="Account"/>, made on first use. It goes through the Security framework in process, so
/// the key never appears on a command line or in another process's input.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class MacKeychainProtector(string? machineKeyFile = null) : KeyedProtector(machineKeyFile)
{
    public const string Service = "MindAttic.Orchestrator";
    public const string Account = "secret-protector-key";

    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const int ErrSecSuccess = 0;
    private const int ErrSecDuplicateItem = -25299;
    private const int ErrSecItemNotFound = -25300;

    public override string Store => $"the login Keychain (service {Service})";

    protected override byte[] UserKey()
    {
        if (Find() is { } key) return key;
        var made = NewKey();
        var service = Encoding.UTF8.GetBytes(Service);
        var account = Encoding.UTF8.GetBytes(Account);
        var status = SecKeychainAddGenericPassword(IntPtr.Zero, (uint)service.Length, service, (uint)account.Length, account,
            (uint)made.Length, made, IntPtr.Zero);
        if (status == ErrSecSuccess) return made;
        if (status == ErrSecDuplicateItem && Find() is { } theirs) return theirs;
        throw Failure("store the key in", status);
    }

    private static byte[]? Find()
    {
        var service = Encoding.UTF8.GetBytes(Service);
        var account = Encoding.UTF8.GetBytes(Account);
        var status = SecKeychainFindGenericPassword(IntPtr.Zero, (uint)service.Length, service, (uint)account.Length, account,
            out var length, out var data, IntPtr.Zero);
        if (status == ErrSecItemNotFound) return null;
        if (status != ErrSecSuccess) throw Failure("read the key from", status);
        try
        {
            var key = new byte[length];
            Marshal.Copy(data, key, 0, (int)length);
            return key;
        }
        finally
        {
            SecKeychainItemFreeContent(IntPtr.Zero, data);
        }
    }

    private static CryptographicException Failure(string action, int status) =>
        new($"Couldn't {action} the Keychain (OSStatus {status}); is the login Keychain unlocked?");

    [DllImport(Security)]
    private static extern int SecKeychainFindGenericPassword(IntPtr keychainOrArray, uint serviceNameLength, byte[] serviceName,
        uint accountNameLength, byte[] accountName, out uint passwordLength, out IntPtr passwordData, IntPtr itemRef);

    [DllImport(Security)]
    private static extern int SecKeychainAddGenericPassword(IntPtr keychain, uint serviceNameLength, byte[] serviceName,
        uint accountNameLength, byte[] accountName, uint passwordLength, byte[] passwordData, IntPtr itemRef);

    [DllImport(Security)]
    private static extern int SecKeychainItemFreeContent(IntPtr attrList, IntPtr data);
}
