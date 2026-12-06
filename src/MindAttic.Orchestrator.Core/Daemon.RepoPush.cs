using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Status;

namespace MindAttic.Orchestrator;

/// <summary>The fan-out of repo pushes between mesh nodes (M.ORCH-T3355, <see cref="Mesh.RepoPushFanOut"/>), and the pull of a peer's
/// push into this node's checkout (M.ORCH-T3356, <see cref="Mesh.RepoPushPull"/>).</summary>
public sealed partial class Daemon
{
    private Mesh.RepoPushFanOut? repoPushes;
    private string? repoPushRoot;
    private Mesh.RepoPushPull? repoPull;

    /// <summary>This daemon's fan-out: its checkouts are under the workspace root, read once when a catch-up first asks, and its
    /// catch-up also reads the pushes recorded in the shared mesh database (M.ORCH-T3436).</summary>
    internal Mesh.RepoPushFanOut RepoPushes => repoPushes ??= new(workspaceRoot: RepoPushRoot,
        recorded: s => Mesh.MeshRepoPushes.For(s)?.Latest() ?? []);

    /// <summary>This daemon's peer pull: fast-forwards its checkout to each push a peer sent, or marks it stale.</summary>
    internal Mesh.RepoPushPull RepoPull => repoPull ??= new(RepoPushRoot);

    private string? RepoPushRoot() => repoPushRoot ??= OrchestratorOptions.Load(store).WorkspaceRoot;

    /// <summary>Sends each push detected on this node to every paired peer, and pulls each one a peer sent, until disposed.</summary>
    private IDisposable HookRepoPushes()
    {
        var fanOut = RepoPushes;
        Action<Mesh.RepoPushedEvent> detected = e => fanOut.Detected(e, store.LoadSettings);
        Mesh.RepoPushDetector.Detected += detected;
        var pull = RepoPull.Hook(fanOut);
        return new Unhook(() =>
        {
            Mesh.RepoPushDetector.Detected -= detected;
            pull.Dispose();
        });
    }

    /// <summary>The inbox handler for <see cref="Term.MeshRepoPushWire.Kind"/>: a peer's event, deduped by id.</summary>
    private void TakePeerRepoPush(StatusEnvelope e)
    {
        if (e.PayloadAs<Term.MeshRepoPushedMessage>() is { } message) RepoPushes.Take(message.Event, message.From);
    }

    /// <summary>The mesh heartbeat's part: a node back from offline compares its checkouts with the peers' last events.</summary>
    private void KeepRepoPushes(OrchestratorSettings settings, DateTime? meshDownSinceUtc)
    {
        try
        {
            RepoPushes.Tick(() => settings, meshDownSinceUtc, DateTime.UtcNow);
            RepoPull.Recheck(DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { log.Warning(ex, "Catching up on the peers' pushes failed; contained"); }
    }

    private sealed class Unhook(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }
}
