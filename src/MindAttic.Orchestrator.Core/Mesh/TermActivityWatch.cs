using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Watches this machine's hosted CLIs' badges (<see cref="TermActivity"/>, the file <c>GET /sessions</c> lists agent state from)
/// and calls <see cref="Changed"/> when a session's busy state, model or ticket changed, or a session's badge came or went
/// (M.ORCH-T2790): the daemon sends a <see cref="MeshPokeBus.Sessions"/> poke, gathered by <c>MeshPokeDebounceMs</c>, so every
/// peer's mirrored tab refreshes within seconds instead of at its timed read. Subagent counts, the CLI pid and the context fill
/// move too often to poke on; they ride along with the next read.
/// </summary>
public sealed class TermActivityWatch(Action changed, string? path = null)
{
    private static readonly Serilog.ILogger log = OrchestratorLog.For("TermActivityWatch");

    /// <summary>How often the badges are read: the file is a few hundred bytes, rewritten by the dashboard as badges change.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(1);

    private IReadOnlyDictionary<string, string>? last;

    /// <summary>Called on a change; never on the first read, which only sets what later reads are compared with.</summary>
    public Action Changed { get; } = changed;

    /// <summary>What a badge is judged by for a poke: its busy state, model and ticket.</summary>
    public static string PokeKey(TermActivityEntry entry) => $"{entry.Activity}/{entry.Model}/{entry.Ticket}";

    /// <summary>Each session's <see cref="PokeKey"/>, by session id (case-insensitive).</summary>
    public static IReadOnlyDictionary<string, string> Keys(IReadOnlyDictionary<string, TermActivityEntry> badges) =>
        badges.ToDictionary(b => b.Key, b => PokeKey(b.Value), StringComparer.OrdinalIgnoreCase);

    /// <summary>True when a session is in one and not the other, or its key differs.</summary>
    public static bool Differs(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> now) =>
        before.Count != now.Count || before.Any(b => !now.TryGetValue(b.Key, out var key) || key != b.Value);

    /// <summary>Reads the badges as they stand at <paramref name="nowUtc"/> and calls <see cref="Changed"/> when they differ from the
    /// last read; true when it did.</summary>
    public bool Check(DateTime nowUtc)
    {
        var now = Keys(TermActivity.Read(nowUtc, path));
        var before = last;
        last = now;
        if (before is null || !Differs(before, now)) return false;
        Changed();
        return true;
    }

    /// <summary>Checks every <see cref="Every"/> until <paramref name="cancel"/>; a failed check is logged and the next goes on.</summary>
    public async Task RunAsync(CancellationToken cancel)
    {
        using var timer = new PeriodicTimer(Every);
        try
        {
            while (await timer.WaitForNextTickAsync(cancel).ConfigureAwait(false))
            {
                try { Check(DateTime.UtcNow); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { log.Warning(ex, "Couldn't check the hosted CLIs' badges; contained"); }
            }
        }
        catch (OperationCanceledException) { }
    }
}
