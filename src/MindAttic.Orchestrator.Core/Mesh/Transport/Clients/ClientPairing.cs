using System.Security.Cryptography;
using System.Text;
using MindAttic.Orchestrator.Platform.Files;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>What <see cref="ClientPairing.Redeem"/> decided about a pairing code.</summary>
public enum ClientPairRedeem { Ok, Wrong, Expired }

/// <summary>A code <see cref="ClientPairing.Issue"/> made: the words to show the person once, and when it stops working.</summary>
public sealed record ClientPairCode(string Text, DateTimeOffset Expires);

/// <summary>
/// One-time pairing codes for client devices (M.ORCH-T3912, docs/electron/remote-clients.md section 3): <see cref="Words"/> words
/// from <see cref="JoinWords"/> (66 bits from the CSPRNG), live for <c>ClientPairCodeMinutes</c>, good for one use. Only each
/// code's hash is kept, in <paramref name="file"/>, which only this account may read; the code itself is never stored or logged.
/// Hashes are compared in constant time. A wrong code can't say which live code it was meant for, so every wrong try counts
/// against every live code, and a code that reaches <c>ClientPairCodeAttempts</c> wrong tries is burned.
/// </summary>
public sealed class ClientPairing(string file)
{
    /// <summary>How many words a pairing code has.</summary>
    public const int Words = 6;

    /// <summary>Where this node keeps its live pairing codes' hashes.</summary>
    public static string DefaultFile => Path.Combine(NodeKeys.Dir, "client-pair-codes.json");

    private sealed record Entry(string Hash, DateTimeOffset Expires, int Failures, int MaxFailures);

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

    /// <summary>The hash a code is kept under, under a label of its own so a join code's hash never matches it.</summary>
    public static string Hash(string normalized) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("mindattic-mesh client pair code v1\n" + normalized)));

    /// <summary>Makes a code live for <paramref name="lifetime"/> from <paramref name="now"/>, burned after
    /// <paramref name="maxFailures"/> wrong tries.</summary>
    public ClientPairCode Issue(DateTimeOffset now, TimeSpan lifetime, int maxFailures)
    {
        var text = Generate();
        var expires = now + lifetime;
        Restrict();
        Update(entries => { entries.Add(new Entry(Hash(text), expires, 0, Math.Max(1, maxFailures))); return 0; });
        return new ClientPairCode(text, expires);
    }

    /// <summary>Tries <paramref name="code"/> at <paramref name="now"/>: <see cref="ClientPairRedeem.Ok"/> uses it up (it is
    /// dropped, so it never redeems again), <see cref="ClientPairRedeem.Expired"/> drops it, anything else counts as a wrong try
    /// against every live code and burns those that reach their limit.</summary>
    public ClientPairRedeem Redeem(string? code, DateTimeOffset now) => Update(entries =>
    {
        entries.RemoveAll(e => e.Expires <= now - TimeSpan.FromDays(1));
        var hash = Normalize(code) is { } normalized ? Encoding.ASCII.GetBytes(Hash(normalized)) : null;
        var match = -1;
        for (var i = 0; i < entries.Count; i++)
            if (hash is not null && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(entries[i].Hash), hash)) match = i;
        if (match >= 0)
        {
            var expired = entries[match].Expires <= now;
            entries.RemoveAt(match);
            return expired ? ClientPairRedeem.Expired : ClientPairRedeem.Ok;
        }
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            var failed = entries[i] with { Failures = entries[i].Failures + 1 };
            if (failed.Failures >= failed.MaxFailures || failed.Expires <= now) entries.RemoveAt(i);
            else entries[i] = failed;
        }
        return ClientPairRedeem.Wrong;
    });

    /// <summary>How many codes are live at <paramref name="now"/>.</summary>
    public int Live(DateTimeOffset now) => Update(entries => entries.Count(e => e.Expires > now));

    /// <summary>Makes the file, or limits the one there, to this account before a secret's hash goes into it.</summary>
    private void Restrict()
    {
        UserOnlyFile.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        if (File.Exists(file)) { UserOnlyFile.Restrict(file); return; }
        try { UserOnlyFile.Create(file).Dispose(); }
        catch (IOException) when (File.Exists(file)) { UserOnlyFile.Restrict(file); }
    }

    private T Update<T>(Func<List<Entry>, T> change) => LockedJson.Update(file, change);
}
