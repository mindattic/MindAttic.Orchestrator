using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>One member of the mesh in the roster: its NodeId, machine name, roles (<see cref="RosterMember.Node"/>,
/// <see cref="RosterMember.Issuer"/>, <see cref="RosterMember.Rendezvous"/>), its certificate (public, base64 DER), when and by
/// whom it was added. A rotated key names the key that replaced it (<see cref="RotatedTo"/>) and is refused from
/// <see cref="RotatedUntil"/>; the replacement names the key it replaced (<see cref="PreviousNodeId"/>).
/// <see cref="Keeper"/> is the email of the member who keeps a kept node (docs/MESH_ARCHITECTURE.md section l), null for the owner's own machine.</summary>
public sealed record RosterMember(string NodeId, string Machine, IReadOnlyList<string> Roles, string Certificate, DateTimeOffset AddedAt,
    string AddedBy, string? RotatedTo = null, DateTimeOffset? RotatedUntil = null, string? PreviousNodeId = null, string? Keeper = null)
{
    public const string Node = "node", Issuer = "issuer", Rendezvous = "rendezvous";

    /// <summary>A member for <paramref name="cert"/>, named by its subject's common name and kept by the keeper the certificate names.</summary>
    public static RosterMember For(X509Certificate2 cert, IReadOnlyList<string> roles, string addedBy, DateTimeOffset now) =>
        NodeCertificate.ReadKeeper(cert) is (true, var keeper)
            ? new(NodeKeys.NodeId(cert), cert.GetNameInfo(X509NameType.SimpleName, false), roles, Convert.ToBase64String(cert.RawData), now, addedBy, Keeper: keeper)
            : throw new CryptographicException("the certificate doesn't say whose machine it is");

    /// <summary>Whether it holds <paramref name="role"/>. A kept node is a node and nothing more (M.ORCH-T5002): the issuer and
    /// rendezvous roles are never its, whatever its entry lists.</summary>
    public bool Has(string role) => (Keeper is null || role == Node) && Roles.Contains(role, StringComparer.Ordinal);

    /// <summary>Why the roster can't hold this entry, or null: a keeper has to be a member's email and the one its signed certificate
    /// names (so an issuer from before keepers, which would drop it, can't make a kept node the owner's), and a kept node has only the
    /// <see cref="Node"/> role.</summary>
    internal string? KeeperProblem()
    {
        if (Keeper is not null && !NodeCertificate.IsKeeper(Keeper)) return $"{Machine}'s keeper isn't readable";
        if (Keeper is not null && Roles.Any(r => r != Node)) return $"{Machine} is a kept node, which can't be an issuer or a rendezvous";
        try
        {
            using var cert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(Certificate));
            return NodeCertificate.ReadKeeper(cert) is (true, var named) && named == Keeper ? null : $"{Machine}'s keeper isn't the one its certificate names";
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentNullException) { return $"{Machine}'s certificate isn't readable"; }
    }
}

/// <summary>A revoked NodeId (a node or an issuer), why, when and by whom.</summary>
public sealed record RosterRevocation(string NodeId, string Reason, DateTimeOffset At, string By);

