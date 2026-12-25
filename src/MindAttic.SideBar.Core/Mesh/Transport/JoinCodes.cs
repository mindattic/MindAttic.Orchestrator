using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MindAttic.SideBar.Platform.Files;

namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>What <see cref="JoinCodes.Redeem"/> decided about a code.</summary>
public enum JoinRedeem { Ok, Wrong, Expired }

/// <summary>A code <see cref="JoinCodes.Issue"/> made: the words to show the person once, and when it stops working.</summary>
public sealed record JoinCode(string Text, DateTimeOffset Expires);

/// <summary>
/// One-time join codes an existing node hands out (M.ORCH-T3695, docs/electron/mesh-transport.md section 4): 8 words from
/// <see cref="JoinWords"/> (88 bits from the CSPRNG), live for <c>MeshJoinCodeMinutes</c>, good for one use. Only each code's
/// hash and its <see cref="MailboxSecret"/> are kept, in <paramref name="file"/>, which only this account may read (the mailbox
/// secret opens the code's rendezvous mail, M.ORCH-T4552); the code itself is never stored or logged. A wrong code can't say which live code it
/// was meant for, so every wrong try counts against every live code, and a code that reaches <c>MeshJoinCodeAttempts</c> wrong
/// tries is burned.
/// </summary>
public sealed class JoinCodes(string file)
{
    /// <summary>How many words a code has.</summary>
    public const int Words = 8;

    /// <summary>Where this node keeps its live codes' hashes.</summary>
    public static string DefaultFile => Path.Combine(NodeKeys.Dir, "join-codes.json");

    /// <summary>How long past its expiry a used code's mailbox is still asked after, so a join approved near the end is collected.</summary>
    public static readonly TimeSpan CollectGrace = TimeSpan.FromMinutes(2);

    /// <summary>Whose machine the code is for is always written: <c>Owners</c>, or the keeper. One saying neither lets nothing in.</summary>
    private sealed record Entry(string Hash, DateTimeOffset Expires, int Failures, int MaxFailures, bool Used = false, string? Mailbox = null,
        bool Owners = false, string? Keeper = null);

    /// <summary>A fresh code of <see cref="Words"/> words joined by hyphens.</summary>
    public static string Generate() =>
        string.Join('-', Enumerable.Range(0, Words).Select(_ => JoinWords.All[RandomNumberGenerator.GetInt32(JoinWords.All.Length)]));

    /// <summary><paramref name="text"/> as a code's canonical form (lowercase words joined by hyphens), or null when it isn't
    /// <see cref="Words"/> words of the list. Spaces, hyphens and case are forgiven.</summary>
    public static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var words = text.ToLowerInvariant().Split([' ', '-', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length != Words || words.Any(w => Array.BinarySearch(JoinWords.All, w, StringComparer.Ordinal) < 0)) return null;
        return string.Join('-', words);
    }

