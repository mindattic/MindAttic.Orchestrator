using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard.People;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3689: users, orgs and billing run in Core with no WPF. <see cref="OrgsModel"/> restores, keeps and falls back from
/// the org shown; <see cref="BillingModel"/> shows only the published status, never choosing the API key itself, and ages out what
/// the last switch said; <see cref="UserCredential"/> saves, loads and deletes a roster member's credential.</summary>
public sealed class PeopleModelsTests
{
    private readonly TempDirs temp = new();

    [TearDown]
    public void TearDown() => temp.DeleteAll();

    private static readonly Organization Acme = new("acme", "Acme", 1);
    private static readonly OrgDirectory TwoOrgs = new([Organization.Default, Acme], []);

    [Test]
    public void Orgs_restore_the_remembered_org_and_fall_back_to_the_default_once_it_is_gone()
    {
        var store = new JsonStore(temp.New());
        OrgSelection.Remember(store, "acme");
        var model = new OrgsModel(store);

        Assert.That(model.Apply(TwoOrgs), Is.True, "a second org shows the switcher");
        Assert.That(model.SelectedId, Is.EqualTo("acme"));
        Assert.That(model.Apply(TwoOrgs), Is.False);

        Assert.That(model.Apply(OrgDirectory.Single), Is.True);
        Assert.That(model.SelectedId, Is.EqualTo(Organization.DefaultId));
        Assert.That(model.HasOrgs, Is.False);
    }

    [Test]
    public void Orgs_select_only_a_known_other_org_and_remember_it()
    {
        var store = new JsonStore(temp.New());
        var model = new OrgsModel(store);
        model.Apply(TwoOrgs);

        Assert.That(model.Select(Organization.DefaultId), Is.False, "already shown");
        Assert.That(model.Select("nowhere"), Is.False);
        Assert.That(model.Select("acme"), Is.True);
        Assert.That(OrgSelection.Remembered(store), Is.EqualTo("acme"));

        var slice = model.Slice(o => (o.Name + " people", o.IsDefault ? 0 : 2));
        Assert.That(slice.SelectedId, Is.EqualTo("acme"));
        Assert.That(slice.HasOrgs, Is.True);
        Assert.That(slice.Orgs.Select(o => o.Id), Is.EqualTo(new[] { Organization.DefaultId, "acme" }));
        Assert.That(slice.Orgs[0].Badge, Is.Empty);
        Assert.That(slice.Orgs[1].Badge, Is.EqualTo("2"));
        Assert.That(slice.Orgs[1].Tip, Is.EqualTo("Acme: Acme people. 2 need you."));
    }

    [Test]
    public void Billing_shows_the_published_mode_and_ages_out_the_last_message()
    {
        var now = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var model = new BillingModel();
        Assert.That(model.Slice(now), Is.EqualTo(BillingSlice.Empty with { Clis = model.Slice(now).Clis }));
        Assert.That(model.IsOnApiKey, Is.False, "nothing published: never on the API key by default");

        model.Apply(new BillingStatus(BillingModes.Team, now, "Claude Team: a@example.com (MindAttic)", []), now);
        Assert.That(model.IsOnApiKey, Is.False);
        Assert.That(model.Headline, Is.EqualTo("Billing: Claude Team: a@example.com (MindAttic)"));

        model.Say("Signing every account in to its own login…", now);
        model.Apply(model.Status, now + TimeSpan.FromMinutes(1));
        Assert.That(model.Detail, Is.EqualTo("Signing every account in to its own login…"));
        model.Apply(model.Status, now + BillingModel.MessageLife + TimeSpan.FromSeconds(1));
        Assert.That(model.Detail, Is.Empty);

        model.Apply(new BillingStatus(BillingModes.Api, now, "API KEY: sk-ant-...WXYZ", []), now);
        var slice = model.Slice(now);
        Assert.That(slice.Mode, Is.EqualTo(BillingModes.Api));
        Assert.That(slice.IsOnApiKey, Is.True);
        Assert.That(slice.Detail, Is.EqualTo("For emergencies only: switch back to Claude Team when it's over."));
    }

    [Test]
    public void A_credential_saves_loads_and_deletes_for_each_roster_member()
    {
        var store = new RosterCredentialStore(temp.New());
        var members = new[] { new Member { Email = "b@example.com" }, new Member { Email = "a@example.com" } };

        var rows = UserCredential.ForRoster(members, store);
        Assert.That(rows.Select(r => r.Email), Is.EqualTo(new[] { "a@example.com", "b@example.com" }));
        Assert.That(rows.All(r => !r.HasCredential), Is.True);

        rows[0].Password = "hunter2";
        rows[0].Save();
        Assert.That(rows[0].Row, Is.EqualTo(new UserCredentialRow("a@example.com", rows[0].Name, "hunter2", true, "Saved.")));

        var again = UserCredential.ForRoster(members, store);
        Assert.That(again[0].Password, Is.EqualTo("hunter2"));
        Assert.That(again[0].HasCredential, Is.True);
        Assert.That(again[1].HasCredential, Is.False);

        again[0].Delete();
        Assert.That(again[0].Row, Is.EqualTo(new UserCredentialRow("a@example.com", again[0].Name, "", false, "Deleted.")));
        Assert.That(store.Get("a@example.com"), Is.Null);
    }
}
