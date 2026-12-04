using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using MindAttic.Orchestrator.Mesh;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary><c>orchestrator node install-key</c> (M.ORCH-T2628): makes the mesh install key once and prints its public half.</summary>
internal sealed class NodeInstallKeyCommand : Command
{
    public override int Execute(CommandContext context)
    {
        var existed = MeshInstallKey.Exists;
        string key;
        try { key = MeshInstallKey.Create(NodeInstall.Tool("ssh-keygen")); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]"); return 1; }
        AnsiConsole.MarkupLine(existed ? "This machine's mesh install key:" : $"[green]Made the mesh install key[/] (private half DPAPI-sealed in {Markup.Escape(MeshInstallKey.SealedKeyPath)}).");
        Console.WriteLine(key);
        AnsiConsole.MarkupLine("[grey]To add a PC: orchestrator node invite <its tailnet name> (docs/MESH_OPERATIONS.md).[/]");
        return 0;
    }
}

/// <summary><c>orchestrator node invite &lt;tailnet-name&gt;</c> (M.ORCH-T2732): Taildrops Add-This-PC-As-Mesh-Node.cmd and .ps1
/// (enable-mesh-install.ps1 with this machine's public install key filled in) to a new PC, waits for its sshd once the owner
/// double-clicks the .cmd there, then checks it and prints the <c>node install</c> line.</summary>
internal sealed class NodeInviteCommand : Command<NodeInviteCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<tailnet-name>")]
        public string Name { get; init; } = "";

        [CommandOption("--user <user>")]
        public string? User { get; init; }

        public override ValidationResult Validate() =>
            (NodeInstall.ValidateName(Name) ?? (User is { } u ? NodeInstall.ValidateUser(u) : null)) is { } error ? ValidationResult.Error(error) : ValidationResult.Success();
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (MindAttic.Orchestrator.Term.TermTailscale.Exe() is not { } tailscale) { AnsiConsole.MarkupLine("[red]Tailscale isn't installed here.[/]"); return 1; }
        string key;
        try { key = MeshInstallKey.Create(NodeInstall.Tool("ssh-keygen")); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]"); return 1; }

        string enable;
        try { enable = NodeInstall.ScriptFiles(AppContext.BaseDirectory, Environment.GetEnvironmentVariable("MINDATTIC_WORKSPACE")).Single(f => Path.GetFileName(f) == "enable-mesh-install.ps1"); }
        catch (FileNotFoundException ex) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]"); return 1; }

        string script;
        try { script = NodeInstall.InviteScript(File.ReadAllText(enable), key); }
        catch (InvalidOperationException ex) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]"); return 1; }

        var folder = Path.Combine(Path.GetTempPath(), "mindattic-invite-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var cmd = Path.Combine(folder, NodeInstall.InviteFile + ".cmd");
            var ps1 = Path.Combine(folder, NodeInstall.InviteFile + ".ps1");
            File.WriteAllText(cmd, NodeInstall.InviteCmd, Encoding.ASCII);
            File.WriteAllText(ps1, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            AnsiConsole.MarkupLine($"Sending {NodeInstall.InviteFile}.cmd and .ps1 to {Markup.Escape(settings.Name)} (tailscale file cp).");
            if (NodeInstall.Run(tailscale, ["file", "cp", cmd, ps1, settings.Name + ":"]) != 0)
            { AnsiConsole.MarkupLine($"[red]tailscale file cp failed: is {Markup.Escape(settings.Name)} on the tailnet, online, and signed in as the same Tailscale user?[/]"); return 2; }
        }
        finally { try { Directory.Delete(folder, recursive: true); } catch (IOException) { } }

        AnsiConsole.MarkupLine($"[yellow]On {Markup.Escape(settings.Name)}: open Downloads, double-click {NodeInstall.InviteFile}.cmd, and say Yes.[/]");
        var wait = Ctx.Store().LoadSettings().MeshInviteWaitSeconds;
        AnsiConsole.MarkupLine($"Waiting up to {wait}s for {Markup.Escape(settings.Name)}'s sshd on port 22.");
        if (!NodeInstall.WaitForPort(settings.Name, 22, TimeSpan.FromSeconds(wait)))
        {
            AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(settings.Name)}:22 didn't open in {wait}s. Once it's been double-clicked there, run orchestrator node install {Markup.Escape(settings.Name)} --check.[/]");
            return 3;
        }

        var keyFile = MeshInstallKey.UnsealToTempFile();
        if (keyFile is null) { AnsiConsole.MarkupLine("[red]This machine has no mesh install key it can open.[/]"); return 1; }
        try
        {
            if (NodeInstallCommand.Check(keyFile, NodeInstall.Target(settings.User ?? Environment.UserName, settings.Name)) != 0) return 4;
        }
        finally { File.Delete(keyFile); }
        var user = settings.User is { } u ? $" --user {NodeInstall.Quote(u)}" : "";
        AnsiConsole.MarkupLine($"Next: [bold]orchestrator node install {Markup.Escape(settings.Name)}{Markup.Escape(user)}[/] (--github-owner and --topic default to this machine's setup.json).");
        return 0;
    }
}