    /// <summary>The hash a code is kept under.</summary>
    public static string Hash(string normalized) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("mindattic-mesh join code v1\n" + normalized)));

    /// <summary>The secret a code's rendezvous mailbox is keyed by (<see cref="EnrolWire.Handle"/>, <see cref="EnrolWire.Seal"/>),
    /// worked out from the code under its own label, so the <see cref="Hash"/> <see cref="Redeem"/> compares neither opens nor
    /// makes the code's mail (M.ORCH-T4552).</summary>
    public static string MailboxSecret(string normalized) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("mindattic-mesh join mailbox secret v1\n" + normalized)));

    /// <summary>Makes a code live for <paramref name="lifetime"/> from <paramref name="now"/>, burned after
    /// <paramref name="maxFailures"/> wrong tries. It is for a machine <paramref name="keeper"/> keeps (a member's email, M.ORCH-T5002),
    /// or for one of the owner's own when that is null; the joiner is never asked and never told how to say otherwise.</summary>
    public JoinCode Issue(DateTimeOffset now, TimeSpan lifetime, int maxFailures, string? keeper = null)
    {
        if (keeper is not null && !NodeCertificate.IsKeeper(keeper)) throw new ArgumentException("a keeper is a member's email", nameof(keeper));
        var text = Generate();
        var expires = now + lifetime;
        Restrict();
        Update(entries => { entries.Add(new Entry(Hash(text), expires, 0, Math.Max(1, maxFailures), Mailbox: MailboxSecret(text), Owners: keeper is null, Keeper: keeper)); return 0; });
        return new JoinCode(text, expires);
    }

    /// <summary>Tries <paramref name="code"/> at <paramref name="now"/>: <see cref="JoinRedeem.Ok"/> uses it up (with when it
    /// would have expired, which bounds the approval prompt), <see cref="JoinRedeem.Expired"/> drops it, anything else counts as
    /// a wrong try against every live code. A used code stays on file, unredeemable, so its mailbox is still asked after
    /// (<see cref="LiveMailboxes"/>) while the join it started waits on a person and is collected. An Ok code says whose machine it was
    /// made for: the owner's own, or <c>Keeper</c>'s.</summary>
    public (JoinRedeem Result, DateTimeOffset Expires, bool Owners, string? Keeper) Redeem(string? code, DateTimeOffset now) => Update<(JoinRedeem, DateTimeOffset, bool, string?)>(entries =>
    {
        entries.RemoveAll(e => e.Expires <= now - TimeSpan.FromDays(1));
        var hash = Normalize(code) is { } normalized ? Hash(normalized) : null;
        var match = hash is null ? -1 : entries.FindIndex(e => !e.Used && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(e.Hash), Encoding.ASCII.GetBytes(hash)));
        if (match >= 0)
        {
            var entry = entries[match];
            if (entry.Expires <= now)
            {
                entries.RemoveAt(match);
                return (JoinRedeem.Expired, entry.Expires, false, null);
            }
            entries[match] = entry with { Used = true };
            return (JoinRedeem.Ok, entry.Expires, entry.Owners, entry.Keeper);
        }
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            if (entries[i].Used) continue;
            var failed = entries[i] with { Failures = entries[i].Failures + 1 };
            if (failed.Failures >= failed.MaxFailures || failed.Expires <= now) entries.RemoveAt(i);
            else entries[i] = failed;
        }
        return (JoinRedeem.Wrong, default, false, null);
    });

    /// <summary>How many codes are live at <paramref name="now"/>.</summary>
    public int Live(DateTimeOffset now) => Update(entries => entries.Count(e => !e.Used && e.Expires > now));

    /// <summary>The <see cref="MailboxSecret"/>s whose rendezvous mailboxes (M.ORCH-T4501) are asked after at <paramref name="now"/>:
    /// each live code's, and each used code's until <see cref="CollectGrace"/> past its expiry, so its join's collects are answered
    /// (M.ORCH-T4550).</summary>
    public IReadOnlyList<string> LiveMailboxes(DateTimeOffset now) =>
        Update(entries => entries.Where(e => e.Mailbox is not null && e.Expires + (e.Used ? CollectGrace : TimeSpan.Zero) > now)
            .Select(e => e.Mailbox!).ToList());

    /// <summary>Makes the file, or limits the one there, to this account before a secret goes into it.</summary>
    private void Restrict()
    {
        UserOnlyFile.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        if (File.Exists(file)) { UserOnlyFile.Restrict(file); return; }
        try { UserOnlyFile.Create(file).Dispose(); }
        catch (IOException) when (File.Exists(file)) { UserOnlyFile.Restrict(file); }
    }

    private T Update<T>(Func<List<Entry>, T> change) => LockedJson.Update(file, change);
}

/// <summary>A JSON list in one file, read and rewritten under an exclusive handle so two processes on the node can't interleave.</summary>
internal static class LockedJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static T Update<TItem, T>(string file, Func<List<TItem>, T> change)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        for (var attempt = 0; ; attempt++)
        {
            FileStream stream;
            try { stream = new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (attempt < 100) { Thread.Sleep(20); continue; }
            using (stream)
            {
                List<TItem> items;
                try { items = stream.Length == 0 ? [] : JsonSerializer.Deserialize<List<TItem>>(stream, Options) ?? []; }
                catch (JsonException) { items = []; }
                var result = change(items);
                stream.SetLength(0);
                JsonSerializer.Serialize(stream, items, Options);
                return result;
            }
        }
    }
}
