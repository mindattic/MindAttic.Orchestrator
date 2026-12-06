using System.Globalization;
using System.Text;

namespace MindAttic.Orchestrator.Settings;

/// <summary>Where a node's data is and each table's row count (what bare <c>orchestrator db</c> prints), for
/// <see cref="StoreCutover"/>. <c>Config</c> is database.json exactly as it stood (null: none), kept to put back on a rollback
/// and never printed.</summary>
public sealed record StoreSnapshot(string Where, string? Connection, string? Config, IReadOnlyDictionary<string, long> Counts);

/// <summary>One step of a store cutover and how it went.</summary>
public sealed record StoreCutoverStep(string Name, bool Ok, string Detail);

/// <summary>What <c>orchestrator db cutover</c> does, one call per runbook step (docs/MESH_OPERATIONS.md "A node's store on
/// mindattic-01"); a test passes fakes.</summary>
public interface IStoreCutoverSteps
{
    /// <summary>Null when this node's <c>MindAttic.Orchestrator.&lt;machine&gt;</c> opens on the mesh server with its sealed mesh
    /// login; otherwise why not, naming what to run.</summary>
    string? CheckTarget();

    /// <summary>Where the data is now and each table's row count.</summary>
    StoreSnapshot Snapshot();

    /// <summary>Backs up <paramref name="before"/>'s store and returns the backup's path; throws when it can't.</summary>
    string Backup(StoreSnapshot before);

    /// <summary>Stops the daemon and the dashboard (never a TermHost, TermViewer or the gateway); whether the dashboard was running.
    /// Throws when the daemon won't stop.</summary>
    bool Stop();

    /// <summary><c>orchestrator db back</c>: the data into data/orchestrator.db, SQL Server off for this machine.</summary>
    void Back();

    /// <summary><c>orchestrator db migrate --mesh --replace</c>.</summary>
    void Migrate();

    /// <summary>Points this machine back at <paramref name="before"/>'s store, with its data.</summary>
    void RollBack(StoreSnapshot before);

    /// <summary>Starts the daemon again, and the dashboard when <paramref name="dashboard"/>; what it did.</summary>
    string Restart(bool dashboard);

    /// <summary>Status, a budget read and database.json naming the mesh store without a password: each problem found.</summary>
    IReadOnlyList<string> ReadBack();
}

/// <summary>What a store cutover did: each step, the row counts before and after, the backup and any table whose count moved.</summary>
public sealed class StoreCutoverReport
{
    public List<StoreCutoverStep> Steps { get; } = [];
    public StoreSnapshot? Before { get; set; }
    public StoreSnapshot? After { get; set; }
    public string? BackupPath { get; set; }
    public IReadOnlyList<(string Table, long Before, long After)> Mismatches { get; set; } = [];
    public bool RolledBack { get; set; }

    /// <summary>Every step ran and none failed.</summary>
    public bool Ok => Steps.Count > 0 && Steps.All(s => s.Ok) && !RolledBack;

    /// <summary>The report as text, every one of <paramref name="secrets"/> shown as <c>***</c>.</summary>
    public string Format(IEnumerable<string> secrets)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"Store cutover on {Environment.MachineName}: {(Ok ? "done" : RolledBack ? "rolled back" : "failed")}");
        foreach (var s in Steps) text.AppendLine(CultureInfo.InvariantCulture, $"  {(s.Ok ? "ok    " : "FAILED")} {s.Name,-9} {s.Detail}");
        if (BackupPath is not null) text.AppendLine(CultureInfo.InvariantCulture, $"Backup: {BackupPath}");
        if (Before is not null) text.AppendLine(CultureInfo.InvariantCulture, $"Before: {Before.Where}");
        if (After is not null) text.AppendLine(CultureInfo.InvariantCulture, $"After:  {After.Where}");
        if (Before is not null)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"  {"Table",-16} {"before",9} {"after",9}");
            foreach (var (table, rows) in Before.Counts)
            {
                var after = After is not null && After.Counts.TryGetValue(table, out var a) ? a.ToString(CultureInfo.InvariantCulture) : "-";
                var moved = Mismatches.Any(m => m.Table == table) ? "  differs" : "";
                text.AppendLine(CultureInfo.InvariantCulture, $"  {table,-16} {rows,9} {after,9}{moved}");
            }
        }
        var result = text.ToString();
        foreach (var secret in secrets) result = Mesh.MeshDbShare.Redact(result, secret);
        return result;
    }
}

