using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>What a joining node sends with its code: who it is (shown on the approval prompt), its certificate request, and
/// <see cref="Enrolment.JoinerMac"/> binding both to the code and to the issuer chain it was shown.</summary>
public sealed record JoinRequest(string Machine, string User, string Os, string Source, byte[] Csr, byte[] Mac);

/// <summary>A join waiting on a person: <see cref="Id"/> is the first 8 characters of the joiner's NodeId, which the prompt shows
/// beside its machine, Windows user, OS and address. <see cref="State"/> is pending, approved or refused; an approved one carries
/// what the joiner collects (<see cref="Enrolment.Collect"/>): the certificate issued, the issuer chain and root (public, base64
/// DER) and the peers. Whose machine it is comes from the code (<see cref="Owners"/>, or the member's email in <see cref="Keeper"/>,
/// M.ORCH-T5002), never from the joiner; one saying neither can't be approved.</summary>
public sealed record PendingJoin(string Id, string NodeId, string Machine, string User, string Os, string Source, string Csr,
    DateTimeOffset Expires, string State = PendingJoin.Pending, string? Certificate = null, string? Approver = null,
    IReadOnlyList<string>? Chain = null, string? Root = null, IReadOnlyList<string>? Peers = null, bool Owners = false, string? Keeper = null)
{
    public const string Pending = "pending", Approved = "approved", Refused = "refused";

    /// <summary>Whether it says whose machine it is: the owner's own, or one member's.</summary>
    internal bool SaysWhose => Owners ? Keeper is null : NodeCertificate.IsKeeper(Keeper);

    /// <summary>The one line an approval prompt shows: whose machine first, as the rest is what the joiner says of itself.</summary>
    public string Describe() =>
        $"{(!SaysWhose ? "Not known whose machine" : Keeper is null ? "Your own machine" : $"Member {Keeper}'s machine")}: {Machine} ({User}, {Os}) from {Source}, key {Id}";
}

/// <summary>What the joiner receives once approved: its certificate, the issuer chain above it (issuer first), the mesh root and
/// the members it can reach; collected over the wire, also the issuer's signed roster.</summary>
public sealed record JoinGrant(X509Certificate2 Certificate, IReadOnlyList<X509Certificate2> Chain, X509Certificate2 Root, IReadOnlyList<string> Peers,
    RevocationList? Roster = null);

/// <summary>
/// Joining the mesh with a code (M.ORCH-T3695, docs/electron/mesh-transport.md section 4). The joiner makes a certificate request
/// on its own key (<see cref="CreateRequest"/>) and sends it with <see cref="JoinerMac"/>; the issuer redeems the code, checks the
/// request and the MAC, and holds a <see cref="PendingJoin"/> answered with <see cref="IssuerMac"/>, which proves to the joiner the
/// chain it saw belongs to whoever made the code. Nothing is issued until a person approves it (<see cref="Approve"/>), and a prompt
/// not answered while the code would still have been live is refused. Pending joins are kept in <paramref name="file"/>.
/// </summary>
public sealed class Enrolment(string file)
{
    /// <summary>Where this node keeps the joins waiting on approval.</summary>
    public static string DefaultFile => Path.Combine(NodeKeys.Dir, "join-requests.json");

    private static readonly byte[] Info = "mindattic-mesh join v1"u8.ToArray();

    /// <summary>A PKCS#10 request for <paramref name="key"/>, subject <c>CN=&lt;machine&gt;</c>, signed by the key.</summary>
    public static byte[] CreateRequest(ECDsa key, string machine)
    {
        var subject = new X500DistinguishedNameBuilder();
        subject.AddCommonName(machine);
        return new CertificateRequest(subject.Build(), key, HashAlgorithmName.SHA256).CreateSigningRequest();
    }

