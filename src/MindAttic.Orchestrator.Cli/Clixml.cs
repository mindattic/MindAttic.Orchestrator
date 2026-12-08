using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

/// <summary>Turns the CLIXML Windows PowerShell writes to stderr when it runs a remote -EncodedCommand (<c>#&lt; CLIXML</c>, then
/// <c>&lt;Objs&gt;</c> of progress, information and error records) back into plain lines, one output line at a time (M.ORCH-T3549):
/// progress is dropped, Write-Host's information records too (the host already printed them on stdout), any other information
/// record, error, warning, verbose or debug text is kept. Anything that isn't CLIXML passes through unchanged.</summary>
internal sealed class Clixml
{
    private const string Marker = "#< CLIXML";
    private const string Open = "<Objs";
    private const string Close = "</Objs>";
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/powershell/2004/04";
    private static readonly Regex Escape = new("_x([0-9A-Fa-f]{4})_");

    private StringBuilder? _pending;

    /// <summary>The plain lines <paramref name="line"/> stands for: none while a record set is still open, or for one that held only progress.</summary>
    public IEnumerable<string> Line(string line)
    {
        var rest = line.Replace(Marker, "");
        if (_pending is null && rest.Length == 0) return rest.Length == line.Length ? [""] : [];
        var output = new List<string>();
        while (rest.Length > 0)
        {
            if (_pending is null)
            {
                var start = rest.IndexOf(Open, StringComparison.Ordinal);
                if (start < 0) { output.Add(rest); break; }
                if (start > 0 && rest[..start].Trim().Length > 0) output.Add(rest[..start]);
                _pending = new StringBuilder();
                rest = rest[start..];
            }
            var end = rest.IndexOf(Close, StringComparison.Ordinal);
            if (end < 0) { _pending.Append(rest).Append('\n'); return output; }
            _pending.Append(rest, 0, end + Close.Length);
            output.AddRange(Records(_pending.ToString()));
            _pending = null;
            rest = rest[(end + Close.Length)..];
        }
        return output;
    }

    /// <summary>Whatever is still open when the output ends, as it came, so a cut-off record set isn't lost. Read when it is
    /// enumerated, so one chained after the lines (<see cref="Strip"/>) sees what they left open.</summary>
    public IEnumerable<string> Flush()
    {
        if (_pending is null) yield break;
        var text = _pending.ToString().TrimEnd('\n');
        _pending = null;
        foreach (var line in text.Split('\n')) yield return line;
    }

    /// <summary>Every plain line in <paramref name="text"/>, a whole output read at once.</summary>
    public static string Strip(string text)
    {
        var clixml = new Clixml();
        var lines = text.Replace("\r\n", "\n").Split('\n').SelectMany(clixml.Line).Concat(clixml.Flush());
        return string.Join(Environment.NewLine, lines);
    }

    private static IEnumerable<string> Records(string xml)
    {
        XElement objs;
        try { objs = XElement.Parse(xml); }
        catch (XmlException) { return [xml]; }
        var lines = new List<string>();
        foreach (var record in objs.Elements())
        {
            var kind = (string?)record.Attribute("S");
            string? text = null;
            if (record.Name == Ns + "S") text = record.Value;
            else if (string.Equals(kind, "progress", StringComparison.OrdinalIgnoreCase)) continue;
            else if (string.Equals(kind, "information", StringComparison.OrdinalIgnoreCase) && IsHost(record)) continue;
            else text = record.Element(Ns + "ToString")?.Value;
            if (text is null) continue;
            lines.AddRange(Unescape(text).Replace("\r\n", "\n").TrimEnd('\n').Split('\n'));
        }
        return lines;
    }

    private static bool IsHost(XElement record) =>
        record.Descendants(Ns + "Obj").Where(o => (string?)o.Attribute("N") == "Tags")
            .SelectMany(o => o.Descendants(Ns + "S")).Any(s => s.Value == "PSHOST");

    private static string Unescape(string text) =>
        Escape.Replace(text, m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
}
