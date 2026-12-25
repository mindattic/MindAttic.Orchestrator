using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using MindAttic.SideBar.Platform.Services;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Setup;
using MindAttic.SideBar.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary><c>orchestrator node run</c> (M.ORCH-T5482, docs/plans/MESH-ELECTRON-LINK.md decision 5): the headless node's one
/// start command. In the foreground (a container's main process) it runs the node role set, the daemon and the gateway (the
/// daemon starts each CliHost), restarts either on exit with the gateway supervisor's backoff, writes every line to standard
/// output and stops both on SIGTERM or Ctrl+C. No UiHost, Electron, Scheduler or SQL. <c>--systemd</c> writes and starts a
/// <c>systemd --user</c> unit running the foreground mode instead; <c>--systemd --remove</c> takes it away.</summary>
internal sealed class NodeRunCommand : Command<NodeRunCommand.Settings>
{
    public const string UnitName = "MindAttic.Orchestrator.Node";

    public sealed class Settings : CommandSettings
    {
        [CommandOption("--systemd")]
        [Description("Write and start a systemd --user unit that runs node run in the foreground, then return.")]
        public bool Systemd { get; init; }

        [CommandOption("--remove")]
        [Description("With --systemd: stop and remove the unit.")]
        public bool Remove { get; init; }

        [CommandOption("--install-dir <dir>")]
        [Description("The folder holding the daemon, Gateway\\ and TermHost\\; default the folder above this CLI when the daemon is there (the node bundle), else the Orchestrator's install folder.")]
        public string? InstallDir { get; init; }

        [CommandOption("--stop-grace-seconds <n>")]
        [Description("How long a child gets to exit after SIGTERM before it is killed (default 10).")]
        public int StopGraceSeconds { get; init; } = 10;

        public override ValidationResult Validate() =>
            Remove && !Systemd ? ValidationResult.Error("--remove goes with --systemd.")
            : StopGraceSeconds < 0 ? ValidationResult.Error("--stop-grace-seconds can't be negative.")
            : ValidationResult.Success();
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var installDir = settings.InstallDir is { Length: > 0 } given ? Path.GetFullPath(given) : DefaultInstallDir();
        return settings.Systemd ? RunSystemd(settings, installDir) : RunForeground(settings, installDir);
    }

    /// <summary>The node bundle keeps the CLI in Cli\ under the install folder; anywhere else, the Orchestrator's install.</summary>
    private static string DefaultInstallDir()
    {
        var above = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        return above is not null && File.Exists(Path.Combine(above, Installer.DaemonExeName)) ? above : new Installer().InstallDir;
    }

    private static int RunSystemd(Settings settings, string installDir)
    {
        if (!OperatingSystem.IsLinux()) { Console.Error.WriteLine("--systemd is for Linux; run node run in the foreground instead."); return 2; }
        var systemd = new LinuxSystemd();
        if (settings.Remove)
        {
            systemd.RemoveLogonStart(UnitName);
            Console.WriteLine($"Removed {LinuxSystemd.UnitName(UnitName)}.");
            return 0;
        }
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("This process has no path.");
        systemd.SetLogonStart(UnitName, exe, ["node", "run", "--install-dir", installDir, "--stop-grace-seconds", settings.StopGraceSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        Console.WriteLine($"Wrote and started {Path.Combine(LinuxSystemd.DefaultUnitFolder(), LinuxSystemd.UnitName(UnitName))}; its log: journalctl --user -u {LinuxSystemd.UnitName(UnitName)} -f");
        if (systemd.LingerEnabled() != true) Console.WriteLine($"Lingering is off for {Environment.UserName}, so the unit stops at logout: loginctl enable-linger {Environment.UserName}");
        return 0;
    }

    private static int RunForeground(Settings settings, string installDir)
    {
        var daemonExe = Path.Combine(installDir, Installer.DaemonExeName);
        if (!File.Exists(daemonExe)) { Console.Error.WriteLine($"No daemon at {daemonExe}; give --install-dir."); return 2; }
        using var stop = new CancellationTokenSource();
        using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; stop.Cancel(); });
        using var sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, c => { c.Cancel = true; stop.Cancel(); });
        Say("node", $"running the node role set from {installDir} (pid {Environment.ProcessId})");
        var grace = TimeSpan.FromSeconds(settings.StopGraceSeconds);
        // The gateway first: one the daemon didn't start is left be by its gateway supervisor, so the two never both run one.
        var children = new[]
        {
            new NodeChild("gateway", () => GatewayInstalls.ResolveExe(installDir) is { } exe ? (exe, GatewayArguments()) : null, grace),
            new NodeChild("daemon", () => (daemonExe, []), grace),
        };
        var loops = children.Select(c => Task.Run(() => c.RunAsync(stop.Token))).ToArray();
        Task.WaitAll(loops);
        Say("node", "stopped");
        return 0;
    }

    /// <summary>The gateway's arguments from this node's settings, with the mesh options the daemon gives the one it starts.</summary>
    private static IReadOnlyList<string> GatewayArguments()
    {
        var s = Ctx.Store().LoadSettings();
        return (s.Gateway with { MeshLinks = MindAttic.SideBar.Mesh.Transport.PeerLinkOptions.From(s), MeshTraversal = MindAttic.SideBar.Mesh.Transport.MeshTraversalOptions.From(s), MeshChannels = MindAttic.SideBar.Mesh.Transport.ChannelOptions.From(s), MeshUiSync = MindAttic.SideBar.Mesh.Transport.UiSyncOptions.From(s), MeshDeploy = MindAttic.SideBar.Mesh.Transport.DeployOptions.From(s), MeshHub = MindAttic.SideBar.Mesh.MeshHubOptions.From(s) }).Arguments();
    }

    private static readonly object Out = new();

    internal static void Say(string who, string line)
    {
        lock (Out) Console.Out.WriteLine($"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ} [{who}] {line}");
    }
}

