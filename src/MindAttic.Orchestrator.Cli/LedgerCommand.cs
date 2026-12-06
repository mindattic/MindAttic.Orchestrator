using System.ComponentModel;
using System.Globalization;
using System.Text;
using MindAttic.Orchestrator;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Settings;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>The pace ledger: every 5-hour window graded against "99%, never over", and the record so far (M.ORCH-T166).</summary>
internal sealed class LedgerCommand : Command<LedgerCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--days <N>")]
        [Description("How many days of windows to list (the summary always covers the whole record).")]
        [DefaultValue(7)]
        public int Days { get; init; } = 7;

        [CommandOption("--csv <FILE>")]
        [Description("Also write every recorded window to a CSV file.")]
        public string? Csv { get; init; }

        [CommandArgument(0, "[readings]")]
        [Description("'readings' lists the meter readings of one 5-hour window instead of the grades.")]
        public string? Verb { get; init; }

        [CommandArgument(1, "[end]")]
        [Description("readings: the window's end, local time (e.g. \"Nov 28 02:30\"); default now.")]
        public string? End { get; init; }

        [CommandOption("--account <EMAIL>")]
        [Description("readings: a login's readings by its email; default the global login's.")]
        public string? Account { get; init; }

        [CommandOption("--min <PERCENT>")]
        [Description("readings: list only readings at or above this percent.")]
        [DefaultValue(98.0)]
        public double Min { get; init; } = 98;
    }

    public override int Execute(CommandContext context, Settings settings)
    {
        if (settings.Verb is { } verb)
        {
            if (!verb.Equals("readings", StringComparison.OrdinalIgnoreCase))
            {
                AnsiConsole.MarkupLine($"[red]Unknown ledger argument '{Markup.Escape(verb)}'; the one it takes is 'readings'.[/]");
                return 2;
            }
            return Readings(settings);
        }
        var store = Ctx.Store();
        var now = DateTime.UtcNow;
        var db = new OrchestratorDb(OrchestratorDb.LivePath);
        var samples = db.LoadUsageSamples();
        var hits = store.LoadLimits();
        // A hook that couldn't write the database appended its event to the old log: read in first (M.ORCH-T526).
        try { db.ImportGateLog(PaceLedgerWatch.DefaultEventsPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var events = db.LoadGateEvents(now - PaceLedgerWatch.KeepEvents);
        var recorded = db.LoadLedger();
        var accountAt = PaceLedger.AccountAt(new ClaudeAccount(), now);
        // Windows the daemon hasn't closed yet (it closes them a minute after their reset) are shown as they'll be recorded.
        List<LedgerWindow> rows = [.. recorded.Concat(PaceLedger.Due(recorded, samples, hits, events, now, accountAt, store.LoadSettings())).OrderBy(r => r.EndUtc)];

        AnsiConsole.MarkupLine($"[bold]Pace ledger[/]: {Markup.Escape(PaceLedger.Summary(rows, now))}");
        var table = new Table().Border(TableBorder.Rounded)
            .AddColumn("Window").AddColumn("Grade").AddColumn("Peak", c => c.RightAligned()).AddColumn("End", c => c.RightAligned())
            .AddColumn("Uncached", c => c.RightAligned()).AddColumn("At 99%", c => c.RightAligned()).AddColumn("Held", c => c.RightAligned())
            .AddColumn("Refused", c => c.RightAligned()).AddColumn("Why");
        var from = now.AddDays(-Math.Clamp(settings.Days, 1, 36500));
        foreach (var w in rows.Where(r => r.EndUtc >= from)) table.AddRow(Row(w, null));
        if (PaceLedger.Current(samples, hits, events, now, accountAt, store.LoadSettings()) is { } current) table.AddRow(Row(current, "running"));
        AnsiConsole.Write(table);

        // Weekly-aware pacing's plan for each login's windows against how they ended (M.ORCH-T669), to dial the curve in.
        var plans = PacePlan.Load(db).Where(p => p.EndUtc >= from).OrderBy(p => p.EndUtc).ToList();
        if (plans.Count > 0)
        {
            AnsiConsole.MarkupLine("[bold]Planned vs actual[/] (weekly-aware pacing):");
            var planned = new Table().Border(TableBorder.Rounded)
                .AddColumn("Login").AddColumn("Window").AddColumn("Ends").AddColumn("Planned", c => c.RightAligned())
                .AddColumn("Actual", c => c.RightAligned()).AddColumn("Reached plan");
            foreach (var p in plans)
                planned.AddRow(Markup.Escape(p.Login), p.Kind, $"{p.EndUtc.ToLocalTime():MMM d HH:mm}", $"{p.PlannedPercent:0}%",
                    $"{p.ActualPercent:0}%" + (p.Closed || p.EndUtc <= now ? "" : " so far"),
                    p.ReachedUtc is { } at ? (p.EndUtc - at > TimeSpan.FromMinutes(1) ? $"{Formatting.Span(p.EndUtc - at)} before its reset" : "as it reset") : "");
            AnsiConsole.Write(planned);
        }

        if (settings.Csv is { } csv)
        {
            var sb = new StringBuilder("start_utc,end_utc,grade,peak_percent,final_percent,uncached_tokens,samples,minutes_at_target,limit_hit_utc,weekly_hit_utc,held,held_minutes,refused,prompts_answered,blind_minutes,why,exempt\n");
            foreach (var w in rows)
                sb.Append(CultureInfo.InvariantCulture,
                    $"{w.StartUtc:O},{w.EndUtc:O},{w.Grade},{w.PeakPercent},{w.FinalPercent},{w.Fresh},{w.Samples},{w.MinutesAtTarget},{w.LimitHitUtc:O},{w.WeeklyHitUtc:O},{w.Held},{w.HeldMinutes},{w.Refused},{w.PromptsAnswered},{Math.Round(w.Blind.TotalMinutes)},\"{w.Why.Replace("\"", "\"\"")}\",{w.Exempt}\n");
            // A folder that isn't there or a file open in Excel is said in one line, not a crash (exit 2: 1 means a window went over).
            try { File.WriteAllText(csv, sb.ToString()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                AnsiConsole.MarkupLine($"[red]Couldn't write {Markup.Escape(csv)}: {Markup.Escape(ex.Message)}[/]");
                return 2;
            }
            AnsiConsole.MarkupLine($"Wrote {rows.Count} windows to {Markup.Escape(Path.GetFullPath(csv))}.");
        }
        return rows.Any(r => r.Grade == WindowGrade.Over && now - r.EndUtc <= TimeSpan.FromDays(Math.Clamp(settings.Days, 1, 36500))) ? 1 : 0;
    }

    /// <summary>"ledger readings [end]": the time and percent of each reading in the 5 hours up to <c>end</c> at or above --min (M.ORCH-T3114).</summary>
    private static int Readings(Settings settings)
    {
        var end = DateTime.UtcNow;
        if (settings.End is { } text)
        {
            if (!DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out end))
            {
                AnsiConsole.MarkupLine($"[red]Couldn't read '{Markup.Escape(text)}' as a time; try \"Nov 28 02:30\".[/]");
                return 2;
            }
            // A date with no year means this year; one that lands in the future means last year's.
            if (end > DateTime.UtcNow && !HasYear(text)) end = end.AddYears(-1);
        }
        var readings = new OrchestratorDb(OrchestratorDb.LivePath).LoadReadings(end, settings.Account, settings.Min);
        AnsiConsole.MarkupLine($"[bold]Readings[/] at or above {settings.Min:0.##}% in the 5 hours to {end.ToLocalTime():MMM d HH:mm}"
            + (settings.Account is { } a ? $" for {Markup.Escape(a)}" : "") + $": {readings.Count}");
        foreach (var r in readings)
            AnsiConsole.WriteLine($"{r.AtUtc.ToLocalTime():MMM d HH:mm:ss}  {r.Percent:0.##}%");
        return 0;
    }

    private static bool HasYear(string text) => System.Text.RegularExpressions.Regex.IsMatch(text, @"\b\d{4}\b");

    private static string[] Row(LedgerWindow w, string? running)
    {
        var grade = running ?? w.Grade.ToString().ToLowerInvariant();
        var color = running is not null ? "blue" : w.Grade switch { WindowGrade.Over => "red", WindowGrade.Blind => "yellow", WindowGrade.Under => "grey", _ => "green" };
        return
        [
            $"{w.StartUtc.ToLocalTime():MMM d HH:mm}–{w.EndUtc.ToLocalTime():HH:mm}",
            $"[{color}]{grade}[/]",
            w.PeakPercent is { } p ? $"{p:0}%" : "–",
            w.FinalPercent is { } f ? $"{f:0}%" : "–",
            Formatting.Tokens(w.Fresh),
            w.MinutesAtTarget > 0 ? $"{w.MinutesAtTarget:0}m" : "",
            (w.Held > 0 ? $"{w.Held} ({w.HeldMinutes:0.#}m)" : "") + (w.Exempt > 0 ? $" +{w.Exempt} exempt" : ""),
            w.Refused + w.PromptsAnswered > 0 ? $"{w.Refused}" + (w.PromptsAnswered > 0 ? $" +{w.PromptsAnswered} typed" : "") : "",
            Markup.Escape(running is not null && w.Grade is WindowGrade.Ok or WindowGrade.Under ? $"at {w.FinalPercent:0}% so far" : w.Why),
        ];
    }
}
