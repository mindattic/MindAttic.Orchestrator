using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary><c>POST /mesh/enrol</c>'s body (M.ORCH-T3780): the join code, who the joiner is, its certificate request and its
/// <see cref="Enrolment.JoinerMac"/>, both base64.</summary>
public sealed record EnrolSubmitBody(string? Code, string? Machine, string? User, string? Os, string? Csr, string? Mac);

/// <summary><c>POST /mesh/enrol</c>'s answer: the pending join's id, the issuer's MAC (base64) and when the prompt lapses.</summary>
public sealed record EnrolSubmitAnswer(string Id, string IssuerMac, DateTimeOffset Expires);

/// <summary><c>POST /mesh/enrol/collect</c>'s body: the join id and <see cref="Enrolment.CollectProof"/> (base64).</summary>
public sealed record EnrolCollectBody(string? Id, string? Proof);

/// <summary><c>POST /mesh/enrol/collect</c>'s answer: the join's state and, once approved, the certificate, the issuer chain and
/// root (base64 DER), the peers and the issuer's signed roster (M.ORCH-T3782).</summary>
public sealed record EnrolCollectAnswer(string State, string? Certificate = null, IReadOnlyList<string>? Chain = null, string? Root = null,
    IReadOnlyList<string>? Peers = null, RevocationList? Roster = null);

/// <summary><c>POST /mesh/rotate</c>'s answer (M.ORCH-T3791): the certificate on the new key and the issuer chain above it (base64
/// DER), and the issuer's signed roster with the rotation recorded. The body is a <see cref="RotationRequest"/>.</summary>
public sealed record EnrolRotateAnswer(string Certificate, IReadOnlyList<string> Chain, RevocationList Roster);

/// <summary>
/// Join-code enrolment over the gateway (M.ORCH-T3780, docs/electron/mesh-transport.md section 4). The issuer's gateway hands each
/// body to <c>orchestrator mesh enrol</c>, which answers through <see cref="Submit"/> and <see cref="Collect"/>; the joiner's side is
/// <see cref="EnrolClient"/>. The chain bound into the MACs is the gateway's TLS certificate as presented, so both sides hash the
/// leaf alone. The code is never logged, printed or kept; answers and problems never carry it.
/// </summary>
public static class EnrolWire
{
    /// <summary>Exit codes <c>orchestrator mesh enrol</c> answers with, which the gateway turns into HTTP statuses.</summary>
    public const int Ok = 0, Refused = 2, Waiting = 4;

    /// <summary>The JSON the wire uses: camelCase, one line.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The joiner's certificate once collected.</summary>
    public static string NodeCertFile => Path.Combine(NodeKeys.Dir, "node.cer");

    /// <summary>The issuer chain above the joiner's certificate, issuer first, as PEM.</summary>
    public static string ChainFile => Path.Combine(NodeKeys.Dir, "chain.pem");

    /// <summary>The peers the joiner was given.</summary>
    public static string PeersFile => Path.Combine(NodeKeys.Dir, "peers.json");

    private const int MaxCsr = 4096;

    /// <summary>The issuer's answer to a submit <paramref name="body"/> from <paramref name="from"/>, <paramref name="chainHash"/>
    /// being this node's presented chain: the exit code and one line of JSON (the answer, or <c>{ error }</c>).</summary>
    public static (int Exit, string Json) Submit(string body, byte[] chainHash, string from, JoinCodes codes, Enrolment enrolment, DateTimeOffset now)
    {
        if (Read<EnrolSubmitBody>(body) is not { } submit) return Error("not an enrol request");
        if (!Name(submit.Machine, 64) || !Name(submit.User, 128) || !Name(submit.Os, 128)) return Error("bad machine, user or OS");
        if (Bytes(submit.Csr, MaxCsr) is not { } csr || Bytes(submit.Mac, 64) is not { Length: 32 } mac) return Error("bad certificate request or MAC");
        var request = new JoinRequest(submit.Machine!, submit.User!, submit.Os!, from, csr, mac);
        var (join, issuerMac, problem) = enrolment.Submit(codes, submit.Code ?? "", request, chainHash, now);
        if (join is null || issuerMac is null) return Error(problem ?? "refused");
        return (Ok, JsonSerializer.Serialize(new EnrolSubmitAnswer(join.Id, Convert.ToBase64String(issuerMac), join.Expires), Json));
    }