/// <summary>One supervised child of <c>node run</c>: started, its output copied to standard output, restarted after an exit
/// with <see cref="SessionTimings.GatewayFirstRetry"/> doubling to <see cref="SessionTimings.GatewayMaxRetry"/>, the count
/// forgotten once it has run <see cref="SessionTimings.GatewayHealthy"/>; stopped with SIGTERM, then killed after the grace.</summary>
internal sealed class NodeChild(string name, Func<(string Exe, IReadOnlyList<string> Args)?> resolve, TimeSpan grace)
{
    public async Task RunAsync(CancellationToken stop)
    {
        var failures = 0;
        while (!stop.IsCancellationRequested)
        {
            var started = DateTime.UtcNow;
            var code = await RunOnceAsync(stop);
            if (stop.IsCancellationRequested) break;
            if (DateTime.UtcNow - started >= SessionTimings.GatewayHealthy) failures = 0;
            var wait = TimeSpan.FromTicks(Math.Min(SessionTimings.GatewayMaxRetry.Ticks, SessionTimings.GatewayFirstRetry.Ticks << Math.Min(failures, 10)));
            failures++;
            NodeRunCommand.Say(name, $"{(code is { } c ? $"exited {c}" : "couldn't start")}; starting again in {wait.TotalSeconds:0}s");
            try { await Task.Delay(wait, stop); } catch (OperationCanceledException) { break; }
        }
    }

    private async Task<int?> RunOnceAsync(CancellationToken stop)
    {
        (string Exe, IReadOnlyList<string> Args)? target;
        try { target = resolve(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { NodeRunCommand.Say(name, ex.Message); return null; }
        if (target is not { } t) { NodeRunCommand.Say(name, "not installed"); return null; }
        var psi = new ProcessStartInfo(t.Exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(t.Exe) ?? AppContext.BaseDirectory,
        };
        foreach (var a in t.Args) psi.ArgumentList.Add(a);
        Process? process;
        try { process = Process.Start(psi); }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException) { NodeRunCommand.Say(name, $"{t.Exe}: {ex.Message}"); return null; }
        if (process is null) return null;
        using (process)
        {
            NodeRunCommand.Say(name, $"started {t.Exe} (pid {process.Id})");
            process.OutputDataReceived += (_, e) => { if (e.Data is { } line) NodeRunCommand.Say(name, line); };
            process.ErrorDataReceived += (_, e) => { if (e.Data is { } line) NodeRunCommand.Say(name, line); };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            try { await process.WaitForExitAsync(stop); }
            catch (OperationCanceledException) { await StopAsync(process); }
            return process.HasExited ? process.ExitCode : null;
        }
    }

    private async Task StopAsync(Process process)
    {
        if (process.HasExited) return;
        if (!OperatingSystem.IsWindows() && Kill(process.Id, SigTerm) == 0)
        {
            NodeRunCommand.Say(name, $"sent SIGTERM to pid {process.Id}");
            using var timeout = new CancellationTokenSource(grace);
            try { await process.WaitForExitAsync(timeout.Token); return; }
            catch (OperationCanceledException) { NodeRunCommand.Say(name, $"still running after {grace.TotalSeconds:0}s; killing it"); }
        }
        try { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
        catch (InvalidOperationException) { }
    }

    private const int SigTerm = 15;

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int Kill(int pid, int signal);
}
