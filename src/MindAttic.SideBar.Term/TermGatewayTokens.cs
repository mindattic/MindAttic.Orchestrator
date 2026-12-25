using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MindAttic.SideBar.Platform.Files;

namespace MindAttic.SideBar.Term;

/// <summary>
/// The team gateway's bearer-token format and its key files (M.ORCH-T933), here in the dependency-free Term library so the
/// gateway that checks a token and <c>orchestrator gateway token &lt;who&gt;</c> (M.ORCH-T934), which mints one for a member on
/// the owner's machine, share a single definition. A token is <c>v1.&lt;payload&gt;.&lt;signature&gt;</c>: the payload base64url
/// JSON (<see cref="TermGatewayTokenPayload"/>), the signature its HMAC-SHA256 under <c>signing.key</c>. A token is never logged.
/// </summary>
public static class TermGatewayTokens
{
    /// <summary>What every token starts with: the format's version.</summary>
    public const string Prefix = "v1.";
    /// <summary>The scopes a token can carry: watch (read-only) or interact (may type).</summary>
    public const string Watch = "watch", Interact = "interact";

    /// <summary>A mesh peer's scope (M.ORCH-T2556): the owner's own other machine, which may list, watch, type into and start CLIs
    /// like an interact token, but not run <c>/branches</c>, <c>/tickets</c> or the owner-key administration.</summary>
    public const string Peer = "peer";

    /// <summary>The scope of a link to or from a member's own machine (M.ORCH-T5004, docs/contracts/GATEWAY_SCOPES.md): its subject is
    /// the member who keeps it, never the owner. Minted only by the gateway itself, for one call off such a link, and never handed out.</summary>
    public const string MemberNode = "member-node";

    /// <summary>What a grant to one of the owner's machines rather than to a person starts its viewer with (M.ORCH-T5004), followed by
    /// the machine's name in lower case: a kept node knows an owner's machine by its certificate, not who sits at it.</summary>
    public const string NodeViewer = "node:";

    /// <summary>The file names, in the gateway's folder, of the token signing key and the owner key.</summary>
    public const string SigningKeyFile = "signing.key", OwnerKeyFile = "owner.key";

    /// <summary>The longest a session token may live, in minutes.</summary>
    public const int MaxMinutes = 60;

    /// <summary>The longest, and default, life of a member token minted by <c>orchestrator gateway token</c> (M.ORCH-T1056): a
    /// teammate keeps watching without a new token every hour. Revoking their grants or replacing the signing key still cuts them
    /// off at once.</summary>
    public const int MemberDays = 365;

    /// <summary>The payload kind of a member token.</summary>
    public const string MemberKind = "member";

    /// <summary>Whether <paramref name="scope"/> is a known scope (<see cref="Watch"/>, <see cref="Interact"/>, <see cref="Peer"/>
    /// or <see cref="MemberNode"/>, any case).</summary>
    public static bool IsScope(string? scope) => scope?.ToLowerInvariant() is Watch or Interact or Peer or MemberNode;

    /// <summary>The longest <paramref name="kind"/> of token may live.</summary>
    public static TimeSpan MaxLifetime(string? kind) => kind == MemberKind ? TimeSpan.FromDays(MemberDays) : TimeSpan.FromMinutes(MaxMinutes);

