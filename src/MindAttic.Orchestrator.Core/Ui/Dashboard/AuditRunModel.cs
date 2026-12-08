using System.Globalization;
using MindAttic.Orchestrator.Audit;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>The Dashboard window's Run audit (M.ORCH-T4078).</summary>
public sealed record RunAuditCommand
{
    public const string Name = "cmd.audit.run";
}

/// <summary>
/// The workspace audit without WPF (M.ORCH-T4078): <see cref="Source"/> publishes the audit slice, the last run's drift, missing
/// shared files and duplicates (<see cref="AuditRunner"/>), read from the store when the host starts (<see cref="Load"/>).
/// <see cref="RunAuditCommand"/> starts a run off the caller (<see cref="Start"/>): the slice says it's running, then holds the new
/// findings, saved as the latest; a run that fails keeps the last findings and says why.
/// </summary>
public sealed class AuditRunModel(Func<CancellationToken, AuditReport> scan, Func<AuditReport, string?> save, Func<AuditReport?> latest)
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DashboardModel, AuditRunModel> Owned = [];

    private AuditReport? shown;
    private int busy;

    /// <summary><paramref name="model"/>'s one audit model over its workspace and store; made on first use.</summary>
    public static AuditRunModel For(DashboardModel model) => Owned.GetValue(model, m =>
    {
        var runner = new AuditRunner(m.Aggregator.Options, m.Store);
        return new(runner.Scan, report => runner.TrySave(report, out var error) ? null : error, runner.Latest);
    });

    /// <summary>The audit slice; nothing found and never run until <see cref="Load"/> or a run.</summary>
    public UiSliceValue<AuditSlice> Source { get; } = new(OrchestratorStatePaths.Audit, Slice(null, false, null));

    /// <summary>Handles <see cref="RunAuditCommand"/> on <paramref name="commands"/>.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        var audit = For(model);
        commands.Declare<RunAuditCommand, bool>(RunAuditCommand.Name, "the Dashboard window's Audit tab > Run audit");
        commands.Handle<RunAuditCommand, bool>(RunAuditCommand.Name, _ => audit.Start());
    }

    /// <summary>Publishes the last saved report; none saved, or a store that can't be read, leaves the slice as it is.</summary>
    public void Load()
    {
        if (latest() is not { } report) return;
        shown = report;
        Source.Set(Slice(report, Volatile.Read(ref busy) == 1, null));
    }

    /// <summary>Starts a run off the caller; false when one is already running.</summary>
    public bool Start()
    {
        if (Volatile.Read(ref busy) == 1) return false;
        _ = Task.Run(() => Run());
        return true;
    }

    /// <summary>Scans, saves and publishes; false when a run is already going. Never throws but for cancelling.</summary>
    public bool Run(CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref busy, 1) == 1) return false;
        var log = OrchestratorLog.For("Dashboard");
        try
        {
            Source.Set(Slice(shown, true, null));
            var report = scan(ct);
            shown = report;
            Source.Set(Slice(report, false, save(report) is { } error ? "The audit ran, but its report couldn't be saved: " + error : null));
            log.Information("Audit: {Drift} drifted, {Missing} missing, {Duplicates} duplicates over {Repos} repos",
                report.Drift.Count, report.Missing.Count, report.Duplicates.Count, report.ReposScanned);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            log.Warning(ex, "The audit couldn't run");
            Source.Set(Slice(shown, false, ex.Message));
        }
        catch (OperationCanceledException)
        {
            Source.Set(Slice(shown, false, null));
            throw;
        }
        finally { Volatile.Write(ref busy, 0); }
        return true;
    }

    /// <summary>The slice for <paramref name="report"/> (null: never run).</summary>
    public static AuditSlice Slice(AuditReport? report, bool running, string? error)
    {
        report ??= AuditReport.Empty;
        return new(
            report.RanUtc == default ? null : report.RanUtc.ToString("O", CultureInfo.InvariantCulture),
            (long)report.Took.TotalMilliseconds,
            report.ReposScanned,
            report.FilesScanned,
            running,
            error,
            [.. report.Drift.Select(d => new AuditDrift(d.File, d.Repo, d.Path, d.CanonicalPath, d.CanonicalCount, d.Total, d.Variants, d.Similarity, d.IsCustom))],
            [.. report.Missing.Select(m => new AuditMissing(m.File, m.Repo, m.HaveIt, m.Eligible, m.ExamplePath))],
            [.. report.Duplicates.Select(g => new AuditDuplicate(
                [.. g.Files.Select(f => new AuditDuplicateFile(f.Repo, f.Path, f.Lines))],
                g.Identical, g.Similarity, g.SharedLines, g.SuggestedHome, g.Widespread, g.RepoCount))]);
    }
}
