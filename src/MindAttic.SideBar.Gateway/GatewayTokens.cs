using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Gateway;

/// <summary>What a token lets its holder do: <see cref="Watch"/> sees a session, <see cref="Interact"/> also types into it.</summary>
internal static class GatewayScopes
{
    public const string Watch = TermGatewayTokens.Watch;
    public const string Interact = TermGatewayTokens.Interact;
    public const string Peer = TermGatewayTokens.Peer;

    /// <summary>A link's with a member's own machine on it (M.ORCH-T5004): what it reaches is <see cref="MemberNodes"/>'.</summary>
    public const string MemberNode = TermGatewayTokens.MemberNode;

    public static bool IsValid(string? scope) => TermGatewayTokens.IsScope(scope);

    /// <summary>Whether someone may ask for a <paramref name="scope"/> token: any but <see cref="MemberNode"/>, which only a link gives.</summary>
    public static bool MayAskFor(string? scope) => IsValid(scope) && !string.Equals(scope, MemberNode, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a <paramref name="scope"/> token may type and start CLIs: interact, or a mesh peer's (M.ORCH-T2556).</summary>
    public static bool CanInteract(string? scope) => scope is Interact or Peer;

    /// <summary>The most a <paramref name="scope"/> token gives by itself: nothing for <see cref="MemberNode"/>, which only
    /// <c>GatewayApp.AccessOf</c> judges.</summary>
    public static GatewayAccess ToAccess(string scope) =>
        scope == MemberNode ? GatewayAccess.None : CanInteract(scope) ? GatewayAccess.Interact : GatewayAccess.Watch;
}

/// <summary>A validated token's holder.</summary>
/// <param name="Peer">The mesh peer a peer token was minted for (M.ORCH-T2591): every request checks its key is still live.</param>
internal sealed record GatewayPrincipal(string Subject, string Scope, DateTime ExpiresUtc, string? Peer = null);

/// <summary>
/// Short-lived bearer tokens (M.ORCH-T933): <c>v1.&lt;payload&gt;.&lt;signature&gt;</c>, both base64url, the payload a small JSON
/// object (subject, scope, issued, expires, a random id) and the signature its HMAC-SHA256 under the gateway's signing key
/// (<see cref="GatewayKeys"/>). The format itself is <see cref="TermGatewayTokens"/>, shared with <c>orchestrator gateway token</c>
/// (M.ORCH-T934), which mints a member's token on the owner's machine. Stateless: a token is good until it expires, at most
/// <see cref="GatewayOptions.MaxTokenMinutes"/> after it was issued, or <see cref="TermGatewayTokens.MemberDays"/> days for a member
/// token (M.ORCH-T1056); replacing the signing key revokes every token at once, and grants decide what any token can do. A
/// token is never logged.
/// </summary>
internal sealed class GatewayTokens(Func<byte[]> signingKeyNow, Func<DateTime>? clock = null)
{
    private static readonly TimeSpan Skew = TimeSpan.FromSeconds(30);
    private readonly Func<DateTime> now = clock ?? (() => DateTime.UtcNow);

    /// <param name="signingKey">A fixed key (a test, or a one-off command).</param>
    public GatewayTokens(byte[] signingKey, Func<DateTime>? clock = null) : this(() => signingKey, clock) { }

    public (string Token, DateTime ExpiresUtc) Issue(string subject, string scope, TimeSpan lifetime, string? peer = null) =>
        TermGatewayTokens.Issue(signingKeyNow(), subject, scope, lifetime, now(), peer: peer);

    /// <summary>The token's holder; null when it is malformed, forged, expired, not yet valid or lived too long.</summary>
    public GatewayPrincipal? Validate(string? token)
    {
        try
        {
            if (string.IsNullOrEmpty(token) || token.Length > 2048 || !token.StartsWith(TermGatewayTokens.Prefix, StringComparison.Ordinal)) return null;
            var dot = token.LastIndexOf('.');
            if (dot <= TermGatewayTokens.Prefix.Length) return null;
            var body = token[..dot];
            var signature = FromBase64Url(token[(dot + 1)..]);
            if (signature is null || !CryptographicOperations.FixedTimeEquals(signature, TermGatewayTokens.Sign(signingKeyNow(), body))) return null;
            if (FromBase64Url(body[TermGatewayTokens.Prefix.Length..]) is not { } json) return null;
            var p = JsonSerializer.Deserialize<TermGatewayTokenPayload>(json);
            if (p is null || string.IsNullOrWhiteSpace(p.Sub) || !GatewayScopes.IsValid(p.Scope)) return null;
            if (p.Scope == GatewayScopes.MemberNode && string.IsNullOrWhiteSpace(p.Peer)) return null;
            var at = now();
            var issued = DateTimeOffset.FromUnixTimeSeconds(p.Iat).UtcDateTime;
            var expires = DateTimeOffset.FromUnixTimeSeconds(p.Exp).UtcDateTime;
            var longest = p.Kind == TermGatewayTokens.MemberKind ? TermGatewayTokens.MaxLifetime(p.Kind) : TimeSpan.FromMinutes(GatewayOptions.MaxTokenMinutes);
            if (issued > at + Skew || expires <= at - Skew || expires - issued > longest) return null;
            return new GatewayPrincipal(p.Sub, p.Scope, expires, string.IsNullOrWhiteSpace(p.Peer) ? null : TermPeerKeys.Normalize(p.Peer));
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException) { return null; }
    }

