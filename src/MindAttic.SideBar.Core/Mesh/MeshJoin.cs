using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// Pairing two machines of the mesh (docs/MESH_ARCHITECTURE.md b, M.ORCH-T2589): the joiner presents its name, the nonce it wrote on
/// its own <c>mesh_members</c> row and a peer key it minted for this machine; this machine checks the nonce (the gateway has already
/// checked Tailscale whois), mints a peer key back and keeps the joiner as a gateway remote of kind peer, pinned with the pin the
/// joiner wrote on its own row. Neither side trusts on first use. A member with no gateway URL is kept by its roster NodeId and
/// reached over its link (M.ORCH-T5188).
/// </summary>
public static class MeshJoin
{
    /// <summary>Why <paramref name="machine"/> isn't admitted, or null with <paramref name="keyForCaller"/> (the peer key minted for
    /// it, the only time it is seen) and <paramref name="remote"/> (the joiner as this machine's peer remote) set. A joiner with no gateway URL on its row is kept by its link address when
    /// <paramref name="roster"/> (given when <c>mesh.transport</c> includes the MindAttic transport) names its node.</summary>
    public static string? Admit(MeshMembers members, string machine, string nonce, string peerKeyForYou, int windowMinutes, string? gatewayDirectory,
        DateTime nowUtc, out string? keyForCaller, out GatewayRemote? remote, int graceMinutes = 0,
        Transport.RosterBody? roster = null)
    {
        keyForCaller = null;
        remote = null;
        var who = machine.Trim();
        if (!GatewayRemotes.IsValidName(who)) return "a machine name is 1 to 40 letters, digits, dots, dashes or underscores";
        if (string.Equals(who, members.Machine, StringComparison.OrdinalIgnoreCase)) return "a machine doesn't join itself";
        if (!peerKeyForYou.Trim().StartsWith(TermPeerKeys.Prefix, StringComparison.Ordinal)) return $"a peer key starts with {TermPeerKeys.Prefix}";
        if (!members.NonceMatches(who, nonce, windowMinutes)) return $"the nonce isn't the one on {who}'s mesh_members row, or is older than {windowMinutes} minutes";
        if (members.Find(who) is not { } row) return $"{who} has no mesh_members row";
        var node = GatewayRemotes.NormalizeUrl(row.GatewayUrl) is null ? RosterNode(roster, who, new DateTimeOffset(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc))) : null;
        if (node is null && GatewayRemotes.NormalizeUrl(row.GatewayUrl) is null)
            return $"{who} has no gateway URL on its mesh_members row (orchestrator mesh serve there writes it) and no node on this machine's roster to reach over a link";
        if (!MeshCompat.Compatible(row.Protocol))
            return $"{MeshCompat.NeedsUpdate(who)}: it speaks mesh protocol {row.Protocol} and this machine {MeshClaims.Protocol}; machines pair only on one protocol";
        // Only mesh_<who> can write who's row (MeshOwners), so a nonce found there proves the caller is who: it may replace the key
        // who held, which is how a reinstalled machine or a stale key pairs again. Spent here, so it admits once.
        if (!members.SpendNonce(who, nonce, windowMinutes)) return $"the nonce on {who}'s mesh_members row was already used; join again";
        keyForCaller = TermPeerKeys.Mint(who, nowUtc, gatewayDirectory, TimeSpan.FromMinutes(Math.Max(0, graceMinutes)));
        remote = node is null ? PeerRemote(row, peerKeyForYou) : LinkRemote(roster!, node);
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

    /// <summary><paramref name="node"/> of <paramref name="roster"/> as a peer remote kept by its NodeId: its link address and no URL,
    /// pin or peer key.</summary>
    private static GatewayRemote LinkRemote(Transport.RosterBody roster, Transport.RosterMember node) =>
        new() { Name = node.Machine.Trim(), Link = GatewayRemotes.LinkAddress(roster.MeshId, node.NodeId) };

    /// <summary>The nodes <paramref name="roster"/> accepts at <paramref name="now"/>, one per machine name: the key added last when a
    /// machine enrolled again without its old key being revoked. A key rotated away from is skipped for its replacement.</summary>
    private static IEnumerable<Transport.RosterMember> RosterNodes(Transport.RosterBody roster, DateTimeOffset now) =>
        roster.Members.Where(m => m.Has(Transport.RosterMember.Node) && m.RotatedTo is null && !roster.Refuses(m.NodeId, now))
            .GroupBy(m => m.Machine.Trim(), StringComparer.OrdinalIgnoreCase).Select(g => g.MaxBy(m => m.AddedAt)!);

