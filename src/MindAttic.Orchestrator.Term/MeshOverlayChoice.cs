using System.Net;
using System.Net.Sockets;

namespace MindAttic.Orchestrator.Term;

/// <summary>
/// Which overlays this node runs on (M.ORCH-T3388): the per-node <c>MeshOverlay</c> setting, <see cref="Tailscale"/> (the default),
/// <see cref="MindAtticMesh"/> or <see cref="Both"/> while the two run side by side during the cut-over (docs/contracts/OVERLAY.md).
/// It also holds each overlay's address range, so a range check (the gateway's, the installer's no-IP check) asks per overlay
/// instead of hard-coding Tailscale's CGNAT block.
/// </summary>
public static class MeshOverlayChoice
{
    /// <summary>The setting's values, as stored and as the CLI and the Settings modal take them.</summary>
    public const string Tailscale = "tailscale", MindAtticMesh = "mindattic-mesh", Both = "both";

    /// <summary>Tailscale stays the default and stays in service.</summary>
    public const string Default = Tailscale;

    /// <summary>Every value, in the order the Settings modal lists them.</summary>
    public static IReadOnlyList<string> Names { get; } = [Tailscale, MindAtticMesh, Both];

    /// <summary>The value <paramref name="value"/> names (blank is <see cref="Default"/>); null when it names none.</summary>
    public static string? Normalize(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" => Default,
        "tailscale" or "ts" => Tailscale,
        "mindattic-mesh" or "mindatticmesh" or "mindattic.mesh" or "mesh" => MindAtticMesh,
        "both" => Both,
        _ => null,
    };

    /// <summary>The overlays <paramref name="choice"/> selects, Tailscale first; an unknown value is the default. Tailscale is left out
    /// while <see cref="ForbidTailscale"/> is on (M.ORCH-T4441).</summary>
    public static IReadOnlyList<MeshOverlayKind> Kinds(string? choice) => WithoutForbidden((Normalize(choice) ?? Default) switch
    {
        MindAtticMesh => [MeshOverlayKind.MindAtticMesh],
        Both => [MeshOverlayKind.Tailscale, MeshOverlayKind.MindAtticMesh],
        _ => [MeshOverlayKind.Tailscale],
    });

    /// <summary><paramref name="kinds"/> without Tailscale while <see cref="ForbidTailscale"/> is on.</summary>
    internal static IReadOnlyList<MeshOverlayKind> WithoutForbidden(IReadOnlyList<MeshOverlayKind> kinds) =>
        ForbidTailscale ? [.. kinds.Where(k => k != MeshOverlayKind.Tailscale)] : kinds;

    /// <summary><paramref name="kind"/>'s IPv4 range as a network and prefix length; null while it has none. Tailscale's is
    /// 100.64.0.0/10 (CGNAT space); MindAttic.Mesh's is chosen by the build-vs-adopt decision (M.ORCH-T3364), so it has none yet.</summary>
    public static (IPAddress Network, int PrefixLength)? Range(MeshOverlayKind kind) => kind switch
    {
        MeshOverlayKind.Tailscale => (new IPAddress([100, 64, 0, 0]), 10),
        _ => null,
    };

    /// <summary>Whether <paramref name="ip"/> lies in <paramref name="kind"/>'s range; pure, no I/O.</summary>
    public static bool InRange(MeshOverlayKind kind, IPAddress ip)
    {
        if (Range(kind) is not { } range) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var a = ip.GetAddressBytes();
        var n = range.Network.GetAddressBytes();
        var bits = range.PrefixLength;
        for (var i = 0; i < 4 && bits > 0; i++, bits -= 8)
        {
            var mask = bits >= 8 ? 0xFF : (byte)(0xFF << (8 - bits));
            if ((a[i] & mask) != (n[i] & mask)) return false;
        }
        return true;
    }

    /// <summary>Whether <paramref name="ip"/> lies in the range of any overlay <paramref name="choice"/> selects.</summary>
    public static bool IsOverlayAddress(string? choice, IPAddress ip) => Kinds(choice).Any(k => InRange(k, ip));

    /// <summary>Whether this node forbids Tailscale (M.ORCH-T4439): the per-node <c>MeshForbidTailscale</c> setting, off by default,
    /// set once by each process at start (the gateway from <c>--mesh-forbid-tailscale</c>).</summary>
    public static bool ForbidTailscale { get; set; }

