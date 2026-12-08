using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard.Notices;
using MindAttic.Orchestrator.Wpf.ViewModels;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The dashboard's toast and notice collections are capped by <see cref="OrchestratorSettings.MaxToasts"/> and
/// <see cref="OrchestratorSettings.MaxNotices"/> (M.ORCH-T3194), the oldest trimmed first.</summary>
public sealed class NoticeToastCapSettingTests
{
    [TearDown]
    public void TearDown() => DashboardTimings.Apply(new OrchestratorSettings());

    [Test]
    public void The_defaults_are_four_toasts_and_fifty_notices()
    {
        Assert.That(new OrchestratorSettings().MaxToasts, Is.EqualTo(4));
        Assert.That(new OrchestratorSettings().MaxNotices, Is.EqualTo(50));
        Assert.That(new OrchestratorVaultSettings().MaxToasts, Is.EqualTo(4));
        Assert.That(new OrchestratorVaultSettings().MaxNotices, Is.EqualTo(50));
        Assert.That(MainViewModel.MaxToasts, Is.EqualTo(4));
        Assert.That(DashboardTimings.MaxNotices, Is.EqualTo(50));
    }

    [TestCase(10, 10)]
    [TestCase(0, 1)]
    [TestCase(-3, 1)]
    [TestCase(500, 100)]
    public void The_toast_cap_is_kept_in_range(int setting, int cap)
    {
        DashboardTimings.Apply(new OrchestratorSettings { MaxToasts = setting });
        Assert.That(MainViewModel.MaxToasts, Is.EqualTo(cap));
    }

    [TestCase(10, 10)]
    [TestCase(0, 1)]
    [TestCase(5000, 1000)]
    public void The_notice_cap_is_kept_in_range(int setting, int cap)
    {
        DashboardTimings.Apply(new OrchestratorSettings { MaxNotices = setting });
        Assert.That(DashboardTimings.MaxNotices, Is.EqualTo(cap));
    }

    [Test]
    public void Toasts_past_the_setting_are_trimmed_oldest_last()
    {
        DashboardTimings.Apply(new OrchestratorSettings { MaxToasts = 2 });
        var now = DateTime.UtcNow;
        var toasts = Enumerable.Range(1, 5)
            .Select(i => new ToastViewModel($"t{i}", "", System.Windows.Media.Brushes.Gray, null) { CreatedUtc = now })
            .ToList();
        var newest = toasts.Take(2).ToList();

        MainViewModel.PruneToasts(toasts, now);

        Assert.That(toasts, Is.EqualTo(newest));
    }

    [Test]
    public void Notices_past_the_cap_are_left_out_keeping_the_first()
    {
        var notices = Enumerable.Range(1, 5).Select(i => new StatusNotice(i <= 2, $"n{i}", "")).ToList();

        Assert.That(MainViewModel.CapNotices(notices, 3).Select(n => n.Text), Is.EqualTo(new[] { "n1", "n2", "n3" }));
        Assert.That(MainViewModel.CapNotices(notices, 9), Has.Count.EqualTo(5));
    }

    [Test]
    public void The_vault_values_are_clamped_into_the_settings()
    {
        var applied = new OrchestratorVaultSettings { MaxToasts = 0, MaxNotices = 99999 }.ApplyTo(new OrchestratorSettings(), null);
        Assert.That(applied.MaxToasts, Is.EqualTo(1));
        Assert.That(applied.MaxNotices, Is.EqualTo(1000));
        var back = OrchestratorVaultSettings.From(new OrchestratorSettings { MaxToasts = 7, MaxNotices = 70 });
        Assert.That((back.MaxToasts, back.MaxNotices), Is.EqualTo((7, 70)));
    }
}
