using System.Text;
using System.Text.RegularExpressions;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// Finds secrets in printable terminal text (M.ORCH-T935, spike section 5, mitigation 2): known token shapes and the exact
/// values of the owner's Vault-held secrets. It only finds; <see cref="StreamMasker"/> works out which bytes of a VT stream
/// those characters are and replaces them. The literal values live in memory only and are never logged.
/// <para>Shapes: <c>sk-ant-…</c>, <c>sk-…</c> (OpenAI), <c>ghp_</c>/<c>gho_</c>/<c>ghu_</c>/<c>ghs_</c>/<c>ghr_</c> and
/// <c>github_pat_…</c>, AWS access key ids (<c>AKIA…</c>, <c>ASIA…</c>), JWTs (three base64url segments, the first <c>eyJ</c>),
/// Slack <c>xox[abposr]-</c> tokens, Google <c>AIza…</c> and Stripe <c>sk_live_…</c> keys (all from <see cref="SecretShapes"/>),
/// and long high-entropy hex or base64 after <c>key=</c>, <c>token=</c>, <c>secret=</c>,
/// <c>password=</c> (also <c>:</c>, quoted, any prefix such as <c>API_KEY</c>) or <c>Bearer</c>. PEM private-key blocks are
/// stateful across chunks, so <see cref="StreamMasker"/> handles them with <see cref="PemBegin"/> and <see cref="PemEnd"/>.</para>
/// <para>False positives are guarded: a token must start at a word boundary, the bare <c>sk-</c> shape needs digits and letters
/// and some entropy, and a value after <c>key=</c> needs mixed case and digits (or to be long hex) and high entropy, so prose,
/// identifiers, commit hashes and UUIDs go through untouched.</para>
/// </summary>
internal sealed class SecretMasker
{
    /// <summary>A Vault value shorter than this is not masked as a literal: it would hit ordinary words.</summary>
    public const int MinLiteral = 8;

    /// <summary>No literal secrets: shapes only.</summary>
    public static SecretMasker ShapesOnly { get; } = new();

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(500);
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Compiled;

    private sealed record Shape(Regex Pattern, Func<string, bool>? Valid = null);

    // The shapes themselves are SecretShapes' (M.ORCH-T963), shared with the activity feed; the checks that keep a whole
    // terminal screen's prose and identifiers unmasked stay here.
    private static Regex Compile(string pattern) => new(pattern, Options, RegexTimeout);

    /// <summary>The OpenAI shape's own prefix, matched again so its validator strips exactly what matched - <c>sk-</c>,
    /// <c>sk-proj-</c>, <c>sk-svcacct-</c> or <c>sk-admin-</c> - instead of a fixed 3 characters, which folded the longer
    /// prefixes' literal text into the entropy check and could dilute a borderline key below the threshold.</summary>
    private static readonly Regex OpenAiPrefix = new(@"^sk-(?:proj-|svcacct-|admin-)?", Options, RegexTimeout);

    private static readonly Shape[] Shapes =
    [
        new(Compile(SecretShapes.Anthropic), v => HasDigit(v) && HasLetter(v)),
        new(Compile(SecretShapes.OpenAi), v =>
        {
            var rest = v[OpenAiPrefix.Match(v).Length..];
            return HasDigit(rest) && HasLetter(rest) && Entropy(rest) >= 3.5;
        }),
        new(Compile(SecretShapes.GitHub), v => HasDigit(v)),
        new(Compile(SecretShapes.GitHubPat)),
        new(Compile(SecretShapes.AwsKeyId)),
        new(Compile(SecretShapes.Jwt)),
        new(Compile(SecretShapes.Slack), v => HasDigit(v)),
        new(Compile(SecretShapes.Google), v => HasDigit(v)),
        new(Compile(SecretShapes.Stripe), v => HasDigit(v)),
    ];

    /// <summary>The value after a secret-sounding name (<see cref="SecretShapes.Assigned"/>; group 2 is the value).</summary>
    private static readonly Regex Assigned = Compile(SecretShapes.Assigned);

    /// <summary>The line that opens a PEM private key block.</summary>
    internal static readonly Regex PemBegin = new(@"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----", Options, RegexTimeout);

    /// <summary>The line that closes it.</summary>
    internal static readonly Regex PemEnd = new(@"-----END (?:[A-Z0-9]+ )*PRIVATE KEY-----", Options, RegexTimeout);

    private readonly string[] literals;

    /// <param name="literals">Exact secret values to mask wherever they appear (the Vault's); those under
    /// <see cref="MinLiteral"/> characters are ignored.</param>
    public SecretMasker(IEnumerable<string>? literals = null)
    {
        this.literals = (literals ?? [])
            .Select(l => l?.Trim() ?? "")
            .Where(l => l.Length >= MinLiteral && !l.Contains('\n') && !l.Contains('\r'))
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(l => l.Length)
            .ToArray();
        LongestLiteral = this.literals.Length == 0 ? 0 : this.literals[0].Length;
    }

    /// <summary>How many literal values it masks.</summary>
    public int LiteralCount => literals.Length;