    /// <summary>The issuer's answer to a collect <paramref name="body"/>: <see cref="Ok"/> with the grant once approved,
    /// <see cref="Waiting"/> while a person hasn't answered, <see cref="Refused"/> otherwise. The grant carries
    /// <paramref name="roster"/>, the roster this issuer holds.</summary>
    public static (int Exit, string Json) Collect(string body, Enrolment enrolment, DateTimeOffset now, RevocationList? roster = null)
    {
        if (Read<EnrolCollectBody>(body) is not { Id: { Length: >= 8 and <= 64 } id } collect || Bytes(collect.Proof, 256) is not { } proof)
            return Error("not a collect request");
        if (enrolment.Collect(id, proof, now) is not var (state, grant)) return Error("no such join");
        if (grant is null)
            return (state == PendingJoin.Pending ? Waiting : Refused, JsonSerializer.Serialize(new EnrolCollectAnswer(state), Json));
        return (Ok, JsonSerializer.Serialize(new EnrolCollectAnswer(state, Der(grant.Certificate), [.. grant.Chain.Select(Der)], Der(grant.Root),
            grant.Peers, roster), Json));
    }

    /// <summary>The grant in <paramref name="answer"/>; null when it carries none or a part isn't a certificate.</summary>
    public static JoinGrant? Grant(EnrolCollectAnswer answer)
    {
        if (answer.Certificate is null || answer.Root is null) return null;
        try
        {
            static X509Certificate2 Load(string der) => X509CertificateLoader.LoadCertificate(Convert.FromBase64String(der));
            return new JoinGrant(Load(answer.Certificate), [.. (answer.Chain ?? []).Select(Load)], Load(answer.Root), answer.Peers ?? [], answer.Roster);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { return null; }
    }

    /// <summary>Why <paramref name="grant"/> isn't a certificate for <paramref name="key"/> that the mesh's root accepts, or null.</summary>
    public static string? Check(JoinGrant grant, ECDsa key, DateTimeOffset now)
    {
        var nodeId = NodeKeys.NodeId(key);
        var check = new PeerValidator(grant.Root).Validate(grant.Certificate, grant.Chain, nodeId, now);
        return check.Ok ? null : check.Reason;
    }

    /// <summary>Keeps <paramref name="grant"/> on the joiner: its certificate, the chain, the root and the peers (all public), and its
    /// roster in <paramref name="roster"/>. Null when all were kept, else why the roster wasn't.</summary>
    public static string? Keep(JoinGrant grant, string certFile, string chainFile, string rootFile, string peersFile, RosterStore? roster = null, DateTimeOffset? now = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(certFile))!);
        File.WriteAllBytes(certFile, grant.Certificate.Export(X509ContentType.Cert));
        File.WriteAllText(chainFile, string.Concat(grant.Chain.Select(c => c.ExportCertificatePem() + "\n")));
        File.WriteAllBytes(rootFile, grant.Root.Export(X509ContentType.Cert));
        File.WriteAllText(peersFile, JsonSerializer.Serialize(grant.Peers, Json));
        if (roster is null) return null;
        return grant.Roster is null ? "the issuer sent no roster" : roster.Offer(grant.Roster, grant.Root, now ?? DateTimeOffset.UtcNow);
    }

    /// <summary>The issuer's answer to a rotate <paramref name="body"/> (M.ORCH-T3791): <see cref="KeyRotation.Approve"/> with
    /// <paramref name="issuer"/> (carrying its key) against the roster in <paramref name="store"/>, the old certificate's chain
    /// taken from this issuer and the roster's issuers; the next roster is signed and kept here, and <see cref="Ok"/> carries the
    /// grant. <see cref="Refused"/> when the request doesn't check out or the roster isn't taken.</summary>
    public static (int Exit, string Json) Rotate(string body, X509Certificate2 issuer, X509Certificate2 root, RosterStore store, TimeSpan lifetime,
        TimeSpan grace, string by, DateTimeOffset now)
    {
        if (Read<RotationRequest>(body) is not { } request || Bytes(request.OldCertificate, 4096) is null || Bytes(request.Csr, MaxCsr) is null
            || Bytes(request.Proof, 256) is null)
            return Error("not a rotation request");
        var roster = store.Roster ?? EnrolIssuer.FirstRoster(issuer, root, now);
        var issuers = roster.Members.Where(m => m.Has(RosterMember.Issuer) && !roster.Refuses(m.NodeId, now))
            .Select(m => X509CertificateLoader.LoadCertificate(Convert.FromBase64String(m.Certificate))).ToList();
        try
        {
            var (grant, problem) = KeyRotation.Approve(request, issuer, [issuer, .. issuers], root, roster, lifetime, grace, by, now);
            if (grant is null) return Error(problem ?? "refused");
            using var cert = grant.Certificate;
            var signed = RevocationList.Sign(grant.Roster, issuer);
            if (store.Offer(signed, root, now) is { } refused) return Error("the roster wasn't taken: " + refused);
            return (Ok, JsonSerializer.Serialize(new EnrolRotateAnswer(Der(cert), [Der(issuer)], signed), Json));
        }
        finally { foreach (var c in issuers) c.Dispose(); }
    }

    /// <summary>The certificate and chain in <paramref name="answer"/> once they prove a certificate for <paramref name="newKey"/>
    /// under <paramref name="root"/>; null with why otherwise. One that names another keeper than <paramref name="replaces"/>, the
    /// certificate it takes the place of, is refused: no issuer makes a member's own machine the owner's, or the owner's a member's,
    /// by rotating its key (M.ORCH-T5007).</summary>
    public static (X509Certificate2? Certificate, IReadOnlyList<X509Certificate2> Chain, string? Problem) CheckRotation(EnrolRotateAnswer answer, ECDsa newKey,
        X509Certificate2 root, DateTimeOffset now, X509Certificate2? replaces = null)
    {
        X509Certificate2 cert;
        List<X509Certificate2> chain;
        try
        {
            cert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(answer.Certificate));
            chain = [.. (answer.Chain ?? []).Select(c => X509CertificateLoader.LoadCertificate(Convert.FromBase64String(c)))];
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { return (null, [], "the issuer's certificates weren't readable"); }
        var check = new PeerValidator(root).Validate(cert, chain, NodeKeys.NodeId(newKey), now);
        var problem = !check.Ok ? check.Reason
            : replaces is not null && NodeCertificate.ReadKeeper(cert) != NodeCertificate.ReadKeeper(replaces) ? "it names another keeper than the certificate it replaces" : null;
        if (problem is null) return (cert, chain, null);
        cert.Dispose();
        foreach (var c in chain) c.Dispose();
        return (null, [], problem);
    }

    /// <summary>Puts a rotated identity in place: <paramref name="newKey"/> (sealed with DPAPI) in <paramref name="keyFile"/>,
    /// <paramref name="cert"/> in <paramref name="certFile"/> and <paramref name="chain"/> in <paramref name="chainFile"/>, the
    /// certificate and key each written beside and moved over, so a failure leaves the old pair whole.</summary>
    public static void KeepRotated(ECDsa newKey, X509Certificate2 cert, IEnumerable<X509Certificate2> chain, string keyFile, string certFile, string chainFile)
    {
        string keyNext = keyFile + ".next", certNext = certFile + ".next";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(certFile))!);
        NodeKeys.Save(newKey, keyNext);
        File.WriteAllBytes(certNext, cert.Export(X509ContentType.Cert));
        File.WriteAllText(chainFile, string.Concat(chain.Select(c => c.ExportCertificatePem() + "\n")));
        File.Move(certNext, certFile, overwrite: true);
        File.Move(keyNext, keyFile, overwrite: true);
    }

    /// <summary>The HTTP status and JSON that <c>orchestrator mesh enrol</c>'s exit code and output answer a joiner with off the
    /// gateway: on the rendezvous's mailbox and on the LAN.</summary>
    internal static (int Status, string Json) Reply(int exit, string output)
    {
        var json = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault(l => l.StartsWith('{'));
        return exit switch
        {
            Ok when json is not null => (200, json),
            Waiting when json is not null => (202, json),
            Refused => (403, json ?? """{"error":"refused"}"""),
            _ => (403, """{"error":"the issuer couldn't run the enrol step"}"""),
        };
    }

    /// <summary>The joiner's submit body for <paramref name="key"/>, its MAC bound to <paramref name="chainHash"/>, and the
    /// certificate request in it.</summary>
    internal static (EnrolSubmitBody Body, byte[] Csr) Request(string code, ECDsa key, string machine, string user, string os, byte[] chainHash)
    {
        var csr = Enrolment.CreateRequest(key, machine);
        return (new EnrolSubmitBody(code, machine, user, os, Convert.ToBase64String(csr), Convert.ToBase64String(Enrolment.JoinerMac(code, csr, chainHash))), csr);
    }

    /// <summary>The issuer's answer to a submit once its MAC proves it made <paramref name="code"/>, or why not.</summary>
    internal static (EnrolSubmitAnswer? Answer, string? Problem) Submitted(int status, string text, string code, byte[] csr, byte[] chainHash)
    {
        if (status != 200) return (null, EnrolClient.Problem(status, text));
        if (Read<EnrolSubmitAnswer>(text) is not { } answer) return (null, "the issuer's answer wasn't readable");
        byte[] issuerMac;
        try { issuerMac = Convert.FromBase64String(answer.IssuerMac); }
        catch (FormatException) { return (null, "the issuer's answer wasn't readable"); }
        return Enrolment.IssuerIsGenuine(code, csr, chainHash, issuerMac)
            ? (answer, null)
            : (null, "the issuer couldn't prove it made this code; someone may be in the middle");
    }

    /// <summary>The issuer's answer to a collect: the join's state and, once approved, the grant; or why not.</summary>
    internal static (string? State, JoinGrant? Grant, string? Problem) Collected(int status, string text)
    {
        if (Read<EnrolCollectAnswer>(text) is not { State.Length: > 0 } answer) return (null, null, EnrolClient.Problem(status, text));
        if (answer.State != PendingJoin.Approved) return (answer.State, null, null);
        return Grant(answer) is { } grant ? (answer.State, grant, null) : (answer.State, null, "the issuer's certificates weren't readable");
    }

    /// <summary>The rendezvous mailbox handle (M.ORCH-T4498) of the code whose <see cref="JoinCodes.MailboxSecret"/> is
    /// <paramref name="mailbox"/>: the joiner and the issuer each work it out, and it says nothing of the code.</summary>
    public static string Handle(string mailbox) =>
        "j" + Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes("mindattic-mesh join handle v2\n" + mailbox)))[..24].ToLowerInvariant();

    /// <summary>What the two MACs bind to on a join through the mailbox, where no TLS certificate of the issuer's stands between
    /// them: the handle. The seal under the code's key is what keeps the rendezvous out of the middle there.</summary>
    public static byte[] MailboxChainHash(string handle) => SHA256.HashData(Encoding.ASCII.GetBytes("mindattic-mesh join mailbox chain v1\n" + handle));

    /// <summary>Who sealed a mailbox body: the joiner's letters and the issuer's answers are sealed apart, so neither passes for the other.</summary>
    public const string FromJoiner = "joiner", FromIssuer = "issuer";

    /// <summary><paramref name="plain"/> sealed for the rendezvous mailbox under the code whose <see cref="JoinCodes.MailboxSecret"/> is
    /// <paramref name="mailbox"/> (AES-256-GCM, the key from HKDF over the secret, salted with the handle): nonce, tag, ciphertext.
    /// Only the code's holders can read or make one. An issuer's answer names the sealed <paramref name="letter"/> it answers in its
    /// associated data, so it opens only as the answer to that letter and can't be replayed to another (M.ORCH-T4552).</summary>
    public static byte[] Seal(string mailbox, string from, byte[] plain, byte[]? letter = null)
    {
        var handle = Handle(mailbox);
        var sealedBody = new byte[12 + 16 + plain.Length];
        RandomNumberGenerator.Fill(sealedBody.AsSpan(0, 12));
        using var aes = new AesGcm(SealKey(mailbox, handle), 16);
        aes.Encrypt(sealedBody.AsSpan(0, 12), plain, sealedBody.AsSpan(28), sealedBody.AsSpan(12, 16), Associated(from, handle, letter));
        return sealedBody;
    }

    /// <summary>The body <see cref="Seal"/> made, when <paramref name="from"/> sealed it under <paramref name="mailbox"/> (as the
    /// answer to <paramref name="letter"/>, when one is given); null otherwise.</summary>
    public static byte[]? Open(string mailbox, string from, byte[] sealedBody, byte[]? letter = null)
    {
        if (sealedBody.Length < 28) return null;
        var handle = Handle(mailbox);
        var plain = new byte[sealedBody.Length - 28];
        using var aes = new AesGcm(SealKey(mailbox, handle), 16);
        try { aes.Decrypt(sealedBody.AsSpan(0, 12), sealedBody.AsSpan(28), sealedBody.AsSpan(12, 16), plain, Associated(from, handle, letter)); }
        catch (AuthenticationTagMismatchException) { return null; }
        return plain;
    }

    private static byte[] Associated(string from, string handle, byte[]? letter) =>
        Encoding.ASCII.GetBytes(from + "\n" + handle + "\n" + (letter is null ? "" : Convert.ToHexString(SHA256.HashData(letter))));

    private static byte[] SealKey(string mailbox, string handle) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.ASCII.GetBytes(mailbox), 32, Encoding.ASCII.GetBytes(handle), Encoding.ASCII.GetBytes("mindattic-mesh join mailbox v2"));

    private static string Der(X509Certificate2 cert) => Convert.ToBase64String(cert.RawData);

    private static (int, string) Error(string why) => (Refused, JsonSerializer.Serialize(new { error = why }, Json));

    private static T? Read<T>(string body) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(body, Json); }
        catch (JsonException) { return null; }
    }

    private static bool Name(string? text, int max) => text is { Length: > 0 } t && t.Length <= max && !t.Any(char.IsControl);

    private static byte[]? Bytes(string? base64, int max)
    {
        if (base64 is not { Length: > 0 } b || b.Length > max * 4 / 3 + 4) return null;
        try { return Convert.FromBase64String(b); }
        catch (FormatException) { return null; }
    }
}

