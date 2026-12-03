using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Pairing two machines of the mesh (docs/MESH_ARCHITECTURE.md b, M.ORCH-T2589): the joiner presents its name, the nonce it wrote on
/// its own <c>mesh_members</c> row and a peer key it minted for this machine; this machine checks the nonce (the gateway has already
/// checked Tailscale whois), mints a peer key back and keeps the joiner as a gateway remote of kind peer, pinned with the pin the
/// joiner wrote on its own row. Neither side trusts on first use.
/// </summary>
public static class MeshJoin
{
    /// <summary>Why <paramref name="machine"/> isn't admitted, or null with <paramref name="keyForCaller"/> (the peer key minted for
    /// it, the only time it is seen) and <paramref name="remote"/> (the joiner as this machine's peer remote) set.</summary>
    public static string? Admit(MeshMembers members, string machine, string nonce, string peerKeyForYou, int windowMinutes, string? gatewayDirectory,
        DateTime nowUtc, out string? keyForCaller, out GatewayRemote? remote)
    {
        keyForCaller = null;
        remote = null;
        var who = machine.Trim();
        if (!GatewayRemotes.IsValidName(who)) return "a machine name is 1 to 40 letters, digits, dots, dashes or underscores";
        if (string.Equals(who, members.Machine, StringComparison.OrdinalIgnoreCase)) return "a machine doesn't join itself";
        if (!peerKeyForYou.Trim().StartsWith(TermPeerKeys.Prefix, StringComparison.Ordinal)) return $"a peer key starts with {TermPeerKeys.Prefix}";
        if (!members.NonceMatches(who, nonce, windowMinutes)) return $"the nonce isn't the one on {who}'s mesh_members row, or is older than {windowMinutes} minutes";
        if (members.Find(who) is not { } row || GatewayRemotes.NormalizeUrl(row.GatewayUrl) is null)
            return $"{who} has no gateway URL on its mesh_members row (orchestrator mesh serve there writes it)";
        keyForCaller = TermPeerKeys.Mint(who, nowUtc, gatewayDirectory);
        remote = PeerRemote(row, peerKeyForYou);
        return null;
    }

    /// <summary><paramref name="row"/>'s machine as a gateway remote of kind peer: its URL and pin from its own row, and
    /// <paramref name="peerKey"/> (the key it minted for this machine) DPAPI-sealed.</summary>
    public static GatewayRemote PeerRemote(MeshMembers.Member row, string peerKey) => new()
    {
        Name = row.Machine.Trim(),
        Url = GatewayRemotes.NormalizeUrl(row.GatewayUrl) ?? row.GatewayUrl ?? "",
        CertSha256 = GatewayRemotes.NormalizePin(row.GatewayPin),
        SealedPeerKey = GatewayRemotes.Seal(peerKey),
    };

    /// <summary><paramref name="settings"/> with <paramref name="remote"/> in place of any remote of its name.</summary>
    public static GatewaySettings WithRemote(GatewaySettings settings, GatewayRemote remote) => settings with
    {
        Remotes = [.. settings.Remotes.Where(r => !string.Equals(r.Name, remote.Name, StringComparison.OrdinalIgnoreCase)), remote],
    };
}
