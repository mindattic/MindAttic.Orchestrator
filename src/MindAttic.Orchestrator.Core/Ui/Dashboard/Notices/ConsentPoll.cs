using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Setup;

namespace MindAttic.Orchestrator.Ui.Dashboard.Notices;

/// <summary>
/// On a member's own PC connected to the host (hub phase 2, M.ORCH-T1641): the host's consent requests on this member's CLIs, asked
/// every <see cref="OrchestratorSettings.HubConsentPollSeconds"/> over one host connection kept for the poll's life. Worked out in Core
/// (M.ORCH-T4063) so UiHost's inbox lists them as WPF's does; WPF delegates to one.
/// </summary>
public sealed class ConsentPoll : IDisposable
{
    private volatile IReadOnlyList<RemoteConsent> read = [];
    private GatewayClient? client;
    private DateTime polledUtc = DateTime.MinValue;
    private readonly object gate = new();
    private bool disposed;

    /// <summary>The host's consent requests waiting on this member, when a look is due; the last ones read otherwise, and none on
    /// any machine but a member's client. Never throws; bounded to a few seconds.</summary>
    public IReadOnlyList<RemoteConsent> Now(OrchestratorSettings? settings)
    {
        try
        {
            if (!MachineTopology.Current.IsMemberClient) return [];
            GatewayClient? asking;
            lock (gate)
            {
                if (disposed) return [];
                var every = TimeSpan.FromSeconds(Math.Max(1, settings?.HubConsentPollSeconds ?? OrchestratorSettings.DefaultHubConsentPollSeconds));
                if (DateTime.UtcNow - polledUtc < every) return read;
                polledUtc = DateTime.UtcNow;
                asking = client ??= MachineSetup.HostClient();
            }
            if (asking is null) return [];
            using var bounded = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            return read = asking.ConsentsAsync(bounded.Token).GetAwaiter().GetResult() ?? [];
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException or InvalidOperationException
                                       or ObjectDisposedException or System.Text.Json.JsonException or System.Net.Http.HttpRequestException) { return read = []; }
    }

    /// <summary>Releases the host connection, once, when the dashboard closes (M.ORCH-T2325).</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            client?.Dispose();
        }
    }
}