/// <summary>
/// The joiner's side of <see cref="EnrolWire"/>: reaches the issuer's gateway at <paramref name="issuer"/> over TLS with server auth
/// only (it doesn't know the root yet), remembers the certificate the gateway presented, and refuses to go on if it changes
/// between calls.
/// </summary>
public sealed class EnrolClient : IEnrolClient
{
    private readonly HttpClient http;
    private byte[]? presented;
    private bool changed;

    public EnrolClient(Uri issuer, TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = timeout,
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, cert, _, _) => Seen(cert) },
        };
        http = new HttpClient(handler) { BaseAddress = issuer, Timeout = timeout };
    }

    private bool Seen(X509Certificate? cert)
    {
        if (cert is null) return false;
        var raw = cert.GetRawCertData();
        if (presented is null) presented = raw;
        else if (!presented.AsSpan().SequenceEqual(raw)) changed = true;
        return !changed;
    }

    /// <summary>Sends <paramref name="code"/> with a request for <paramref name="key"/>, and checks the issuer's MAC: the answer, or
    /// why not. The code goes only to the issuer, inside TLS.</summary>
    public async Task<(EnrolSubmitAnswer? Answer, string? Problem)> SubmitAsync(string code, ECDsa key, string machine, string user, string os, CancellationToken ct)
    {
        using (await http.GetAsync("/health", ct).ConfigureAwait(false)) { }
        if (presented is null) return (null, "the issuer presented no certificate");
        var chainHash = SHA256.HashData(presented);
        var (body, csr) = EnrolWire.Request(code, key, machine, user, os, chainHash);
        var (status, text) = await PostAsync("/mesh/enrol", body, ct).ConfigureAwait(false);
        if (changed) return (null, "the issuer's certificate changed during the join; someone may be in the middle");
        return EnrolWire.Submitted(status, text, code, csr, chainHash);
    }

    /// <summary>Asks after join <paramref name="id"/>: its state and, once approved, the grant; or why not.</summary>
    public async Task<(string? State, JoinGrant? Grant, string? Problem)> CollectAsync(string id, ECDsa key, CancellationToken ct)
    {
        var (status, text) = await PostAsync("/mesh/enrol/collect", new EnrolCollectBody(id, Convert.ToBase64String(Enrolment.CollectProof(key, id))), ct).ConfigureAwait(false);
        if (changed) return (null, null, "the issuer's certificate changed during the join; someone may be in the middle");
        return EnrolWire.Collected(status, text);
    }

    /// <summary>Sends <paramref name="request"/>, signed by the node's current key, to the issuer's <c>/mesh/rotate</c>: its
    /// answer, or why not (M.ORCH-T3791). The answer is checked by <see cref="EnrolWire.CheckRotation"/>
    /// and its roster by the node's <see cref="RosterStore"/>, so the gateway's certificate needn't be trusted here.</summary>
    public async Task<(EnrolRotateAnswer? Answer, string? Problem)> RotateAsync(RotationRequest request, CancellationToken ct)
    {
        var (status, text) = await PostAsync("/mesh/rotate", request, ct).ConfigureAwait(false);
        if (status != 200) return (null, Problem(status, text));
        return Read<EnrolRotateAnswer>(text) is { Certificate.Length: > 0, Roster: not null } answer ? (answer, null) : (null, "the issuer's answer wasn't readable");
    }

    private async Task<(int Status, string Text)> PostAsync<T>(string path, T body, CancellationToken ct)
    {
        using var content = new StringContent(JsonSerializer.Serialize(body, EnrolWire.Json), Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(path, content, ct).ConfigureAwait(false);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    private static T? Read<T>(string text) where T : class
    {
        try { return string.IsNullOrWhiteSpace(text) ? null : JsonSerializer.Deserialize<T>(text, EnrolWire.Json); }
        catch (JsonException) { return null; }
    }

    internal static string Problem(int status, string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String)
                return $"{status}: {e.GetString()}";
        }
        catch (JsonException) { }
        return $"the issuer answered {status}";
    }

    public void Dispose() => http.Dispose();
}

