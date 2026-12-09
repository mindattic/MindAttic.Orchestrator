using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MindAttic.Orchestrator.Client;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Slices;
using MindAttic.Orchestrator.WpfShell.Work;

namespace MindAttic.Orchestrator.WpfShell.Dashboard;

/// <summary>
/// The Dashboard's Audit tab (M.ORCH-T4504), as Electron's dashboard\AuditPanel.tsx over the audit slice: Run audit
/// (cmd.audit.run, off while a run is going or the call is out) beside when the last run was and what it scanned, a failed
/// run's error, "The last audit found nothing." when it found nothing, then the drifted copies of shared files, the shared files
/// a repo lacks and the code more than one repo holds, each list under its count.
/// </summary>
public partial class AuditPanel : UserControl, IDisposable
{
    /// <summary>Said when cmd.audit.run answers false: a run is already going.</summary>
    public const string AuditBusy = "An audit is already running.";

    private readonly OrchestratorClient _client;
    private readonly SliceViewModel<AuditSlice> _audit;
    private bool _sending;

    public AuditPanel()
    {
        InitializeComponent();
        _client = ((App)Application.Current).Host.Client;
        _audit = new SliceViewModel<AuditSlice>(_client, OrchestratorStatePaths.Audit, Dispatcher);
        _audit.PropertyChanged += (_, _) => Show();
    }

    /// <summary>How many findings the last audit holds: drifted copies, missing files and duplicates.</summary>
    public static int AuditFindings(AuditSlice? slice) => slice is null ? 0 : slice.Drift.Count + slice.Missing.Count + slice.Duplicates.Count;

    private static string Percent(double similarity) => $"{Math.Round(similarity * 100, MidpointRounding.AwayFromZero):N0}%";

    /// <summary>The line beside Run audit: when the last run was and what it scanned, or that none has run, as audit.ts's auditSummary.</summary>
    public static string AuditSummary(AuditSlice slice)
    {
        if (slice.RanUtc is null || !DateTimeOffset.TryParse(slice.RanUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var ran))
            return slice.Running ? "Running the first audit..." : "No audit has run yet.";
        return string.Join(" · ", new[]
        {
            slice.Running ? "Running; the findings are the last run's" : "",
            $"Ran {ran.ToLocalTime().DateTime.ToString(CultureInfo.CurrentCulture)}",
            $"{slice.ReposScanned:N0} repos",
            $"{slice.FilesScanned:N0} files",
            $"took {slice.TookMs / 1000.0:#,0.#}s",
        }.Where(part => part.Length > 0));
    }

    /// <summary>How like the most common copy it is and how many repos hold that copy.</summary>
    public static string DriftNote(AuditDrift drift) => $"{Percent(drift.Similarity)} like the copy {drift.CanonicalCount:N0} of {drift.Total:N0} repos hold";

    /// <summary>How many of the repos that could hold it do.</summary>
    public static string MissingNote(AuditMissing missing) => $"{missing.HaveIt:N0} of {missing.Eligible:N0} repos have it";

    /// <summary>How alike its files are, over how many repos, and where it would live.</summary>
    public static string DuplicateNote(AuditDuplicate duplicate) => string.Join(" · ", new[]
    {
        duplicate.Identical ? "identical" : $"{Percent(duplicate.Similarity)} alike",
        $"{duplicate.SharedLines:N0} shared lines",
        $"{duplicate.RepoCount:N0} repos",
        duplicate.SuggestedHome.Length > 0 ? $"home: {duplicate.SuggestedHome}" : "",
    }.Where(part => part.Length > 0));

    public void Dispose() => _audit.Dispose();

    private async void OnRun(object sender, RoutedEventArgs e)
    {
        _sending = true;
        Say("");
        Show();
        string said;
        try
        {
            var started = await _client.CallAsync<bool?>(OrchestratorMethodNames.CmdAuditRun, new CmdAuditRunParams()).ConfigureAwait(true);
            said = started == false ? AuditBusy : "";
        }
        catch (Exception error)
        {
            said = error.Message;
        }
        _sending = false;
        Say(said);
        Show();
    }

    private void Say(string text)
    {
        Message.Text = text;
        Message.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Show()
    {
        if (_audit.Value is not { } slice) return;
        Connecting.Visibility = Visibility.Collapsed;
        Scroller.Visibility = Visibility.Visible;
        Run.IsEnabled = !slice.Running && !_sending;
        Busy.Visibility = slice.Running ? Visibility.Visible : Visibility.Collapsed;
        Summary.Text = AuditSummary(slice);

        Findings.Children.Clear();
        if (slice.Error is { } error)
        {
            var failed = WorkRow.Create(WorkRow.Badge("Failed", "bad"), WorkRow.Line(error));
            failed.ToolTip = error;
            AutomationProperties.SetAutomationId(failed, "AuditError");
            Findings.Children.Add(failed);
        }
        if (AuditFindings(slice) == 0 && slice.RanUtc is not null && slice.Error is null)
            Findings.Children.Add(WorkRow.Empty("The last audit found nothing."));

        if (slice.Drift.Count > 0)
        {
            var section = Section("Drift", slice.Drift.Count);
            foreach (var drift in slice.Drift)
            {
                var row = WorkRow.Create(
                    WorkRow.Repo(drift.Repo),
                    WorkRow.Line(drift.File),
                    drift.Custom ? WorkRow.Badge("Custom", "info") : null,
                    WorkRow.Note(DriftNote(drift)));
                row.ToolTip = $"{drift.Path}\n{drift.CanonicalPath}";
                section.Children.Add(row);
            }
        }
        if (slice.Missing.Count > 0)
        {
            var section = Section("Missing files", slice.Missing.Count);
            foreach (var missing in slice.Missing)
            {
                var row = WorkRow.Create(WorkRow.Repo(missing.Repo), WorkRow.Line(missing.File), WorkRow.Note(MissingNote(missing)));
                row.ToolTip = missing.ExamplePath;
                section.Children.Add(row);
            }
        }
        if (slice.Duplicates.Count > 0)
        {
            var section = Section("Duplicates", slice.Duplicates.Count);
            foreach (var duplicate in slice.Duplicates)
            {
                var paths = duplicate.Files.Select(file => $"{file.Repo}: {file.Path}").ToList();
                var row = WorkRow.Create(
                    WorkRow.Line(string.Join(" · ", paths)),
                    duplicate.Widespread ? WorkRow.Badge("Widespread", "neutral") : null,
                    WorkRow.Note(DuplicateNote(duplicate)));
                row.ToolTip = string.Join("\n", paths);
                section.Children.Add(row);
            }
        }
    }

    private StackPanel Section(string label, int count)
    {
        var section = new StackPanel();
        AutomationProperties.SetName(section, label);
        section.Children.Add(WorkRow.Heading(WorkRow.Label(label, count)));
        Findings.Children.Add(section);
        return section;
    }
}
