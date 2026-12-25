using System.Text;
using System.Text.Json;
using MindAttic.SideBar.Sessions;

namespace MindAttic.SideBar.Settings;

/// <summary>
/// A teammate's gateway the Team Wall watches (M.ORCH-T936), in <see cref="GatewaySettings.Remotes"/>: a name, whose CLIs they
/// are, the gateway's URL, its certificate pin and the token the teammate issued for this member
/// (<c>orchestrator gateway token &lt;who&gt;</c> on their machine, M.ORCH-T934). The token is kept sealed with DPAPI for the
/// current Windows user: the settings never hold it in the clear, and another user or machine can't open it.
/// </summary>
public sealed record GatewayRemote
{
    /// <summary>The short name it is added, removed and popped out by (unique, case-insensitive).</summary>
    public string Name { get; init; } = "";

    /// <summary>Whose CLIs they are, as the wall labels them; the name when empty.</summary>
    public string? Person { get; init; }

    /// <summary>The gateway's base URL, <c>https://host:port</c> (<see cref="GatewayRemotes.NormalizeUrl"/>).</summary>
    public string Url { get; init; } = "";

    /// <summary>The SHA-256 of the gateway's certificate (64 hex characters), as <c>orchestrator gateway</c> prints it on the
    /// teammate's machine. Null: the certificate must be one Windows trusts.</summary>
    public string? CertSha256 { get; init; }

    /// <summary>The bearer token, DPAPI-sealed for this Windows user and base64 (<see cref="GatewayRemotes.Seal"/>).</summary>
    public string? SealedToken { get; init; }

    /// <summary>The gateway's owner key, DPAPI-sealed for this Windows user and base64: set only for the owner's own host
    /// (<c>orchestrator machine client</c>, M.ORCH-T1473), so this machine mints fresh tokens itself (<c>POST /auth/token</c>)
    /// and the link never expires.</summary>
    public string? SealedOwnerKey { get; init; }

    /// <summary>An org member's key to the central host (hub phase 1, M.ORCH-T1640; <c>orchestrator machine connect --member-key</c>),
    /// DPAPI-sealed for this Windows user and base64: like <see cref="SealedOwnerKey"/>, this machine mints fresh tokens with it, but
    /// they are the member's own, never the owner's.</summary>
    public string? SealedMemberKey { get; init; }

    /// <summary>A mesh peer's key to this gateway (docs/MESH_ARCHITECTURE.md b, M.ORCH-T2556), DPAPI-sealed for this Windows user and
    /// base64: like <see cref="SealedOwnerKey"/>, this machine mints fresh 60-minute tokens with it so the link never lapses, but they
    /// carry the <c>peer</c> scope, never the owner key's administration. Revoked on its own, without touching the owner key.</summary>
    public string? SealedPeerKey { get; init; }

    /// <summary>The member <see cref="SealedMemberKey"/> is for (their email), as the host invited them.</summary>
    public string? Member { get; init; }

    /// <summary>A mesh peer reached only over its link (M.ORCH-T4558): <c>mindattic-mesh://&lt;meshId&gt;/node/&lt;NodeId&gt;</c>
    /// (<see cref="GatewayRemotes.LinkAddress"/>). Such a remote has no URL, pin or peer key: its calls go through this machine's
    /// own gateway at <c>/mesh/peers/{name}/gw</c>.</summary>
    public string? Link { get; init; }

    /// <summary>The roster NodeId <see cref="Link"/> names (M.ORCH-T5188): what a peer kept from the roster is known by, whatever
    /// its machine is called. Null for a remote kept by its URL.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? NodeId => GatewayRemotes.ReadLinkAddress(Link)?.NodeId;

    /// <summary>Who the wall says these CLIs belong to.</summary>
    public string Who => string.IsNullOrWhiteSpace(Person) ? Name : Person.Trim();
}