/// <summary>A joiner's way to the issuer: its gateway (<see cref="EnrolClient"/>), the rendezvous's mailbox (<see cref="MailboxEnrolClient"/>)
/// or its join listener on the LAN (<see cref="LanEnrolClient"/>).</summary>
public interface IEnrolClient : IDisposable
{
    /// <summary>Sends <paramref name="code"/> with a request for <paramref name="key"/> and checks the issuer's MAC: the answer, or why not.</summary>
    Task<(EnrolSubmitAnswer? Answer, string? Problem)> SubmitAsync(string code, ECDsa key, string machine, string user, string os, CancellationToken ct);

    /// <summary>Asks after join <paramref name="id"/>: its state and, once approved, the grant; or why not.</summary>
    Task<(string? State, JoinGrant? Grant, string? Problem)> CollectAsync(string id, ECDsa key, CancellationToken ct);
}

/// <summary>
/// The joiner's side of a join through the rendezvous's mailbox (M.ORCH-T4498, docs/electron/mesh-transport.md section 4), for a
/// joiner and issuer that can't reach each other. It posts the same bodies <see cref="EnrolClient"/> sends the issuer's gateway to
/// <c>/join/{handle}</c> and <c>/join/{handle}/collect</c> on the rendezvous at <paramref name="rendezvous"/>, the handle worked out from
/// the code, each sealed under the code (<see cref="EnrolWire.Seal"/>) so the rendezvous sees neither the code nor the answer and
/// can't make one. The MACs bind to <see cref="EnrolWire.MailboxChainHash"/>, and the issuer's answers must open under the code, so
/// whoever answers holds the code. The rendezvous's own certificate isn't checked: the joiner has no root yet, and nothing it
/// carries is readable or forgeable without the code. A post the issuer hasn't answered yet (504) is sent again, the same bytes,
/// until <paramref name="patience"/> runs out.
/// </summary>
public sealed class MailboxEnrolClient : IEnrolClient
{
    private readonly HttpClient http;
    private readonly TimeSpan patience;
    private string? mailbox;

