namespace MindAttic.Orchestrator.WpfShell.Shell.Commands;

/// <summary>
/// The commands the shell's modules registered, by id (M.ORCH-T4377). Filled at start on the UI thread and only read after.
/// A menu item or key whose id no module registered can't run, so it shows disabled.
/// </summary>
public sealed class CommandRegistry
{
    private readonly Dictionary<string, ShellCommand> _commands = new(StringComparer.Ordinal);

    /// <summary>Every command, as registered.</summary>
    public IReadOnlyCollection<ShellCommand> All => _commands.Values;

    public void Add(ShellCommand command) => _commands.Add(command.Id, command);

    /// <summary>The command of that id, or null when no module has it.</summary>
    public ShellCommand? Find(string id) => _commands.GetValueOrDefault(id);

    /// <summary>Whether a module has the command and it can run now.</summary>
    public bool CanRun(string id) => Find(id) is { } command && (command.CanRun?.Invoke() ?? true);

    /// <summary>Runs the command; false when no module has it or it can't run now.</summary>
    public bool Run(string id)
    {
        if (!CanRun(id)) return false;
        _commands[id].Run();
        return true;
    }
}
