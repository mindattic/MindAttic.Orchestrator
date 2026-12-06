using System.Text.RegularExpressions;
using System.Xml.Linq;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// The dashboard's dialogs and its cog. The settings dialog (M.ORCH-T498, M.ORCH-T804) is gone: LAMP (M.ORCH-T1308) moved every
/// app-level setting to MindAttic Vault, so the cog opens MindAttic.Vault.Desktop at the Orchestrator tab (LampSettingsTests
/// covers what it calls). The org-wide login actions it also held are the Logins dialog, the shared MaModal, last in the
/// window's root grid spanning every row, opened by IsLoginsOpen and closed (Esc, its close button, the backdrop) through
/// ToggleLoginsCommand.
/// </summary>
public sealed class SettingsModalTests
{
    private static readonly XNamespace P = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Mc = "clr-namespace:MindAttic.Components.Wpf.Controls;assembly=MindAttic.Components.Wpf";

    private static string RepoRoot()
    {
        var root = TestContext.CurrentContext.TestDirectory;
        while (!Path.Exists(Path.Combine(root, ".git"))) root = Path.GetDirectoryName(root) ?? throw new AssertionException("no repo root above the tests");
        return root;
    }

    [Test]
    public void Logins_open_in_the_shared_McModal_last_in_the_root_grid()
    {
        var root = RepoRoot();
        var doc = XDocument.Load(Path.Combine(root, "src", "MindAttic.Orchestrator.Wpf", "MainWindow.xaml"));
        var grid = doc.Root!.Element(P + "Grid")!;
        var rows = grid.Element(P + "Grid.RowDefinitions")!.Elements(P + "RowDefinition").Count();

        var children = grid.Elements().ToList();
        var modal = children.Single(e => e.Name == Mc + "MaModal" && (string?)e.Attribute("IsOpen") == "{Binding IsLoginsOpen}");
        Assert.That(children.Skip(children.IndexOf(modal)).All(e => e.Name == Mc + "MaModal"), Is.True, "the modals come last in the root grid, over everything");
        Assert.That((string?)modal.Attribute("Grid.RowSpan"), Is.EqualTo(rows.ToString()), "it spans every row");
        Assert.That((string?)modal.Attribute("Grid.Row"), Is.Null.Or.EqualTo("0"));
        Assert.That((string?)modal.Attribute("CloseCommand"), Is.EqualTo("{Binding ToggleLoginsCommand}"));
        Assert.That((string?)modal.Attribute("Title"), Is.EqualTo("User Management"));
        Assert.That(modal.Element(Mc + "MaModal.Footer"), Is.Null, "nothing to save: every action acts at once");

        // No settings dialog any more, and nothing binds what it bound.
        Assert.That(children.Any(e => (string?)e.Attribute(X + "Name") == "SettingsModal"), Is.False);
        var text = File.ReadAllText(Path.Combine(root, "src", "MindAttic.Orchestrator.Wpf", "MainWindow.xaml"));
        Assert.That(text, Does.Not.Contain("IsSettingsOpen").And.Not.Contain("ToggleSettingsCommand").And.Not.Contain("{Binding Settings}")
            .And.Not.Contain("x:Name=\"SettingsTabs\""));
    }

    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static XDocument Window() => XDocument.Load(Path.Combine(RepoRoot(), "src", "MindAttic.Orchestrator.Wpf", "MainWindow.xaml"));

    private static XElement Named(XDocument doc, string name) => doc.Descendants().Single(e => (string?)e.Attribute(X + "Name") == name);