/// <summary>What a roster says: the mesh it is for, its version (which only goes up), every member, every revocation and the
/// paired client devices (<see cref="ClientRoster"/>, M.ORCH-T3912; absent in a roster that has none).</summary>
public sealed record RosterBody(string MeshId, long Version, IReadOnlyList<RosterMember> Members, IReadOnlyList<RosterRevocation> Revoked,
    IReadOnlyList<ClientDevice>? Clients = null)
{
    /// <summary>The first roster of mesh <paramref name="meshId"/>, holding <paramref name="members"/>.</summary>
    public static RosterBody First(string meshId, IEnumerable<RosterMember> members) => new(meshId, 1, [.. members], []);

    public RosterMember? Member(string nodeId) => Members.FirstOrDefault(m => m.NodeId == nodeId);

    public bool IsRevoked(string nodeId) => Revoked.Any(r => r.NodeId == nodeId);

    /// <summary>Whether <paramref name="nodeId"/> is refused at <paramref name="now"/>: revoked, a client device's key (a client
    /// never acts as a node, M.ORCH-T3912), or a rotated key past its grace.</summary>
    public bool Refuses(string nodeId, DateTimeOffset now) =>
        IsRevoked(nodeId) || this.Device(nodeId) is not null || Member(nodeId) is { RotatedUntil: { } until } && now >= until;

    /// <summary>Whether a node still accepted at <paramref name="now"/> under the name <paramref name="machine"/> is a kept node (M.ORCH-T5002).</summary>
    public bool IsKept(string machine, DateTimeOffset now) => Named(machine, now).Any(m => m.Keeper is not null);

    /// <summary>The member who keeps the node still accepted at <paramref name="now"/> under the name <paramref name="machine"/>; null
    /// for the owner's own (M.ORCH-T5006).</summary>
    public string? KeeperOf(string machine, DateTimeOffset now) => Named(machine, now).Select(m => m.Keeper).FirstOrDefault(k => k is not null);

    /// <summary>Why <paramref name="machine"/> on the key <paramref name="nodeId"/> can't join as <paramref name="keeper"/>'s (null: the
    /// owner's own), or null when it can: a machine name or key already here keeps the keeper it has until it is revoked, so no join
    /// passes for another person's machine.</summary>
    public string? KeeperConflict(string nodeId, string machine, string? keeper, DateTimeOffset now)
    {
        if (Named(machine, now).Concat(Members.Where(m => m.NodeId == nodeId)).FirstOrDefault(m => m.Keeper != keeper) is not { } other) return null;
        return $"{other.Machine} (key {other.NodeId[..Math.Min(8, other.NodeId.Length)]}) is already in the mesh as {(other.Keeper is { } k ? $"{k}'s" : "the owner's own")}; "
            + "revoke it first (orchestrator mesh revoke), or join under another name and key";
    }

    private IEnumerable<RosterMember> Named(string machine, DateTimeOffset now) =>
        Members.Where(m => string.Equals(m.Machine.Trim(), machine.Trim(), StringComparison.OrdinalIgnoreCase) && !Refuses(m.NodeId, now));

    /// <summary>The next version with <paramref name="member"/> added, or put in place of the member with its NodeId.</summary>
    public RosterBody With(RosterMember member) =>
        this with { Version = Version + 1, Members = [.. Members.Where(m => m.NodeId != member.NodeId), member] };

    /// <summary>The next version with <paramref name="nodeId"/> revoked by <paramref name="by"/>, whose own key is
    /// <paramref name="signerNodeId"/>: an issuer can't revoke itself. Null with why when it can't be.</summary>
    public (RosterBody? Roster, string? Problem) Revoke(string nodeId, string reason, string by, string signerNodeId, DateTimeOffset now)
    {
        if (nodeId == signerNodeId) return (null, "an issuer can't revoke itself; revoke it from another issuer or the root");
        if (IsRevoked(nodeId)) return (null, $"{nodeId} is already revoked");
        return (this with { Version = Version + 1, Revoked = [.. Revoked, new RosterRevocation(nodeId, reason, now, by)] }, null);
    }

    /// <summary>The members <paramref name="text"/> names: a NodeId prefix of at least 8 characters, or a machine name (its keys
    /// still accepted at <paramref name="now"/>).</summary>
    public IReadOnlyList<RosterMember> Find(string text, DateTimeOffset now)
    {
        if (text.Length >= 8 && Members.Where(m => m.NodeId.StartsWith(text, StringComparison.Ordinal)).ToList() is { Count: > 0 } byKey) return byKey;
        return Members.Where(m => string.Equals(m.Machine, text, StringComparison.OrdinalIgnoreCase) && !Refuses(m.NodeId, now)).ToList();
    }
}

