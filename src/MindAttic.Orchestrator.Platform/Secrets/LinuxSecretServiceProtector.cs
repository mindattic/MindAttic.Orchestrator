using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace MindAttic.Orchestrator.Platform.Secrets;

/// <summary>
/// Linux with a desktop keyring (M.ORCH-T3969): the current user's key lives in the Secret Service (GNOME Keyring, KWallet) under
/// <c>service</c> <see cref="Service"/> and <c>account</c> <see cref="Account"/>, through <c>secret-tool</c> from libsecret-tools.
/// The key goes to <c>secret-tool store</c> on its standard input and comes back on <c>secret-tool lookup</c>'s output, never on a
/// command line. With secret-tool missing or no Secret Service answering it fails with an error naming the fix; it never falls
/// back to plain text.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class LinuxSecretServiceProtector(string? machineKeyFile = null) : KeyedProtector(machineKeyFile)
{
    public const string Service = "MindAttic.Orchestrator";
    public const string Account = "secret-protector-key";
    public const string Tool = "secret-tool";

    public override string Store => $"the Secret Service (service {Service}, through {Tool})";

    /// <summary>Whether secret-tool is on the PATH and this session has a D-Bus session bus for it to reach.</summary>
    public static bool Available()
    {
        var bus = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS") is { Length: > 0 }
            || Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } run && File.Exists(Path.Combine(run, "bus"));
        return bus && OnPath(Tool);
    }

    protected override byte[] UserKey()
    {
        var (code, output, error) = Run(["lookup", "service", Service, "account", Account], stdin: null);
        if (code == 0 && output.Trim() is { Length: > 0 } found) return Decode(found);
        if (code != 0 && error.Trim().Length > 0) throw Failure("read the key from", error);

        var key = NewKey();
        (code, _, error) = Run(["store", "--label=MindAttic Orchestrator secret key", "service", Service, "account", Account],
            stdin: Convert.ToBase64String(key));
        if (code != 0) throw Failure("store the key in", error);
        return key;
    }

    private static byte[] Decode(string text)
    {
        try { return Convert.FromBase64String(text); }
        catch (FormatException) { throw new CryptographicException($"The Secret Service item {Service}/{Account} doesn't hold a key."); }
    }

    private static CryptographicException Failure(string action, string error) =>
        new($"Couldn't {action} the Secret Service through {Tool} ({FirstLine(error)}); is a keyring (gnome-keyring, KWallet) running and unlocked?");

    private static string FirstLine(string text) => text.Trim().Split('\n')[0].Trim() is { Length: > 0 } line ? line : "no message";

    private static (int Code, string Output, string Error) Run(IReadOnlyList<string> args, string? stdin)
    {
        var psi = new ProcessStartInfo(Tool)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi) ?? throw new CryptographicException($"{Tool} didn't start.");
            var output = p.StandardOutput.ReadToEndAsync();
            var error = p.StandardError.ReadToEndAsync();
            if (stdin is not null) p.StandardInput.Write(stdin);
            p.StandardInput.Close();
            if (!p.WaitForExit(TimeSpan.FromSeconds(30)))
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw new CryptographicException($"{Tool} didn't answer in 30 seconds; is the keyring waiting to be unlocked?");
            }
            return (p.ExitCode, output.Result, error.Result);
        }
        catch (Win32Exception)
        {
            throw new CryptographicException($"{Tool} isn't installed; install the libsecret-tools package (apt install libsecret-tools, dnf install libsecret).");
        }
    }

    private static bool OnPath(string file) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(dir => File.Exists(Path.Combine(dir, file)));
}