    /// <summary>SHA-256 over the issuer's chain as presented, leaf first.</summary>
    public static byte[] ChainHash(IEnumerable<X509Certificate2> chain)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var cert in chain) hash.AppendData(cert.RawData);
        return hash.GetHashAndReset();
    }

    /// <summary>The joiner's proof that it holds <paramref name="code"/> and saw <paramref name="chainHash"/>.</summary>
    public static byte[] JoinerMac(string code, byte[] csr, byte[] chainHash) => Mac(code, "joiner", csr, chainHash);

    /// <summary>The issuer's answer: proof the chain belongs to whoever made <paramref name="code"/>.</summary>
    public static byte[] IssuerMac(string code, byte[] csr, byte[] chainHash) => Mac(code, "issuer", csr, chainHash);

    private static byte[] Mac(string code, string role, byte[] csr, byte[] chainHash)
    {
        var normalized = JoinCodes.Normalize(code) ?? throw new ArgumentException("not a join code", nameof(code));
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(normalized), 32, salt: Info, info: Info);
        byte[] message = [.. Encoding.ASCII.GetBytes(role), .. SHA256.HashData(csr), .. chainHash];
        try { return HMACSHA256.HashData(key, message); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>The joiner's check of the issuer's answer.</summary>
    public static bool IssuerIsGenuine(string code, byte[] csr, byte[] chainHash, byte[] issuerMac) =>
        CryptographicOperations.FixedTimeEquals(IssuerMac(code, csr, chainHash), issuerMac);

    /// <summary>The issuer's side of a join: redeems <paramref name="code"/> in <paramref name="codes"/>, checks the request's
    /// signature and MAC against <paramref name="chainHash"/> (the chain this node presented), and holds it for approval. Returns
    /// the pending join and the issuer's MAC, or why it was refused.</summary>
    public (PendingJoin? Join, byte[]? IssuerMac, string? Problem) Submit(JoinCodes codes, string code, JoinRequest request, byte[] chainHash, DateTimeOffset now)
    {
        var (result, expires, owners, keeper) = codes.Redeem(code, now);
        if (result != JoinRedeem.Ok) return (null, null, result == JoinRedeem.Expired ? "the join code has expired" : "the join code isn't valid");
        if (!CryptographicOperations.FixedTimeEquals(JoinerMac(code, request.Csr, chainHash), request.Mac))
            return (null, null, "the request doesn't match the code and this node's certificate");
        CertificateRequest csr;
        try { csr = CertificateRequest.LoadSigningRequest(request.Csr, HashAlgorithmName.SHA256); }
        catch (CryptographicException) { return (null, null, "the certificate request isn't valid"); }
        var nodeId = NodeKeys.NodeId(csr.PublicKey.ExportSubjectPublicKeyInfo());
        var join = new PendingJoin(nodeId[..8], nodeId, request.Machine, request.User, request.Os, request.Source,
            Convert.ToBase64String(request.Csr), expires, Owners: owners, Keeper: keeper);
        if (!join.SaysWhose) return (null, null, "the join code doesn't say whose machine it is for; ask for a new one");
        // A join a person may be looking at can't turn into another person's under the same key.
        var taken = Update(joins =>
        {
            if (joins.Any(j => j.Id == join.Id && j.State == PendingJoin.Pending && j.Expires > now && (j.Owners != owners || j.Keeper != keeper))) return false;
            joins.RemoveAll(j => j.Id == join.Id);
            joins.Add(join);
            return true;
        });
        return taken ? (join, IssuerMac(code, request.Csr, chainHash), null) : (null, null, "this key is already waiting to join as someone else's machine");
    }

    /// <summary>The joins still waiting on a person at <paramref name="now"/>.</summary>
    public IReadOnlyList<PendingJoin> Waiting(DateTimeOffset now) =>
        Update(joins => joins.Where(j => j.State == PendingJoin.Pending && j.Expires > now).ToList());

    /// <summary>The join <paramref name="id"/> (a NodeId prefix of at least 8 characters), whatever its state.</summary>
    public PendingJoin? Find(string id) => id.Length < 8 ? null : Update(joins => joins.FirstOrDefault(j => j.NodeId.StartsWith(id, StringComparison.Ordinal)));

    /// <summary>A person's yes: signs the joiner's certificate with <paramref name="issuer"/> (carrying its key) for
    /// <paramref name="lifetime"/>, records who approved it, and returns what the joiner receives. Refused when the join isn't
    /// pending, its code's lifetime has passed, it doesn't say whose machine it is, or <paramref name="conflict"/> says why it can't
    /// join. The certificate names the keeper the code was made for (M.ORCH-T5002).</summary>
    public (JoinGrant? Grant, string? Problem) Approve(string id, X509Certificate2 issuer, IReadOnlyList<X509Certificate2> chain, X509Certificate2 root,
        IReadOnlyList<string> peers, TimeSpan lifetime, string approver, DateTimeOffset now, Func<PendingJoin, string?>? conflict = null) => Update<(JoinGrant?, string?)>(joins =>
    {
        var index = joins.FindIndex(j => j.Id == id || j.NodeId == id);
        if (index < 0) return (null, $"no join {id} is waiting");
        var join = joins[index];
        if (join.State != PendingJoin.Pending) return (null, $"join {id} is already {join.State}");
        if (join.Expires <= now)
        {
            joins[index] = join with { State = PendingJoin.Refused };
            return (null, $"join {id} wasn't approved in time; issue a new code");
        }
        if (!join.SaysWhose) return (null, $"join {id} doesn't say whose machine it is; issue a new code");
        if (join.Keeper is not null && !Settings.GatewayRemotes.IsValidName(join.Machine)) return (null, $"join {id} gives no machine name");
        if (conflict?.Invoke(join) is { } why) return (null, why);
        var csr = CertificateRequest.LoadSigningRequest(Convert.FromBase64String(join.Csr), HashAlgorithmName.SHA256);
        var cert = NodeCertificate.Issue(issuer, csr.PublicKey, join.Machine, MeshCa.MeshId(root), now, lifetime, join.Keeper);
        joins[index] = join with
        {
            State = PendingJoin.Approved, Certificate = Convert.ToBase64String(cert.RawData), Approver = approver,
            Chain = [.. chain.Select(c => Convert.ToBase64String(c.RawData))], Root = Convert.ToBase64String(root.RawData), Peers = [.. peers],
        };
        return (new JoinGrant(cert, chain, root, peers), null);
    });

    /// <summary>The joiner's proof, when it collects its grant, that it holds the key its request was for.</summary>
    public static byte[] CollectProof(ECDsa key, string id) => key.SignData(CollectMessage(id), HashAlgorithmName.SHA256);

    private static byte[] CollectMessage(string id) => Encoding.UTF8.GetBytes("mindattic-mesh collect v1\n" + id);

    /// <summary>The joiner asking after join <paramref name="id"/> with <paramref name="proof"/> (<see cref="CollectProof"/>): its
    /// state and, once approved, the grant. A join past its code's lifetime still unanswered reads as refused. Null when there is
    /// no such join or the proof isn't from the key it asked for, which are told apart from nothing.</summary>
    public (string State, JoinGrant? Grant)? Collect(string id, byte[] proof, DateTimeOffset now)
    {
        if (Find(id) is not { } join || join.Id != id && join.NodeId != id) return null;
        byte[] csrBytes = Convert.FromBase64String(join.Csr);
        using (var key = CertificateRequest.LoadSigningRequest(csrBytes, HashAlgorithmName.SHA256).PublicKey.GetECDsaPublicKey())
            if (key is null || !key.VerifyData(CollectMessage(id), proof, HashAlgorithmName.SHA256)) return null;
        if (join.State == PendingJoin.Pending) return (join.Expires > now ? PendingJoin.Pending : PendingJoin.Refused, null);
        if (join.State != PendingJoin.Approved || join.Certificate is null || join.Root is null) return (join.State, null);
        static X509Certificate2 Load(string der) => X509CertificateLoader.LoadCertificate(Convert.FromBase64String(der));
        return (join.State, new JoinGrant(Load(join.Certificate), [.. (join.Chain ?? []).Select(Load)], Load(join.Root), join.Peers ?? []));
    }

    /// <summary>A person's no.</summary>
    public bool Refuse(string id, string approver) => Update(joins =>
    {
        var index = joins.FindIndex(j => (j.Id == id || j.NodeId == id) && j.State == PendingJoin.Pending);
        if (index < 0) return false;
        joins[index] = joins[index] with { State = PendingJoin.Refused, Approver = approver };
        return true;
    });

    private T Update<T>(Func<List<PendingJoin>, T> change) => LockedJson.Update(file, change);
}
