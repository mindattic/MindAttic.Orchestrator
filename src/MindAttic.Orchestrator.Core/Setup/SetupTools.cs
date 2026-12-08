using System.Diagnostics;

namespace MindAttic.Orchestrator.Setup;

/// <summary>The tools a new user's PC needs (M.ORCH-T1545), how to find them and how to install them.</summary>
public static class SetupTools
{
    /// <param name="Present">How to tell it's installed when it isn't an exe on PATH (a .NET runtime).</param>
    public sealed record Tool(string Name, string Exe, string Install, Func<bool>? Present = null);

    private const string Winget = "--exact --source winget --accept-package-agreements --accept-source-agreements";

    public static readonly Tool[] All =
    [
        new("git", "git", $"winget install --id Git.Git {Winget}"),
        new("the GitHub CLI", "gh", $"winget install --id GitHub.cli {Winget}"),
        new("Claude Code", "claude", "irm https://claude.ai/install.ps1 | iex"),
        // The pacing and context hooks the Orchestrator installs into Claude Code are Python (AgentGate.Command, M.ORCH-T1558).
        new("Python 3", "python", $"winget install --id Python.Python.3.13 {Winget}"),
        // The CLI, TermHost, Gateway and TermViewer beside the self-contained Desktop exe run on the shared runtimes (M.ORCH-T1547).
        new("the .NET 10 Desktop Runtime", "", $"winget install --id Microsoft.DotNet.DesktopRuntime.10 {Winget}", () => HasRuntime("Microsoft.WindowsDesktop.App")),
        new("the ASP.NET Core 10 Runtime", "", $"winget install --id Microsoft.DotNet.AspNetCore.10 {Winget}", () => HasRuntime("Microsoft.AspNetCore.App")),
    ];

    /// <summary>The tools not installed as things are now (PATH read fresh from the registry, so an install just made counts).</summary>
    public static IReadOnlyList<Tool> Missing() => [.. All.Where(t => !(t.Present is { } present ? present() : Find(t.Exe) is not null))];

    private static bool HasRuntime(string framework)
    {
        var shared = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared", framework);
        try { return Directory.Exists(shared) && Directory.EnumerateDirectories(shared, "10.*").Any(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public static string? Find(string exe)
    {
        var path = $"{Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.Machine)};{Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User)}";
        // Claude Code's own installer puts it here, and adds that to PATH only for new shells.
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin");
        foreach (var dir in path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Append(local))
            foreach (var ext in new[] { ".exe", ".cmd" })
            {
                try
                {
                    var candidate = Path.Combine(Environment.ExpandEnvironmentVariables(dir), exe + ext);
                    // WindowsApps' python.exe is only a shortcut to the Store page, not Python.
                    if (File.Exists(candidate) && !candidate.Contains(@"\Microsoft\WindowsApps\", StringComparison.OrdinalIgnoreCase)) return candidate;
                }
                catch (ArgumentException) { }
            }
        return null;
    }

    /// <summary>Whether the GitHub CLI is signed in (<c>gh auth status</c> exits 0).</summary>
    public static bool GitHubSignedIn()
    {
        if (Find("gh") is not { } gh) return false;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(gh, "auth status")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            });
            if (p is null) return false;
            _ = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(15_000)) { try { p.Kill(); } catch (InvalidOperationException) { } return false; }
            return p.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    /// <summary>Runs <paramref name="exe"/> with <paramref name="args"/> in <paramref name="directory"/>, windowless; its exit code
    /// and everything it printed. Never longer than two minutes.</summary>
    public static async Task<(int Code, string Output)> RunAsync(string exe, IEnumerable<string> args, string directory)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = directory,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        // gh would stop to ask in a terminal that isn't there.
        psi.Environment["GH_PROMPT_DISABLED"] = "1";
        try
        {
            using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{exe} didn't start.");
            var output = p.StandardOutput.ReadToEndAsync();
            var error = p.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            try { await p.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch (InvalidOperationException) { } return (-1, "timed out"); }
            return (p.ExitCode, await output + await error);
        }
        catch (System.ComponentModel.Win32Exception ex) { return (-1, ex.Message); }
    }

    /// <summary>Runs <paramref name="script"/> in a PowerShell window the user can watch (an installer's progress, a sign-in's
    /// device code), with PATH read fresh so a tool installed a step earlier is found; its exit code.</summary>
    public static async Task<int> RunVisibleAsync(string script)
    {
        var full = "$env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' + [Environment]::GetEnvironmentVariable('Path','User') + ';' + \"$env:USERPROFILE\\.local\\bin\"\n" +
                   "$ErrorActionPreference = 'Continue'\n" + script + "\nexit $LASTEXITCODE";
        var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(full));
        using var p = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {encoded}")
        {
            UseShellExecute = true,
        }) ?? throw new InvalidOperationException("PowerShell didn't start.");
        await p.WaitForExitAsync();
        return p.ExitCode;
    }
}
