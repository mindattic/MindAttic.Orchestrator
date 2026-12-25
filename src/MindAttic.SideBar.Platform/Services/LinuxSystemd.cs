using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace MindAttic.SideBar.Platform.Services;

/// <summary>
/// Linux (M.ORCH-T3972): a logon start is a <c>systemd --user</c> unit in <c>~/.config/systemd/user</c> with
/// <c>Restart=on-failure</c>, enabled and started with <c>systemctl --user enable --now</c>; a scheduled job is a user unit of
/// that name. A headless node (no one logged in, such as mindattic-01) needs lingering on for its user units to run:
/// <see cref="LingerEnabled"/> says whether it is.
/// </summary>
public sealed partial class LinuxSystemd(string? unitFolder = null, Func<string, IReadOnlyList<string>, (int Code, string Output)>? run = null) : IServiceInstaller
{
    private readonly string folder = unitFolder ?? DefaultUnitFolder();
    private readonly Func<string, IReadOnlyList<string>, (int Code, string Output)> run = run ?? Run;

    /// <summary><c>$XDG_CONFIG_HOME/systemd/user</c>, else <c>~/.config/systemd/user</c>.</summary>
    public static string DefaultUnitFolder()
    {
        var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x && x.StartsWith('/')
            ? x
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(config, "systemd", "user");
    }

    /// <summary>The unit file name for <paramref name="name"/>: lower case, anything but letters, digits, dots and dashes made a dash
    /// (<c>MindAttic.SideBar.Daemon</c> is <c>mindattic.orchestrator.daemon.service</c>).</summary>
    public static string UnitName(string name) => UnitChars().Replace(name.Trim().ToLowerInvariant(), "-") + ".service";

    /// <summary>The unit's text: a simple service run from <paramref name="exe"/>'s folder, restarted on failure, wanted by the
    /// user's default target so it starts at logon (or at boot with lingering on).</summary>
    public static string UnitText(string name, string exe, IReadOnlyList<string> args)
    {
        var text = new StringBuilder();
        text.Append("# Written by MindAttic.Orchestrator (M.ORCH-T3972). orchestrator setup rewrites it; edits are lost.\n");
        text.Append("[Unit]\n");
        text.Append("Description=").Append(name).Append('\n');
        text.Append("After=network-online.target\n");
        text.Append('\n');
        text.Append("[Service]\n");
        text.Append("Type=simple\n");
        text.Append("ExecStart=").Append(ExecStart(exe, args)).Append('\n');
        text.Append("WorkingDirectory=").Append(Quote(exe.LastIndexOf('/') is > 0 and var slash ? exe[..slash] : "/")).Append('\n');
        text.Append("Restart=on-failure\n");
        text.Append("RestartSec=5\n");
        text.Append('\n');
        text.Append("[Install]\n");
        text.Append("WantedBy=default.target\n");
        return text.ToString();
    }

    /// <summary>The ExecStart line: the exe and each argument, quoted when they hold a space, a quote or a backslash.</summary>
    public static string ExecStart(string exe, IReadOnlyList<string> args) => string.Join(' ', new[] { exe }.Concat(args).Select(Quote));

    string IServiceInstaller.CommandLine(string exe, IReadOnlyList<string> args) => ExecStart(exe, args);

    public string? LogonStart(string name)
    {
        var file = Path.Combine(folder, UnitName(name));
        if (!File.Exists(file)) return null;
        var line = File.ReadLines(file).FirstOrDefault(l => l.StartsWith("ExecStart=", StringComparison.Ordinal));
        return line?["ExecStart=".Length..];
    }

    public void SetLogonStart(string name, string exe, IReadOnlyList<string> args)
    {
        Directory.CreateDirectory(folder);
        var unit = UnitName(name);
        var file = Path.Combine(folder, unit);
        var text = UnitText(name, exe, args);
        var same = File.Exists(file) && File.ReadAllText(file) == text;
        if (!same) File.WriteAllText(file, text);
        Systemctl("daemon-reload");
        Systemctl("enable", same ? "" : "--now", unit);
        if (!same) Systemctl("restart", unit);
    }

    public void RemoveLogonStart(string name)
    {
        var unit = UnitName(name);
        var file = Path.Combine(folder, unit);
        if (!File.Exists(file)) return;
        Systemctl("disable", "--now", unit);
        File.Delete(file);
        Systemctl("daemon-reload");
    }

    public bool JobExists(string name) => run("systemctl", ["--user", "cat", UnitName(name)]).Code == 0;

    public bool RunJob(string name) => run("systemctl", ["--user", "start", UnitName(name)]).Code == 0;

    public void EndJob(string name) => Systemctl("stop", UnitName(name));

    public void DeleteJob(string name) => RemoveLogonStart(name);

    /// <summary>Whether this user's units keep running with nobody logged in (<c>loginctl show-user &lt;user&gt; -p Linger</c>
    /// reads <c>Linger=yes</c>); null when loginctl can't say. A headless node needs it: <c>loginctl enable-linger</c>.</summary>
    public bool? LingerEnabled(string? user = null)
    {
        var (code, output) = run("loginctl", ["show-user", user ?? Environment.UserName, "-p", "Linger"]);
        if (code != 0) return null;
        return output.Trim().Equals("Linger=yes", StringComparison.OrdinalIgnoreCase);
    }

    private void Systemctl(params string[] args) => run("systemctl", ["--user", .. args.Where(a => a.Length > 0)]);

    private static string Quote(string value) =>
        value.Length > 0 && value.All(c => !char.IsWhiteSpace(c) && c is not ('"' or '\\' or '\''))
            ? value
            : "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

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

    [GeneratedRegex("[^a-z0-9.-]")]
    private static partial Regex UnitChars();
}