    /// <summary>A token for <paramref name="subject"/> with <paramref name="scope"/>, living <paramref name="lifetime"/> from
    /// <paramref name="nowUtc"/>: at most <see cref="MaxMinutes"/>, or <see cref="MemberDays"/> for a <paramref name="member"/> token.</summary>
    public static (string Token, DateTime ExpiresUtc) Issue(byte[] signingKey, string subject, string scope, TimeSpan lifetime, DateTime nowUtc,
        bool member = false, string? peer = null)
    {
        if (string.IsNullOrWhiteSpace(subject)) throw new ArgumentException("A token needs a subject.", nameof(subject));
        if (!IsScope(scope)) throw new ArgumentException($"Unknown scope {scope}.", nameof(scope));
        if (string.Equals(scope, MemberNode, StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(peer))
            throw new ArgumentException("A member-node token names the machine at the link's other end.", nameof(peer));
        var kind = member ? MemberKind : null;
        var max = MaxLifetime(kind);
        if (lifetime <= TimeSpan.Zero || lifetime > max) lifetime = max;
        var expires = nowUtc + lifetime;
        var payload = new TermGatewayTokenPayload(subject.Trim(), scope.ToLowerInvariant(), ToUnix(nowUtc), ToUnix(expires),
            Convert.ToHexString(RandomNumberGenerator.GetBytes(8)), kind, string.IsNullOrWhiteSpace(peer) ? null : TermPeerKeys.Normalize(peer));
        var body = Prefix + Base64Url(JsonSerializer.SerializeToUtf8Bytes(payload));
        return (body + "." + Base64Url(Sign(signingKey, body)), DateTimeOffset.FromUnixTimeSeconds(payload.Exp).UtcDateTime);
    }

    /// <summary>The HMAC-SHA256 of a token's <paramref name="body"/> (prefix and payload) under <paramref name="signingKey"/>.</summary>
    public static byte[] Sign(byte[] signingKey, string body) => HMACSHA256.HashData(signingKey, Encoding.ASCII.GetBytes(body));

    /// <summary>The key in <paramref name="file"/> under <paramref name="directory"/>: 32 random bytes, made on first use. The file is
    /// readable by this account only (<see cref="UserOnlyFile"/>).</summary>
    public static byte[] LoadOrCreateKey(string directory, string file)
    {
        UserOnlyFile.CreateDirectory(directory);
        var path = Path.Combine(directory, file);
        bool replace;
        for (var attempt = 0; ; attempt++)
        {
            // A key file that can't be read just now is tried again, then throws: never replaced, which would revoke every
            // token signed with it (bughunt 2026-10-27). One there but holding no key is replaced, as before.
            try
            {
                replace = File.Exists(path);
                if (replace && FromBase64Url(File.ReadAllText(path).Trim()) is { Length: >= 32 } existing)
                {
                    // A key written before this had the default mode: 0644 on Linux, readable by any local account.
                    if (!OperatingSystem.IsWindows())
                        try { UserOnlyFile.Restrict(path); }
                        catch (Exception) { }
                    return existing;
                }
                break;
            }
            catch (Exception ex) when (attempt < 5 && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(20 * (attempt + 1)); }
        }
        var key = RandomNumberGenerator.GetBytes(32);
        var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        using (var stream = UserOnlyFile.Create(temp)) stream.Write(Encoding.ASCII.GetBytes(Base64Url(key)));
        try
        {
            File.Move(temp, path, overwrite: replace);
            if (replace)
            {
                // Overwriting a corrupt file never throws just because it's there, so (unlike the !replace case below) the move
                // itself can't tell us a concurrent repair won: re-read what's on disk now and adopt it if it isn't ours, so two
                // processes racing the same corrupt file don't end up signing with two different keys (bughunt 2026-10-28).
                try
                {
                    if (FromBase64Url(File.ReadAllText(path).Trim()) is { Length: >= 32 } onDisk && !onDisk.AsSpan().SequenceEqual(key))
                        return onDisk;
                }
                catch (Exception) { }
            }
            return key;
        }
        catch (IOException) when (!replace && File.Exists(path))
        {
            // Another process made it first: use its key, so every process holds the one on disk (bughunt 2026-10-27).
            try { File.Delete(temp); } catch (Exception) { }
            return LoadOrCreateKey(directory, file);
        }
    }

    /// <summary><paramref name="bytes"/> as unpadded base64url.</summary>
    public static string Base64Url(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The bytes of base64url <paramref name="text"/>, padded or not; null when it is empty or isn't base64url.</summary>
    public static byte[]? FromBase64Url(string text)
    {
        if (text.Length == 0 || text.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))) return null;
        var padded = text.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - padded.Length % 4) % 4);
        try { return Convert.FromBase64String(padded); }
        catch (FormatException) { return null; }
    }

    /// <summary><paramref name="utc"/> as Unix seconds, its kind taken as UTC whatever it says.</summary>
    public static long ToUnix(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();
}

/// <summary>A token's payload: subject, scope, issued and expires (Unix seconds), a random id, and its kind (null for a session
/// token, <see cref="TermGatewayTokens.MemberKind"/> for a member token), and for a mesh peer's token the peer it was minted for (M.ORCH-T2591),
/// so the gateway cuts it off the moment that peer's key is revoked.</summary>
public sealed record TermGatewayTokenPayload(
    [property: JsonPropertyName("sub")] string Sub,
    [property: JsonPropertyName("scope")] string Scope,
    [property: JsonPropertyName("iat")] long Iat,
    [property: JsonPropertyName("exp")] long Exp,
    [property: JsonPropertyName("jti")] string Jti,
    [property: JsonPropertyName("kind"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null,
    [property: JsonPropertyName("peer"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Peer = null);
