using System.Windows.Media;
using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Ui.Dashboard.People;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>
/// Who every CLI bills (M.ORCH-T436), in the tooltip of the Accounts view's billing button, and what's being done about the CLIs
/// billing the other thing, on the line under the view's toolbar (M.ORCH-T628). The Core <see cref="BillingModel"/> holds it
/// (M.ORCH-T3689).
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>This tab's billing; the global tab's is the dashboard's, which UiHost publishes (M.ORCH-T3772).</summary>
    private BillingModel billingModel => IsGlobalTab ? dashboard.Billing : ownBillingModel ??= new();
    private BillingModel? ownBillingModel;

    /// <summary>"Billing: Claude Team: pdftransferjr@mindattic.com (MindAttic)" or "Billing: API KEY: sk-ant-...WXYZ".</summary>
    public string BillingHeadline => billingModel.Headline;

    /// <summary>Amber while the API key bills (emergencies only), so it's never left on unnoticed.</summary>
    public Brush BillingBrush => billingModel.IsOnApiKey ? Palette.Waiting : Palette.Working;

    /// <summary>What needs saying under it: what the last switch did, a problem, and the CLIs billing the other thing.</summary>
    public string BillingDetail => billingModel.Detail;

    /// <summary>Every open CLI's own billing, one line each, for the tooltip.</summary>
    public string BillingClis => string.Join(Environment.NewLine, billingModel.Clis(DateTime.UtcNow));

    /// <summary>The problem, and how many open CLIs bill the other thing and how many of those only you can restart.</summary>
    internal static string DetailOf(BillingStatus? status) => BillingModel.DetailOf(status);

    private void ApplyBilling(Snapshot next)
    {
        billingModel.Apply(next.Billing, DateTime.UtcNow);
        Raise(nameof(IsOnApiKey)); Raise(nameof(BillingHeadline)); Raise(nameof(BillingBrush)); Raise(nameof(BillingDetail)); Raise(nameof(BillingClis));
        RaiseTabStatus();
    }
}
