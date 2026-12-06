using System.Globalization;

namespace MindAttic.Orchestrator.Soak;

/// <summary>One figure a soak sampled (M.ORCH-T3152): when, whose (<see cref="SoakCsv.Node"/> for the machine, or a process as
/// <c>exe#pid</c>), which figure, and its value.</summary>
public sealed record SoakRow(DateTime TimeUtc, string Subject, string Metric, double Value);

/// <summary>
/// The soak's CSV (M.ORCH-T3152): one row per figure, <c>TimeUtc,Subject,Metric,Value</c>, in the invariant culture so it reads
/// back the same anywhere. The node's rows carry its admission <see cref="Level"/> (as the <see cref="Activity.MemoryLevel"/>
/// number), free RAM, commit and handles and the soak's own counts; each long-running process's rows carry its private MB and
/// handles. A long format, so a process that starts or ends mid-soak needs no new column.
/// </summary>
public static class SoakCsv
{
    public const string Header = "TimeUtc,Subject,Metric,Value";

    /// <summary>The machine's own subject.</summary>
    public const string Node = "node";

    public const string Level = "Level";
    public const string FreeGb = "FreeGb";
    public const string CommitPercent = "CommitPercent";
    public const string Handles = "Handles";
    public const string Agents = "Agents";
    public const string Starts = "Starts";
    public const string Held = "Held";
    public const string PrivateMb = "PrivateMb";

    /// <summary>A process's subject: its exe name without the extension, then <c>#pid</c>.</summary>
    public static string Process(string name, int pid) => $"{name}#{pid.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>One row as a CSV line (no newline).</summary>
    public static string Line(SoakRow r) =>
        string.Join(',', r.TimeUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture), Clean(r.Subject), Clean(r.Metric),
            r.Value.ToString("R", CultureInfo.InvariantCulture));

    /// <summary>Appends <paramref name="rows"/> to <paramref name="path"/>, writing the header first when the file is new.</summary>
    public static void Append(string path, IEnumerable<SoakRow> rows)
    {
        var fresh = !File.Exists(path) || new FileInfo(path).Length == 0;
        using var w = new StreamWriter(path, append: true);
        if (fresh) w.WriteLine(Header);
        foreach (var r in rows) w.WriteLine(Line(r));
    }

    /// <summary>The rows of a soak CSV; the header, blank lines and lines that don't parse are skipped.</summary>
    public static List<SoakRow> Read(string path) => Parse(File.ReadLines(path));

    /// <summary>The rows in <paramref name="lines"/>, as <see cref="Read"/> reads them.</summary>
    public static List<SoakRow> Parse(IEnumerable<string> lines)
    {
        var rows = new List<SoakRow>();
        foreach (var line in lines)
        {
            var parts = line.Split(',');
            if (parts.Length != 4) continue;
            if (!DateTime.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)) continue;
            if (!double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) continue;
            rows.Add(new SoakRow(at.ToUniversalTime(), parts[1].Trim(), parts[2].Trim(), value));
        }
        return rows;
    }

    private static string Clean(string s) => s.Replace(',', ' ').Replace('\r', ' ').Replace('\n', ' ');
}
