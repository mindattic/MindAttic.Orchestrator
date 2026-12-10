using System.Security.Cryptography;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Platform.Secrets;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator doctor [--json]</c> (M.ORCH-T4756): checks this machine's own setup, one row per check in the style of
/// <c>orchestrator mesh doctor</c>. Exit 0 when every check is ok or warns, 2 when any fails. Its one check so far is where secrets
/// are kept; add a check by adding it to <see cref="Checks"/>.
/// </summary>
internal sealed class DoctorCommand : Command<DoctorCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--json")]
        [System.ComponentModel.Description("Print the checks as JSON instead of a table.")]
        public bool Json { get; init; }
    }

    private static readonly Func<MeshDoctor.Check>[] Checks = [SecretsCheck];

    public override int Execute(CommandContext context, Settings settings)
    {
        var checks = Checks.Select(Run).ToList();
        var exit = checks.Any(c => c.Verdict == MeshDoctor.Verdict.Fail) ? 2 : 0;
        if (settings.Json)
        {
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(checks.Select(c => new { check = c.Name, verdict = c.Verdict.ToString().ToLowerInvariant(), detail = c.Detail, fix = c.Fix }),
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            return exit;
        }
        var table = new Table().Border(TableBorder.Rounded).AddColumns("Check", "Result", "Detail", "Fix");
        foreach (var c in checks)
        {
            var verdict = c.Verdict switch { MeshDoctor.Verdict.Ok => "[green]ok[/]", MeshDoctor.Verdict.Warn => "[yellow]warn[/]", _ => "[red]fail[/]" };
            table.AddRow(Markup.Escape(c.Name), verdict, Markup.Escape(c.Detail), Markup.Escape(c.Fix ?? ""));
        }
        AnsiConsole.Write(table);
        return exit;
    }

    /// <summary>Runs one check; one that throws fails with its message instead of stopping the rest.</summary>
    private static MeshDoctor.Check Run(Func<MeshDoctor.Check> check)
    {
        try { return check(); }
        catch (Exception e) { return new(check.Method.Name, MeshDoctor.Verdict.Fail, e.Message); }
    }

    /// <summary>
    /// Where this OS keeps the key secrets are sealed under (<see cref="SecretStore.Describe"/>), proven by sealing and unsealing a
    /// throwaway value with it; never prints a secret. Warns on Linux's user-only key file, the fallback with no keyring.
    /// </summary>
    private static MeshDoctor.Check SecretsCheck()
    {
        const string name = "secrets";
        string store;
        try
        {
            store = SecretStore.Describe();
            var probe = RandomNumberGenerator.GetBytes(16);
            var entropy = "orchestrator doctor"u8.ToArray();
            if (!SecretStore.Protector.Unprotect(SecretStore.Protector.Protect(probe, entropy), entropy).AsSpan().SequenceEqual(probe))
                return new(name, MeshDoctor.Verdict.Fail, $"Kept in {store}, but a value sealed there came back different.", "Check the store is this account's own and not damaged.");
        }
        catch (Exception e) when (e is CryptographicException or PlatformNotSupportedException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new(name, MeshDoctor.Verdict.Fail, $"The secret store can't be reached: {e.Message}",
                OperatingSystem.IsLinux() ? "Unlock the keyring (or check the key file's owner and mode is 0600), then run doctor again."
                : OperatingSystem.IsMacOS() ? "Unlock the login Keychain, then run doctor again." : "Sign in as this account and run doctor again.");
        }
        if (OperatingSystem.IsLinux() && SecretStore.Protector is LinuxKeyFileProtector)
            return new(name, MeshDoctor.Verdict.Warn, $"Kept in {store}.",
                "No keyring: install one (gnome-keyring or KeePassXC with its Secret Service on, and libsecret-tools for secret-tool). Secrets sealed under the key file keep using it until it is removed.");
        return new(name, MeshDoctor.Verdict.Ok, $"Kept in {store}.");
    }
}
