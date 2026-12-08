using System.Collections.Concurrent;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Flow;

/// <summary>
/// A node's Flow counters for its hosted CLIs (M.ORCH-T4136, docs/electron/flow.md section 1), fed from the totals each
/// TermHost reports on its <c>term-session</c> messages (<see cref="TermSessionRecord.Flow"/>): a <c>cli</c> edge per session
/// for the CLI's own pipe (sent is what was written to its input, received what it wrote out) and a <c>viewer</c> edge for all
/// its viewer links together (sent is what the viewers wrote to the host, received what the host wrote to them; the errors are
/// the links that failed). A session whose host reports no totals has no edges: unknown, not zero. Its edges go when it ends.
/// </summary>
public sealed class TermFlow(FlowRegistry registry, string selfNodeId)
{
    public const string CliKind = "cli", ViewerKind = "viewer";

    /// <summary>One session's two counters.</summary>
    public sealed record Session(FlowCounter Cli, FlowCounter Viewers);

    private readonly ConcurrentDictionary<string, Session> sessions = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Lazy<TermFlow> process = new(() => new(FlowRegistry.Process, LocalNodeId()));

    /// <summary>This process's hosted-CLI counters, in <see cref="FlowRegistry.Process"/>, under this machine's node id.</summary>
    public static TermFlow Process => process.Value;

    public FlowRegistry Registry => registry;

    public FlowEdgeId CliEdge(string sessionId) => FlowEdgeId.Of(CliKind, Host(sessionId), Host(sessionId) + ":cli");

    public FlowEdgeId ViewerEdge(string sessionId) => FlowEdgeId.Of(ViewerKind, $"p:{selfNodeId}:viewers", Host(sessionId));

    /// <summary>The counters of <paramref name="sessionId"/>; null while its host has reported no totals, or once it ended.</summary>
    public Session? Of(string sessionId) => sessions.GetValueOrDefault(sessionId);

    /// <summary>Takes one <c>term-session</c> message: its totals, when it carries any, into the session's counters; an
    /// <see cref="TermSessionEvents.Ended"/> drops them.</summary>
    public void Take(TermSessionEvent message)
    {
        if (message.Id.Length == 0) return;
        if (message.Event == TermSessionEvents.Ended)
        {
            Forget(message.Id);
            return;
        }
        if (message.Flow is not { } counts) return;

        var session = sessions.GetOrAdd(message.Id, static (id, self) => new(self.Registry.Counter(self.CliEdge(id)), self.Registry.Counter(self.ViewerEdge(id))), this);
        var at = new DateTimeOffset(DateTime.SpecifyKind(counts.AtUtc, DateTimeKind.Utc));
        session.Cli.Report(counts.CliInBytes, counts.CliOutBytes, counts.CliInWrites, counts.CliOutChunks, 0, at);
        session.Viewers.Report(counts.ViewerInBytes, counts.ViewerOutBytes, counts.ViewerInFrames, counts.ViewerOutFrames, counts.Errors, at);
    }

    /// <summary>Drops the counters of a session that is gone; true if it had any.</summary>
    public bool Forget(string sessionId)
    {
        if (!sessions.TryRemove(sessionId, out var session)) return false;
        registry.Remove(session.Cli.Id);
        registry.Remove(session.Viewers.Id);
        return true;
    }

    private string Host(string sessionId) => $"p:{selfNodeId}:term:{sessionId}";

    private static string LocalNodeId()
    {
        try
        {
            using var key = NodeKeys.Load(NodeKeys.NodeKeyFile);
            if (key is not null) return NodeKeys.NodeId(key);
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException)
        {
        }
        return Environment.MachineName;
    }
}
