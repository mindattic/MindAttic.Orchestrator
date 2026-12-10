using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MindAttic.Orchestrator.Platform.Secrets;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>
/// The mesh's own certificate authority (M.ORCH-T3694, docs/electron/mesh-transport.md section 3), in two signing levels: the
/// mesh root, made once on the founding node, signs issuer certificates; an issuer (an owner node) signs node certificates
/// (<see cref="NodeCertificate"/>). Peers trust the root and nothing else, never the Windows trust store. The root's key is
/// sealed on the founding node with DPAPI machine scope (<see cref="RootKeyFile"/>) and leaves it only through
/// <see cref="ExportRoot"/>, which an explicit owner command calls.
/// </summary>
public static class MeshCa
{
    /// <summary>How long the root and an issuer certificate last.</summary>
    public static readonly TimeSpan RootLifetime = TimeSpan.FromDays(3650), IssuerLifetime = TimeSpan.FromDays(365);

    /// <summary>PBKDF2 rounds for the passphrase-encrypted root export.</summary>
    public const int ExportIterations = 600_000;

    /// <summary>The founding node's sealed root key.</summary>
    public static string RootKeyFile => Path.Combine(NodeKeys.Dir, "root.key.dpapi");

    /// <summary>The root certificate (public half) every node trusts.</summary>
    public static string RootCertFile => Path.Combine(NodeKeys.Dir, "root.cer");

    /// <summary>This node's issuer key, sealed for the current Windows user like the node key (M.ORCH-T3780).</summary>
    public static string IssuerKeyFile => Path.Combine(NodeKeys.Dir, "issuer.key.dpapi");

    /// <summary>This node's issuer certificate (public half).</summary>
    public static string IssuerCertFile => Path.Combine(NodeKeys.Dir, "issuer.cer");

    /// <summary>Keeps <paramref name="issuer"/> as this node's issuer: its <paramref name="key"/> sealed in <paramref name="keyFile"/>
    /// with DPAPI, the certificate in <paramref name="certFile"/>.</summary>
    public static void SaveIssuer(X509Certificate2 issuer, ECDsa key, string keyFile, string certFile)
    {
        NodeKeys.Save(key, keyFile);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(certFile))!);
        File.WriteAllBytes(certFile, issuer.Export(X509ContentType.Cert));
    }

    /// <summary>This node's issuer certificate joined to its key; null when it isn't an issuer.</summary>
    public static X509Certificate2? LoadIssuer(string keyFile, string certFile) => LoadWithKey(keyFile, certFile, SecretScope.CurrentUser);

    /// <summary>The root certificate joined to its key on the founding node; null anywhere else.</summary>
    public static X509Certificate2? LoadRoot(string keyFile, string certFile) => LoadWithKey(keyFile, certFile, SecretScope.Machine);

    private static X509Certificate2? LoadWithKey(string keyFile, string certFile, SecretScope scope)
    {
        if (!File.Exists(certFile)) return null;
        var key = NodeKeys.Load(keyFile, scope);
        if (key is null) return null;
        using var cert = X509CertificateLoader.LoadCertificateFromFile(certFile);
        return cert.CopyWithPrivateKey(key);
    }

    /// <summary>Founds a mesh on this machine:a new root key sealed with DPAPI machine scope in <paramref name="keyFile"/> and its
    /// self-signed root certificate written to <paramref name="certFile"/>. Returns the root certificate with its private key.</summary>
    public static X509Certificate2 Found(string keyFile, string certFile, DateTimeOffset now)
    {
        if (File.Exists(keyFile)) throw new InvalidOperationException($"A mesh root key already exists at {keyFile}.");
        using var key = NodeKeys.Create();
        var root = CreateRoot(key, now);
        NodeKeys.Save(key, keyFile, SecretScope.Machine);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(certFile))!);
        File.WriteAllBytes(certFile, root.Export(X509ContentType.Cert));
        return root;
    }

    /// <summary>A self-signed root certificate for <paramref name="rootKey"/>, carrying the key.</summary>
    public static X509Certificate2 CreateRoot(ECDsa rootKey, DateTimeOffset now)
    {
        var request = new CertificateRequest("CN=MindAttic Mesh Root, O=MindAttic", rootKey, HashAlgorithmName.SHA256);
        AddCaExtensions(request, pathLength: 1);
        return request.CreateSelfSigned(now.AddMinutes(-5), now + RootLifetime);
    }

    /// <summary>An issuer certificate for <paramref name="issuerKey"/> on <paramref name="machine"/>, signed by <paramref name="root"/>
    /// (which must carry its private key), carrying the issuer key so it can sign node certificates.</summary>
    public static X509Certificate2 CreateIssuer(X509Certificate2 root, ECDsa issuerKey, string machine, DateTimeOffset now)
    {
        var request = new CertificateRequest($"CN={machine}, OU=Issuer, O=MindAttic", issuerKey, HashAlgorithmName.SHA256);
        AddCaExtensions(request, pathLength: 0);
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(root, includeKeyIdentifier: true, includeIssuerAndSerial: false));
        var (notBefore, notAfter) = Within(root, now, IssuerLifetime);
        using var cert = request.Create(root, notBefore, notAfter, Serial());
        return cert.CopyWithPrivateKey(issuerKey);
    }

    /// <summary>The mesh's id: the first 16 hex characters of SHA-256 over the root's SubjectPublicKeyInfo, so two meshes never
    /// accept each other's nodes.</summary>
    public static string MeshId(X509Certificate2 root) =>
        Convert.ToHexStringLower(SHA256.HashData(root.PublicKey.ExportSubjectPublicKeyInfo()))[..16];

    /// <summary>The root key as a passphrase-encrypted PKCS#8 export (AES-256, PBKDF2-SHA256, <see cref="ExportIterations"/>
    /// rounds) for the owner to keep off the machines. Only an explicit owner command calls this.</summary>
    public static byte[] ExportRoot(ECDsa rootKey, ReadOnlySpan<char> passphrase) =>
        rootKey.ExportEncryptedPkcs8PrivateKey(passphrase, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, ExportIterations));

    /// <summary>A root key back from <see cref="ExportRoot"/>; a wrong passphrase throws.</summary>
    public static ECDsa ImportRoot(ReadOnlySpan<byte> export, ReadOnlySpan<char> passphrase)
    {
        var key = ECDsa.Create();
        key.ImportEncryptedPkcs8PrivateKey(passphrase, export, out _);
        return key;
    }

    /// <summary>16 random bytes, positive as a DER integer.</summary>
    internal static byte[] Serial()
    {
        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        if (serial[0] == 0) serial[0] = 1;
        return serial;
    }

    /// <summary>A validity of <paramref name="lifetime"/> from <paramref name="now"/>, kept inside <paramref name="issuer"/>'s own.</summary>
    internal static (DateTimeOffset NotBefore, DateTimeOffset NotAfter) Within(X509Certificate2 issuer, DateTimeOffset now, TimeSpan lifetime)
    {
        DateTimeOffset issuerFrom = issuer.NotBefore.ToUniversalTime(), issuerTo = issuer.NotAfter.ToUniversalTime();
        var notBefore = now.AddMinutes(-5) < issuerFrom ? issuerFrom : now.AddMinutes(-5);
        var notAfter = now + lifetime > issuerTo ? issuerTo : now + lifetime;
        return (notBefore, notAfter);
    }

    private static void AddCaExtensions(CertificateRequest request, int pathLength)
    {
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: true, pathLength, critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
    }
}
