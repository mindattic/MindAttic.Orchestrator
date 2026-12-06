using System.ComponentModel;
using System.Globalization;
using Microsoft.Data.Sqlite;
using MindAttic.Orchestrator;
using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Health;
using MindAttic.Orchestrator.Settings;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator health --week</c> (M.ORCH-T2367, week-run evidence): for the last 7 days, read from the MindAttic.Log database the
/// Orchestrator already writes, how often the headless daemon started, how often its loop died, and how often the dashboard crashed
/// (and how often it contained a UI-thread exception). Reads only. Since M.ORCH-T2826 also this machine's unexpected daemon exits (a
/// start with no clean-stop marker after the one before it) and, from the daemon's kept health rows, the peak working set of the daemon
/// and the dashboard, the peak commit charge and the lowest free RAM.
/// </summary>
internal sealed class HealthWeekCommand : Command<HealthWeekCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--week")]
        [Description("Report the last 7 days (the only window there is so far).")]
        public bool Week { get; init; }

        [CommandOption("--days <DAYS>")]
        [Description("Days to look back (default 7).")]
        public int? Days { get; init; }
    }

    /// <summary>One figure: its name, its count (null when there is no source) and where it was read from.</summary>
    internal sealed record Figure(string Name, string? Value, string Source)
    {
        public Figure(string name, long? count, string source) : this(name, count?.ToString(CultureInfo.InvariantCulture), source) { }
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        var days = Math.Clamp(settings.Days ?? 7, 1, 365);
        var since = DateTime.UtcNow.AddDays(-days);
        var limits = new JsonStore().TryLoadSettings(out var loaded) ? loaded : new OrchestratorSettings();
        var figures = Read(OrchestratorLog.DbPath, since, limits.LeakGrowthMbPerDay, limits.LeakGrowthHandlesPerDay);
        var table = new Table().AddColumn("Last " + days + " days").AddColumn("Value").AddColumn("Source");
        foreach (var f in figures)
            table.AddRow(Markup.Escape(f.Name), f.Value is null ? "[grey]no source[/]" : Markup.Escape(f.Value), Markup.Escape(f.Source));
        AnsiConsole.Write(table);
        return 0;
    }

    /// <summary>Message templates counted, by figure (as Daemon/DaemonHost and the dashboard's App write them).</summary>
    internal static readonly (string Name, string Template)[] Counted =
    [
        ("Daemon starts", HealthRecord.StartTemplate),
        ("Daemon loop deaths (restarted in-process)", "The daemon loop died; starting it again in {Seconds:0}s"),
        ("Dashboard crashes", "Dashboard crashed"),
        ("Dashboard UI exceptions contained", "Dashboard hit an unhandled exception on the UI thread; contained, not crashing the window or its terminals"),
        ("CLI command crashes", "orchestrator {Command:l} crashed"),
    ];

    internal static IReadOnlyList<Figure> Read(string dbPath, DateTime sinceUtc) => Read(dbPath, sinceUtc, 200, 5000);

    internal static IReadOnlyList<Figure> Read(string dbPath, DateTime sinceUtc, double leakMbPerDay, double leakHandlesPerDay)
    {
        var figures = new List<Figure>();
        var cut = sinceUtc.ToString("o", CultureInfo.InvariantCulture);
        SqliteConnection? connection = null;
        try
        {
            if (File.Exists(dbPath))
            {
                connection = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly;Pooling=False");
                connection.Open();
            }
            foreach (var (name, template) in Counted)
            {
                if (connection is null) { figures.Add(new Figure(name, (string?)null, "MindAttic.Log database not found")); continue; }
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM MindAttic_Log WHERE TimestampUtc >= $cut AND MessageTemplate = $t;";
                cmd.Parameters.AddWithValue("$cut", cut);
                cmd.Parameters.AddWithValue("$t", template);
                figures.Add(new Figure(name, Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture), "MindAttic.Log"));
            }
            if (connection is not null) figures.AddRange(Kept(connection, cut, leakMbPerDay, leakHandlesPerDay));
        }
        catch (SqliteException ex)
        {
            figures.Add(new Figure("Log read failed: " + ex.Message, (string?)null, "MindAttic.Log"));
        }
        finally { connection?.Dispose(); }

        return figures;
    }

    /// <summary>This machine's figures from the daemon's kept rows (M.ORCH-T2826): unexpected daemon exits and the health rows' peaks
    /// and lows since <paramref name="cut"/>.</summary>
    private static IEnumerable<Figure> Kept(SqliteConnection connection, string cut, double leakMbPerDay, double leakHandlesPerDay)
    {
        const string source = "MindAttic.Log, this machine";
        // A start whose previous start had no clean stop after it. Only starts after the first clean stop on record count, so the
        // history from before the marker existed doesn't read as crashes.
        var exits = 0L;
        string? last = null;
        var marked = false;
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT TimestampUtc, MessageTemplate FROM MindAttic_Log WHERE MachineName = $m AND MessageTemplate IN ($start, $stop) ORDER BY TimestampUtc;";
            cmd.Parameters.AddWithValue("$m", Environment.MachineName);
            cmd.Parameters.AddWithValue("$start", HealthRecord.StartTemplate);
            cmd.Parameters.AddWithValue("$stop", HealthRecord.CleanStopTemplate);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var (at, template) = (r.GetString(0), r.GetString(1));
                if (template == HealthRecord.StartTemplate && last == HealthRecord.StartTemplate && marked && string.CompareOrdinal(at, cut) >= 0) exits++;
                if (template == HealthRecord.CleanStopTemplate) marked = true;
                last = template;
            }
        }
        yield return new Figure("Daemon unexpected exits", marked ? exits : (long?)null, marked ? source : "no clean-stop marker logged yet");

        using var peaks = connection.CreateCommand();
        peaks.CommandText = """
            SELECT COUNT(*),
                   MAX(CAST(json_extract(PropertiesJson, '$.DaemonMb') AS INTEGER)),
                   MAX(CAST(json_extract(PropertiesJson, '$.DashboardMb') AS INTEGER)),
                   MAX(CAST(json_extract(PropertiesJson, '$.CommitPercent') AS INTEGER)),
                   MIN(CAST(json_extract(PropertiesJson, '$.FreeRamMb') AS INTEGER))
            FROM MindAttic_Log WHERE TimestampUtc >= $cut AND MachineName = $m AND MessageTemplate = $t;
            """;
        peaks.Parameters.AddWithValue("$cut", cut);
        peaks.Parameters.AddWithValue("$m", Environment.MachineName);
        peaks.Parameters.AddWithValue("$t", HealthRecord.SampleTemplate);
        using var p = peaks.ExecuteReader();
        p.Read();
        var samples = p.GetInt64(0);
        string? At(int i, Func<long, string> say) => samples == 0 || p.IsDBNull(i) ? null : say(p.GetInt64(i));
        var from = samples == 0 ? "no health samples kept yet" : $"{source}, {samples:N0} health samples";
        var daemon = At(1, v => $"{v:N0} MB");
        var dashboard = At(2, v => $"{v:N0} MB");
        yield return new Figure("Peak working set, daemon / dashboard", daemon is null ? null : $"{daemon} / {dashboard ?? "-"}", from);
        yield return new Figure("Peak commit charge", At(3, v => $"{v}%"), from);
        yield return new Figure("Lowest free RAM", At(4, v => $"{v / 1024.0:0.0} GB"), from);
        p.Close();

        foreach (var f in Growth(connection, cut, leakMbPerDay, leakHandlesPerDay)) yield return f;
    }

    /// <summary>The process groups whose sample properties carry per-process figures (M.ORCH-T3187), as HealthRecord names them.</summary>
    private static readonly string[] Groups = ["Daemon", "Dashboard", "Gateway", "TermHost"];

    /// <summary>Per process group, the growth per day (<see cref="LeakTrend.SlopePerDay"/>) of its largest process's private MB and
    /// handles over the health rows since <paramref name="cut"/> (M.ORCH-T3189), flagged when it reaches the settings' leak thresholds.
    /// A row without the group's properties (an old row) is skipped; a group with no slope (under a day of rows) shows "-".</summary>
    internal static IEnumerable<Figure> Growth(SqliteConnection connection, string cut, double leakMbPerDay, double leakHandlesPerDay)
    {
        const string source = "MindAttic.Log, this machine, health samples";
        var rows = new List<(DateTime Time, string Json)>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT TimestampUtc, PropertiesJson FROM MindAttic_Log WHERE TimestampUtc >= $cut AND MachineName = $m AND MessageTemplate = $t ORDER BY TimestampUtc;";
            cmd.Parameters.AddWithValue("$cut", cut);
            cmd.Parameters.AddWithValue("$m", Environment.MachineName);
            cmd.Parameters.AddWithValue("$t", HealthRecord.SampleTemplate);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                if (!r.IsDBNull(1) && DateTime.TryParse(r.GetString(0), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at))
                    rows.Add((at.ToUniversalTime(), r.GetString(1)));
        }

        foreach (var group in Groups)
            foreach (var (suffix, unit, label, threshold) in new[] { ("PrivateMbMax", "MB/day", "private MB", leakMbPerDay), ("HandlesMax", "handles/day", "handles", leakHandlesPerDay) })
            {
                var points = new List<(DateTime Time, double Value)>();
                foreach (var (at, json) in rows)
                    if (Number(json, group + suffix) is { } v) points.Add((at, v));
                var name = $"Growth per day, {group} {label} (largest process)";
                if (points.Count == 0) { yield return new Figure(name, (string?)null, "no samples with the per-process figures yet"); continue; }
                var slope = LeakTrend.SlopePerDay(points);
                if (slope is null) { yield return new Figure(name, "-", $"{source}, {points.Count:N0} rows, under a day of them"); continue; }
                var flag = LeakTrend.IsLeaking(points, threshold) ? $" LEAK (past {threshold:N0} {unit})" : "";
                yield return new Figure(name, $"{slope.Value:+0.#;-0.#;0} {unit}{flag}", $"{source}, {points.Count:N0} rows");
            }
    }

    private static double? Number(string json, string key)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && doc.RootElement.TryGetProperty(key, out var e) && e.ValueKind == System.Text.Json.JsonValueKind.Number && e.TryGetDouble(out var d) ? d : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }
}