/// <summary>
/// The mesh roster and revocation list (M.ORCH-T3696, docs/electron/mesh-transport.md section 5): a <see cref="RosterBody"/> as the
/// exact JSON that was signed (<see cref="Body"/>), the signer's certificate and a detached ECDSA signature over that JSON. A node
/// keeps the highest version it has accepted (<see cref="RosterStore"/>): one signed by the root, or by an issuer chaining to the
/// root that the roster it already holds lists as a non-revoked issuer (any issuer chaining to the root for its first). The
/// signature is checked over the stored bytes, so the JSON never has to be re-serialized the same way to verify.
/// </summary>
public sealed record RevocationList(string Body, string Signer, string Signature)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary><paramref name="body"/> signed by <paramref name="signer"/>, which carries its private key (an issuer or the root).</summary>
    public static RevocationList Sign(RosterBody body, X509Certificate2 signer)
    {
        var text = JsonSerializer.Serialize(body, Json);
        using var key = signer.GetECDsaPrivateKey() ?? throw new InvalidOperationException("the signer carries no ECDSA key");
        return new RevocationList(text, Convert.ToBase64String(signer.RawData),
            Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(text), HashAlgorithmName.SHA256)));
    }

    /// <summary>What the list says; null when it isn't readable.</summary>
    public RosterBody? Read()
    {
        try { return JsonSerializer.Deserialize<RosterBody>(Body, Json); }
        catch (JsonException) { return null; }
    }

    /// <summary>Why this list must not replace <paramref name="current"/> (null when none is held) on a node trusting
    /// <paramref name="root"/> at <paramref name="now"/>; null when it may. Signed by whoever, it is refused when an entry's keeper
    /// doesn't hold (<see cref="RosterMember.KeeperProblem"/>).</summary>
    public string? Check(X509Certificate2 root, RosterBody? current, DateTimeOffset now) =>
        CheckSigned(root, current, now) ?? Read()?.Members.Select(m => m.KeeperProblem()).FirstOrDefault(p => p is not null);

    private string? CheckSigned(X509Certificate2 root, RosterBody? current, DateTimeOffset now)
    {
        if (Read() is not { Members: not null, Revoked: not null } body) return "the roster isn't readable";
        if (body.MeshId != MeshCa.MeshId(root)) return "the roster is for another mesh";
        if (current is not null && body.Version <= current.Version) return $"version {body.Version} isn't newer than {current.Version}";
        return SignerProblem("roster", Encoding.UTF8.GetBytes(Body), Signer, Signature, root, current, now);
    }

    /// <summary>Why <paramref name="signature64"/> over <paramref name="signed"/> isn't the word of <paramref name="root"/> or of an
    /// issuer chaining to it that <paramref name="current"/> lists and doesn't refuse at <paramref name="now"/> (any issuer chaining to
    /// it when that is null); null when it is. <paramref name="what"/> was signed, for the line.</summary>
    internal static string? SignerProblem(string what, byte[] signed, string signer64, string signature64, X509Certificate2 root, RosterBody? current,
        DateTimeOffset now)
    {
        X509Certificate2 signer;
        try { signer = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(signer64)); }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { return $"the {what}'s signer isn't a certificate"; }
        using (signer)
        {
            using (var key = signer.GetECDsaPublicKey())
            {
                byte[] signature;
                try { signature = Convert.FromBase64String(signature64); }
                catch (FormatException) { return $"the {what}'s signature isn't valid"; }
                if (key is null || !key.VerifyData(signed, signature, HashAlgorithmName.SHA256)) return $"the {what}'s signature isn't valid";
            }
            if (signer.RawDataMemory.Span.SequenceEqual(root.RawDataMemory.Span)) return null;
            if (signer.Extensions["2.5.29.19"] is not X509BasicConstraintsExtension { CertificateAuthority: true })
                return $"the {what} isn't signed by an issuer";
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(root);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.DisableCertificateDownloads = true;
            chain.ChainPolicy.VerificationTime = now.UtcDateTime;
            if (!chain.Build(signer) || !chain.ChainElements[^1].Certificate.RawDataMemory.Span.SequenceEqual(root.RawDataMemory.Span))
                return $"the {what}'s signer doesn't chain to the mesh root";
            if (current is null) return null;
            var signerId = NodeKeys.NodeId(signer);
            if (current.Member(signerId) is not { } member || !member.Has(RosterMember.Issuer)) return $"the {what}'s signer isn't an issuer of this mesh";
            return current.Refuses(signerId, now) ? $"the {what}'s signer is revoked" : null;
        }
    }
}

