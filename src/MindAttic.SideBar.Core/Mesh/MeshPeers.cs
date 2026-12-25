using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// What every dashboard shows about the other machines of the mesh (M.ORCH-T2567, docs/MESH_ARCHITECTURE.md f): which are lost (no
/// heartbeat for <c>MeshPeerStaleSeconds</c>), which need an update (M.ORCH-T2568), and the orphaned claims, whose lease stopped
/// being renewed, with when each returns to the queue. Read in one go on the database's clock; the dashboard calls it off its UI thread.
/// </summary>
public static class MeshPeers
{
    /// <summary>One other machine: when it was last seen (UTC), whether it is lost, and whether it speaks another protocol.</summary>
    public sealed record Peer(string Machine, int Protocol, DateTime LastSeenUtc, bool Lost, bool NeedsUpdate)
    {
        /// <summary>"LAPTOP unreachable since 14:02", "LAPTOP needs update", or null for a peer that is fine.</summary>
        public string? Label => Lost ? Unreachable(Machine, LastSeenUtc) : NeedsUpdate ? MeshCompat.NeedsUpdate(Machine) : null;
    }

    /// <summary>A claim whose holder stopped renewing it: the ticket requeues at <see cref="FreesUtc"/>.</summary>
    public sealed record Orphan(string Ticket, string Machine, int? Cli, DateTime ExpiredUtc, DateTime FreesUtc)
    {
        public string Label => $"{Ticket} orphaned on {Machine.ToUpperInvariant()}" + (Cli is { } c ? $" (CLI {c})" : "") + $", requeues {FreesUtc.ToLocalTime():HH:mm}";
    }

    /// <summary>A claim row as read: its holder and when its lease runs out.</summary>
    public sealed record Claim(string Ticket, string Machine, int? Cli, DateTime? ExpiresUtc);

