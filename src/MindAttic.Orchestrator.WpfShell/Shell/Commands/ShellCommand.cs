namespace MindAttic.Orchestrator.WpfShell.Shell.Commands;

/// <summary>
/// Something the menus and keys run (M.ORCH-T4377), as Electron's CommandContribution: its id (Electron's, so a menu item
/// names the same command in both), its title, the key that runs it ("Ctrl+Shift+N", null for none) and whether it can run
/// now (null is always). <see cref="Run"/> and <see cref="CanRun"/> are called on the UI thread and must not wait: a
/// command that calls the host starts the call and returns.
/// </summary>
public sealed record ShellCommand(string Id, string Title, Action Run, string? Accelerator = null, Func<bool>? CanRun = null);
