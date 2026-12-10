using System.Net.WebSockets;
using Microsoft.Extensions.Logging;
using MindAttic.Orchestrator.Client.Hosting;

namespace MindAttic.Orchestrator.Client.WebRelay;

/// <summary>
/// The UiHost a page's relays connect to (M.ORCH-T4586), as its discovery files name it: they are read again before each
/// connect, and when they name a live host other than the one held (another pid, epoch or token, or none held) it is switched
/// to once its hello answers, as the kits' <c>refresh</c> does (MindAttic.Components M.COMP-T638 and M.COMP-T640), so a
/// reconnect reaches a host that took over while the old one's process lingered. It starts no host. The token is read only
/// by the relays in this assembly; it is not logged and never handed to the page.
/// </summary>
public sealed class RelayHost(BackendOptions options, ILogger<RelayHost> logger)
{
    private readonly SemaphoreSlim _turn = new(1, 1);
    private Live? _held;

    internal sealed record Live(HostEndpoint Endpoint, string Token);

    /// <summary>Where UiHost's discovery files are, and ChatHost's beside them.</summary>
    internal string DiscoveryFolder => options.DiscoveryFolder;

    /// <summary>The host held now, as last read.</summary>
    public HostEndpoint? Endpoint => _held?.Endpoint;

    /// <summary>
    /// The host after reading the discovery files again, switching to the one they name once its hello answers; the host
    /// already held when they name it, are unreadable or name one whose hello fails. Concurrent calls take turns.
    /// </summary>
    internal async Task<Live?> RefreshAsync(CancellationToken cancel)
    {
        await _turn.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var held = _held;
            var found = HostDiscovery.Read(options.DiscoveryFolder);
            if (!found.Ok) return held;
            var endpoint = found.Endpoint!;
            if (held is not null && held.Endpoint.Pid == endpoint.Pid && held.Endpoint.Epoch == endpoint.Epoch
                && HostDiscovery.HashesEqual(held.Endpoint.TokenHash, endpoint.TokenHash))
                return held;

            ClientWebSocket probe;
            try
            {
                probe = await HostConnection.OpenHelloAsync(options, [], endpoint, found.Token!, cancel).ConfigureAwait(false);
            }
            catch (Exception e) when (!cancel.IsCancellationRequested && e is WebSocketException or TimeoutException or System.Text.Json.JsonException or InvalidOperationException)
            {
                logger.LogInformation("Not switching to UiHost (pid {Pid}): hello failed: {Why}.", endpoint.Pid, e.Message);
                return held;
            }
            await Relay.CloseQuietlyAsync(probe).ConfigureAwait(false);

            logger.LogInformation("Switching to UiHost (pid {Pid}) on port {Port}, which the discovery file names.", endpoint.Pid, endpoint.Port);
            return _held = new Live(endpoint, found.Token!);
        }
        finally
        {
            _turn.Release();
        }
    }
}