/// <summary>
/// <c>orchestrator db cutover</c> (M.ORCH-T3299): moves this node's Orchestrator store to its own database on mindattic-01, the
/// runbook's steps 2-7 in order (docs/MESH_OPERATIONS.md "A node's store on mindattic-01"), stopping at the first failure. When
/// a table's row count after the move differs from before, it rolls back (repoints at the local store or file) and says which.
/// What was stopped is always started again.
/// </summary>
public static class StoreCutover
{
    /// <summary>Each table's rows where its data lives: the server's count when there is one, otherwise the file's.</summary>
    public static IReadOnlyDictionary<string, long> Authoritative(IEnumerable<(string Table, long? Server, long Local)> counts) =>
        counts.ToDictionary(c => c.Table, c => c.Server ?? c.Local, StringComparer.Ordinal);

    /// <summary>Every table whose count in <paramref name="after"/> isn't the one in <paramref name="before"/> (a table missing
    /// after counts as 0 rows).</summary>
    public static IReadOnlyList<(string Table, long Before, long After)> Mismatches(IReadOnlyDictionary<string, long> before, IReadOnlyDictionary<string, long> after) =>
        [.. before.Keys.Union(after.Keys, StringComparer.Ordinal)
            .Select(t => (Table: t, Before: before.GetValueOrDefault(t), After: after.GetValueOrDefault(t)))
            .Where(m => m.Before != m.After)];

    public static StoreCutoverReport Run(IStoreCutoverSteps steps)
    {
        var report = new StoreCutoverReport();
        bool Step(string name, Func<string> act)
        {
            try { report.Steps.Add(new(name, true, act())); return true; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { report.Steps.Add(new(name, false, ex.Message)); return false; }
        }

        if (steps.CheckTarget() is { } refused) { report.Steps.Add(new("target", false, refused)); return report; }
        report.Steps.Add(new("target", true, "this node's database opens on the mesh server"));
        if (!Step("record", () => { report.Before = steps.Snapshot(); return report.Before.Where; })) return report;
        var before = report.Before!;
        if (!Step("backup", () => report.BackupPath = steps.Backup(before))) return report;
        var dashboard = false;
        if (!Step("stop", () => { dashboard = steps.Stop(); return dashboard ? "stopped the daemon and the dashboard" : "stopped the daemon"; })) return report;

        var moved = Step("back", () => { steps.Back(); return "the data is in data/orchestrator.db"; })
            && Step("migrate", () => { steps.Migrate(); return "copied to the mesh server and switched to it"; })
            && Step("compare", () =>
            {
                report.After = steps.Snapshot();
                report.Mismatches = Mismatches(before.Counts, report.After.Counts);
                if (report.Mismatches.Count > 0)
                    throw new InvalidOperationException("row counts differ in " + string.Join(", ", report.Mismatches.Select(m => $"{m.Table} ({m.Before} -> {m.After})")));
                return $"all {before.Counts.Count} tables match";
            });
        if (!moved)
            report.RolledBack = Step("rollback", () => { steps.RollBack(before); return "pointed back at " + before.Where; });

        Step("restart", () => steps.Restart(dashboard));
        if (moved)
            Step("readback", () => steps.ReadBack() is { Count: > 0 } problems ? throw new InvalidOperationException(string.Join("; ", problems)) : "status, budget and database.json all read back");
        return report;
    }
}
