using System.Windows;
using MindAttic.Orchestrator.WpfShell.Hosting;
using MindAttic.Orchestrator.WpfShell.Shell;

namespace MindAttic.Orchestrator.WpfShell;

public partial class App : Application
{
    /// <summary>The shell's services, built before the window opens (M.ORCH-T4368).</summary>
    public ShellHost Host { get; private set; } = null!;

    /// <summary>What the shell's modules registered, found before the window opens (M.ORCH-T4369).</summary>
    public ShellRegistry Modules { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        Host = new ShellHost();
        Modules = ShellRegistry.Load(Host);
        Host.Start();
        base.OnStartup(e);
    }

    /// <summary>Closes the socket off the UI thread, waiting no longer than a hello may take; UiHost keeps running.</summary>
    protected override void OnExit(ExitEventArgs e)
    {
        Task.Run(async () => await Host.DisposeAsync()).Wait(Host.Options.HelloTimeoutMs);
        base.OnExit(e);
    }
}
