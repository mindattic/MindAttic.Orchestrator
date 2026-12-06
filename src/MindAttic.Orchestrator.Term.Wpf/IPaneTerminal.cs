using System.Windows;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Term.Wpf;

/// <summary>
/// What the dashboard's keyboard, copy, paste and compose paths need of a Terminals tab's terminal (M.ORCH-T3462), so they work
/// the same against the native renderer (<see cref="RelayTerminal"/>) and the headless text view that replaces it, without
/// type checks.
/// </summary>
public interface IPaneTerminal
{
    /// <summary>The live connection to the CLI's TermHost; null until attached.</summary>
    RelayConnection? Connection { get; }

    /// <summary>The host's tracked modes (bracketed paste decides how a paste is sent).</summary>
    TermModes Modes { get; }

    /// <summary>Handed each piece of input this viewer sent (an Enter presumes the CLI busy).</summary>
    Action<string>? InputTap { get; set; }

    /// <summary>The selected text, clearing it (copy and cut); null when there is none or it can't be read.</summary>
    string? ReadSelection();

    /// <summary>Whether <paramref name="element"/>, holding keyboard focus, is where this terminal takes typed keys, so the
    /// window's own key bindings stand aside for it.</summary>
    bool IsInputSurface(DependencyObject element);
}