/// <summary><c>orchestrator node install &lt;tailnet-name&gt;</c> (M.ORCH-T2628): sets a machine up as a mesh node over SSH with the mesh
/// install key, once enable-mesh-install.ps1 has authorized it there.</summary>
internal sealed class NodeInstallCommand : Command<NodeInstallCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<tailnet-name>")]
        public string Name { get; init; } = "";

        [CommandOption("--user <user>")]
        public string? User { get; init; }

        [CommandOption("--workspace <folder>")]
        public string? Workspace { get; init; }

        [CommandOption("--temp <folder>")]
        public string? Temp { get; init; }

        [CommandOption("--release <folder>")]
        public string? Release { get; init; }

        [CommandOption("--github-owner <owner>")]
        public string? GitHubOwner { get; init; }

        [CommandOption("--topic <topic>")]
        public string? Topic { get; init; }

        [CommandOption("--logins <emails>")]
        public string? Logins { get; init; }

        [CommandOption("--redeploy")]
        public bool Redeploy { get; init; }

        [CommandOption("--check")]
        public bool Check { get; init; }

        [CommandOption("--disable")]
        public bool Disable { get; init; }

        public override ValidationResult Validate() =>
            NodeInstall.Validate(this) is { } error ? ValidationResult.Error(error) : ValidationResult.Success();
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var keyFile = MeshInstallKey.UnsealToTempFile();
        if (keyFile is null) { AnsiConsole.MarkupLine("[red]This machine has no mesh install key it can open; make it with orchestrator node install-key.[/]"); return 1; }
        try
        {
            var target = NodeInstall.Target(settings.User ?? Environment.UserName, settings.Name);
            if (settings.Check) return Check(keyFile, target);
            if (settings.Disable)
            {
                AnsiConsole.MarkupLine($"Turning remote install off on {Markup.Escape(settings.Name)} (removes the key, stops sshd, removes the firewall rule).");
                var exit = NodeInstall.Run("ssh", NodeInstall.SshArgs(keyFile, target, NodeInstall.PowerShell(NodeInstall.DisableScript)));
                AnsiConsole.MarkupLine(exit == 0 ? "[green]Remote install is off there.[/]" : $"[yellow]ssh ended with {exit}; sshd stopping drops the session, so check with --check.[/]");
                return 0;
            }
            if (Check(keyFile, target) != 0) return 2;

            IEnumerable<string> scripts;
            try { scripts = NodeInstall.ScriptFiles(AppContext.BaseDirectory, Environment.GetEnvironmentVariable("MINDATTIC_WORKSPACE")); }
            catch (FileNotFoundException ex) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]"); return 3; }
            AnsiConsole.MarkupLine($"Copying the setup scripts to {Markup.Escape(settings.Name)}.");
            if (NodeInstall.Run("ssh", NodeInstall.SshArgs(keyFile, target, NodeInstall.PowerShell(NodeInstall.PrepareScript))) != 0
                || NodeInstall.Run("scp", NodeInstall.ScpArgs(keyFile, target, scripts)) != 0)
            { AnsiConsole.MarkupLine("[red]Couldn't copy the setup scripts.[/]"); return 3; }

            AnsiConsole.MarkupLine("Running setup-node.ps1 there; its log follows. A GitHub sign-in shows a one-time code here: open https://github.com/login/device in any browser and enter it.");
            var setup = NodeInstall.Run("ssh", NodeInstall.SshArgs(keyFile, target, NodeInstall.PowerShell(NodeInstall.SetupScript(settings, MindAttic.Orchestrator.Term.SetupConfig.Current))));
            if (setup != 0) { AnsiConsole.MarkupLine($"[red]setup-node.ps1 stopped (exit {setup}); its log is under the Temp and Cache folder there, MindAttic\\Setup\\setup-node.log.[/]"); return 4; }
            foreach (var login in NodeInstall.SplitLogins(settings.Logins))
                AnsiConsole.MarkupLine($"[yellow]At {Markup.Escape(settings.Name)}: sign {Markup.Escape(login)} in with orchestrator login {Markup.Escape(login)} (or the dashboard's Sign in tab). Claude's sign-in returns to a browser on that machine, so it can't be finished from here.[/]");
            AnsiConsole.MarkupLine($"[green]{Markup.Escape(settings.Name)} is set up as a mesh node.[/]");
            return 0;
        }
        finally { File.Delete(keyFile); }
    }

    internal static int Check(string keyFile, string target)
    {
        AnsiConsole.MarkupLine($"Checking {Markup.Escape(target)}: reachable over Tailscale, sshd answering, the install key accepted, an administrator session.");
        var exit = NodeInstall.Run("ssh", NodeInstall.SshArgs(keyFile, target, NodeInstall.PowerShell(NodeInstall.CheckScript)));
        if (exit == 0) AnsiConsole.MarkupLine("[green]Ready for orchestrator node install.[/]");
        else if (exit == 255) AnsiConsole.MarkupLine("[red]ssh couldn't get in: the machine is off the tailnet, sshd isn't on, or it doesn't hold the install key (run orchestrator node invite <its name> first).[/]");
        else AnsiConsole.MarkupLine("[red]Signed in, but the session isn't an administrator's; the install key must be in administrators_authorized_keys and --user an administrator.[/]");
        return exit;
    }
}

