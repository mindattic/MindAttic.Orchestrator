using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>What the owner's deploy tells the keepers of kept nodes (M.ORCH-T5007): a build of a core app is out. It names the version
/// people see and the full commit, which is what gets installed; it carries no build.</summary>
public sealed record UpdateNotice(string MeshId, string App, string Version, string Commit, DateTimeOffset At)
{
    private static readonly Regex Sha = new(@"^[0-9a-f]{40}\z");

    /// <summary>Why it can't be offered to anyone, or null: it has to name a core app, a full commit and a version fit to show.</summary>
    internal string? Problem() =>
        App is null || MeshBuildReport.CoreApp(App) != App || !MeshBuildReport.IsCoreApp(App) ? "it names no core app"
        : Commit is null || !Sha.IsMatch(Commit) ? "it doesn't name a full commit"
        : string.IsNullOrWhiteSpace(Version) || Version.Length > 64 || Version.Any(char.IsControl) ? "it names no version"
        : null;
}

/// <summary>
/// An <see cref="UpdateNotice"/> as the exact JSON that was signed, the signer's certificate and its signature (M.ORCH-T5007). It holds
/// when the mesh root, or an issuer the roster lists and doesn't refuse, signed it: the same authority a build over the deploy channel
/// needs. What is signed starts with <see cref="Domain"/>, so no roster's signature passes for a notice's, nor the other way round.
/// </summary>
public sealed record SignedUpdateNotice(string Body, string Signer, string Signature)
{
    private const string Domain = "mindattic-mesh update notice v1\n";

    private static byte[] Signed(string body) => Encoding.UTF8.GetBytes(Domain + body);

    /// <summary><paramref name="notice"/> signed by <paramref name="signer"/>, which carries its private key (an issuer or the root).</summary>
    public static SignedUpdateNotice Sign(UpdateNotice notice, X509Certificate2 signer)
    {
        if (notice.Problem() is { } problem) throw new ArgumentException($"The update notice can't be signed: {problem}.", nameof(notice));
        var body = JsonSerializer.Serialize(notice, RevocationList.Json);
        using var key = signer.GetECDsaPrivateKey() ?? throw new InvalidOperationException("the signer carries no ECDSA key");
        return new(body, Convert.ToBase64String(signer.RawData), Convert.ToBase64String(key.SignData(Signed(body), HashAlgorithmName.SHA256)));
    }

    /// <summary>What it says; null when it isn't readable.</summary>
    public UpdateNotice? Read()
    {
        try { return Body is null ? null : JsonSerializer.Deserialize<UpdateNotice>(Body, RevocationList.Json); }
        catch (JsonException) { return null; }
    }

    /// <summary>Why it doesn't hold at <paramref name="now"/> on a node trusting <paramref name="root"/> and holding
    /// <paramref name="roster"/>, or null when it does. With no roster nobody can say who the issuers are, so nothing holds.</summary>
    public string? Check(X509Certificate2 root, RosterBody? roster, DateTimeOffset now)
    {
        if (Read() is not { } notice || Signer is null || Signature is null) return "the update notice isn't readable";
        if (notice.Problem() is { } problem) return $"the update notice is refused: {problem}";
        if (notice.MeshId != MeshCa.MeshId(root)) return "the update notice is for another mesh";
        return roster is null ? "there is no roster to check the update notice's signer against"
            : RevocationList.SignerProblem("update notice", Signed(Body), Signer, Signature, root, roster, now);
    }

    /// <summary>The name of the machine whose issuer signed it, as its certificate has it.</summary>
    public string SignedBy()
    {
        try
        {
            using var cert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(Signer));
            return cert.GetNameInfo(X509NameType.SimpleName, false);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentNullException) { return ""; }
    }
}

