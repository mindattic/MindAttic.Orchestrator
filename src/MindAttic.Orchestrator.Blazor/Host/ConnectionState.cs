using System.Net.WebSockets;

namespace MindAttic.Orchestrator.Blazor.Host;

/// <summary>Where the pages stand with UiHost.</summary>
public enum ConnectionState
{
    /// <summary>Finding or starting UiHost; nothing was connected yet.</summary>
    Connecting,
    /// <summary>Connected: calls go out and slices arrive.</summary>
    Connected,
    /// <summary>The connection was lost and is being made again; the slices held are the last ones seen.</summary>
    Reconnecting,
    /// <summary>UiHost can't be found or keeps exiting; nothing more is tried.</summary>
    Down,
}

/// <summary>
/// What the app hosting the pages gives the typed client (M.ORCH-T4204): a socket to UiHost on which
/// <c>session.hello</c> was already answered. The app holds the token and says hello; neither reaches this library.
/// </summary>
public interface IHostLink
{
    /// <summary>The state now.</summary>
    ConnectionState State { get; }

    /// <summary>Why the last attempt failed or the host was lost; never holds the token.</summary>
    string? LastError { get; }

    /// <summary>The socket hello was answered on; null unless <see cref="State"/> is <see cref="ConnectionState.Connected"/>.</summary>
    WebSocket? Socket { get; }

    /// <summary>Raised on whichever thread changed <see cref="State"/> or <see cref="Socket"/>.</summary>
    event Action? Changed;

    /// <summary>The client's read of <paramref name="socket"/> ended; the app connects again when it is still the current one.</summary>
    void Dropped(WebSocket socket, string why);
}

/// <summary>The typed client's waits (M.ORCH-T4204); the app sets them from its own settings.</summary>
public sealed record OrchestratorClientOptions
{
    /// <summary>A watcher of a slice is told of changes at most once in this long.</summary>
    public int UiPatchBatchMs { get; init; } = 16;

    /// <summary>How long a call may take before it is cancelled and fails with <see cref="HostErrorCodes.Timeout"/>.</summary>
    public int RequestTimeoutMs { get; init; } = 30_000;
}
