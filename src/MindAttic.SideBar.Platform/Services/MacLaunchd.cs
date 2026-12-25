using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MindAttic.SideBar.Platform.Services;

/// <summary>
/// macOS (M.ORCH-T3971): a logon start is a per-user launchd agent, <c>~/Library/LaunchAgents/com.mindattic.orchestrator.daemon.plist</c>
/// for <c>MindAttic.SideBar.Daemon</c>, run at load and kept alive after a failure, its output in <c>~/Library/Logs/MindAttic</c>.
/// It is loaded with <c>launchctl bootstrap gui/&lt;uid&gt;</c> (<c>launchctl load -w</c> where that fails), removed with
/// <c>launchctl bootout</c>, and <see cref="State"/> reads <c>launchctl print gui/&lt;uid&gt;/&lt;label&gt;</c>. A scheduled job is
/// an agent of that label.
/// </summary>
public sealed partial class MacLaunchd(
    string? agentFolder = null,
    string? logFolder = null,
    Func<string, IReadOnlyList<string>, (int Code, string Output)>? run = null,
    uint? uid = null) : IServiceInstaller
{
    private readonly string folder = agentFolder ?? DefaultAgentFolder();
    private readonly string logs = logFolder ?? DefaultLogFolder();
    private readonly Func<string, IReadOnlyList<string>, (int Code, string Output)> run = run ?? Run;
    private readonly uint user = uid ?? (OperatingSystem.IsMacOS() ? getuid() : 0);

    /// <summary><c>~/Library/LaunchAgents</c>.</summary>
    public static string DefaultAgentFolder() => Path.Combine(Home(), "Library", "LaunchAgents");

    /// <summary><c>~/Library/Logs/MindAttic</c>.</summary>
    public static string DefaultLogFolder() => Path.Combine(Home(), "Library", "Logs", "MindAttic");

    /// <summary>The agent's label for <paramref name="name"/>: <c>com.</c> and the name in lower case, anything but letters, digits,
    /// dots and dashes made a dash (<c>MindAttic.SideBar.Daemon</c> is <c>com.mindattic.orchestrator.daemon</c>).</summary>
    public static string Label(string name) => "com." + LabelChars().Replace(name.Trim().ToLowerInvariant(), "-");

    /// <summary>The domain target of this user's GUI session, <c>gui/&lt;uid&gt;</c>.</summary>
    public string Domain => "gui/" + user;

    /// <summary>The service target of <paramref name="name"/>'s agent, <c>gui/&lt;uid&gt;/&lt;label&gt;</c>.</summary>
    public string Target(string name) => Domain + "/" + Label(name);

    /// <summary>The plist file of <paramref name="name"/>'s agent.</summary>
    public string PlistPath(string name) => Path.Combine(folder, Label(name) + ".plist");

    /// <summary>The agent's plist: <paramref name="exe"/> and <paramref name="args"/> as its program arguments, run from the exe's
    /// folder at load, started again when it exits with a failure (not after a clean exit, so setup can stop it for an update),
    /// its output and errors appended to <c>&lt;label&gt;.log</c> in <paramref name="logFolder"/>.</summary>
    public static string PlistText(string name, string exe, IReadOnlyList<string> args, string logFolder)
    {
        var label = Label(name);
        var log = Path.Combine(logFolder, label + ".log");
        var text = new StringBuilder();
        text.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        text.Append("<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n");
        text.Append("<!-- Written by MindAttic.Orchestrator (M.ORCH-T3971). orchestrator setup rewrites it; edits are lost. -->\n");
        text.Append("<plist version=\"1.0\">\n");
        text.Append("<dict>\n");
        Key(text, "Label").Append('\t').Append(Str(label)).Append('\n');
        Key(text, "ProgramArguments").Append("\t<array>\n");
        foreach (var arg in new[] { exe }.Concat(args)) text.Append("\t\t").Append(Str(arg)).Append('\n');
        text.Append("\t</array>\n");
        Key(text, "WorkingDirectory").Append('\t').Append(Str(Path.GetDirectoryName(exe) is { Length: > 0 } dir ? dir : "/")).Append('\n');
        Key(text, "RunAtLoad").Append("\t<true/>\n");
        Key(text, "KeepAlive").Append("\t<dict>\n");
        text.Append("\t\t<key>SuccessfulExit</key>\n\t\t<false/>\n");
        text.Append("\t</dict>\n");
        Key(text, "ThrottleInterval").Append("\t<integer>5</integer>\n");
        Key(text, "ProcessType").Append('\t').Append(Str("Background")).Append('\n');
        Key(text, "StandardOutPath").Append('\t').Append(Str(log)).Append('\n');
        Key(text, "StandardErrorPath").Append('\t').Append(Str(log)).Append('\n');
        text.Append("</dict>\n");
        text.Append("</plist>\n");
        return text.ToString();
    }

    /// <summary>The program arguments read back from a plist's text, or null when it has none.</summary>
    public static IReadOnlyList<string>? ProgramArguments(string plist)
    {
        try
        {
            var dict = XDocument.Parse(plist).Root?.Element("dict");
            var key = dict?.Elements("key").FirstOrDefault(k => k.Value == "ProgramArguments");
            if (key?.ElementsAfterSelf().FirstOrDefault() is not { Name.LocalName: "array" } array) return null;
            var values = array.Elements("string").Select(s => s.Value).ToList();
            return values.Count == 0 ? null : values;
        }
        catch (System.Xml.XmlException) { return null; }
    }

    /// <summary>The exe and each argument, quoted when they hold a space, a quote or a backslash.</summary>
    public static string CommandLine(string exe, IReadOnlyList<string> args) => string.Join(' ', new[] { exe }.Concat(args).Select(Quote));

    string IServiceInstaller.CommandLine(string exe, IReadOnlyList<string> args) => CommandLine(exe, args);

    public string? LogonStart(string name)
    {
        var file = PlistPath(name);
        if (!File.Exists(file)) return null;
        var values = ProgramArguments(File.ReadAllText(file));
        return values is null ? null : CommandLine(values[0], values.Skip(1).ToList());
    }

    public void SetLogonStart(string name, string exe, IReadOnlyList<string> args)
    {
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(logs);
        var file = PlistPath(name);
        var text = PlistText(name, exe, args, logs);
        var same = File.Exists(file) && File.ReadAllText(file) == text;
        if (same && State(name).Loaded) return;
        if (!same) File.WriteAllText(file, text);
        Launchctl("bootout", Target(name));
        Launchctl("enable", Target(name));
        if (Launchctl("bootstrap", Domain, file) != 0) Launchctl("load", "-w", file);
    }

    public void RemoveLogonStart(string name)
    {
        var file = PlistPath(name);
        var loaded = State(name).Loaded;
        if (loaded && Launchctl("bootout", Target(name)) != 0 && File.Exists(file)) Launchctl("unload", "-w", file);
        if (File.Exists(file)) File.Delete(file);
    }

    public bool JobExists(string name) => State(name).Loaded;

    public bool RunJob(string name) => Launchctl("kickstart", Target(name)) == 0;

    public void EndJob(string name) => Launchctl("kill", "SIGTERM", Target(name));

    public void DeleteJob(string name) => RemoveLogonStart(name);

    /// <summary>Whether <paramref name="name"/>'s agent is loaded in this user's session and running, with its process id, from
    /// <c>launchctl print gui/&lt;uid&gt;/&lt;label&gt;</c> (not loaded when that fails).</summary>
    public LaunchdState State(string name)
    {
        var (code, output) = run("launchctl", ["print", Target(name)]);
        if (code != 0) return new LaunchdState(false, false, null);
        var running = StateLine().Match(output) is { Success: true } s && s.Groups[1].Value == "running";
        int? pid = PidLine().Match(output) is { Success: true } p && int.TryParse(p.Groups[1].Value, out var id) ? id : null;
        return new LaunchdState(true, running, pid);
    }

    private int Launchctl(params string[] args) => run("launchctl", args).Code;

    private static StringBuilder Key(StringBuilder text, string key) => text.Append("\t<key>").Append(key).Append("</key>\n");

    private static string Str(string value) => "<string>" + SecurityElement.Escape(value) + "</string>";

    private static string Quote(string value) =>
        value.Length > 0 && value.All(c => !char.IsWhiteSpace(c) && c is not ('"' or '\\' or '\''))
            ? value
            : "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string Home() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static (int Code, string Output) Run(string file, IReadOnlyList<string> args)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return (-1, "");
            var output = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(TimeSpan.FromMinutes(1)))
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return (-1, "");
            }
            return (p.ExitCode, output.Result);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return (-1, ""); }
    }

    [DllImport("libc")]
    private static extern uint getuid();

    [GeneratedRegex("[^a-z0-9.-]")]
    private static partial Regex LabelChars();

    [GeneratedRegex(@"^\s*state = (\S+)", RegexOptions.Multiline)]
    private static partial Regex StateLine();

    [GeneratedRegex(@"^\s*pid = (\d+)", RegexOptions.Multiline)]
    private static partial Regex PidLine();
}

/// <summary>A launchd agent as <c>launchctl print</c> reports it: loaded in the user's session, running, and its process id.</summary>
public sealed record LaunchdState(bool Loaded, bool Running, int? Pid);