    public MailboxEnrolClient(Uri rendezvous, TimeSpan timeout, TimeSpan patience)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = timeout,
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, cert, _, _) => cert is not null },
        };
        // The rendezvous holds a post open while it waits on the issuer, so a request may take that long on top of the timeout.
        http = new HttpClient(handler) { BaseAddress = rendezvous, Timeout = timeout + TimeSpan.FromMinutes(2) };
        this.patience = patience;
    }

    public async Task<(EnrolSubmitAnswer? Answer, string? Problem)> SubmitAsync(string code, ECDsa key, string machine, string user, string os, CancellationToken ct)
    {
        if (JoinCodes.Normalize(code) is not { } normalized) return (null, "that isn't a join code");
        mailbox = JoinCodes.MailboxSecret(normalized);
        var handle = EnrolWire.Handle(mailbox);
        var chainHash = EnrolWire.MailboxChainHash(handle);
        var (body, csr) = EnrolWire.Request(normalized, key, machine, user, os, chainHash);
        var (status, text, problem) = await PostAsync($"/join/{handle}", body, ct).ConfigureAwait(false);
        return problem is not null ? (null, problem) : EnrolWire.Submitted(status, text!, normalized, csr, chainHash);
    }

    public async Task<(string? State, JoinGrant? Grant, string? Problem)> CollectAsync(string id, ECDsa key, CancellationToken ct)
    {
        if (mailbox is null) return (null, null, "nothing was submitted");
        var body = new EnrolCollectBody(id, Convert.ToBase64String(Enrolment.CollectProof(key, id)));
        var (status, text, problem) = await PostAsync($"/join/{EnrolWire.Handle(mailbox)}/collect", body, ct).ConfigureAwait(false);
        return problem is not null ? (null, null, problem) : EnrolWire.Collected(status, text!);
    }

    /// <summary>Posts <paramref name="body"/> sealed and waits for the issuer's answer: its status and opened text, or why there's none.</summary>
    private async Task<(int Status, string? Text, string? Problem)> PostAsync<T>(string path, T body, CancellationToken ct)
    {
        var sealedBody = EnrolWire.Seal(mailbox!, EnrolWire.FromJoiner, JsonSerializer.SerializeToUtf8Bytes(body, EnrolWire.Json));
        var deadline = DateTimeOffset.UtcNow + patience;
        while (true)
        {
            using var content = new ByteArrayContent(sealedBody);
            content.Headers.ContentType = new("application/octet-stream");
            using var response = await http.PostAsync(path, content, ct).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var reply = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (status == 504)
            {
                if (DateTimeOffset.UtcNow >= deadline) return (status, null, "the issuer didn't take the join from the rendezvous; is its gateway running with the code live?");
                continue;
            }
            if (status == 429) return (status, null, "the rendezvous is limiting join attempts from this address; try again within the hour");
            if (status is 404 or 413 or 503 or 401) return (status, null, $"the rendezvous refused the join ({status})");
            if (EnrolWire.Open(mailbox!, EnrolWire.FromIssuer, reply, sealedBody) is not { } plain)
                return (status, null, "the answer through the rendezvous wasn't sealed with this code; someone may be in the middle");
            return (status, Encoding.UTF8.GetString(plain), null);
        }
    }

    public void Dispose() => http.Dispose();
}
