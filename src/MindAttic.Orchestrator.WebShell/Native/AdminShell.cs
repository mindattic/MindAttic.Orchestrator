using System.Diagnostics;
using System.Text.Json;

namespace MindAttic.Orchestrator.WebShell.Native;

/// <summary>Starts Command Prompt or PowerShell elevated in a folder (open_admin_shell), as native.rs does; nothing else is started.</summary>
internal static class AdminShell
{
    private static readonly string[] Shells = ["cmd.exe", "powershell.exe"];

    internal const string NotAnAdminShell = "Only Command Prompt or PowerShell, in a whole folder path, can be started.";

    /// <summary>Starts <c>exe</c> elevated in <c>root</c>; answers why it couldn't, or null once started.</summary>
    public static string? Open(JsonElement? args)
    {
        var exe = Args.Text(args, "exe");
        var root = Args.Text(args, "root");
        var arguments = exe is null || root is null ? null : ArgumentsOf(exe, root);
        if (arguments is null) return NotAnAdminShell;
        return HostInstructions.Started(new ProcessStartInfo(exe!, arguments) { UseShellExecute = true, Verb = "runas" });
    }

    /// <summary>
    /// The arguments <paramref name="exe"/> takes to open in <paramref name="root"/>: an elevated start ignores its working
    /// directory and lands in System32, so the shell changes to the root itself. Null for any other program, a root that
    /// isn't a whole path, or one holding a double quote, which no Windows path has and which would end the quoted folder.
    /// </summary>
    internal static string? ArgumentsOf(string exe, string root)
    {
        if (!Shells.Contains(exe, StringComparer.Ordinal) || !WholePath.Is(root) || root.Contains('"')) return null;
        return exe == "cmd.exe"
            ? $"/k cd /d \"{root}\""
            : $"-NoExit -Command \"Set-Location -LiteralPath '{root.Replace("'", "''")}'\"";
    }
}
