using System.Collections.Concurrent;
using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Flow;
using KitSession = MindAttic.Components.Electron.Host.HostSession;

namespace MindAttic.Orchestrator.UiHost;

/// <summary>
/// UiHost's Flow counters for its <c>/ui</c> connections (M.ORCH-T4122, docs/electron/flow.md section 1): one <c>ui</c> edge
/// per kit <see cref="KitSession"/>, <c>ui:p:&lt;node&gt;:renderer&gt;p:&lt;node&gt;:uihost:&lt;sessionId&gt;</c>, taken when
/// <see cref="HostSessions.SessionsChanged"/> says the session opened and dropped when it says it closed. The kit counts each
/// session's whole text messages and their payload bytes (<see cref="KitSession.BytesSent"/> and its three siblings); once
/// per <see cref="FlowOptions.RateWindow"/> those totals replace the edge's (<see cref="FlowCounter.Report"/>). As on the
/// <c>term</c> edge, sent is what UiHost wrote to the client and received what it read from it.
/// </summary>
internal sealed class UiSessionFlow(HostSessions sessions, FlowRegistry? registry = null) : BackgroundService
{
    public const string Kind = "ui";

    private readonly FlowRegistry registry = registry ?? FlowRegistry.Process;
    private readonly ConcurrentDictionary<KitSession, FlowCounter> counters = new();
    private readonly Lazy<string> node = new(() => HostInfoService.LocalNodeId() is { Length: > 0 } id ? id : Environment.MachineName);

    /// <summary>The <c>ui</c> edge of session <paramref name="sessionId"/> on <paramref name="node"/>.</summary>
    internal static FlowEdgeId EdgeOf(string node, string sessionId) =>
        FlowEdgeId.Of(Kind, $"p:{node}:renderer", $"p:{node}:uihost", sessionId);

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        sessions.SessionsChanged += OnSessionsChanged;
        foreach (var session in sessions.All)
        {
            Take(session);
            if (session.Closed.IsCancellationRequested) Forget(session);
        }
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(registry.Options.RateWindow);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var (session, counter) in counters) Report(session, counter);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        sessions.SessionsChanged -= OnSessionsChanged;
        await base.StopAsync(cancellationToken);
        foreach (var session in counters.Keys) Forget(session);
    }

    private void OnSessionsChanged(object? sender, HostSessionsChangedEventArgs e)
    {
        if (e.Opened) Take(e.Session);
        else Forget(e.Session);
    }

    private void Take(KitSession session) =>
        Report(session, counters.GetOrAdd(session, static (s, self) => self.registry.Counter(EdgeOf(self.node.Value, s.Id)), this));

    private void Forget(KitSession session)
    {
        if (counters.TryRemove(session, out var counter)) registry.Remove(counter.Id);
    }

    private static void Report(KitSession session, FlowCounter counter) =>
        counter.Report(session.BytesSent, session.BytesReceived, session.MessagesSent, session.MessagesReceived, 0, DateTimeOffset.UtcNow);
}
