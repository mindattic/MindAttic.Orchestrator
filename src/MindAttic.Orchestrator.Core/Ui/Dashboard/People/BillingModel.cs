using MindAttic.Orchestrator.Billing;

namespace MindAttic.Orchestrator.Ui.Dashboard.People;

/// <summary>
/// Who every CLI bills (M.ORCH-T436): "Claude Team: you (org)" or "API KEY: sk-ant-...WXYZ" (masked), what the last switch did, and
/// the CLIs billing the other thing (M.ORCH-T628). It only shows the status the daemon published; nothing here picks a billing
/// destination, so the API key is never chosen on its own.
/// </summary>
public sealed class BillingModel : IUiSliceSource
{
    /// <summary>How long what the last switch did stays up, as a toast would.</summary>
    public static readonly TimeSpan MessageLife = TimeSpan.FromMinutes(2);

    private DateTime messageUtc;

    /// <summary>The status read with the last snapshot; null before the first.</summary>
    public BillingStatus? Status { get; private set; }

    /// <summary>What the last switch or sign-in did, empty once it's older than <see cref="MessageLife"/> at a snapshot.</summary>
    public string Message { get; private set; } = "";

    /// <summary>Whether the Vault's API key bills every CLI right now.</summary>
    public bool IsOnApiKey => Status?.Mode == BillingModes.Api;

    /// <summary>"Billing: Claude Team: pdftransferjr@mindattic.com (MindAttic)" or "Billing: API KEY: sk-ant-...WXYZ".</summary>
    public string Headline => Status is null ? "" : $"Billing: {Status.Headline}";

    /// <summary>What needs saying under it: what the last switch did, a problem, and the CLIs billing the other thing.</summary>
    public string Detail => string.Join(" ", new[] { Message, DetailOf(Status) }.Where(s => s.Length > 0));

    /// <summary>Every open CLI's own billing, one line each.</summary>
    public IReadOnlyList<string> Clis(DateTime nowUtc) => Status is null ? [] : BillingText.Lines(Status, nowUtc);

    /// <summary>Takes the status read with a snapshot, dropping a message older than <see cref="MessageLife"/>.</summary>
    public void Apply(BillingStatus? status, DateTime nowUtc)
    {
        Status = status;
        if (nowUtc - messageUtc > MessageLife) Message = "";
        Changed?.Invoke();
    }

    /// <summary>Says what a switch or sign-in is doing, kept up for <see cref="MessageLife"/>.</summary>
    public void Say(string text, DateTime nowUtc)
    {
        Message = text;
        messageUtc = nowUtc;
        Changed?.Invoke();
    }

    /// <summary>The billing slice as it stands.</summary>
    public BillingSlice Slice(DateTime nowUtc) => new(Status?.Mode, IsOnApiKey, Headline, Detail, Clis(nowUtc));

    /// <summary>Raised after <see cref="Apply"/> or <see cref="Say"/>, on the caller's thread.</summary>
    public event Action? Changed;

    string IUiSliceSource.StatePath => Contract.OrchestratorStatePaths.Billing;

    object IUiSliceSource.Slice() => Slice(DateTime.UtcNow);

    /// <summary>The problem, and how many open CLIs bill the other thing and how many of those only you can restart.</summary>
    public static string DetailOf(BillingStatus? status)
    {
        if (status is null) return "";
        var parts = new List<string>();
        if (status.Problem is { } problem) parts.Add(problem);
        if (status.Mismatched is { Count: > 0 } off)
        {
            var other = BillingModes.Name(BillingModes.Other(status.Mode));
            var manual = off.Where(c => c.Restart is "manual" or "refused").ToList();
            parts.Add($"{off.Count} open CLI{(off.Count == 1 ? "" : "s")} still bill{(off.Count == 1 ? "s" : "")} {other}" +
                      (off.Count > manual.Count ? $"; {off.Count - manual.Count} restart{(off.Count - manual.Count == 1 ? "s" : "")} through the Launcher at the next idle point" : "") +
                      (manual.Count > 0 ? $"; restart by hand: {string.Join(", ", manual.Select(c => $"{c.Where} (pid {c.Pid})"))}" : "") + ".");
        }
        else if (status.Mode == BillingModes.Api) parts.Add("For emergencies only: switch back to Claude Team when it's over.");
        return string.Join(" ", parts);
    }
}
