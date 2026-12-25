using System.Runtime.InteropServices;
using System.Text;
using MindAttic.SideBar.Mesh;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary><c>orchestrator node exec &lt;tailnet-name&gt; [--user U] -- &lt;command&gt;</c> (M.ORCH-T2911): runs a PowerShell command on a node
/// over SSH with the mesh install key, like <c>node update</c>, its output streamed here and its exit code returned.</summary>
internal sealed class NodeExecCommand : Command<NodeExecCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<tailnet-name>")]
        public string Name { get; init; } = "";

        [CommandOption("--user <user>")]
        public string? User { get; init; }

        public override ValidationResult Validate()
        {
            if (NodeInstall.ValidateName(Name) is { } badName) return ValidationResult.Error(badName);
            if (User is { } u && NodeInstall.ValidateUser(u) is { } badUser) return ValidationResult.Error(badUser);
            return ValidationResult.Success();
        }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var command = NodeExec.Command([.. context.Remaining.Raw], NodeExec.ProcessCommandLine());
        if (command is null) { AnsiConsole.MarkupLine("[red]Give the PowerShell command to run after --.[/]"); return 1; }

        if (KeptNodes.Refused(settings.Name)) return 1;
        var keyFile = MeshInstallKey.UnsealToTempFile();
        if (keyFile is null) { AnsiConsole.MarkupLine("[red]This machine has no mesh install key it can open; make it with orchestrator node install-key.[/]"); return 1; }
        try
        {
            var target = NodeInstall.Target(settings.User ?? Environment.UserName, settings.Name);
            MindAttic.SideBar.OrchestratorLog.For("Node").Information("node exec on {Target:l}: {Command:l}", target, NodeExec.Redacted(command));
            var exit = NodeInstall.Run("ssh", NodeExec.Args(keyFile, target, command));
            if (exit == 255) AnsiConsole.MarkupLine($"[red]ssh couldn't get in to {Markup.Escape(target)}; orchestrator node install {Markup.Escape(settings.Name)} --check says why.[/]");
            MindAttic.SideBar.OrchestratorLog.For("Node").Information("node exec on {Target:l} exited {Exit}", target, exit);
            return exit;
        }
        finally { File.Delete(keyFile); }
    }
}

/// <summary>The ssh call <c>node exec</c> makes, built here so it can be tested without a node.</summary>
internal static class NodeExec
{
    /// <summary>The command line exactly as this process was started with it; .NET's Environment.CommandLine is rebuilt from the
    /// split words, so it has already lost what they lost.</summary>
    internal static string ProcessCommandLine() => Marshal.PtrToStringUni(GetCommandLineW()) ?? "";

#pragma warning disable SYSLIB1054 // LibraryImport needs AllowUnsafeBlocks; a bare pointer return needs no marshalling
    [DllImport("kernel32.dll")]
    private static extern nint GetCommandLineW();
#pragma warning restore SYSLIB1054

    /// <summary>The command as the log may hold it (M.ORCH-T4828): a one-time join code after <c>mesh join</c> becomes <c>&lt;code&gt;</c>.</summary>
    internal static string Redacted(string command) =>
        System.Text.RegularExpressions.Regex.Replace(command, @"(\bmesh\s+join\s+)(?!-)(""[^""]*""|'[^']*'|\S+)", "$1<code>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>The words after <c>--</c> as one PowerShell command, or null when there are none.</summary>
    internal static string? Command(IEnumerable<string> raw) =>
        string.Join(' ', raw).Trim() is { Length: > 0 } command ? command : null;

    /// <summary>The command, its quotes kept (M.ORCH-T3033): when it came as one quoted argument, it is read from the process's
    /// own command line after <c>--</c>, not from the words Windows split it into. Windows PowerShell 5.1 passes the inner double
    /// quotes of <c>"Write-Output 'a' ""b"""</c> unescaped, so the split drops them; the command line still holds them.</summary>
    internal static string? Command(IReadOnlyList<string> raw, string commandLine) =>
        QuotedTail(raw, commandLine) is { } whole ? Command([whole]) : Command(raw);

    /// <summary>The single quoted argument after <c>--</c> in <paramref name="commandLine"/>, unquoted, when that text splits into
    /// exactly <paramref name="raw"/> (so it is where those words came from); else null.</summary>
    private static string? QuotedTail(IReadOnlyList<string> raw, string commandLine)
    {
        var words = Split(commandLine);
        var separator = words.Count < 2 ? -1 : words.FindIndex(1, w => w.Raw == "--");
        if (separator < 0) return null;
        var tail = commandLine[words[separator].End..].Trim();
        if (tail.Length < 2 || tail[0] != '"' || tail[^1] != '"') return null;
        if (!words.Skip(separator + 1).Select(w => w.Value).SequenceEqual(raw)) return null;
        return Unescape(tail[1..^1]);
    }

    /// <summary>Inside the quotes: backslashes before a quote are halved, and every quote, escaped or not, is kept.</summary>
    private static string Unescape(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var n = 0;
            while (i < text.Length && text[i] == '\\') { n++; i++; }
            if (i == text.Length) { sb.Append('\\', n); break; }
            if (text[i] == '"') sb.Append('\\', n / 2).Append('"');
            else sb.Append('\\', n).Append(text[i]);
        }
        return sb.ToString();
    }

    /// <summary>The command line split the way Windows splits arguments, each word with its text as written and where it ends.</summary>
    private static List<(string Value, string Raw, int End)> Split(string commandLine)
    {
        var words = new List<(string, string, int)>();
        var i = 0;
        while (true)
        {
            while (i < commandLine.Length && commandLine[i] is ' ' or '\t') i++;
            if (i == commandLine.Length) return words;
            var start = i;
            var sb = new StringBuilder();
            var quoted = false;
            while (i < commandLine.Length && (quoted || commandLine[i] is not (' ' or '\t')))
            {
                var n = 0;
                while (i < commandLine.Length && commandLine[i] == '\\') { n++; i++; }
                if (i < commandLine.Length && commandLine[i] == '"')
                {
                    sb.Append('\\', n / 2);
                    if (n % 2 == 1) sb.Append('"');
                    else if (quoted && i + 1 < commandLine.Length && commandLine[i + 1] == '"') { sb.Append('"'); i++; }
                    else quoted = !quoted;
                    i++;
                }
                else
                {
                    sb.Append('\\', n);
                    if (n == 0) sb.Append(commandLine[i++]);
                }
            }
            words.Add((sb.ToString(), commandLine[start..i], i));
        }
    }

    /// <summary>The command, then its exit code passed on (a cmdlet's failure as 1), encoded so no shell between here and there rewrites it.</summary>
    internal static IReadOnlyList<string> Args(string keyFile, string target, string command) =>
        NodeInstall.SshArgs(keyFile, target, NodeInstall.PowerShell(Script(command)));

    internal static string Script(string command) =>
        $"$ProgressPreference = 'SilentlyContinue'; $global:LASTEXITCODE = 0; {command}\nif (-not $?) {{ if ($LASTEXITCODE) {{ exit $LASTEXITCODE }} exit 1 }}; exit $LASTEXITCODE";
}