    /// <summary>Whether a token that validated as <paramref name="principal"/> has since expired (M.ORCH-T1041), by the same clock
    /// and skew as <see cref="Validate"/>: when it no longer validates and this is false, the signing key changed.</summary>
    public bool Expired(GatewayPrincipal principal) => principal.ExpiresUtc <= now() - Skew;

    internal static string Base64Url(ReadOnlySpan<byte> bytes) => TermGatewayTokens.Base64Url(bytes);

    internal static byte[]? FromBase64Url(string text) => TermGatewayTokens.FromBase64Url(text);
}

/// <summary>
/// The serving gateway's signing key as <c>signing.key</c> holds it now (M.ORCH-T983): the file's time is looked at, at most once
/// every <see cref="Recheck"/>, and the key read again when it changes, so replacing or deleting the file revokes every token,
/// open streams included (each re-validates its token), without a restart. A gone or unusable file gets a new key (as at
/// first use); a file that can't be read just now keeps the key it had, since making a new one then would revoke every token
/// over a sharing violation. The key is never logged.
/// </summary>
internal sealed class SigningKeyFile
{
    public static readonly TimeSpan Recheck = TimeSpan.FromSeconds(1);
    private readonly string directory;
    private readonly string path;
    private readonly System.Threading.Lock gate = new();
    private byte[] key;
    private DateTime stamp, checkedUtc;

    public SigningKeyFile(string directory)
    {
        this.directory = directory;
        path = Path.Combine(directory, GatewayKeys.SigningKeyFile);
        key = GatewayKeys.LoadOrCreate(directory, GatewayKeys.SigningKeyFile);
        stamp = WrittenUtc();
        checkedUtc = DateTime.UtcNow;
    }

    /// <summary>The signing key now: reread when the file's write time changes (checked at most every <see cref="Recheck"/>), remade when it is gone.</summary>
    public byte[] Current
    {
        get
        {
            lock (gate)
            {
                var at = DateTime.UtcNow;
                if (at - checkedUtc < Recheck) return key;
                checkedUtc = at;
                try
                {
                    if (!File.Exists(path))
                    {
                        key = GatewayKeys.LoadOrCreate(directory, GatewayKeys.SigningKeyFile);
                        stamp = WrittenUtc();
                        return key;
                    }
                    var written = File.GetLastWriteTimeUtc(path);
                    if (written == stamp) return key;
                    var read = TermGatewayTokens.FromBase64Url(File.ReadAllText(path).Trim());
                    key = read is { Length: >= 32 } ? read : GatewayKeys.LoadOrCreate(directory, GatewayKeys.SigningKeyFile);
                    stamp = read is { Length: >= 32 } ? written : WrittenUtc();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                return key;
            }
        }
    }

    private DateTime WrittenUtc()
    {
        try { return File.GetLastWriteTimeUtc(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return DateTime.MinValue; }
    }
}

/// <summary>
/// The gateway's two secrets, each 32 random bytes in its own file in the data folder (under the user's own
/// <c>%LOCALAPPDATA%</c>), made on first use: <c>signing.key</c> signs tokens, and <c>owner.key</c> is what the machine owner
/// trades for a token (<c>POST /auth/token</c>) from another machine. Reading either file proves you are the owner, so a token can
/// also be minted locally (<c>MindAttic.SideBar.Gateway token</c>, or <c>orchestrator gateway token &lt;who&gt;</c> for a
/// member). Delete or replace <c>signing.key</c> to revoke every token (the serving gateway notices within a second and
/// closes open streams within a watch interval, <see cref="SigningKeyFile"/>); delete <c>owner.key</c> to change the owner key.
/// </summary>
internal static class GatewayKeys
{
    public const string SigningKeyFile = TermGatewayTokens.SigningKeyFile, OwnerKeyFile = TermGatewayTokens.OwnerKeyFile;

    public static byte[] LoadOrCreate(string directory, string file) => TermGatewayTokens.LoadOrCreateKey(directory, file);

    /// <summary>The owner key as the owner types or pastes it.</summary>
    public static string Text(byte[] key) => GatewayTokens.Base64Url(key);

    /// <summary>Whether <paramref name="presented"/> is the owner key, in constant time.</summary>
    public static bool Matches(byte[] ownerKey, string? presented)
    {
        if (string.IsNullOrEmpty(presented) || presented.Length > 256) return false;
        var given = SHA256.HashData(Encoding.UTF8.GetBytes(presented.Trim()));
        var expected = SHA256.HashData(Encoding.UTF8.GetBytes(Text(ownerKey)));
        return CryptographicOperations.FixedTimeEquals(given, expected);
    }
}