/// <summary>
/// The newest update notice of each core app this node holds (M.ORCH-T5007), in <paramref name="file"/>. <c>mesh deploy</c> signs them on
/// an issuer, roster gossip carries them from node to node (<see cref="RosterGossip"/>), and a kept node's keeper is asked about them
/// (<see cref="MemberUpdates"/>). Each is checked when it is taken and again whenever it is read, so one whose signer has been revoked
/// since counts for nothing.
/// </summary>
public sealed class UpdateNotices(string file, RosterStore roster, X509Certificate2 root)
{
    /// <summary><see cref="Offer"/>'s answer to a notice no newer than the one held, which is nothing to log.</summary>
    public const string OlderThanHeld = "the update notice isn't newer than the one held";

    /// <summary>Where this node keeps them.</summary>
    public static string DefaultFile => Path.Combine(NodeKeys.Dir, "updates.json");

    /// <summary>This node's; null when it isn't in a mesh with a root.</summary>
    public static UpdateNotices? Here()
    {
        try { return new(DefaultFile, new RosterStore(RosterStore.DefaultFile), X509CertificateLoader.LoadCertificateFromFile(MeshCa.RootCertFile)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { return null; }
    }

    /// <summary>When the file last changed, for whoever passes them on.</summary>
    public DateTime Stamp => File.GetLastWriteTimeUtc(file);

    /// <summary>The mesh they are for.</summary>
    public string MeshId => MeshCa.MeshId(root);

    /// <summary>The ones that hold at <paramref name="now"/>, as they were signed.</summary>
    public IReadOnlyList<SignedUpdateNotice> Holding(DateTimeOffset now) => Valid(MeshStateFile.Read<List<SignedUpdateNotice>>(file), now);

    /// <summary>The one that holds for <paramref name="app"/> at <paramref name="now"/>, and the machine that signed it.</summary>
    public (UpdateNotice Notice, string SignedBy)? For(string app, DateTimeOffset now) =>
        Holding(now).FirstOrDefault(n => n.Read()!.App == app) is { } held ? (held.Read()!, held.SignedBy()) : null;

    /// <summary>Keeps <paramref name="incoming"/> when it holds and is newer than its app's; null when kept, else why not.</summary>
    public string? Offer(SignedUpdateNotice incoming, DateTimeOffset now)
    {
        if (incoming.Check(root, roster.Roster, now) is { } problem) return problem;
        var notice = incoming.Read()!;
        // Read first without the lock: every hello repeats the notices, and nearly all are held already.
        if (For(notice.App, now) is { } known && known.Notice.At >= notice.At) return OlderThanHeld;
        string? refused = null;
        MeshStateFile.Update<List<SignedUpdateNotice>>(file, held =>
        {
            var valid = Valid(held, now);
            if (valid.Any(n => n.Read() is { } h && h.App == notice.App && h.At >= notice.At))
            {
                refused = OlderThanHeld;
                return null;
            }
            return [.. valid.Where(n => n.Read()!.App != notice.App), incoming];
        });
        return refused;
    }

    private List<SignedUpdateNotice> Valid(List<SignedUpdateNotice>? held, DateTimeOffset now) =>
        [.. (held ?? []).Where(n => n is not null && n.Check(root, roster.Roster, now) is null)];
}

/// <summary>A small JSON file two processes may write: one writer at a time behind a lock file, and renamed into place, so a reader
/// never sees half of it.</summary>
internal static class MeshStateFile
{
    /// <summary>What <paramref name="file"/> holds; null when it isn't there or can't be read.</summary>
    internal static T? Read<T>(string file) where T : class
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<T>(stream, RevocationList.Json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>Writes what <paramref name="change"/> makes of what is there; null from it writes nothing. Throws
    /// <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the file can't be written.</summary>
    internal static void Update<T>(string file, Func<T?, T?> change) where T : class
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        using var held = Retry(() => new FileStream(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        if (change(Read<T>(file)) is not { } next) return;
        var draft = file + ".next";
        File.WriteAllText(draft, JsonSerializer.Serialize(next, RevocationList.Json));
        Retry(() => { File.Move(draft, file, overwrite: true); return true; });
    }

    private static T Retry<T>(Func<T> work)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return work(); }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 100) { Thread.Sleep(20); }
        }
    }
}
