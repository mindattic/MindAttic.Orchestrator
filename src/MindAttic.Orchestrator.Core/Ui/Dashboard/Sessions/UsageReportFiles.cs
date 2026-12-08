using MindAttic.Orchestrator.Budget;

namespace MindAttic.Orchestrator.Ui.Dashboard.Sessions;

/// <summary>The usage report as files to share (M.ORCH-T685): an HTML page and a Markdown file of the same name.</summary>
public static class UsageReportFiles
{
    /// <summary>Writes <paramref name="report"/> into <paramref name="folder"/> as an HTML page and a Markdown file of the same
    /// name (<see cref="UsageReport.FileName"/>); returns the page's path.</summary>
    public static string Write(UsageReport report, string folder)
    {
        ArgumentNullException.ThrowIfNull(report);
        var html = Path.Combine(folder, UsageReport.FileName(report.GeneratedUtc, ".html"));
        report.WriteFile(html);
        report.WriteFile(Path.ChangeExtension(html, ".md"));
        return html;
    }
}
