using System.ComponentModel;
using System.Globalization;
using Microsoft.Data.Sqlite;
using MindAttic.Orchestrator;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// <c>orchestrator health --week</c> (M.ORCH-T2367, week-run evidence): for the last 7 days, read from the MindAttic.Log database the
/// Orchestrator already writes, how often the headless daemon started, how often its loop died, and how often the dashboard crashed
/// (and how often it contained a UI-thread exception). Reads only. Peak working sets, peak commit charge and the lowest free RAM have
/// no kept source yet (MachineHealth samples live only in memory), so they are reported as such.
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
    internal sealed record Figure(string Name, long? Count, string Source);

    public override int Execute(CommandContext context, Settings settings)
    {
        var days = Math.Clamp(settings.Days ?? 7, 1, 365);
        var since = DateTime.UtcNow.AddDays(-days);
        var figures = Read(OrchestratorLog.DbPath, since);
        var table = new Table().AddColumn("Last " + days + " days").AddColumn("Count").AddColumn("Source");
        foreach (var f in figures)
            table.AddRow(Markup.Escape(f.Name), f.Count?.ToString(CultureInfo.InvariantCulture) ?? "[grey]no source[/]", Markup.Escape(f.Source));
        AnsiConsole.Write(table);
        return 0;
    }

    /// <summary>Message templates counted, by figure (as Daemon/DaemonHost and the dashboard's App write them).</summary>
    internal static readonly (string Name, string Template)[] Counted =
    [
        ("Daemon starts", "Headless daemon started (pid {Pid}, {Exe:l})"),
        ("Daemon loop deaths (restarted in-process)", "The daemon loop died; starting it again in {Seconds:0}s"),
        ("Dashboard crashes", "Dashboard crashed"),
        ("Dashboard UI exceptions contained", "Dashboard hit an unhandled exception on the UI thread; contained, not crashing the window or its terminals"),
        ("CLI command crashes", "orchestrator {Command:l} crashed"),
    ];

    internal static IReadOnlyList<Figure> Read(string dbPath, DateTime sinceUtc)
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
                if (connection is null) { figures.Add(new Figure(name, null, "MindAttic.Log database not found")); continue; }
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM MindAttic_Log WHERE TimestampUtc >= $cut AND MessageTemplate = $t;";
                cmd.Parameters.AddWithValue("$cut", cut);
                cmd.Parameters.AddWithValue("$t", template);
                figures.Add(new Figure(name, Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture), "MindAttic.Log"));
            }
        }
        catch (SqliteException ex)
        {
            figures.Add(new Figure("Log read failed: " + ex.Message, null, "MindAttic.Log"));
        }
        finally { connection?.Dispose(); }

        // No kept source yet (M.ORCH-T2826): MachineHealth samples and the hub's health history live only in memory,
        // and no clean-shutdown marker is logged to tell an unexpected daemon exit from a planned one.
        const string none = "not kept yet (M.ORCH-T2826)";
        figures.Add(new Figure("Daemon unexpected exits", null, none));
        figures.Add(new Figure("Peak working set, daemon / dashboard", null, none));
        figures.Add(new Figure("Peak commit charge", null, none));
        figures.Add(new Figure("Lowest free RAM", null, none));
        return figures;
    }
}
