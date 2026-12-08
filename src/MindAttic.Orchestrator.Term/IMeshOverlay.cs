using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace MindAttic.Orchestrator.Term;

/// <summary>
/// The private network mesh nodes reach each other over (docs/contracts/OVERLAY.md, M.ORCH-T3317): Tailscale now, MindAttic.Mesh
/// next. Core and the gateway see only this seam, so the owner can cut over from one overlay to the other without either noticing.
/// </summary>
public interface IMeshOverlay
{
    /// <summary>Which overlay this is.</summary>
    MeshOverlayKind Kind { get; }

    /// <summary>This machine's own addresses on the overlay; empty while it isn't up.</summary>
    IReadOnlyList<IPAddress> SelfAddresses { get; }

    /// <summary>Every other node the overlay knows of, online or not; empty while the overlay isn't up.</summary>
    IReadOnlyList<MeshOverlayPeer> Peers();

    /// <summary>The overlay address of the node named <paramref name="name"/> (its short name or its full name under the overlay's
    /// DNS suffix); null when no node has that name or the overlay doesn't answer in time.</summary>
    Task<IPAddress?> ResolveAsync(string name, CancellationToken ct = default);

    /// <summary>Whether <paramref name="ip"/> lies in this overlay's own address range, so a connection from it came over the
    /// overlay.</summary>
    bool IsOverlayAddress(IPAddress ip);

    /// <summary>How the overlay is doing on this machine right now.</summary>
    MeshOverlayHealth Health { get; }

    /// <summary>This machine's full name under the overlay's DNS suffix, without the trailing dot; null while the overlay isn't up.</summary>
    string? SelfDnsName { get; }

    /// <summary>The shell command that prints a Linux node's own overlay IPv4 address as the first line of its output
    /// (run on a remote server through <see cref="SshStart"/>).</summary>
    string RemoteSelfAddressCommand { get; }

    /// <summary>The process that runs <paramref name="remoteCommand"/> as <paramref name="user"/> on <paramref name="host"/> over the
    /// overlay's own ssh (no key file; the overlay authenticates), not yet started; null when the overlay isn't installed here.</summary>
    ProcessStartInfo? SshStart(string user, string host, string remoteCommand);

    /// <summary>The process that sends <paramref name="files"/> to the node <paramref name="peer"/> through the overlay, not yet
    /// started; null when the overlay isn't installed here.</summary>
    ProcessStartInfo? SendFilesStart(string peer, IReadOnlyList<string> files);
}

/// <summary>Which overlay this machine's code talks to: the one place the cut-over from Tailscale to MindAttic.Mesh flips.</summary>
public static class MeshOverlays
{
    /// <summary>The overlay in use (Tailscale until the owner cuts over).</summary>
    public static IMeshOverlay Current { get; set; } = TermTailscale.Overlay;

    /// <summary>This machine's first IPv4 overlay address as text; null while the overlay isn't up.</summary>
    public static string? SelfIpv4(this IMeshOverlay overlay) =>
        overlay.SelfAddresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)?.ToString();
}

/// <summary>An overlay behind <see cref="IMeshOverlay"/>.</summary>
public enum MeshOverlayKind
{
    /// <summary>Tailscale: 100.64.0.0/10, MagicDNS (<c>*.ts.net</c>).</summary>
    Tailscale,

    /// <summary>MindAttic.Mesh, the self-hosted overlay that replaces Tailscale (M.ORCH-T3363).</summary>
    MindAtticMesh,

    /// <summary>The MindAttic mesh transport (docs/electron/mesh-transport.md section 10, M.ORCH-T3706): mutual-TLS links between
    /// Orchestrator processes, peers named by NodeId; it has no IP addresses of its own.</summary>
    MindAtticTransport,
}

/// <summary>Another node on the overlay.</summary>
/// <param name="Name">Its short name (the first label of <paramref name="DnsName"/>).</param>
/// <param name="DnsName">Its full name under the overlay's DNS suffix, without the trailing dot.</param>
/// <param name="Addresses">Its overlay addresses.</param>
/// <param name="Online">Whether the overlay currently sees it connected.</param>
/// <param name="UserId">The overlay user it belongs to, as text; null when the overlay doesn't say.</param>
/// <param name="Os">Its operating system as the overlay reports it (<c>windows</c>, <c>linux</c>...); null when it doesn't say.</param>
public sealed record MeshOverlayPeer(string Name, string DnsName, IReadOnlyList<IPAddress> Addresses, bool Online, string? UserId, string? Os = null, string? HostName = null);

/// <summary>How the overlay is doing on this machine.</summary>
public enum MeshOverlayHealth
{
    /// <summary>The overlay isn't installed here.</summary>
    Missing,

    /// <summary>Installed but not connected (stopped, signed out, or not answering in time).</summary>
    Down,

    /// <summary>Connected, but with a problem it reports (an expiring key, relay-only paths, a coordination server it can't reach).</summary>
    Degraded,

    /// <summary>Connected and well.</summary>
    Up,
}
