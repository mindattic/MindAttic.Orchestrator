using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>
/// The compose box's passthrough without a terminal stream (M.ORCH-T4188): <see cref="TermKeyCommand"/> writes one of
/// <see cref="ComposeKeys"/>'s keys into a CLI this machine hosts, over its TermHost pipe, as WPF's box writes it into the selected
/// pane. A key the box keeps is refused; a tab of another node, or a CLI that has exited, answers false.
/// </summary>
public static class TermKeyCommands
{
    /// <summary>Declares and handles <see cref="TermKeyCommand"/> on <paramref name="commands"/>.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        commands.Declare<TermKeyCommand, bool>(TermKeyCommand.Name, "the compose box's keys with an empty draft (ComposeKeys.Passthrough)", Problems);
        commands.Handle<TermKeyCommand, bool>(TermKeyCommand.Name, (p, ct) => WriteAsync(model, p,
            (session, keys) => TermHostInput.SendAsync(TermProtocol.PipeName(session), keys, submit: false, ct)));
    }

    /// <summary>Why <paramref name="p"/> writes nothing: no session named, or a key the compose box keeps.</summary>
    public static IEnumerable<string> Problems(TermKeyCommand p)
    {
        if (string.IsNullOrWhiteSpace(p.SessionId)) yield return "The session is blank.";
        if (ComposeKeys.Passthrough(p.Key, p.Shift, p.Ctrl) is null) yield return $"Not a key the compose box passes on: \"{p.Key}\".";
    }

    /// <summary>Writes <paramref name="p"/>'s key through <paramref name="write"/> (a session and its keys) when
    /// <paramref name="model"/>'s tabs hold the session on this machine; whether it was written.</summary>
    public static async Task<bool> WriteAsync(DashboardModel model, TermKeyCommand p, Func<string, string, Task<bool>> write) =>
        ComposeKeys.Passthrough(p.Key, p.Shift, p.Ctrl) is { } keys && model.Tabs.Get(p.SessionId) is { Node: null }
        && await write(p.SessionId, keys).ConfigureAwait(false);
}
