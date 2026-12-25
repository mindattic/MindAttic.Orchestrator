using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>
/// A node's certificate (M.ORCH-T3694, docs/electron/mesh-transport.md section 3): an issuer's signature over the node's public
/// key, subject <c>CN=&lt;machine&gt;</c>, SAN URI <c>mindattic-mesh://&lt;meshId&gt;/node/&lt;NodeId&gt;</c>, EKU server and
/// client auth, key usage digital signature, not a CA, a 16-byte random serial. A node asks for a new one on the same key once
/// two thirds of its life has passed (<see cref="NeedsRenewal"/>).
/// </summary>
public static class NodeCertificate
{
    /// <summary>The SAN URI scheme.</summary>
    public const string Scheme = "mindattic-mesh";

    /// <summary>TLS server and client authentication.</summary>
    public const string ServerAuth = "1.3.6.1.5.5.7.3.1", ClientAuth = "1.3.6.1.5.5.7.3.2";

    /// <summary>How long a node certificate lasts when the caller doesn't say.</summary>
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromDays(365);

    /// <summary>The certificate <paramref name="issuer"/> (carrying its private key) signs for the node key
    /// <paramref name="nodePublicKey"/> on <paramref name="machine"/> in mesh <paramref name="meshId"/>, lasting
    /// <paramref name="lifetime"/> (<see cref="DefaultLifetime"/> when null) but never past the issuer's own. A kept node's names its
    /// <paramref name="keeper"/> (M.ORCH-T5002) in a second SAN URI, <see cref="KeeperUri"/>; null is the owner's own machine.</summary>
    public static X509Certificate2 Issue(X509Certificate2 issuer, PublicKey nodePublicKey, string machine, string meshId, DateTimeOffset now, TimeSpan? lifetime = null,
        string? keeper = null)
    {
        if (keeper is not null && !IsKeeper(keeper)) throw new ArgumentException("a keeper is a member's email", nameof(keeper));
        var subject = new X500DistinguishedNameBuilder();
        subject.AddCommonName(machine);
        var request = new CertificateRequest(subject.Build(), nodePublicKey, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ServerAuth), new Oid(ClientAuth)], false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(nodePublicKey, false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(issuer, includeKeyIdentifier: true, includeIssuerAndSerial: false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddUri(SanUri(meshId, NodeKeys.NodeId(nodePublicKey.ExportSubjectPublicKeyInfo())));
        if (keeper is not null) san.AddUri(KeeperUri(meshId, keeper));
        request.CertificateExtensions.Add(san.Build());
        var (notBefore, notAfter) = MeshCa.Within(issuer, now, lifetime ?? DefaultLifetime);
        return request.Create(issuer, notBefore, notAfter, MeshCa.Serial());
    }

    /// <summary><paramref name="cert"/> joined to the node's own <paramref name="key"/>, ready to present on a link.</summary>
    public static X509Certificate2 WithKey(X509Certificate2 cert, ECDsa key) => cert.CopyWithPrivateKey(key);

    /// <summary><paramref name="cert"/> with <paramref name="key"/> in a form TLS (SslStream and QUIC) can present (M.ORCH-T4832).
    /// Windows' SChannel refuses a key that lives only in memory ("the platform does not support ephemeral keys"), and
    /// EphemeralKeySet is exactly that, even after a PKCS#12 round trip; there the key goes to a per-user key container that is
    /// not persisted and is removed when the certificate is disposed. Elsewhere it stays in memory.</summary>
    public static X509Certificate2 ForTls(X509Certificate2 cert, ECDsa key)
    {
        using var withKey = WithKey(cert, key);
        var flags = OperatingSystem.IsWindows() ? X509KeyStorageFlags.UserKeySet : X509KeyStorageFlags.EphemeralKeySet;
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null, flags);
    }

    /// <summary>The SAN URI naming node <paramref name="nodeId"/> in mesh <paramref name="meshId"/>.</summary>
    public static Uri SanUri(string meshId, string nodeId) => new($"{Scheme}://{meshId}/node/{nodeId}");

    /// <summary>The SAN URI naming the member who keeps a kept node of mesh <paramref name="meshId"/> (M.ORCH-T5002).</summary>
    public static Uri KeeperUri(string meshId, string keeper) => new($"{Scheme}://{meshId}/keeper/{Uri.EscapeDataString(keeper)}");

    /// <summary>Whether <paramref name="text"/> is a keeper as it's kept: a member's email, normalized.</summary>
    public static bool IsKeeper(string? text) => text is { Length: > 0 and <= 254 } && text.All(char.IsAscii) && Sessions.AccountDirs.Normalize(text) == text;

    /// <summary>The mesh id and NodeId <paramref name="cert"/>'s SAN names; null when it names none.</summary>
    public static (string MeshId, string NodeId)? ReadSan(X509Certificate2 cert)
    {
        foreach (var text in SanUris(cert).Uris)
            if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Scheme
                && uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries) is ["node", var nodeId])
                return (uri.Host, nodeId);
        return null;
    }

    /// <summary>The member <paramref name="cert"/> names as its node's keeper (M.ORCH-T5002): readable with null when it names none, the
    /// owner's own machine; not readable when what it says isn't one keeper, which is never to be taken for the owner's own.</summary>
    public static (bool Readable, string? Keeper) ReadKeeper(X509Certificate2 cert)
    {
        var (whole, uris) = SanUris(cert);
        if (!whole) return (false, null);
        string? keeper = null;
        foreach (var text in uris.Where(u => u.StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase)))
        {
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return (false, null);
            var path = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (path is ["node", _]) continue;
            if (keeper is not null || path is not ["keeper", var named] || Uri.UnescapeDataString(named) is var email && !IsKeeper(email)) return (false, null);
            keeper = Uri.UnescapeDataString(named);
        }
        return (true, keeper);
    }

    /// <summary>The URIs in <paramref name="cert"/>'s SAN, and whether all of it was readable.</summary>
    private static (bool Whole, IReadOnlyList<string> Uris) SanUris(X509Certificate2 cert)
    {
        var uris = new List<string>();
        if (cert.Extensions["2.5.29.17"] is not { } extension) return (true, uris);
        try
        {
            var names = new AsnReader(extension.RawData, AsnEncodingRules.DER).ReadSequence();
            var uriTag = new Asn1Tag(TagClass.ContextSpecific, 6);
            while (names.HasData)
            {
                if (!names.PeekTag().HasSameClassAndValue(uriTag)) { names.ReadEncodedValue(); continue; }
                uris.Add(names.ReadCharacterString(UniversalTagNumber.IA5String, uriTag));
            }
            return (true, uris);
        }
        catch (AsnContentException) { return (false, uris); }
    }

    /// <summary>Whether two thirds of <paramref name="cert"/>'s life has passed at <paramref name="now"/>.</summary>
    public static bool NeedsRenewal(X509Certificate2 cert, DateTimeOffset now)
    {
        DateTimeOffset from = cert.NotBefore.ToUniversalTime(), to = cert.NotAfter.ToUniversalTime();
        return now >= from + (to - from) * 2 / 3;
    }
}