    /// <summary>The literal values, longest first (memory only, never logged): the stream masker holds a run that begins one.</summary>
    internal IReadOnlyList<string> Literals => literals;

    /// <summary>The longest literal's length: how much already-sent text a stream keeps to catch one split across chunks.</summary>
    public int LongestLiteral { get; }

    /// <summary>Every range of <paramref name="text"/> to mask (start, end exclusive), in no particular order; ranges may overlap.</summary>
    public IEnumerable<(int Start, int End)> Find(string text)
    {
        if (text.Length == 0) yield break;
        foreach (var shape in Shapes)
        {
            foreach (Match m in SafeMatches(shape.Pattern, text))
                if (shape.Valid is null || shape.Valid(m.Value)) yield return (m.Index, m.Index + m.Length);
        }
        foreach (Match m in SafeMatches(Assigned, text))
        {
            var v = m.Groups[2];
            if (LooksRandom(v.Value)) yield return (v.Index, v.Index + v.Length);
        }
        foreach (var literal in literals)
        {
            for (var at = text.IndexOf(literal, StringComparison.Ordinal); at >= 0; at = text.IndexOf(literal, at + 1, StringComparison.Ordinal))
                yield return (at, at + literal.Length);
        }
    }

    /// <summary><paramref name="text"/> with each secret character replaced by <c>•</c> (a whole text, no escapes: a title).</summary>
    public string MaskText(string text)
    {
        var masked = new StreamMasker(this);
        var bytes = masked.Process(Encoding.UTF8.GetBytes(text), final: true);
        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>A screen's <paramref name="rows"/> with each secret character replaced by <c>•</c>, one wrapped over several rows
    /// included (M.ORCH-T5572): as the terminal wraps it, or as a CLI does with its own indent and borders. A row and those under it
    /// are read as one while they hold no space, as the rest of a wrapped token does, up to the first that does.</summary>
    public IReadOnlyList<string> MaskScreen(IReadOnlyList<string> rows)
    {
        var masked = rows.Select(r => r.ToCharArray()).ToList();
        void Mask(int row, int at) => masked[row][at] = '•';
        for (var first = 0; first < rows.Count; first++)
        {
            foreach (var (start, end) in Find(rows[first]))
                for (var i = start; i < end; i++) Mask(first, i);
            var joined = new StringBuilder();
            var cells = new List<(int Row, int Col)>();
            for (var row = first; row < rows.Count; row++)
            {
                var (from, to) = Inside(rows[row]);
                if (from == to) break;
                for (var i = from; i < to; i++) { joined.Append(rows[row][i]); cells.Add((row, i)); }
                if (row == first) continue;
                foreach (var (start, end) in Find(joined.ToString()))
                    for (var i = start; i < end; i++) Mask(cells[i].Row, cells[i].Col);
                if (rows[row].AsSpan(from, to - from).ContainsAny(' ', '\t')) break;
            }
        }
        // Private-key blocks, which span rows of their own.
        return MaskText(string.Join('\n', masked.Select(r => new string(r)))).Split('\n');

        static (int From, int To) Inside(string row)
        {
            static bool Edge(char c) => char.IsWhiteSpace(c) || c is '│' or '┃' or '║' or '|';
            var (from, to) = (0, row.Length);
            while (from < to && Edge(row[from])) from++;
            while (to > from && Edge(row[to - 1])) to--;
            return (from, to);
        }
    }

    private static IEnumerable<Match> SafeMatches(Regex regex, string text)
    {
        MatchCollection matches;
        try
        {
            matches = regex.Matches(text);
            _ = matches.Count; // evaluates them all here, inside the try
        }
        catch (RegexMatchTimeoutException) { return []; }
        return matches;
    }

    /// <summary>Whether a value after <c>key=</c> looks generated rather than written: long hex, or mixed-case letters with
    /// digits and high entropy. Words, identifiers and kebab-case names don't.</summary>
    internal static bool LooksRandom(string value)
    {
        var v = value.TrimEnd('=', '.');
        if (v.Length < 16) return false;
        var hex = v.All(Uri.IsHexDigit);
        if (hex) return v.Length >= 20 && HasDigit(v) && HasLetter(v) && Entropy(v) >= 3.0;
        return HasDigit(v) && v.Any(char.IsAsciiLetterUpper) && v.Any(char.IsAsciiLetterLower) && Entropy(v) >= 3.5;
    }

    private static bool HasDigit(string s) => s.Any(char.IsAsciiDigit);

    private static bool HasLetter(string s) => s.Any(char.IsAsciiLetter);

    /// <summary>Shannon entropy in bits per character.</summary>
    internal static double Entropy(string s)
    {
        if (s.Length == 0) return 0;
        var counts = new Dictionary<char, int>();
        foreach (var c in s) counts[c] = counts.GetValueOrDefault(c) + 1;
        double h = 0;
        foreach (var n in counts.Values)
        {
            var p = (double)n / s.Length;
            h -= p * Math.Log2(p);
        }
        return h;
    }
}
