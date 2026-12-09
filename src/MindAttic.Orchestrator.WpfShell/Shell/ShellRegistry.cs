using System.Windows;
using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.WpfShell.Hosting;
using MindAttic.Orchestrator.WpfShell.Shell.Commands;

namespace MindAttic.Orchestrator.WpfShell.Shell;

/// <summary>The end of the status bar an item shows at, as <c>align</c> in Electron's statusItems.ts (M.ORCH-T4460).</summary>
public enum StatusSide
{
    Start,
    End,
}

/// <summary>
/// What the shell's modules registered (M.ORCH-T4369): a page per route kind (the <see cref="OrchestratorRoute"/> record a
/// route is), a panel per name (<see cref="OrchestratorPanels"/>), the status bar's items in order and the commands by name.
/// Filled once by <see cref="Load"/> on the UI thread and only read after; every element is made on the UI thread when asked for.
/// </summary>
public sealed class ShellRegistry
{
    private readonly Dictionary<Type, Func<OrchestratorRoute, FrameworkElement>> _pages = [];
    private readonly Dictionary<string, Func<FrameworkElement>> _panels = new(StringComparer.Ordinal);
    private readonly List<(StatusSide Side, int Order, Func<FrameworkElement> Create)> _statusItems = [];

    private ShellRegistry(ShellHost host) => Host = host;

    /// <summary>The shell's services, for a module's slices and <c>cmd.*</c> calls.</summary>
    public ShellHost Host { get; }

    /// <summary>The commands the menus and keys run (M.ORCH-T4377).</summary>
    public CommandRegistry Commands { get; } = new();

    /// <summary>Every <see cref="IShellModule"/> in this assembly, registered in name order.</summary>
    public static ShellRegistry Load(ShellHost host)
    {
        var registry = new ShellRegistry(host);
        var modules = typeof(ShellRegistry).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IShellModule).IsAssignableFrom(type))
            .OrderBy(type => type.FullName, StringComparer.Ordinal);
        foreach (var module in modules) ((IShellModule)Activator.CreateInstance(module)!).Register(registry);
        return registry;
    }

    /// <summary>The page shown for routes of kind <typeparamref name="TRoute"/>.</summary>
    public void Page<TRoute>(Func<TRoute, FrameworkElement> create) where TRoute : OrchestratorRoute =>
        _pages.Add(typeof(TRoute), route => create((TRoute)route));

    /// <summary>The panel named <paramref name="name"/>.</summary>
    public void Panel(string name, Func<FrameworkElement> create) => _panels.Add(name, create);

    /// <summary>A status bar item; a side's items show left to right by <paramref name="order"/>, then as registered.</summary>
    public void StatusItem(Func<FrameworkElement> create, int order = 0, StatusSide side = StatusSide.Start) =>
        _statusItems.Add((side, order, create));

    /// <summary>A command the menus and keys run by <paramref name="name"/>.</summary>
    public void Command(string name, Action run) => Commands.Add(new ShellCommand(name, name, run));

    /// <summary>A command with its title, key and whether it can run.</summary>
    public void Command(ShellCommand command) => Commands.Add(command);

    /// <summary>A new page for the route, or null when no module has one for its kind.</summary>
    public FrameworkElement? CreatePage(OrchestratorRoute route) =>
        _pages.TryGetValue(route.GetType(), out var create) ? create(route) : null;

    /// <summary>A new panel of that name, or null when no module has it.</summary>
    public FrameworkElement? CreatePanel(string name) => _panels.TryGetValue(name, out var create) ? create() : null;

    /// <summary>New status bar items for one side, in the order they show.</summary>
    public IReadOnlyList<FrameworkElement> CreateStatusItems(StatusSide side) =>
        [.. _statusItems.Where(item => item.Side == side).OrderBy(item => item.Order).Select(item => item.Create())];

    /// <summary>Runs the command; false when no module has it or it can't run now.</summary>
    public bool Run(string name) => Commands.Run(name);
}