/// <summary>The commands <c>node install</c> runs, built here so they can be tested without a machine to run them on.</summary>
internal static class NodeInstall
{
    /// <summary>Where the scripts go on the target, under the SSH user's own profile (scp's paths are relative to it).</summary>
    internal const string RemoteDir = "AppData/Local/MindAttic/Setup/remote";
    internal static readonly string[] Scripts = ["setup-node.ps1", "setup-common.ps1", "setup-host.ps1", "enable-mesh-install.ps1"];

    private static readonly Regex Name = new(@"^[A-Za-z0-9][A-Za-z0-9.-]{0,252}$");
    private static readonly Regex User = new(@"^[A-Za-z0-9][A-Za-z0-9._ -]{0,63}$");
    private static readonly Regex Folder = new(@"^[A-Za-z]:\\[^""'`$]*$");
    private static readonly Regex Email = new(@"^[^@\s'""`$]+@[^@\s'""`$]+\.[^@\s'""`$]+$");

    internal static string? Validate(NodeInstallCommand.Settings s)
    {
        if (ValidateName(s.Name) is { } badName) return badName;
        if (s.User is { } u && ValidateUser(u) is { } badUser) return badUser;
        if (s.Workspace is { } w && !Folder.IsMatch(w)) return $"--workspace '{w}' isn't a full folder path (like E:\\Projects\\MindAttic\\).";
        if (s.Temp is { } t && !Folder.IsMatch(t)) return $"--temp '{t}' isn't a full folder path (like E:\\MindAttic-Temp\\).";
        if (s.Release is { } r && !Folder.IsMatch(r)) return $"--release '{r}' isn't a full folder path (like E:\\MindAttic-Temp\\Apps\\).";
        if (s.GitHubOwner is { } o && !Regex.IsMatch(o, @"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?$")) return $"'{o}' isn't a GitHub account name.";
        if (s.Topic is { } p && !Regex.IsMatch(p, "^[a-z0-9][a-z0-9-]{0,49}$")) return $"'{p}' isn't a GitHub topic (lowercase letters, digits and hyphens).";
        if (SplitLogins(s.Logins).FirstOrDefault(e => !Email.IsMatch(e)) is { } bad) return $"'{bad}' isn't an email.";
        if (s.Check && s.Disable) return "Give --check or --disable, not both.";
        return null;
    }

