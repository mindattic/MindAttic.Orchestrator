namespace MindAttic.Orchestrator.WpfShell.Shell;

/// <summary>
/// A part of the shell (M.ORCH-T4369): its pages, panels, status items and commands, registered once at start. A module is a
/// public or internal class in this assembly with a parameterless constructor; <see cref="ShellRegistry.Load"/> finds it by
/// reflection, so adding one is adding its file.
/// </summary>
public interface IShellModule
{
    void Register(ShellRegistry registry);
}