/// <summary>
/// The roster this node holds (M.ORCH-T3696), in <paramref name="file"/>: it only ever takes a newer one that
/// <see cref="RevocationList.Check"/> accepts (<see cref="Offer"/>), and answers the revocation hooks of
/// <see cref="PeerValidator"/>, <see cref="RendezvousGate"/> and <see cref="LanDiscovery"/> (<see cref="Refuses"/>,
/// <see cref="Certificate"/>) from it, re-reading the file when it changes.
/// </summary>
public sealed class RosterStore(string file)
{
    /// <summary>Where this node keeps its roster.</summary>
    public static string DefaultFile => Path.Combine(NodeKeys.Dir, "roster.json");

    private readonly object gate = new();
    private (DateTime Written, RevocationList? List, RosterBody? Body) cache;

    /// <summary>The roster held, signed; null when there is none.</summary>
    public RevocationList? Signed => Current().List;

    /// <summary>What the roster held says; null when there is none.</summary>
    public RosterBody? Roster => Current().Body;

    /// <summary>Whether there is a roster here that can't be read, so nobody can tell a kept node from the owner's own. A refused first
    /// <see cref="Offer"/> leaves an empty file, which is no roster.</summary>
    public bool Unreadable => Roster is null && new FileInfo(file) is { Exists: true, Length: > 0 };

    /// <summary>Keeps <paramref name="incoming"/> when it is newer and properly signed for <paramref name="root"/>; null when
    /// kept, else why not. Two processes offering at once can't both write.</summary>
    public string? Offer(RevocationList incoming, X509Certificate2 root, DateTimeOffset now)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        for (var attempt = 0; ; attempt++)
        {
            FileStream stream;
            try { stream = new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read); }
            catch (IOException) when (attempt < 100) { Thread.Sleep(20); continue; }
            using (stream)
            {
                RevocationList? held = null;
                try { if (stream.Length > 0) held = JsonSerializer.Deserialize<RevocationList>(stream, RevocationList.Json); }
                catch (JsonException) { }
                if (incoming.Check(root, held?.Read(), now) is { } problem) return problem;
                stream.SetLength(0);
                JsonSerializer.Serialize(stream, incoming, RevocationList.Json);
                lock (gate) cache = default;
                return null;
            }
        }
    }

    /// <summary>Whether <paramref name="nodeId"/> is refused now (revoked, or a rotated key past its grace); false with no roster.</summary>
    public bool Refuses(string nodeId) => Roster?.Refuses(nodeId, DateTimeOffset.UtcNow) ?? false;

    /// <summary>A member's certificate when it is still accepted; null otherwise.</summary>
    public X509Certificate2? Certificate(string nodeId) =>
        Roster is { } roster && roster.Member(nodeId) is { } member && !roster.Refuses(nodeId, DateTimeOffset.UtcNow)
            ? X509CertificateLoader.LoadCertificate(Convert.FromBase64String(member.Certificate)) : null;

    private (DateTime Written, RevocationList? List, RosterBody? Body) Current()
    {
        lock (gate)
        {
            var written = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : DateTime.MinValue;
            if (written == cache.Written && written != DateTime.MinValue) return cache;
            RevocationList? list = null;
            try { if (written != DateTime.MinValue) list = JsonSerializer.Deserialize<RevocationList>(File.ReadAllText(file), RevocationList.Json); }
            catch (Exception ex) when (ex is JsonException or IOException) { return cache; }
            return cache = (written, list, list?.Read());
        }
    }
}
