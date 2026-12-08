using System.Globalization;
using System.IO;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Ui.Dashboard.People;

/// <summary>One org's pill in the switcher above the person tabs (M.ORCH-T655): its name, who's in it, and how many of its people's
/// repos need you, so one waiting in another org is seen.</summary>
public sealed record OrgRow(string Id, string Name, string Summary, int Waiting)
{
    /// <summary>The waiting count, empty at none (the pill shows no badge).</summary>
    public string Badge => Waiting > 0 ? Waiting.ToString(CultureInfo.InvariantCulture) : "";

    /// <summary>The pill's tooltip: its name, who's in it and how many need you.</summary>
    public string Tip => $"{Name}: {Summary}" + (Waiting == 0 ? "" : $". {Waiting} need{(Waiting == 1 ? "s" : "")} you.");

    public static OrgRow Of(Organization org, string summary, int waiting) => new(org.Id, org.Name, summary, waiting);
}

/// <summary>
/// Organizations above people (M.ORCH-T655): the orgs read with each snapshot and the one shown, remembered across restarts in the
/// dashboard's store. With one org there's no switcher and the default org is shown.
/// </summary>
public sealed class OrgsModel(JsonStore store)
{
    private bool restored;

    /// <summary>The orgs read with the last snapshot.</summary>
    public OrgDirectory Directory { get; private set; } = OrgDirectory.Single;

    /// <summary>The org shown.</summary>
    public string SelectedId { get; private set; } = Organization.DefaultId;

    /// <summary>Whether the switcher shows: there's a second org.</summary>
    public bool HasOrgs => Directory.HasOrgs;

    /// <summary>Takes the orgs read with a snapshot: the first time, the org shown last time; the default org once the one shown is
    /// removed. Returns whether <see cref="HasOrgs"/> changed.</summary>
    public bool Apply(OrgDirectory next)
    {
        var had = Directory.HasOrgs;
        Directory = next;
        if (!restored)
        {
            restored = true;
            if (OrgSelection.Remembered(store) is { } saved) SelectedId = saved;
        }
        if (next.Find(SelectedId) is null) SelectedId = Organization.DefaultId;
        return had != next.HasOrgs;
    }

    /// <summary>Shows org <paramref name="id"/> and remembers it; false when it's already shown or isn't an org.</summary>
    public bool Select(string id)
    {
        if (id == SelectedId || Directory.Find(id) is null) return false;
        SelectedId = id;
        try { OrgSelection.Remember(store, id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return true;
    }

    /// <summary>The orgs slice, each pill's summary and waiting count from <paramref name="pill"/>.</summary>
    public OrgsSlice Slice(Func<Organization, (string Summary, int Waiting)> pill) =>
        new([.. Directory.Orgs.Select(o => { var (summary, waiting) = pill(o); return OrgRow.Of(o, summary, waiting); })], SelectedId, HasOrgs);

    /// <summary>The orgs slice as last published (M.ORCH-T3772).</summary>
    public UiSliceValue<OrgsSlice> Source { get; } = new(Contract.OrchestratorStatePaths.Orgs, OrgsSlice.Empty);

    /// <summary>Publishes <see cref="Slice"/> with <paramref name="pill"/>'s pills.</summary>
    public void Publish(Func<Organization, (string Summary, int Waiting)> pill) => Source.Set(Slice(pill));
}