    internal static string? ValidateName(string name) => Name.IsMatch(name) ? null : $"'{name}' isn't a tailnet machine name.";

    internal static string? ValidateUser(string user) => User.IsMatch(user) ? null : $"'{user}' isn't a Windows user name.";

    /// <summary>The two files <c>node invite</c> sends, without extension (M.ORCH-T2732).</summary>
    internal const string InviteFile = "Add-This-PC-As-Mesh-Node";

    /// <summary>One UAC prompt, then the .ps1 beside it with -File and no arguments, so nothing needs quoting.</summary>
    internal const string InviteCmd =
        "@echo off\r\n" +
        "rem Lets the mesh node that sent this install and update this PC over Tailscale SSH (M.ORCH-T2732). One UAC prompt.\r\n" +
        "powershell.exe -NoProfile -ExecutionPolicy Bypass -Command \"Start-Process powershell.exe -Verb RunAs -ArgumentList " +
        "'-NoProfile -NoExit -ExecutionPolicy Bypass -File \"\"%~dp0" + InviteFile + ".ps1\"\"'\"\r\n";

    private const string PublicKeyParam = "    [string]$PublicKey,";

    /// <summary>enable-mesh-install.ps1 (<paramref name="enableScript"/>) with <paramref name="publicKey"/> as -PublicKey's
    /// default, so the script runs with no arguments; the repo's script stays the one source.</summary>
    internal static string InviteScript(string enableScript, string publicKey)
    {
        if (!MeshInstallKey.IsPublicKey(publicKey)) throw new InvalidOperationException($"That isn't an ssh-ed25519 public key: {publicKey}");
        var lines = enableScript.Replace("\r\n", "\n").Split('\n');
        var at = Array.IndexOf(lines, PublicKeyParam);
        if (at < 0) throw new InvalidOperationException($"enable-mesh-install.ps1 has no '{PublicKeyParam.Trim()}' parameter line to fill in.");
        lines[at] = $"    [string]$PublicKey = {Quote(publicKey.Trim())},";
        return string.Join("\r\n", lines);
    }

    /// <summary>Whether <paramref name="host"/>:<paramref name="port"/> accepts a TCP connection within <paramref name="wait"/>,
    /// tried every few seconds.</summary>
    internal static bool WaitForPort(string host, int port, TimeSpan wait)
    {
        var deadline = DateTime.UtcNow + wait;
        while (true)
        {
            try
            {
                using var client = new System.Net.Sockets.TcpClient();
                if (client.ConnectAsync(host, port).Wait(TimeSpan.FromSeconds(5)) && client.Connected) return true;
            }
            catch (AggregateException) { }
            if (DateTime.UtcNow >= deadline) return false;
            Thread.Sleep(TimeSpan.FromSeconds(5));
        }
    }