/// <summary>Helpers for <see cref="GatewayRemote"/>: URLs, pins and the sealed token. Nothing here logs a token.</summary>
public static class GatewayRemotes
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MindAttic.SideBar.GatewayRemote.v1");

    /// <summary>A gateway URL as <c>https://host:port</c>: <c>host</c>, <c>host:port</c>, <c>https://…</c> and <c>wss://…</c> are
    /// all taken (no port means <see cref="Term.TermGateway.DefaultPort"/>); null when it isn't one, or is plain http.</summary>
    public static string? NormalizeUrl(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        var hadScheme = t.Contains("://", StringComparison.Ordinal);
        if (!hadScheme) t = "https://" + t;
        if (!Uri.TryCreate(t, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme is not ("https" or "wss")) return null;
        if (string.IsNullOrEmpty(uri.Host)) return null;
        var port = uri.IsDefaultPort && !HasExplicitPort(t) ? Term.TermGateway.DefaultPort : uri.Port;
        var host = uri.HostNameType == UriHostNameType.IPv6 ? "[" + uri.IdnHost.Trim('[', ']') + "]" : uri.IdnHost;
        return $"https://{host}:{port}";
    }

    private static bool HasExplicitPort(string url)
    {
        var rest = url[(url.IndexOf("://", StringComparison.Ordinal) + 3)..];
        var authority = rest.Split('/', 2)[0];
        var close = authority.LastIndexOf(']');
        return authority.LastIndexOf(':') > close;
    }

    /// <summary>The link address naming node <paramref name="nodeId"/> in mesh <paramref name="meshId"/> (M.ORCH-T4558), as its
    /// node certificate's SAN does.</summary>
    public static string LinkAddress(string meshId, string nodeId) => Mesh.Transport.NodeCertificate.SanUri(meshId, nodeId).ToString();

    /// <summary>The mesh id and NodeId a link address names; null when <paramref name="text"/> isn't one.</summary>
    public static (string MeshId, string NodeId)? ReadLinkAddress(string? text) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Mesh.Transport.NodeCertificate.Scheme && uri.Host.Length > 0
            && uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries) is ["node", var nodeId]
            ? (uri.Host, nodeId) : null;

    /// <summary>Whether <paramref name="remote"/> is a mesh peer reached only over its link (<see cref="GatewayRemote.Link"/>).</summary>
    public static bool IsLinkOnly(GatewayRemote remote) => ReadLinkAddress(remote.Link) is not null;

    /// <summary>Whether <paramref name="remote"/> is a mesh peer (M.ORCH-T4563): paired with a peer key, or kept by its link address
    /// (<see cref="IsLinkOnly"/>).</summary>
    public static bool IsMeshPeer(GatewayRemote remote) => remote.SealedPeerKey is not null || IsLinkOnly(remote);

    /// <summary>Whether <paramref name="a"/> and <paramref name="b"/> are the same peer: one name, or one roster NodeId under two
    /// names (M.ORCH-T5188).</summary>
    public static bool IsSame(GatewayRemote a, GatewayRemote b) =>
        string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) || a.NodeId is { } node && node == b.NodeId;

    /// <summary>The machine name <paramref name="remote"/>'s calls over the link are addressed to (M.ORCH-T5188): what
    /// <paramref name="roster"/> calls its NodeId now, following a rotated key to its replacement; its own name when it has no
    /// NodeId or the roster doesn't hold it.</summary>
    public static string RosterMachine(GatewayRemote remote, Mesh.Transport.RosterBody? roster)
    {
        if (remote.NodeId is not { } nodeId || roster?.Member(nodeId) is not { } member) return remote.Name;
        for (var hops = 0; hops < roster.Members.Count && member.RotatedTo is { } next && roster.Member(next) is { } replacement; hops++) member = replacement;
        return member.Machine.Trim();
    }

    private static readonly Mesh.Transport.RosterStore Held = new(Mesh.Transport.RosterStore.DefaultFile);

    /// <summary><see cref="RosterMachine(GatewayRemote, Mesh.Transport.RosterBody?)"/> by the roster this node holds, read only for
    /// a remote with a NodeId.</summary>
    public static string RosterMachine(GatewayRemote remote) => remote.NodeId is null ? remote.Name : RosterMachine(remote, Held.Roster);

    /// <summary>A certificate pin as 64 upper-case hex characters (colons and spaces dropped); null when it isn't one.</summary>
    public static string? NormalizePin(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var pin = text.Replace(":", "").Replace(" ", "").Replace("-", "").Trim().ToUpperInvariant();
        return pin.Length == 64 && pin.All(char.IsAsciiHexDigit) ? pin : null;
    }

    /// <summary>Seals <paramref name="token"/> for this Windows user (DPAPI), as base64.</summary>
    public static string Seal(string token) =>
        Convert.ToBase64String(LoginTokens.Dpapi.Protect(Encoding.UTF8.GetBytes(token.Trim()), Entropy));

    /// <summary>The remote's token in the clear, or null when it has none or it can't be unsealed here (another user or machine).</summary>
    public static string? Token(GatewayRemote remote) => Unseal(remote.SealedToken);

    /// <summary>The remote's owner key in the clear, or null when it has none or it can't be unsealed here.</summary>
    public static string? OwnerKey(GatewayRemote remote) => Unseal(remote.SealedOwnerKey);

    /// <summary>The remote's member key in the clear (hub phase 1), or null when it has none or it can't be unsealed here.</summary>
    public static string? MemberKey(GatewayRemote remote) => Unseal(remote.SealedMemberKey);

    /// <summary>The remote's mesh peer key in the clear (M.ORCH-T2556), or null when it has none or it can't be unsealed here.</summary>
    public static string? PeerKey(GatewayRemote remote) => Unseal(remote.SealedPeerKey);

    private static string? Unseal(string? sealedText)
    {
        if (string.IsNullOrWhiteSpace(sealedText)) return null;
        try
        {
            return LoginTokens.Dpapi.Unprotect(Convert.FromBase64String(sealedText), Entropy) is { } plain
                ? Encoding.UTF8.GetString(plain) : null;
        }
        catch (FormatException) { return null; }
    }

    /// <summary>When a <c>v1.&lt;payload&gt;.&lt;signature&gt;</c> gateway token says it expires (read, not verified: only the
    /// gateway can check it); null when it isn't one.</summary>
    public static DateTime? ExpiresUtc(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var parts = token.Trim().Split('.');
        if (parts.Length != 3 || parts[0] != "v1") return null;
        try
        {
            var padded = parts[1].Replace('-', '+').Replace('_', '/');
            padded += new string('=', (4 - padded.Length % 4) % 4);
            using var doc = JsonDocument.Parse(Convert.FromBase64String(padded));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("exp", out var exp) && exp.TryGetInt64(out var seconds)
                ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentOutOfRangeException) { return null; }
    }

    /// <summary>The remote named <paramref name="name"/> (case-insensitive), or null.</summary>
    public static GatewayRemote? Find(GatewaySettings settings, string name) =>
        settings.Remotes.FirstOrDefault(r => string.Equals(r.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>A remote's name is letters, digits, dots, dashes and underscores, 1 to 40 of them.</summary>
    public static bool IsValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= 40 && name.Trim().All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');
}
