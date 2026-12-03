using System.Windows.Controls;
using System.Windows.Threading;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Wpf;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// The sidebar remembers its layout across restarts (M.ORCH-T2179): the draggable panels' order and every keyed panel's
/// collapsed state, nested ones included, applied at start and saved once per change.
/// </summary>
[Apartment(ApartmentState.STA)]
public sealed class SidebarPanelsTests
{
    private string dir = "";

    [SetUp]
    public void SetUp() => Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "orch-sidebar-" + Guid.NewGuid().ToString("N")));

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private JsonStore Store() => new(dir);

    private static MaPanel Panel(string key, bool draggable = true, object? content = null)
    {
        var panel = new MaPanel { IsCollapsible = true, Content = content };
        MaPanelGroup.SetPanelKey(panel, key);
        MaPanelGroup.SetIsDraggable(panel, draggable);
        return panel;
    }

    private static string Key(object item) => MaPanelGroup.GetPanelKey((MaPanel)item)!;

    [Test]
    public void The_saved_order_and_collapsed_panels_apply_at_start()
    {
        var store = Store();
        store.SaveSettings(store.LoadSettingsToChange() with
        {
            SidebarPanelOrder = ["tickets", "gone", "orgs"],
            SidebarCollapsedPanels = ["machine", "tickets.top"],
        });
        var top = Panel("tickets.top", draggable: false);
        var group = new MaPanelGroup();
        foreach (var p in new[] { Panel("orgs"), Panel("machine"), Panel("tickets", content: new StackPanel { Children = { top } }) })
            group.Items.Add(p);

        MainWindow.AttachSidebarPanels(group, store);

        Assert.That(group.Items.Cast<object>().Select(Key), Is.EqualTo(new[] { "tickets", "machine", "orgs" }),
            "listed panels take the saved order around the unlisted one; an unknown key is ignored");
        Assert.That(((MaPanel)group.Items[1]).IsExpanded, Is.False);
        Assert.That(top.IsExpanded, Is.False, "a nested panel is restored too");
        Assert.That(((MaPanel)group.Items[0]).IsExpanded, Is.True);
        Pump();
        Assert.That(store.LoadSettings().SidebarCollapsedPanels, Is.EqualTo(new[] { "machine", "tickets.top" }), "loading writes nothing back");
    }

    [Test]
    public void A_collapse_or_a_move_is_saved_keeping_every_other_setting()
    {
        var store = Store();
        store.SaveSettings(store.LoadSettingsToChange() with { MaxConcurrentSessions = 7 });
        var orgs = Panel("orgs");
        var machine = Panel("machine");
        var group = new MaPanelGroup();
        group.Items.Add(orgs);
        group.Items.Add(machine);
        MainWindow.AttachSidebarPanels(group, store);

        orgs.IsExpanded = false;
        Pump();
        var s = store.LoadSettings();
        Assert.That(s.SidebarCollapsedPanels, Is.EqualTo(new[] { "orgs" }));
        Assert.That(s.SidebarPanelOrder, Is.Empty, "no panel has moved");
        Assert.That(s.MaxConcurrentSessions, Is.EqualTo(7));

        Assert.That(group.MovePanel(machine, 0), Is.True);
        Pump();
        Assert.That(store.LoadSettings().SidebarPanelOrder, Is.EqualTo(new[] { "machine", "orgs" }));
    }

    [Test]
    public void A_layout_saved_with_this_machines_old_users_and_resources_keys_maps_to_its_one_pane()
    {
        var (order, collapsed) = MainWindow.MigrateSidebarLayout(["orgs", "host", "tickets", "users"], ["users", "orgs"]);
        Assert.That(order, Is.EqualTo(new[] { "orgs", "machine", "tickets" }), "the pane takes the first of the two places, the other is dropped");
        Assert.That(collapsed, Is.EquivalentTo(new[] { "orgs" }), "only one of the two was collapsed, so the pane shows");

        (_, collapsed) = MainWindow.MigrateSidebarLayout([], ["host", "users"]);
        Assert.That(collapsed, Is.EquivalentTo(new[] { "machine" }), "both were collapsed, so the pane is");

        (order, collapsed) = MainWindow.MigrateSidebarLayout(["machine", "orgs"], ["machine"]);
        Assert.That(order, Is.EqualTo(new[] { "machine", "orgs" }));
        Assert.That(collapsed, Is.EquivalentTo(new[] { "machine" }), "a layout in the new keys comes back as it was");
    }

    [Test]
    public void An_old_layout_applies_to_the_machine_pane_at_start()
    {
        var store = Store();
        store.SaveSettings(store.LoadSettingsToChange() with { SidebarPanelOrder = ["users", "orgs", "host"], SidebarCollapsedPanels = ["users", "host"] });
        var machine = Panel("machine");
        var group = new MaPanelGroup();
        group.Items.Add(Panel("orgs"));
        group.Items.Add(machine);

        MainWindow.AttachSidebarPanels(group, store);

        Assert.That(group.Items.Cast<object>().Select(Key), Is.EqualTo(new[] { "machine", "orgs" }));
        Assert.That(machine.IsExpanded, Is.False);
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
}