    internal static IReadOnlyList<string> SplitLogins(string? logins) =>
        (logins ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    internal static string Target(string user, string name) => $"{user}@{name}";

    /// <summary>Windows' own OpenSSH client tool, else whatever PATH finds.</summary>
    internal static string Tool(string name) =>
        Path.Combine(Environment.SystemDirectory, "OpenSSH", name + ".exe") is var own && File.Exists(own) ? own : name;

    private static readonly string[] Options =
        ["-o", "IdentitiesOnly=yes", "-o", "BatchMode=yes", "-o", "PasswordAuthentication=no", "-o", "StrictHostKeyChecking=accept-new"];

    internal static IReadOnlyList<string> SshArgs(string keyFile, string target, string command) =>
        ["-i", keyFile, .. Options, target, command];

    internal static IReadOnlyList<string> ScpArgs(string keyFile, string target, IEnumerable<string> files) =>
        ["-i", keyFile, .. Options, .. files, $"{target}:{RemoteDir}/"];

    /// <summary>The scripts from the checkout the CLI was built in (a folder above it), else this machine's workspace copy of the repo.</summary>
    internal static IEnumerable<string> ScriptFiles(string baseDir, string? workspace)
    {
        var candidates = new List<string>();
        for (var dir = new DirectoryInfo(baseDir); dir is not null; dir = dir.Parent) candidates.Add(dir.FullName);
        if (workspace is { Length: > 0 }) candidates.Add(Path.Combine(workspace, "MindAttic.Orchestrator"));
        var home = candidates.FirstOrDefault(d => Scripts.All(s => File.Exists(Path.Combine(d, s))))
            ?? throw new FileNotFoundException($"{string.Join(", ", Scripts)} aren't above the CLI or in the workspace's MindAttic.Orchestrator.");
        return Scripts.Select(s => Path.Combine(home, s));
    }

    /// <summary>A PowerShell script as one command line for the target's default shell (cmd): -EncodedCommand needs no quoting.</summary>
    internal static string PowerShell(string script) =>
        "powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    internal static string Quote(string value) => "'" + value.Replace("'", "''") + "'";

    internal const string CheckScript =
        "$id = [Security.Principal.WindowsIdentity]::GetCurrent(); " +
        "$admin = (New-Object Security.Principal.WindowsPrincipal $id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator); " +
        "Write-Output \"Signed in as $($id.Name), profile $env:USERPROFILE, on $env:COMPUTERNAME; administrator: $admin.\"; " +
        "Write-Output 'Per-user setup (%APPDATA%, gh, Claude Code) lands in that profile: it must be the owner''s own (else pass --user).'; " +
        "if (-not $admin) { exit 3 }";

    internal const string PrepareScript = "$null = New-Item -ItemType Directory -Force -Path (Join-Path $env:USERPROFILE '" + RemoteDir + "')";

    internal const string DisableScript =
        "& (Join-Path $env:ProgramData 'MindAttic\\enable-mesh-install.ps1') -Disable";

    /// <summary>setup-node.ps1 with the given answers, never asking (-NonInteractive fails on a missing answer instead).
    /// <paramref name="here"/>, this machine's own setup, answers --github-owner and --topic when they aren't given (M.ORCH-T2732).</summary>
    internal static string SetupScript(NodeInstallCommand.Settings s, MindAttic.Orchestrator.Term.SetupConfig? here = null)
    {
        var args = new StringBuilder(" -NonInteractive");
        if (s.Workspace is { } w) args.Append(" -Workspace ").Append(Quote(w));
        if (s.Temp is { } t) args.Append(" -TempFolder ").Append(Quote(t));
        if (s.Release is { } r) args.Append(" -ReleaseFolder ").Append(Quote(r));
        if ((s.GitHubOwner ?? here?.GitHubOwner) is { } o) args.Append(" -GitHubOwner ").Append(Quote(o));
        if ((s.Topic ?? here?.Topic) is { } p) args.Append(" -Topic ").Append(Quote(p));
        if (SplitLogins(s.Logins) is { Count: > 0 } logins) args.Append(" -Logins ").Append(string.Join(",", logins.Select(Quote)));
        if (s.Redeploy) args.Append(" -Redeploy");
        return $"& (Join-Path $env:USERPROFILE '{RemoteDir}/setup-node.ps1'){args}; exit $LASTEXITCODE";
    }

    /// <summary>Runs a native tool with its output going straight to this console (so the log streams live); returns its exit code.</summary>
    internal static int Run(string tool, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(Tool(tool)) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{tool} didn't start.");
        p.WaitForExit();
        return p.ExitCode;
    }
}