    /// <summary>Whether <paramref name="ip"/> is a Tailscale address: 100.64.0.0/10 or fd7a:115c:a1e0::/48; pure, no I/O.</summary>
    public static bool IsTailscale(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetwork) return InRange(MeshOverlayKind.Tailscale, ip);
        if (ip.AddressFamily != AddressFamily.InterNetworkV6) return false;
        var a = ip.GetAddressBytes();
        return a[0] == 0xfd && a[1] == 0x7a && a[2] == 0x11 && a[3] == 0x5c && a[4] == 0xa1 && a[5] == 0xe0;
    }

    /// <summary>Whether <paramref name="hostOrAddress"/> (an address, a host name, or either with a port or in a URL) names Tailscale:
    /// a Tailscale address or a MagicDNS name under ts.net; pure, no I/O.</summary>
    public static bool IsTailscale(string? hostOrAddress)
    {
        var text = hostOrAddress?.Trim() ?? "";
        if (text.Length == 0) return false;
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Host.Length > 0) text = uri.Host;
        text = text.Trim('[', ']');
        if (IPAddress.TryParse(text, out var ip)) return IsTailscale(ip);
        var colon = text.LastIndexOf(':');
        var host = (colon > 0 ? text[..colon] : text).Trim('[', ']');
        if (IPAddress.TryParse(host, out ip)) return IsTailscale(ip);
        host = host.TrimEnd('.');
        return host.Equals("ts.net", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase);
    }

    private static IMeshOverlay? mindAtticMesh, mindAtticTransport;

    /// <summary>Registers the MindAttic.Mesh implementation (M.ORCH-T3390) or the MindAttic transport's (M.ORCH-T3706); until then
    /// that one has none here.</summary>
    public static void Register(IMeshOverlay overlay)
    {
        if (overlay.Kind == MeshOverlayKind.MindAtticMesh) mindAtticMesh = overlay;
        else if (overlay.Kind == MeshOverlayKind.MindAtticTransport) mindAtticTransport = overlay;
    }

    /// <summary>The implementation of <paramref name="kind"/>; null when this build has none for it.</summary>
    public static IMeshOverlay? Of(MeshOverlayKind kind) => kind switch
    {
        MeshOverlayKind.Tailscale => TermTailscale.Overlay,
        MeshOverlayKind.MindAtticMesh => mindAtticMesh,
        _ => mindAtticTransport,
    };

    /// <summary>The overlays <paramref name="choice"/> selects that this build has an implementation of, Tailscale first.</summary>
    public static IReadOnlyList<IMeshOverlay> Selected(string? choice) => [.. Kinds(choice).Select(Of).OfType<IMeshOverlay>()];

    /// <summary>This machine's IPv4 address on each selected overlay that is up, Tailscale first, without repeats: where the gateway
    /// binds.</summary>
    public static IReadOnlyList<string> SelfAddresses(string? choice) =>
        [.. Selected(choice).Select(o => o.SelfIpv4()).OfType<string>().Distinct(StringComparer.Ordinal)];
}

/// <summary>
/// How this node reaches its peers (M.ORCH-T3706, docs/electron/mesh-transport.md sections 10 and 12): the per-node
/// <c>mesh.transport</c> setting, <see cref="Tailscale"/> (the default until the cut-over), <see cref="MindAttic"/> (the MindAttic
/// mesh transport, <see cref="MeshOverlayKind.MindAtticTransport"/>) or <see cref="Both"/>, which tries the transport first and
/// falls back to Tailscale.
/// </summary>
public static class MeshTransportChoice
{
    /// <summary>The setting's values, as stored and as the CLI and the Settings modal take them.</summary>
    public const string Tailscale = "tailscale", MindAttic = "mindattic", Both = "both";

    /// <summary>Tailscale until the owner signs off on the cut-over (M.ORCH-T3710).</summary>
    public const string Default = Tailscale;

    /// <summary>Every value, in the order the Settings modal lists them.</summary>
    public static IReadOnlyList<string> Names { get; } = [Tailscale, MindAttic, Both];

    /// <summary>The value <paramref name="value"/> names (blank is <see cref="Default"/>); null when it names none.</summary>
    public static string? Normalize(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" => Default,
        "tailscale" or "ts" => Tailscale,
        "mindattic" or "mindattic-transport" or "transport" => MindAttic,
        "both" => Both,
        _ => null,
    };

    /// <summary>The ways <paramref name="choice"/> reaches a peer, in the order to try them; an unknown value is the default. Tailscale
    /// is left out while <see cref="MeshOverlayChoice.ForbidTailscale"/> is on (M.ORCH-T4441).</summary>
    public static IReadOnlyList<MeshOverlayKind> Kinds(string? choice) => MeshOverlayChoice.WithoutForbidden((Normalize(choice) ?? Default) switch
    {
        MindAttic => [MeshOverlayKind.MindAtticTransport],
        Both => [MeshOverlayKind.MindAtticTransport, MeshOverlayKind.Tailscale],
        _ => [MeshOverlayKind.Tailscale],
    });

    /// <summary>The overlays <paramref name="choice"/> selects that this build has an implementation of, in the order to try them.</summary>
    public static IReadOnlyList<IMeshOverlay> Selected(string? choice) =>
        [.. Kinds(choice).Select(MeshOverlayChoice.Of).OfType<IMeshOverlay>()];
}