    private static Transport.RosterMember? RosterNode(Transport.RosterBody? roster, string machine, DateTimeOffset now) =>
        roster is null ? null : RosterNodes(roster, now).FirstOrDefault(m => string.Equals(m.Machine.Trim(), machine.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>One machine <see cref="PairAsync"/> looked at: paired, or why not.</summary>
    public sealed record Paired(string Machine, bool Ok, string? Problem);

    /// <summary>Asks <paramref name="peer"/>'s gateway to admit this machine: the key it minted for this machine, or why not.</summary>
    public delegate Task<(string? PeerKey, string? Problem)> JoinCall(MeshMembers.Member peer, string machine, string nonce, string keyForPeer, CancellationToken ct);

    /// <summary>
    /// Pairs this machine with every other member that has a gateway URL (<c>orchestrator mesh join</c>, M.ORCH-T2590): writes a fresh
    /// join nonce on its own row for each peer (the peer spends it, M.ORCH-T2600), mints each peer a key to this machine's gateway, presents it at the peer's <c>/mesh/join</c> and keeps
    /// the peer as a peer remote with the key it answers. A member on another mesh protocol is skipped (M.ORCH-T2568). A member already kept as a peer remote is left alone unless
    /// <paramref name="again"/>, so running it twice changes nothing. A refused or unreachable peer's fresh key is revoked again.
    /// </summary>
    public static async Task<IReadOnlyList<Paired>> PairAsync(MeshMembers members, IReadOnlyList<GatewayRemote> remotes, bool again, JoinCall call,
        Action<GatewayRemote> keep, string? gatewayDirectory, CancellationToken ct, Func<MeshMembers.Member, bool>? only = null)
    {
        var due = members.List()
            .Where(m => !string.Equals(m.Machine, members.Machine, StringComparison.OrdinalIgnoreCase) && GatewayRemotes.NormalizeUrl(m.GatewayUrl) is not null)
            .Where(m => MeshCompat.Compatible(m.Protocol))
            .Where(m => again || !remotes.Any(r => GatewayRemotes.IsMeshPeer(r) && string.Equals(r.Name, m.Machine, StringComparison.OrdinalIgnoreCase)))
            .Where(m => only is null || only(m))
            .ToList();
        if (due.Count == 0) return [];
        var results = new List<Paired>();
        foreach (var peer in due)
        {
            var nonce = members.NewJoinNonce();
            var keyForPeer = TermPeerKeys.Mint(peer.Machine, DateTime.UtcNow, gatewayDirectory);
            string? key, problem;
            try { (key, problem) = await call(peer, members.Machine, nonce, keyForPeer, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException) { (key, problem) = (null, ex.Message); }
            if (key is null || !key.StartsWith(TermPeerKeys.Prefix, StringComparison.Ordinal))
            {
                TermPeerKeys.Revoke(peer.Machine, DateTime.UtcNow, gatewayDirectory);
                results.Add(new(peer.Machine, false, problem ?? "no peer key in its answer"));
                continue;
            }
            keep(PeerRemote(peer, key));
            results.Add(new(peer.Machine, true, null));
        }
        return results;
    }

    /// <summary>
    /// Under <c>mesh.transport mindattic</c> (M.ORCH-T4560): keeps every node of <paramref name="roster"/> other than
    /// <paramref name="self"/> that the roster doesn't refuse at <paramref name="now"/> as a peer remote named by its machine with its
    /// link address (<see cref="GatewayRemotes.LinkAddress"/>) and no URL, pin or peer key, in place of any remote of its name. The
    /// roster's signed membership stands for the pairing: no nonce or key is traded. A machine kept with that address already is
    /// left alone unless <paramref name="again"/>; a key rotated away from is skipped, its replacement kept.
    /// </summary>
    public static IReadOnlyList<Paired> KeepRoster(Transport.RosterBody roster, string self, IReadOnlyList<GatewayRemote> remotes, bool again,
        Action<GatewayRemote> keep, DateTimeOffset now, Func<Transport.RosterMember, bool>? only = null)
    {
        var results = new List<Paired>();
        foreach (var m in RosterNodes(roster, now))
        {
            if (only is not null && !only(m)) continue;
            var name = m.Machine.Trim();
            if (string.Equals(name, self.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            if (!GatewayRemotes.IsValidName(name)) { results.Add(new(name, false, "its roster name isn't a machine name (1 to 40 letters, digits, dots, dashes or underscores)")); continue; }
            var remote = LinkRemote(roster, m);
            if (!again && remotes.Any(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase) && r.Link == remote.Link)) continue;
            keep(remote);
            results.Add(new(name, true, null));
        }
        return results;
    }

    /// <summary>
    /// <see cref="KeepRoster"/> for the mesh members of <paramref name="rows"/> on this mesh protocol (M.ORCH-T5188), so a machine
    /// removed from the mesh isn't kept again while the roster still names it: every one of them with <paramref name="linkOnly"/>
    /// (<c>mesh.transport mindattic</c>), else only those with no gateway URL, which <see cref="PairAsync"/> passes over. No row needs
    /// a gateway URL. A peer held here with a URL and a peer key is left as it is: its calls take the link already, and going back to
    /// Tailscale needs both.
    /// </summary>
    public static IReadOnlyList<Paired> KeepMembers(Transport.RosterBody roster, string self, IReadOnlyList<MeshMembers.Member> rows,
        IReadOnlyList<GatewayRemote> remotes, bool linkOnly, bool again, Action<GatewayRemote> keep, DateTimeOffset now, Func<MeshMembers.Member, bool>? only = null) =>
        KeepRoster(roster, self, remotes, again, keep, now, m =>
            rows.FirstOrDefault(r => string.Equals(r.Machine, m.Machine.Trim(), StringComparison.OrdinalIgnoreCase)) is { } row
            && MeshCompat.Compatible(row.Protocol) && (linkOnly || GatewayRemotes.NormalizeUrl(row.GatewayUrl) is null) && (only is null || only(row))
            && !remotes.Any(r => string.Equals(r.Name, row.Machine, StringComparison.OrdinalIgnoreCase) && r.SealedPeerKey is not null && GatewayRemotes.NormalizeUrl(r.Url) is not null));

    /// <summary>The real <see cref="JoinCall"/>: <c>POST /mesh/join</c> on the peer's gateway, its certificate checked against the pin
    /// the peer wrote on its own row (Windows' checks when it wrote none), within <paramref name="timeout"/>.</summary>
    public static JoinCall Http(TimeSpan timeout) => async (peer, machine, nonce, keyForPeer, ct) =>
    {
        if (GatewayRemotes.NormalizeUrl(peer.GatewayUrl) is null) return (null, "it has no gateway URL on its mesh_members row");
        if (Term.MeshOverlayChoice.ForbidTailscale && Term.MeshOverlayChoice.IsTailscale(peer.GatewayUrl))
            return (null, "its gateway URL is a Tailscale address, and this node forbids Tailscale (MeshForbidTailscale)");
        var pin = GatewayRemotes.NormalizePin(peer.GatewayPin);
        using var handler = new SocketsHttpHandler
        {
            ConnectTimeout = timeout,
            SslOptions = new System.Net.Security.SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, cert, _, errors) => Sessions.GatewayClient.PinMatches(cert, pin, errors),
            },
        };
        using var http = new HttpClient(handler) { Timeout = timeout };
        var body = System.Text.Json.JsonSerializer.Serialize(new { machine, nonce, peerKeyForYou = keyForPeer });
        using var response = await http.PostAsync(GatewayRemotes.NormalizeUrl(peer.GatewayUrl) + "/mesh/join",
            new StringContent(body, System.Text.Encoding.UTF8, "application/json"), ct).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = string.IsNullOrWhiteSpace(text) ? null : System.Text.Json.JsonDocument.Parse(text);
        string? Field(string name) => doc?.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var v)
            && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
        return response.IsSuccessStatusCode ? (Field("peerKey"), null) : (null, $"{(int)response.StatusCode}: {Field("error") ?? response.ReasonPhrase}");
    };

    /// <summary>A <see cref="JoinCall"/> over the peer's MindAttic link (M.ORCH-T4243): this machine's own gateway asks the peer's rpc
    /// channel (<see cref="Sessions.GatewayClient.PeerJoinAsync"/>), within <paramref name="timeout"/>. The link's authenticated
    /// node stands for the Tailscale whois check; the peer still checks the nonce.</summary>
    public static JoinCall Link(TimeSpan timeout) => async (peer, machine, nonce, keyForPeer, ct) =>
    {
        if (Sessions.GatewayClient.LocalRemote() is not { } local) return (null, "this machine's gateway isn't running, so no mesh link carries it");
        using var client = new Sessions.GatewayClient(local);
        return await client.PeerJoinAsync(peer.Machine, machine, nonce, keyForPeer, timeout, ct).ConfigureAwait(false);
    };

    /// <summary>The <see cref="JoinCall"/> <paramref name="transport"/> (the <c>mesh.transport</c> setting) chooses, in
    /// <see cref="Transport.PeerRpc.OverAsync"/>'s order: <paramref name="link"/> first when it includes the MindAttic transport,
    /// <paramref name="tailscale"/> when it includes Tailscale too and the link didn't admit, only that under <c>tailscale</c>.</summary>
    public static JoinCall Over(string? transport, JoinCall link, JoinCall tailscale) => async (peer, machine, nonce, keyForPeer, ct) =>
    {
        var (key, problem, _) = await Transport.PeerRpc.OverAsync<string>(transport,
            () => link(peer, machine, nonce, keyForPeer, ct), () => Caught(tailscale, peer, machine, nonce, keyForPeer, ct)).ConfigureAwait(false);
        return (key, problem);
    };

    private static async Task<(string? PeerKey, string? Problem)> Caught(JoinCall call, MeshMembers.Member peer, string machine, string nonce, string keyForPeer, CancellationToken ct)
    {
        try { return await call(peer, machine, nonce, keyForPeer, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException) { return (null, ex.Message); }
    }

    /// <summary>The T-SQL that drops <paramref name="machine"/>'s own SQL login, <c>mesh_&lt;machine&gt;</c>, and its users in the mesh and
    /// tickets databases (<c>orchestrator mesh remove</c>, M.ORCH-T2591), ending its open sessions first. Null for a name that isn't
    /// one (<see cref="GatewayRemotes.IsValidName"/>), so nothing else can reach the script.</summary>
    public static string? DropLoginSql(string machine)
    {
        if (!GatewayRemotes.IsValidName(machine)) return null;
        var login = "mesh_" + machine.Trim();
        string DropUser(string db) => $"USE [{db}]; IF USER_ID(N'{login}') IS NOT NULL DROP USER [{login}];";
        return "DECLARE @k NVARCHAR(MAX) = N''; " +
               $"SELECT @k += N'KILL ' + CAST(session_id AS NVARCHAR(10)) + N';' FROM sys.dm_exec_sessions WHERE login_name = N'{login}'; EXEC(@k); " +
               DropUser("MindAttic.Mesh") + " " + DropUser("MindAttic.Tickets") + " " +
               $"USE [master]; IF SUSER_ID(N'{login}') IS NOT NULL DROP LOGIN [{login}];";
    }

    /// <summary><paramref name="settings"/> with <paramref name="remote"/> in place of any remote of its name or NodeId
    /// (<see cref="GatewayRemotes.IsSame"/>).</summary>
    public static GatewaySettings WithRemote(GatewaySettings settings, GatewayRemote remote) => settings with
    {
        Remotes = [.. settings.Remotes.Where(r => !GatewayRemotes.IsSame(r, remote)), remote],
    };

    /// <summary>Keeps <paramref name="remote"/> in <paramref name="store"/>'s settings as one read-modify-write in the store's own
    /// transaction (<see cref="Settings.JsonStore.Update{T}"/>), so the pairer, <c>mesh admit</c>, <c>mesh join</c> and the dashboard
    /// saving at once don't lose each other's changes.</summary>
    public static void Keep(Settings.JsonStore store, GatewayRemote remote) =>
        store.Update<Settings.OrchestratorSettings>(Settings.JsonStore.SettingsName, s =>
        {
            s.Gateway.Remotes.RemoveAll(r => GatewayRemotes.IsSame(r, remote));
            s.Gateway.Remotes.Add(remote);
        });

    /// <summary>The state row naming the peers that refused this machine's peer key (M.ORCH-T2602): written by whichever process
    /// minted at them (the dashboard's Team Wall), read by the daemon's <see cref="MeshLeases.Pairer"/>, which pairs with them again.</summary>
    public const string RefusedStateName = "mesh-refused-peers";

    /// <summary>Records that <paramref name="machine"/> refused this machine's peer key. Never throws: a store that can't be
    /// written now only delays the re-pairing to the next refusal.</summary>
    public static void NoteRefused(Settings.JsonStore store, string machine)
    {
        try
        {
            store.Update<List<string>>(RefusedStateName, names =>
            {
                if (!names.Contains(machine, StringComparer.OrdinalIgnoreCase)) names.Add(machine);
            });
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Data.Common.DbException or UnauthorizedAccessException) { }
    }

    /// <summary>The peers that refused this machine's peer key and aren't paired again yet.</summary>
    public static IReadOnlyList<string> Refused(Settings.JsonStore store) => store.Load<List<string>>(RefusedStateName);

    /// <summary>Forgets <paramref name="machine"/>'s refusal once it is paired again.</summary>
    public static void ClearRefused(Settings.JsonStore store, string machine)
    {
        try { store.Update<List<string>>(RefusedStateName, names => names.RemoveAll(n => string.Equals(n, machine, StringComparison.OrdinalIgnoreCase))); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Data.Common.DbException or UnauthorizedAccessException) { }
    }
}
