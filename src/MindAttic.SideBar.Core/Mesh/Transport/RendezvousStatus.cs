using System.Net.Http.Json;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>
/// How this node's last registration with its rendezvous went (M.ORCH-T5182), as the gateway's <see cref="MeshTraversal"/> keeps it and
/// <c>orchestrator mesh doctor</c> reads it at <see cref="Route"/>: the host it is with, whether that host took the registration and
/// how long it took, the public address its echo saw the punch port at (null when the echo stays silent), the roster version there
/// and the one held here, and why the registration failed when it did.
/// </summary>
public sealed record RendezvousStatus(string? Host, bool Registered, DateTimeOffset At, double? RoundTripMs = null, string? Reflexive = null,
    long? RosterVersion = null, long? HeldRosterVersion = null, string? Problem = null)
{
    /// <summary>The gateway route answering this node's status, on loopback only.</summary>
    public const string Route = "/mesh/rendezvous";

    /// <summary>This machine's status from its gateway on <paramref name="port"/>; null when the gateway doesn't answer or uses no
    /// rendezvous.</summary>
    public static RendezvousStatus? Fetch(int port, TimeSpan timeout)
    {
        try
        {
            using var http = new HttpClient { Timeout = timeout };
            using var response = http.GetAsync($"http://127.0.0.1:{port}{Route}").GetAwaiter().GetResult();
            return response.IsSuccessStatusCode ? response.Content.ReadFromJsonAsync<RendezvousStatus>().GetAwaiter().GetResult() : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