    /// <summary>The mesh as a dashboard shows it.</summary>
    public sealed record Snapshot(IReadOnlyList<Peer> Peers, IReadOnlyList<Orphan> Orphans, DateTime DbNowUtc)
    {
        public Peer? Find(string machine) => Peers.FirstOrDefault(p => string.Equals(p.Machine, machine, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>"LAPTOP unreachable since 14:02" (local time).</summary>
    public static string Unreachable(string machine, DateTime sinceUtc) => $"{machine.ToUpperInvariant()} unreachable since {sinceUtc.ToLocalTime():HH:mm}";

    /// <summary>"LAPTOP cut off from the shared database since 14:02" (local time): its heartbeat stopped, but its gateway answers.</summary>
    public static string CutOff(string machine, DateTime sinceUtc) =>
        $"{machine.ToUpperInvariant()} cut off from the shared database since {sinceUtc.ToLocalTime():HH:mm}";

    /// <summary>"LAPTOP's heartbeat is late, but so is this machine's own: not marked lost".</summary>
    public static string Unsure(string machine) =>
        $"{machine.ToUpperInvariant()}'s heartbeat is late, but so is this machine's own: not marked lost";

    /// <summary>How a peer stands (M.ORCH-T2640): fine, lost (its machine is gone), cut off (it runs but can't reach the shared
    /// database), or unsure (this machine's own heartbeat is late too, so the lag may be this machine's).</summary>
    public enum Reach { Fine, Lost, CutOff, Unsure }

    /// <summary>A stale heartbeat alone can't tell a dead machine from one cut off from the shared database (Chandra-Toueg 1996): a
    /// peer is <see cref="Reach.Lost"/> only when its heartbeat is stale and its gateway doesn't answer (<paramref name="gatewayAnswers"/>
    /// false, or null when no gateway to it is paired here, so only the heartbeat speaks), <see cref="Reach.CutOff"/> when its gateway
    /// still answers, and never lost while this machine's own heartbeat is late (<paramref name="selfLate"/>, Lifeguard 2018).</summary>
    public static Reach Judge(Peer peer, bool? gatewayAnswers, bool selfLate) =>
        !peer.Lost ? Reach.Fine : selfLate ? Reach.Unsure : gatewayAnswers == true ? Reach.CutOff : Reach.Lost;

    /// <summary>Whether <paramref name="self"/>'s own heartbeat on <c>mesh_members</c> is past <paramref name="staleSeconds"/> on the
    /// database's clock: this machine's ticks are lagging, so it must not mark others lost (M.ORCH-T2640).</summary>
    public static bool SelfLate(string self, IEnumerable<MeshMembers.Member> members, DateTime nowUtc, int staleSeconds) =>
        members.FirstOrDefault(m => string.Equals(m.Machine, self, StringComparison.OrdinalIgnoreCase)) is { } me
        && MeshCompat.IsStale(me.LastSeen, nowUtc, staleSeconds);

    /// <summary>The pure part: every member but <paramref name="self"/> as a peer, and every lapsed claim (expired before
    /// <paramref name="nowUtc"/>) as an orphan freed <paramref name="graceMinutes"/> after the later of its expiry and
    /// <paramref name="recoveredUtc"/>, as <see cref="MeshClaims.Claim"/> frees it.</summary>
    public static Snapshot Build(string self, IReadOnlyList<MeshMembers.Member> members, IReadOnlyList<Claim> claims, DateTime nowUtc,
        int staleSeconds, int graceMinutes, DateTime? recoveredUtc)
    {
        var newest = MeshCompat.Newest(members, nowUtc, staleSeconds);
        var peers = members
            .Where(m => !string.Equals(m.Machine, self, StringComparison.OrdinalIgnoreCase))
            .Select(m => new Peer(m.Machine, m.Protocol, m.LastSeen, MeshCompat.IsStale(m.LastSeen, nowUtc, staleSeconds), m.Protocol < newest))
            .ToList();
        var orphans = claims
            .Where(c => c.ExpiresUtc is { } e && e < nowUtc)
            .Select(c => new Orphan(c.Ticket, c.Machine, c.Cli, c.ExpiresUtc!.Value,
                (recoveredUtc is { } r && r > c.ExpiresUtc ? r : c.ExpiresUtc.Value).AddMinutes(Math.Max(0, graceMinutes))))
            .OrderBy(o => o.FreesUtc)
            .ToList();
        return new(peers, orphans, nowUtc);
    }

    /// <summary>One way to reach a peer: the overlay it goes over and the peer as that overlay knows it.</summary>
    public sealed record Route(Term.MeshOverlayKind Via, Term.MeshOverlayPeer Peer);

    /// <summary>The ways to reach <paramref name="machine"/> under the <c>mesh.transport</c> setting <paramref name="transport"/>
    /// (M.ORCH-T3706, <see cref="Term.MeshTransportChoice"/>), in the order to try them: each selected overlay this build has
    /// (<paramref name="overlayOf"/>, <see cref="Term.MeshOverlayChoice.Of"/> by default) that knows a peer by that machine, short or
    /// host name; with <c>both</c> the transport comes before Tailscale, and an online route before an offline one.</summary>
    public static IReadOnlyList<Route> Routes(string? transport, string machine, Func<Term.MeshOverlayKind, Term.IMeshOverlay?>? overlayOf = null) =>
        [.. Term.MeshTransportChoice.Kinds(transport)
            .Select(kind => (overlayOf ?? Term.MeshOverlayChoice.Of)(kind))
            .OfType<Term.IMeshOverlay>()
            .SelectMany(o => o.Peers()
                .Where(p => string.Equals(p.Name, machine, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(p.HostName, machine, StringComparison.OrdinalIgnoreCase))
                .Take(1)
                .Select(p => new Route(o.Kind, p)))
            .OrderBy(r => r.Peer.Online ? 0 : 1)];

    /// <summary>Reads the mesh for a dashboard through <see cref="MeshConfig.Store"/>, in one <c>store.peers.read</c> on a spoke
    /// (M.ORCH-T5606), judged there by the hub's settings; null when this machine isn't in a mesh. Throws <see cref="SqlException"/>
    /// when the shared database can't be reached, <see cref="MeshStoreException"/> when a spoke's hub can't.</summary>
    public static Snapshot? Read(OrchestratorSettings settings, MeshConfig? config = null) =>
        (config ?? MeshConfig.Load()) is { } c ? MeshDatabases.AskHub(() => c.Store(settings).PeersAsync()) : null;

    /// <summary>The snapshot as <paramref name="c"/>'s machine sees it, from its <paramref name="members"/> and the claims in SQL.</summary>
    internal static Snapshot ReadSql(MeshConfig c, IReadOnlyList<MeshMembers.Member> members, int staleSeconds, int graceMinutes, int connectTimeoutSeconds)
    {
        using var connection = new SqlConnection(connectTimeoutSeconds > 0
            ? new SqlConnectionStringBuilder(c.ConnectionString) { ConnectTimeout = connectTimeoutSeconds }.ConnectionString
            : c.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ticket, holder, cli, expires FROM dbo.mesh_claims WHERE holder IS NOT NULL AND expires IS NOT NULL
                AND ticket NOT LIKE N'DUMP[_]COMMIT:%' AND ticket NOT LIKE N'SCHED[_]JOB:%';
            SELECT SYSUTCDATETIME(), (SELECT value_utc FROM dbo.mesh_state WHERE name = N'recovered_at');
            """;
        var claims = new List<Claim>();
        DateTime now;
        DateTime? recovered;
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
                claims.Add(new(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetInt32(2),
                    DateTime.SpecifyKind(reader.GetDateTime(3), DateTimeKind.Utc)));
            reader.NextResult();
            reader.Read();
            now = DateTime.SpecifyKind(reader.GetDateTime(0), DateTimeKind.Utc);
            recovered = reader.IsDBNull(1) ? null : DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc);
        }
        var utcMembers = members.Select(m => m with { LastSeen = DateTime.SpecifyKind(m.LastSeen, DateTimeKind.Utc) }).ToList();
        return Build(c.Machine, utcMembers, claims, now, staleSeconds, graceMinutes, recovered);
    }
}
