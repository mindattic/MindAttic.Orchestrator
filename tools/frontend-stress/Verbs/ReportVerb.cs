using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MindAttic.Orchestrator.FrontendStress.Verbs;

/// <summary>
/// Turns a run into the comparison (M.ORCH-T4275): <c>report [run folder] [measure folder]</c> reads the run verb's run.json
/// (the newest results folder holding one when none is named) and, when a measure folder is named, each frontend's
/// startup.json, stall.json and echo.json, and writes report.md beside run.json with the tables of
/// docs/electron/frontend-comparison.md section 5 and the outcome of its section 4 rule (draft until the owner confirms it):
/// a frontend is out for a crash, an echo p95 past thresholds.echoMs or a long task past thresholds.stallMs; the rest rank by
/// loaded RAM at the highest CLI count, then loaded CPU, then cold start, each key deciding only outside
/// thresholds.tieMarginPercent. It prints a recommendation and the reason; the pick is the owner's.
/// </summary>
public sealed class ReportVerb : IVerb
{
    public const string ReportFileName = "report.md";

    public string Name => "report";
    public string Summary => "write the comparison from a results folder";

    sealed record Measured(double? ColdPaintMs, double? EchoP95Ms, double? WorstLongTaskMs, double? P95FrameMs);

    public int Run(StressOptions options, TextWriter output)
    {
        var runFolder = options.Arguments.Count > 0 ? options.Arguments[0] : Newest(options);
        if (runFolder is null || !File.Exists(Path.Combine(runFolder, RunVerb.RunFileName)))
        {
            output.WriteLine("report: no run.json found; name a run folder, or run the run verb first.");
            return 2;
        }
        var steps = JsonSerializer.Deserialize<List<RunVerb.StepResult>>(File.ReadAllText(Path.Combine(runFolder, RunVerb.RunFileName)),
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }) ?? [];
        var measureFolder = options.Arguments.Count > 1 ? options.Arguments[1] : null;
        var frontends = steps.Select(s => s.Frontend).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var measured = frontends.ToDictionary(f => f, f => Read(measureFolder, f), StringComparer.OrdinalIgnoreCase);
        var t = options.Thresholds;
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"# Frontend comparison: {Path.GetFileName(runFolder.TrimEnd('\\', '/'))}");
        text.AppendLine();
        text.AppendLine("RAM is the frontend's own process tree (private MB, median), CPU its share of one core (median); the shared hosts are charged to none.");
        text.AppendLine();
        text.AppendLine("| Scenario | CLIs | Frontend | Repeats | Private MB | Working set MB | CPU (cores) | Handles | Threads | Note |");
        text.AppendLine("|---|---:|---|---:|---:|---:|---:|---:|---:|---|");
        foreach (var s in steps.OrderBy(s => s.Scenario).ThenBy(s => s.Clis).ThenBy(s => s.Frontend))
            text.AppendLine(CultureInfo.InvariantCulture,
                $"| {s.Scenario} | {s.Clis} | {s.Frontend} | {s.Repeats} | {N(s.PrivateMb)} | {N(s.WorkingSetMb)} | {N(s.CpuCores, "0.000")} | {N(s.Handles, "0")} | {N(s.Threads, "0")} | {s.Note ?? ""} |");
        if (measureFolder is not null)
        {
            text.AppendLine();
            text.AppendLine("| Frontend | Cold first paint ms | Echo p95 ms | Worst long task ms | Frame p95 ms |");
            text.AppendLine("|---|---:|---:|---:|---:|");
            foreach (var f in frontends)
            {
                var m = measured[f];
                text.AppendLine(CultureInfo.InvariantCulture, $"| {f} | {N(m.ColdPaintMs, "0")} | {N(m.EchoP95Ms, "0")} | {N(m.WorstLongTaskMs, "0")} | {N(m.P95FrameMs, "0")} |");
            }
        }

        // Step 1: out. Step 2: ranked by loaded RAM at the highest count, then CPU, then cold start.
        var top = steps.Where(s => s.PrivateMb is not null).Select(s => s.Clis).DefaultIfEmpty(-1).Max();
        var reasons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in frontends)
        {
            var mine = steps.Where(s => string.Equals(s.Frontend, f, StringComparison.OrdinalIgnoreCase)).ToList();
            var m = measured[f];
            if (mine.Any(s => s.Note?.Contains("ended", StringComparison.OrdinalIgnoreCase) == true)) reasons[f] = "it ended during a run (a crash)";
            else if (m.EchoP95Ms > t.EchoMs) reasons[f] = $"echo p95 {N(m.EchoP95Ms, "0")} ms is past thresholds.echoMs ({t.EchoMs})";
            else if (m.WorstLongTaskMs > t.StallMs) reasons[f] = $"a {N(m.WorstLongTaskMs, "0")} ms long task is past thresholds.stallMs ({t.StallMs})";
            else if (!mine.Any(s => s.Clis == top && s.PrivateMb is not null)) reasons[f] = "not comparable: not measured at the highest count";
        }
        var ranked = frontends.Where(f => !reasons.ContainsKey(f))
            .Select(f => (Frontend: f, Step: steps.First(s => s.Clis == top && s.PrivateMb is not null && string.Equals(s.Frontend, f, StringComparison.OrdinalIgnoreCase)), Cold: measured[f].ColdPaintMs))
            .OrderBy(r => r.Step.PrivateMb).ThenBy(r => r.Step.CpuCores).ThenBy(r => r.Cold ?? double.MaxValue).ToList();

        text.AppendLine();
        text.AppendLine("## Outcome (draft rule, docs/electron/frontend-comparison.md section 4)");
        text.AppendLine();
        foreach (var (f, why) in reasons) text.AppendLine(CultureInfo.InvariantCulture, $"- {f} is out: {why}.");
        if (ranked.Count == 0) text.AppendLine("- No frontend is left to rank.");
        else
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"- Ranked at {top} CLIs: {string.Join(", ", ranked.Select(r => $"{r.Frontend} ({N(r.Step.PrivateMb)} MB, {N(r.Step.CpuCores, "0.000")} cores)"))}.");
            var best = ranked[0];
            var tied = ranked.Skip(1).Where(r => Tied(best.Step.PrivateMb, r.Step.PrivateMb, t) && Tied(best.Step.CpuCores, r.Step.CpuCores, t)
                && Tied(best.Cold, r.Cold, t)).Select(r => r.Frontend).ToList();
            text.AppendLine(tied.Count == 0
                ? $"- Recommendation: keep {best.Frontend}; no other is inside {t.TieMarginPercent}% of it on every key."
                : $"- Recommendation: keep {best.Frontend} and {string.Join(", ", tied)}: tied inside {t.TieMarginPercent}% on every key.");
            if (string.Equals(best.Frontend, "maui", StringComparison.OrdinalIgnoreCase) && !tied.Any(f => f is "electron" or "tauri"))
                text.AppendLine("- MAUI has no Linux desktop target: a Linux node still needs Electron or Tauri (section 4, step 3).");
        }
        text.AppendLine();
        text.AppendLine("The rule is a draft and the pick is the owner's.");
        var file = Path.Combine(runFolder, ReportFileName);
        File.WriteAllText(file, text.ToString());
        output.Write(text.ToString());
        output.WriteLine($"report: written to {file}");
        return 0;
    }

    static bool Tied(double? a, double? b, ThresholdOptions t) =>
        a is null || b is null || Math.Abs(a.Value - b.Value) <= Math.Max(Math.Abs(a.Value), Math.Abs(b.Value)) * t.TieMarginPercent / 100;

    static string? Newest(StressOptions options)
    {
        var root = Path.GetDirectoryName(options.ResultsFolder(DateTime.UtcNow));
        return root is not null && Directory.Exists(root)
            ? Directory.GetDirectories(root).Where(d => File.Exists(Path.Combine(d, RunVerb.RunFileName))).OrderDescending().FirstOrDefault()
            : null;
    }

    /// <summary>A frontend's numbers from a measure folder; each null when that file or field isn't there.</summary>
    static Measured Read(string? folder, string frontend)
    {
        if (folder is null) return new(null, null, null, null);
        JsonNode? Load(string name)
        {
            var path = Path.Combine(folder, frontend, name);
            try { return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) : null; }
            catch (JsonException) { return null; }
        }
        double? Num(JsonNode? node) => node is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;
        var cold = (Load(MeasureVerb.StartupFileName)?["summaries"] as JsonArray)?
            .FirstOrDefault(s => s?["start"]?.GetValue<string>() == "cold")?["firstPaintMs"]?["median"];
        var stall = Load(MeasureVerb.StallFileName)?["sample"];
        var echo = Load(MeasureVerb.EchoFileName)?["paint"];
        return new(Num(cold), Num(echo?["p95Ms"]), Num(stall?["worstLongTaskMs"]), Num(stall?["p95FrameMs"]));
    }

    static string N(double? value, string format = "0.0") => value is { } v ? v.ToString(format, CultureInfo.InvariantCulture) : "-";
}
