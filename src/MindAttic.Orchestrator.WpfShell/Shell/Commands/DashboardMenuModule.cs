using System.Diagnostics;
using System.IO;
using System.Windows;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.Shell.Commands;

/// <summary>
/// The Dashboard menu's commands that need no page of their own (M.ORCH-T4377), under Electron's ids (app\menus.ts): one per
/// panel, Roadmap and Open Tickets (Core answers with Tickets Desktop to start, as mainMenu.tsx's carryOut), the quick
/// saves and About. New CLI…, Team Wall, Settings and Dashboard window are registered by the modules that bring them.
/// Every host call runs on a pool thread; a call that fails says so in a message box.
/// </summary>
public sealed class DashboardMenuModule : IShellModule
{
    /// <summary>The only program a ticket instruction may start, as Electron's hostInstruction.ts.</summary>
    private const string TicketsDesktopExe = "MindAttic.Tickets.Desktop.exe";

    public void Register(ShellRegistry registry)
    {
        var client = registry.Host.Client;
        foreach (var (name, title) in OrchestratorPanels.All)
            registry.Command(new ShellCommand($"orchestrator.panel.{name}", title, () => Navigator.Navigate(new OrchestratorRoute.Panel(name))));

        registry.Command(new ShellCommand("orchestrator.roadmap", "Roadmap", () => Send("Couldn't open it", async () =>
            CarryOut(await client.CallAsync<HostInstruction>(OrchestratorMethodNames.CmdRoadmapShow, new CmdRoadmapShowParams()).ConfigureAwait(false)))));
        registry.Command(new ShellCommand("orchestrator.tickets.app", "Open Tickets", () => Send("Couldn't open it", async () =>
            CarryOut(await client.CallAsync<HostInstruction>(OrchestratorMethodNames.CmdTicketsApp, new CmdTicketsAppParams()).ConfigureAwait(false)))));

        registry.Command(new ShellCommand("orchestrator.sessions.quickSaveAll", "Quick Save All", () => Send("Quick Save All didn't start", () =>
            client.CallAsync<bool>(OrchestratorMethodNames.CmdSessionsQuickSaveAll, new CmdSessionsQuickSaveAllParams()))));
        registry.Command(new ShellCommand("orchestrator.sessions.quickLoadAll", "Quick Load All", () => Send("Quick Load All didn't start", () =>
            client.CallAsync<bool>(OrchestratorMethodNames.CmdSessionsQuickLoadAll, new CmdSessionsQuickLoadAllParams()))));
        registry.Command(new ShellCommand("orchestrator.sessions.quicksaveShown", "Quicksave shown CLI",
            () =>
            {
                if (Navigator.Shown is not OrchestratorRoute.Cli cli) return;
                Send("Couldn't quicksave the shown CLI", () =>
                    client.CallAsync<bool>(OrchestratorMethodNames.CmdSessionsQuicksaveShown, new CmdSessionsQuicksaveShownParams(cli.TabId)));
            },
            CanRun: () => Navigator.Shown is OrchestratorRoute.Cli));

        var info = new SliceViewModel<HostInfo>(client, OrchestratorStatePaths.HostInfo, Application.Current.Dispatcher);
        registry.Command(new ShellCommand("shell.about", "About", () =>
            MaMessageBox.Show(Application.Current.MainWindow, AboutText(info.Value), "About MindAttic Orchestrator")));
    }

    /// <summary>This build of the shell: "Debug" or "Release".</summary>
#if DEBUG
    private const string ShellBuild = "Debug";
#else
    private const string ShellBuild = "Release";
#endif

    /// <summary>
    /// About's text: the shell's own vN and build as Electron's aboutVersion ("v884 (Release)"), then UiHost's from host.info
    /// when it differs (the installed shell and UiHost are each replaced only when changed, M.ORCH-T4566), that this is the
    /// WPF shell, and the description and copyright of mainMenu.tsx's aboutInfo.
    /// </summary>
    public static string AboutText(HostInfo? info) => AboutText(typeof(DashboardMenuModule).Assembly.GetName().Version, ShellBuild, info);

    internal static string AboutText(Version? version, string build, HostInfo? info)
    {
        var own = version is { Major: > 0 } v ? $"v{v.Major}" : null;
        var host = info is { AppVersion.Length: > 0 } ? $"{info.AppVersion} ({info.Build})" : null;
        var line = (own, host) switch
        {
            (null, null) => "WPF",
            (null, _) => $"{host} · WPF",
            _ when host is null || host == $"{own} ({build})" => $"{own} ({build}) · WPF",
            _ => $"{own} ({build}) · WPF · UiHost {host}",
        };
        return string.Join(Environment.NewLine, [line, "", "Runs the work: every login's CLIs, their pacing and the queue.", "", "© 2026 MindAttic"]);
    }

    private static Navigator Navigator => ((App)Application.Current).Navigator;

    /// <summary>Starts <paramref name="call"/> on a pool thread; when it fails, a warning titled <paramref name="failed"/> says why.</summary>
    private static void Send(string failed, Func<Task> call) => _ = Task.Run(async () =>
    {
        try
        {
            await call().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            Application.Current?.Dispatcher.BeginInvoke(() =>
                MaMessageBox.Show(Application.Current.MainWindow, error.Message, failed, MessageBoxButton.OK, MessageBoxImage.Warning));
        }
    });

    /// <summary>Starts Tickets Desktop as the instruction says; anything else is refused, as Electron's carryOutInstruction.</summary>
    private static void CarryOut(HostInstruction? instruction)
    {
        if (instruction is null) return;
        if (instruction.Kind is not (HostInstructionKind.OpenTicket or HostInstructionKind.OpenTicketsApp or HostInstructionKind.OpenRoadmap))
            throw new InvalidOperationException($"The WPF shell can't carry out {instruction.Kind} yet.");
        if (instruction.Launch is not { } launch || !Path.IsPathFullyQualified(launch.Program)
            || !string.Equals(Path.GetFileName(launch.Program), TicketsDesktopExe, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Tickets Desktop's location didn't come with the instruction.");
        var start = new ProcessStartInfo(launch.Program) { UseShellExecute = false };
        foreach (var argument in launch.Arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start);
    }
}
