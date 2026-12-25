using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Ui.Dashboard;
using MindAttic.Tickets.Log;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>Automatic dispatch's provider (M.ORCH-T5632): Claude while any login has room, else the spillover provider under its cap.</summary>
public sealed class ProviderChoiceTests
{
    private static readonly DateTime Now = new(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);
    private static readonly OrchestratorSettings On = new() { ProviderSpillover = "Codex" };
    private static readonly Ticket Work = new("A-T1", "2026-12-25", "fix", "open", "summary of A-T1", "");
    private static readonly QueueItem Item = new("A", @"D:\W\A", Work, 0, null, false);

    private static Pace P(bool stop) => new(stop ? PaceMode.Over : PaceMode.Open, 4, 0, 0, null, "5-hour", Now.AddHours(1), "") { Stop = stop };

    private static Snapshot Snap(bool globalOut, bool ownOut, params (string Window, double Used, int ResetsInMinutes)[] codex) =>
        new(Now, [new RepoStatus("A", @"D:\W\A", RepoState.Dormant, [], [], [Work], null, default)], [])
        {
            GlobalEmail = "ryan@example.com", Pace = P(globalOut),
            Accounts = [new AccountPace("amy@example.com", @"C:\x\a", null, default!, P(ownOut), null, 0)],
            ProviderUsage = [new(Providers.Codex, default, default,
                [.. codex.Select(c => new ProviderLimit(Providers.Codex, c.Window, c.Used, Now.AddMinutes(c.ResetsInMinutes), Now))])],
        };

    private static string Pick(Snapshot snapshot, OrchestratorSettings? settings = null, QueueItem? item = null) =>
        ProviderChoice.For(item ?? Item, snapshot, settings ?? On, OrgRouting.Single);

    [Test]
    public void It_spills_only_when_switched_on_and_every_claude_login_is_at_its_cutoff()
    {
        Assert.That(new OrchestratorSettings().ProviderSpillover, Is.EqualTo("Off"));
        Assert.That(Pick(Snap(true, true), new OrchestratorSettings()), Is.EqualTo("Claude"), "off by default");
        Assert.That(Pick(Snap(true, true)), Is.EqualTo("Codex"));
        Assert.That(Pick(Snap(true, false)), Is.EqualTo("Claude"), "one login still has room");
        Assert.That(Pick(Snap(false, true)), Is.EqualTo("Claude"));
        Assert.That(Pick(Snap(true, true) with { GlobalEmail = null, Accounts = [] }), Is.EqualTo("Claude"), "no login known isn't one run out");
        Assert.That(Pick(Snap(true, true), item: Item with { Assignee = "amy@example.com" }), Is.EqualTo("Claude"), "an assigned ticket is its login's");
    }

    [Test]
    public void The_spillover_providers_own_cap_holds_on_either_window_until_it_resets()
    {
        Assert.That(Pick(Snap(true, true, ("5h", 89, 60), ("7d", 50, 600))), Is.EqualTo("Codex"));
        Assert.That(Pick(Snap(true, true, ("5h", 90, 60))), Is.EqualTo("Claude"));
        Assert.That(Pick(Snap(true, true, ("5h", 10, 60), ("7d", 95, 600))), Is.EqualTo("Claude"));
        Assert.That(Pick(Snap(true, true, ("5h", 100, -1))), Is.EqualTo("Codex"), "that window has reset");
        Assert.That(Pick(Snap(true, true, ("5h", 100, 60)), On with { ProviderCapPercent = 0 }), Is.EqualTo("Codex"), "0 never holds");
    }

    [Test]
    public void With_one_org_the_next_ticket_starts_on_codex_while_claude_is_out_and_waits_for_claude_otherwise()
    {
        var dir = Path.Combine(Path.GetTempPath(), "spillover-" + Guid.NewGuid().ToString("N"));
        try
        {
            var opened = new List<string>();
            var reach = new OrgReach(new JsonStore(dir))
            {
                StillOpen = (_, _) => true, MainlineOf = _ => "main",
                OpenTab = (_, _, provider) => { opened.Add(provider); return new Dispatcher.Result(true, "Opened.", null); },
            };
            var pilots = new Dictionary<int, IReadOnlyList<string>> { [7] = ["A"] };
            IReadOnlyList<string> Tick(Snapshot s, OrchestratorSettings settings, DateTime at) =>
                reach.Tick(Scheduler.Plan(s, settings, []), s, settings, OrgRouting.Single, pilots, new Dictionary<int, string?>(), at);

            Tick(Snap(true, true), new OrchestratorSettings(), Now);
            Tick(Snap(true, false), On, Now);
            Assert.That(opened, Is.Empty);
            Assert.That(Tick(Snap(true, true), On, Now).Single(), Does.StartWith("spillover: "));
            Tick(Snap(true, true), On, Now.AddSeconds(30));
            Assert.That(opened, Is.EqualTo(new[] { "Codex" }), "one, then none until the spacing has passed");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public void The_setting_is_listed_and_round_trips()
    {
        Assert.That(SettingChange.List(new OrchestratorSettings()).Select(r => r.Name), Does.Contain(nameof(OrchestratorSettings.ProviderSpillover)));
        Assert.That(OrchestratorVaultSettings.From(On).ApplyTo(new OrchestratorSettings(), null).ProviderSpillover, Is.EqualTo("Codex"));
        Assert.That(new OrchestratorVaultSettings { ProviderSpillover = "nonsense" }.ApplyTo(On, null).ProviderSpillover, Is.EqualTo("Off"));
    }
}