    [Test]
    public void A_single_cog_opens_the_settings_in_MindAttic_Vault()
    {
        // M.ORCH-T804: the tools end cog. LAMP (M.ORCH-T1308) put Logins beside the cog; the theme toggle that used to end
        // the row left it entirely for Vault's own Settings (M.ORCH-T1512), not used often enough to earn an icon here.
        // Since M.ORCH-T2101 the icon strip is gone: the menu bar's Dashboard menu (M.ORCH-T2100) holds those window tools.
        var doc = Window();
        foreach (var gone in new[] { "MenuBar", "MenuBarTools", "DashboardToolbar", "SettingsButton", "ToolbarSettingsButton", "SaveButton" })
            Assert.That(doc.Descendants().Any(e => (string?)e.Attribute(X + "Name") == gone), Is.False, gone);
        Assert.That(doc.Descendants(Mc + "MaToggleIcon").Where(t => (string?)t.Attribute("IsThemeToggle") == "True"), Is.Empty,
            "no theme toggle of its own any more");
        // No phone/desktop toggle (M.ORCH-T1560, removed by M.ORCH-T1567): the window's size alone switches the layout.
        Assert.That(doc.Descendants().Any(e => (string?)e.Attribute(X + "Name") == "LayoutToggle"), Is.False);

        var bar = Named(doc, "MainMenuBar");
        var labels = bar.Elements(P + "Button").ToList();
        Assert.That(labels.Select(b => (string?)b.Attribute("Tag")), Is.EqualTo(new[] { "Dashboard", "Projects", "Git", "Settings", "Shells" }));
        Assert.That(labels.All(b => (string?)b.Attribute("Click") == "MainMenu_Click"), Is.True);

        var menu = File.ReadAllText(Path.Combine(RepoRoot(), "src", "MindAttic.Orchestrator.Wpf", "MainWindow.MainMenu.cs"));
        var dashboard = menu[menu.IndexOf("case \"Dashboard\":", StringComparison.Ordinal)..menu.IndexOf("case \"Projects\":", StringComparison.Ordinal)];
        var items = Regex.Matches(dashboard, "Menu(?:Command|Action)\\(\".\", (?:(?:model\\.HasInbox|roadmapFraction is \\{ \\} done) \\? [^\\n]+? : )?\"([^\"]+)\"")
            .Select(m => m.Groups[1].Value).ToList();
        Assert.That(items, Is.EqualTo(new[] { "Team Wall", "Inbox", "Plans", "Roadmap", "Open Tickets", "User Management", "Settings", "Quick Save All", "Quicksave shown CLI", "Quick Load All" }));
        Assert.That(dashboard, Does.Contain("\"Open Tickets\", model.OpenTicketsAppCommand").And.Contain("\"User Management\", model.ToggleLoginsCommand"));
        // The cog: Segoe's Settings glyph on the Dashboard menu's Settings item, opening MindAttic Vault.
        Assert.That(dashboard, Does.Contain("MenuCommand(\"\", \"Settings\", model.OpenSettingsCommand)"));

        // Model selection lives under Settings alone (M.ORCH-T2106): its Provider and Model submenus, no combo in the Add modal.
        var settings = menu[menu.IndexOf("case \"Settings\":", StringComparison.Ordinal)..menu.IndexOf("case \"Shells\":", StringComparison.Ordinal)];
        Assert.That(settings, Does.Contain("ProviderMenu(providers)").And.Contain("ModelMenu(providers)"));
        var add = File.ReadAllText(Path.Combine(RepoRoot(), "src", "MindAttic.Orchestrator.Wpf", "OpenProjectWindow.cs"));
        Assert.That(add, Does.Not.Contain("ComboBox"));

        // The only openers of the settings: the Dashboard menu's cog and the Settings menu's own first item (M.ORCH-T2024).
        Assert.That(Regex.Matches(menu, @"\.OpenSettingsCommand\b").Count, Is.EqualTo(2));
        Assert.That(doc.Descendants().Any(e => (string?)e.Attribute("Command") == "{Binding OpenSettingsCommand}"), Is.False);
        Assert.That(doc.Descendants(P + "Button").Where(b => (string?)b.Attribute("Content") == "Settings"),
            Is.EqualTo(new[] { labels.Single(b => (string?)b.Attribute("Tag") == "Settings") }), "the menu bar's own Settings label is the only button by that name");
    }

    [Test]
    public void The_org_login_toolbar_is_the_Logins_dialogs_body()
    {
        var doc = Window();
        var modal = Named(doc, "LoginsModal");
        var toolbar = Named(doc, "OrgToolbar");
        Assert.That(toolbar.Ancestors().Contains(modal), Is.True);
        Assert.That(Named(doc, "LoginsBody").Name, Is.EqualTo(P + "ScrollViewer"), "it scrolls itself");
        foreach (var name in new[] { "NewAccountBox", "AddLoginButton", "SignInAllButton", "UsageReportButton" })
            Assert.That(Named(doc, name).Ancestors().Contains(toolbar), Is.True, name);
        Assert.That(Named(doc, "TopRow").Descendants().Any(e => (string?)e.Attribute(X + "Name") is "OrgToolbar" or "NewAccountBox"), Is.False);
        // The Team Wall's Launcher toggle that sat beside it is a Vault setting now.
        Assert.That(doc.Descendants().Any(e => (string?)e.Attribute(X + "Name") == "ExcludeLauncherToggle"), Is.False);

        var code = File.ReadAllText(Path.Combine(RepoRoot(), "src", "MindAttic.Orchestrator.Wpf", "MainWindow.xaml.cs"));
        Assert.That(code, Does.Contain("OrgToolbar.DataContext = model;"));
        // The old app-level settings dialog (M.ORCH-T498, M.ORCH-T804) is gone for good: LAMP (M.ORCH-T1308) moved every
        // app-level setting to MindAttic Vault. UserSettingsModal (M.ORCH-T1419) is a different, legitimate per-user
        // dialog (usage cutoffs), so only a bare "SettingsModal" - not preceded by "User" - should trip this.
        Assert.That(Regex.IsMatch(code, @"(?<!User)SettingsModal"), Is.False, "the old app-level SettingsModal is gone for good");
        Assert.That(code, Does.Not.Contain("SizeSettings"));
    }

    [Test]
    public void The_app_merges_the_components_theme_and_references_at_least_24_0_0()
    {
        var root = RepoRoot();
        var app = File.ReadAllText(Path.Combine(root, "src", "MindAttic.Orchestrator.Wpf", "App.xaml"));
        Assert.That(app, Does.Contain("pack://application:,,,/MindAttic.Components.Wpf;component/Theme.xaml"), "MaModal's look lives in Theme.xaml");
        var csproj = XDocument.Load(Path.Combine(root, "src", "MindAttic.Orchestrator.Wpf", "MindAttic.Orchestrator.Wpf.csproj"));
        var reference = csproj.Descendants("PackageReference").Single(r => (string?)r.Attribute("Include") == "MindAttic.Components.Wpf");
        // A floor, not an exact pin: later bumps (26.0.0, M.ORCH-T1327) keep the Glyph spinner (M.ORCH-T1331).
        Assert.That(Version.Parse(((string?)reference.Attribute("Version") ?? "0.0.0").Split('-')[0]), Is.GreaterThanOrEqualTo(new Version(24, 0, 0)),
            "M.COMP-T147: MaSpinner's Glyph design arrived in 24.0.0");
    }
}
