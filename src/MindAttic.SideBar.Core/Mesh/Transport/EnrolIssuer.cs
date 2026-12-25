using System.Security.Cryptography.X509Certificates;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>
/// This node as a join issuer (M.ORCH-T3780, M.ORCH-T3781): its issuer certificate, and a person's yes or no to a waiting join,
/// shared by <c>orchestrator mesh invite|approve</c> and the dashboard's pending-joins notice so both sign the same way.
/// </summary>
public static class EnrolIssuer
{
    /// <summary>This node's issuer certificate with its key: the one kept here, else one made from the mesh root on this machine,
    /// else, with <paramref name="found"/>, a new mesh founded here. Null with why when it can't issue; a kept node, or a node whose own
    /// certificate doesn't say whose it is, never can (M.ORCH-T5002).</summary>
    public static X509Certificate2? Issuer(bool found, DateTimeOffset now, out string? problem)
    {
        problem = KeptHere(EnrolWire.NodeCertFile);
        if (problem is not null) return null;
        if (MeshCa.LoadIssuer(MeshCa.IssuerKeyFile, MeshCa.IssuerCertFile) is { } issuer) return issuer;
        var root = MeshCa.LoadRoot(MeshCa.RootKeyFile, MeshCa.RootCertFile);
        if (root is null && found && !File.Exists(MeshCa.RootKeyFile)) root = MeshCa.Found(MeshCa.RootKeyFile, MeshCa.RootCertFile, now);
        if (root is null)
        {
            problem = "This machine can't issue join codes: it holds no mesh issuer or root. Run orchestrator mesh invite on an issuer node, or --found to found a mesh here.";
            return null;
        }
        using (root)
        {
            var key = NodeKeys.Create();
            issuer = MeshCa.CreateIssuer(root, key, Environment.MachineName, now);
            MeshCa.SaveIssuer(issuer, key, MeshCa.IssuerKeyFile, MeshCa.IssuerCertFile);
            return issuer;
        }
    }

    /// <summary>Why the node whose certificate is <paramref name="nodeCertFile"/> can't take the issuer role: it is kept, or it can't say.
    /// Null when it is the owner's own, or no node yet.</summary>
    public static string? KeptHere(string nodeCertFile)
    {
        if (!File.Exists(nodeCertFile)) return null;
        try
        {
            using var node = X509CertificateLoader.LoadCertificateFromFile(nodeCertFile);
            var (readable, keeper) = NodeCertificate.ReadKeeper(node);
            return !readable ? "This machine's mesh certificate doesn't say whose machine it is, so it can't issue join codes."
                : keeper is null ? null : $"This machine is {keeper}'s own, kept in the mesh as theirs, so it can't issue join codes: invite from one of the owner's machines.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            return $"This machine's mesh certificate can't be read ({nodeCertFile}), so it can't issue join codes.";
        }
    }

    /// <summary>Approves (<paramref name="approve"/>, signing its node certificate with this node's issuer for
    /// <paramref name="lifetime"/>, which the joiner then collects) or refuses the waiting join <paramref name="key"/> as this
    /// Windows user. An approved node is added to the roster this node holds (<paramref name="rosters"/>, the default file when
    /// null), and is given the roster's nodes as its peers. Exit 0 done, 1 this node can't issue, 2 the join isn't waiting; and a
    /// line fit to show saying how it went.</summary>
    public static (int Exit, string Line) Answer(Enrolment enrolment, string key, bool approve, TimeSpan lifetime, DateTimeOffset now, RosterStore? rosters = null)
    {
        if (!approve)
            return enrolment.Refuse(key, Environment.UserName) ? (0, $"Refused {key}.") : (2, $"No join {key} is waiting.");
        using var issuer = Issuer(found: false, now, out var problem);
        if (issuer is null) return (1, problem!);
        if (!File.Exists(MeshCa.RootCertFile)) return (1, $"No mesh root certificate at {MeshCa.RootCertFile}.");
        using var root = X509CertificateLoader.LoadCertificateFromFile(MeshCa.RootCertFile);
        rosters ??= new RosterStore(RosterStore.DefaultFile);
        if (rosters.Unreadable) return (1, "This machine's mesh roster can't be read, so it can't tell whose machines are already in it.");
        var held = rosters.Roster;
        var known = held ?? FirstRoster(issuer, root, now);
        var (grant, refused) = enrolment.Approve(key, issuer, [issuer], root, Peers(held, now), lifetime, Environment.UserName, now,
            join => known.KeeperConflict(join.NodeId, join.Machine, join.Keeper, now));
        if (grant is null) return (2, refused ?? "refused");
        var member = RosterMember.For(grant.Certificate, [RosterMember.Node], Environment.UserName, now);
        var kept = rosters.Offer(RevocationList.Sign(known.With(member), issuer), root, now);
        return (0, $"Approved {member.Machine}{(member.Keeper is { } keeper ? $" as {keeper}'s own machine" : "")} until {grant.Certificate.NotAfter:yyyy-MM-dd}; it collects its certificate on its next ask."
            + (kept is null ? "" : $" It isn't in the roster: {kept}."));
    }

