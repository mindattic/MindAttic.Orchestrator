using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Ui.Dashboard.Presence;

/// <summary>Pauses or resumes what remote viewers see: of CLI <paramref name="SessionId"/>, or of every CLI with
/// <paramref name="All"/>. Resuming one CLI while all are paused resumes all, as WPF's Pause broadcast does.</summary>
public sealed record PauseBroadcastCommand(string? SessionId = null, bool All = false, bool Paused = true)
{
    public const string Name = "cmd.broadcast.pause";
}

/// <summary>The broadcast slice: whether every CLI's broadcast is paused, and the session ids paused on their own (lower case).</summary>
public sealed record BroadcastSlice(bool PauseAll, IReadOnlyList<string> Paused)
{
    public static BroadcastSlice Empty { get; } = new(false, []);
}

/// <summary>
/// The banner's Pause broadcast and Pause all without a window (M.ORCH-T4035): <see cref="PauseBroadcastCommand"/> changes this
/// machine's <see cref="TermBroadcast"/> settings as WPF's TogglePauseCommand and PauseAllCommand do, pokes the mesh peers, and
/// publishes the paused state at <c>broadcast</c>, read when the model is made and after each change.
/// </summary>
public sealed class BroadcastPause
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DashboardModel, BroadcastPause> Owned = [];

    private readonly string? directory;

    /// <summary>Over the broadcast settings in <paramref name="directory"/> (the gateway's by default, which also pokes the mesh).</summary>
    public BroadcastPause(string? directory = null)
    {
        this.directory = directory;
        Source = new(Contract.OrchestratorStatePaths.Broadcast, Of(TermBroadcast.Read(directory)));
    }

    /// <summary><paramref name="model"/>'s one broadcast model; made on first use.</summary>
    public static BroadcastPause For(DashboardModel model) => Owned.GetValue(model, _ => new());

    /// <summary>The broadcast slice as last read or changed.</summary>
    public UiSliceValue<BroadcastSlice> Source { get; }

    /// <summary>What's wrong with <paramref name="p"/>: neither a session nor all named.</summary>
    public static IEnumerable<string> Problems(PauseBroadcastCommand p) =>
        p.All || !string.IsNullOrWhiteSpace(p.SessionId) ? [] : ["Name a sessionId, or all."];

    /// <summary><paramref name="s"/> with <paramref name="p"/> applied at <paramref name="now"/>.</summary>
    public static TermBroadcastSettings Apply(TermBroadcastSettings s, PauseBroadcastCommand p, DateTime now) =>
        p.All ? s.PauseEvery(p.Paused, now)
        : p.Paused ? s.Pause(p.SessionId!, true, now)
        : s.PauseAll ? s.PauseEvery(false, now)
        : s.Pause(p.SessionId!, false, now);

    /// <summary>The slice <paramref name="s"/> reads as.</summary>
    public static BroadcastSlice Of(TermBroadcastSettings s) =>
        new(s.PauseAll, [.. s.Sessions.Where(p => p.Value.Paused).Select(p => p.Key).Order(StringComparer.Ordinal)]);

    /// <summary>Applies <paramref name="p"/> and publishes the result; false when the settings couldn't be written.</summary>
    public bool Pause(PauseBroadcastCommand p)
    {
        if (Problems(p).Any()) return false;
        if (TermBroadcast.Update(s => Apply(s, p, DateTime.UtcNow), directory) is not { } now)
        {
            OrchestratorLog.For("Dashboard").Warning("Couldn't write the broadcast settings");
            return false;
        }
        Source.Set(Of(now));
        if (directory is null) MeshPoker.Poke(MeshPokeBus.Sessions, () => new JsonStore().LoadSettings());
        return true;
    }

    /// <summary>Declares and handles <see cref="PauseBroadcastCommand"/> on <paramref name="commands"/>.</summary>
    internal static void Add(DashboardCommands commands, BroadcastPause broadcast)
    {
        commands.Declare<PauseBroadcastCommand, bool>(PauseBroadcastCommand.Name,
            "the CLI banner's Pause broadcast (Ctrl+Shift+B) and Pause all (TerminalsViewModel.TogglePauseCommand, PauseAllCommand)", Problems);
        commands.Handle<PauseBroadcastCommand, bool>(PauseBroadcastCommand.Name, (p, ct) => Task.Run(() => broadcast.Pause(p), ct));
    }
}
