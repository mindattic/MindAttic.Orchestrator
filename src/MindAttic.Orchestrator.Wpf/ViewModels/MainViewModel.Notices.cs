using System.ComponentModel;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>One red (<paramref name="IsError"/>) or orange status-bar message in full, with what its tooltip says.</summary>
public sealed record StatusNotice(bool IsError, string Text, string Detail);

/// <summary>
/// The status bar's notifications icon (M.ORCH-T2723): every red and orange status-bar message, which the bar itself cuts off,
/// gathered so the icon can count them and its window can show them in full, copyable.
/// </summary>
public sealed partial class MainViewModel
{
    private static readonly HashSet<string> NoticeSources =
        [nameof(AllocatePausedText), nameof(TicketsLoadingText), nameof(DiskHoldText), nameof(MeshDownText), nameof(MeshSchemaText), nameof(Warnings)];

    /// <summary>Every red and orange status-bar message now showing, the red ones first.</summary>
    public IReadOnlyList<StatusNotice> StatusNotices
    {
        get
        {
            var notices = new List<StatusNotice>();
            if (Warnings.Count > 0) notices.Add(new(true, WarningsText.Replace(", hover for details", ""), string.Join(Environment.NewLine, Warnings)));
            if (DiskHoldText.Length > 0) notices.Add(new(true, DiskHoldText, DiskHoldToolTip));
            if (MeshDownText.Length > 0) notices.Add(new(true, MeshDownText, MeshDownToolTip));
            if (MeshSchemaText.Length > 0) notices.Add(new(false, MeshSchemaText, ""));
            if (AllocatePausedText.Length > 0) notices.Add(new(false, AllocatePausedText, AllocatePausedToolTip));
            if (TicketsLoadingText.Length > 0) notices.Add(new(false, TicketsLoadingText, "The ticket database is slow to answer; the dashboard fills in once it does"));
            return notices;
        }
    }

    /// <summary>How many messages the icon counts, or empty when none.</summary>
    public string NoticeCountText => StatusNotices.Count is var n and > 0 ? n.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";

    /// <summary>A red message is among them: the icon shows in MaBad.</summary>
    public bool HasErrorNotice => StatusNotices.Any(n => n.IsError);

    /// <summary>Only orange messages are: the icon shows in MaWarn.</summary>
    public bool HasWarningNotice => StatusNotices.Count > 0 && !HasErrorNotice;

    /// <summary>The icon's tooltip.</summary>
    public string NoticesToolTip => StatusNotices.Count switch
    {
        0 => "No problems or warnings",
        1 => "1 problem or warning: click to read it in full",
        var n => $"{n} problems and warnings: click to read them in full",
    };

    /// <summary>Every message and its detail as plain text, for the window's Copy all.</summary>
    internal static string NoticesText(IEnumerable<StatusNotice> notices) =>
        string.Join(Environment.NewLine + Environment.NewLine, notices.Select(n =>
            $"[{(n.IsError ? "Error" : "Warning")}] {n.Text}" + (n.Detail.Length > 0 ? Environment.NewLine + n.Detail : "")));

    private void OnNoticeSourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not { } name || !NoticeSources.Contains(name)) return;
        Raise(nameof(StatusNotices));
        Raise(nameof(NoticeCountText));
        Raise(nameof(HasErrorNotice));
        Raise(nameof(HasWarningNotice));
        Raise(nameof(NoticesToolTip));
    }
}