    /// <summary>
    /// Makes the machine holding <paramref name="issuer"/> a node of its own mesh (M.ORCH-T4557), as a joiner becomes one but with
    /// no join: its node key (<see cref="NodeKeys.NodeKeyFile"/>, sealed with DPAPI), its certificate signed here for
    /// <paramref name="lifetime"/> (<see cref="EnrolWire.NodeCertFile"/>), the chain (the issuer, <see cref="EnrolWire.ChainFile"/>)
    /// and an empty peers file when there is none, then the roster with it as a node, signed by the issuer (version 1 when this
    /// machine held none). So a founded machine's Gateway links up as a node on its next start. Null with nothing done when it
    /// already holds a node certificate; else the line to show.
    /// </summary>
    public static string? BecomeNode(X509Certificate2 issuer, TimeSpan lifetime, DateTimeOffset now, RosterStore? rosters = null)
    {
        if (File.Exists(EnrolWire.NodeCertFile)) return null;
        if (!File.Exists(MeshCa.RootCertFile)) return $"Not made a node: no mesh root certificate at {MeshCa.RootCertFile}.";
        using var root = X509CertificateLoader.LoadCertificateFromFile(MeshCa.RootCertFile);
        using var key = NodeKeys.LoadOrCreate(NodeKeys.NodeKeyFile);
        using var node = NodeCertificate.Issue(issuer, new PublicKey(key), Environment.MachineName, MeshCa.MeshId(root), now, lifetime);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(EnrolWire.NodeCertFile))!);
        File.WriteAllBytes(EnrolWire.NodeCertFile, node.Export(X509ContentType.Cert));
        File.WriteAllText(EnrolWire.ChainFile, issuer.ExportCertificatePem() + "\n");
        if (!File.Exists(EnrolWire.PeersFile)) File.WriteAllText(EnrolWire.PeersFile, "[]");
        rosters ??= new RosterStore(RosterStore.DefaultFile);
        var roster = (rosters.Roster ?? FirstRoster(issuer, root, now)).With(RosterMember.For(node, [RosterMember.Node], Environment.UserName, now));
        var refused = rosters.Offer(RevocationList.Sign(roster, issuer), root, now);
        var id = NodeKeys.NodeId(node);
        return $"{Environment.MachineName} is a node of its mesh (NodeId {id[..8]}, until {node.NotAfter:yyyy-MM-dd})"
            + (refused is null ? $", in roster v{roster.Version}." : $"; its roster wasn't taken: {refused}.");
    }

    /// <summary>The machines a joiner is given as peers: this one and every node <paramref name="roster"/> still accepts.</summary>
    public static IReadOnlyList<string> Peers(RosterBody? roster, DateTimeOffset now) =>
        [.. new[] { Environment.MachineName }
            .Concat((roster?.Members ?? []).Where(m => m.Has(RosterMember.Node) && !roster!.Refuses(m.NodeId, now)).Select(m => m.Machine))
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The roster an issuer starts from when it holds none (version 0, so its first signed one is 1):
    /// <paramref name="signer"/> as issuer unless it is the root and, when this machine is a node, its node key.</summary>
    public static RosterBody FirstRoster(X509Certificate2 signer, X509Certificate2 root, DateTimeOffset now)
    {
        var members = new List<RosterMember>();
        if (!signer.RawDataMemory.Span.SequenceEqual(root.RawDataMemory.Span))
            members.Add(RosterMember.For(signer, [RosterMember.Issuer], Environment.UserName, now) with { Machine = Environment.MachineName });
        if (File.Exists(EnrolWire.NodeCertFile))
        {
            using var node = X509CertificateLoader.LoadCertificateFromFile(EnrolWire.NodeCertFile);
            members.Add(RosterMember.For(node, [RosterMember.Node], Environment.UserName, now));
        }
        return RosterBody.First(MeshCa.MeshId(root), members) with { Version = 0 };
    }
}
