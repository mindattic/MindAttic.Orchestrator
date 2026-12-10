using MindAttic.Orchestrator.Platform;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T4660: the shells a TermHost offers per OS, from a fake file system.</summary>
[TestFixture]
public sealed class TermShellsTests
{
    private static Func<string, bool> Files(params string[] files) => files.ToHashSet(StringComparer.Ordinal).Contains;

    [Test]
    public void Windows_offers_pwsh_first_when_it_is_on_path_then_powershell_and_cmd()
    {
        var shells = TermShells.For(OsKind.Windows, @"C:\Windows;C:\Program Files\PowerShell\7", Files(@"C:\Program Files\PowerShell\7\pwsh.exe"));
        Assert.That(shells.Select(s => s.Command), Is.EqualTo(new[] { "pwsh", "powershell.exe", "cmd.exe" }));
    }

    [Test]
    public void Windows_without_pwsh_offers_powershell_and_cmd()
    {
        var shells = TermShells.For(OsKind.Windows, @"C:\Windows", Files());
        Assert.That(shells.Select(s => s.Name), Is.EqualTo(new[] { "powershell.exe", "cmd.exe" }));
    }

    [Test]
    public void Linux_offers_zsh_bash_and_pwsh_that_are_installed_in_that_order()
    {
        var shells = TermShells.For(OsKind.Linux, "/usr/bin:/snap/bin", Files("/snap/bin/pwsh", "/bin/bash", "/usr/bin/zsh"));
        Assert.That(shells, Is.EqualTo(new[]
        {
            new TermShell("zsh", "/usr/bin/zsh"),
            new TermShell("bash", "/bin/bash"),
            new TermShell("pwsh", "/snap/bin/pwsh"),
        }));
    }

    [Test]
    public void Path_comes_before_the_standard_folders()
    {
        var shells = TermShells.For(OsKind.MacOs, "/Users/me/bin", Files("/bin/zsh", "/Users/me/bin/zsh"));
        Assert.That(shells, Is.EqualTo(new[] { new TermShell("zsh", "/Users/me/bin/zsh") }));
    }

    [Test]
    public void A_mac_finds_homebrew_shells_with_no_path()
    {
        var shells = TermShells.For(OsKind.MacOs, null, Files("/bin/zsh", "/opt/homebrew/bin/bash", "/usr/local/bin/pwsh"));
        Assert.That(shells.Select(s => s.Command), Is.EqualTo(new[] { "/bin/zsh", "/opt/homebrew/bin/bash", "/usr/local/bin/pwsh" }));
    }

    [Test]
    public void A_shell_that_is_not_installed_is_left_out_and_none_falls_back_to_sh()
    {
        var shells = TermShells.For(OsKind.Linux, "/usr/bin", Files("/usr/bin/bash"));
        Assert.That(shells.Select(s => s.Name), Is.EqualTo(new[] { "bash" }));
        Assert.That(TermShells.UnixDefault(shells), Is.EqualTo("/usr/bin/bash"));
        Assert.That(TermShells.UnixDefault(TermShells.For(OsKind.Linux, "", Files())), Is.EqualTo("/bin/sh"));
    }
}
