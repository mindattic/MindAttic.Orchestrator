using MindAttic.Orchestrator.Client.Hosting;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Blazor.Tests.Hosting;

/// <summary>The MAUI app's waits and their environment overrides (M.ORCH-T4287).</summary>
[TestFixture]
public class BackendOptionsTests
{
    private static Func<string, string?> Env(params (string Name, string Value)[] set) =>
        name => set.FirstOrDefault(s => s.Name == name).Value;

    [Test]
    public void FromEnvironment_with_nothing_set_is_the_defaults()
    {
        Assert.That(BackendOptions.FromEnvironment("maui", Env()), Is.EqualTo(new BackendOptions("maui")));
    }

    [Test]
    public void FromEnvironment_reads_each_wait_by_its_upper_case_name()
    {
        var options = BackendOptions.FromEnvironment("maui", Env(
            ("MINDATTIC_MAUI_HELLOTIMEOUTMS", "1500"),
            ("MINDATTIC_MAUI_DISCOVERYTIMEOUTMS", "2000"),
            ("MINDATTIC_MAUI_DISCOVERYPOLLMS", "50"),
            ("MINDATTIC_MAUI_WATCHINTERVALMS", "300"),
            ("MINDATTIC_MAUI_BACKOFFINITIALMS", "10"),
            ("MINDATTIC_MAUI_BACKOFFMAXMS", "400"),
            ("MINDATTIC_MAUI_BACKOFFMULTIPLIER", "1.5"),
            ("MINDATTIC_MAUI_BACKOFFJITTER", "0.1"),
            ("MINDATTIC_MAUI_CRASHLOOPMAXRESTARTS", "2"),
            ("MINDATTIC_MAUI_CRASHLOOPWINDOWMS", "5000"),
            ("MINDATTIC_MAUI_UIPATCHBATCHMS", "40"),
            ("MINDATTIC_MAUI_REQUESTTIMEOUTMS", "9000")));

        Assert.That(options, Is.EqualTo(new BackendOptions("maui")
        {
            HelloTimeoutMs = 1500,
            DiscoveryTimeoutMs = 2000,
            DiscoveryPollMs = 50,
            WatchIntervalMs = 300,
            BackoffInitialMs = 10,
            BackoffMaxMs = 400,
            BackoffMultiplier = 1.5,
            BackoffJitter = 0.1,
            CrashLoopMaxRestarts = 2,
            CrashLoopWindowMs = 5000,
            UiPatchBatchMs = 40,
            RequestTimeoutMs = 9000,
        }));
    }

    [Test]
    public void FromEnvironment_keeps_a_value_within_its_range()
    {
        var options = BackendOptions.FromEnvironment("maui", Env(
            ("MINDATTIC_MAUI_HELLOTIMEOUTMS", "1"),
            ("MINDATTIC_MAUI_WATCHINTERVALMS", "999999999"),
            ("MINDATTIC_MAUI_BACKOFFJITTER", "7"),
            ("MINDATTIC_MAUI_UIPATCHBATCHMS", "-5")));

        Assert.Multiple(() =>
        {
            Assert.That(options.HelloTimeoutMs, Is.EqualTo(100));
            Assert.That(options.WatchIntervalMs, Is.EqualTo(60_000));
            Assert.That(options.BackoffJitter, Is.EqualTo(1));
            Assert.That(options.UiPatchBatchMs, Is.EqualTo(0));
        });
    }

    [Test]
    public void FromEnvironment_ignores_a_value_that_is_not_a_number()
    {
        var options = BackendOptions.FromEnvironment("maui", Env(
            ("MINDATTIC_MAUI_HELLOTIMEOUTMS", "soon"),
            ("MINDATTIC_MAUI_BACKOFFMULTIPLIER", "")));

        Assert.That(options, Is.EqualTo(new BackendOptions("maui")));
    }

    [Test]
    public void BackoffDelayMs_grows_from_the_first_wait_and_stops_at_the_longest()
    {
        var options = new BackendOptions("maui") { BackoffInitialMs = 250, BackoffMaxMs = 10_000, BackoffMultiplier = 2, BackoffJitter = 0 };

        Assert.Multiple(() =>
        {
            Assert.That(options.BackoffDelayMs(1, 0.5), Is.EqualTo(250));
            Assert.That(options.BackoffDelayMs(2, 0.5), Is.EqualTo(500));
            Assert.That(options.BackoffDelayMs(4, 0.5), Is.EqualTo(2_000));
            Assert.That(options.BackoffDelayMs(40, 0.5), Is.EqualTo(10_000));
            Assert.That(options.BackoffDelayMs(0, 0.5), Is.EqualTo(250));
        });
    }

    [Test]
    public void BackoffDelayMs_varies_by_the_jitter_either_way_and_never_passes_the_longest()
    {
        var options = new BackendOptions("maui") { BackoffInitialMs = 1_000, BackoffMaxMs = 1_200, BackoffMultiplier = 2, BackoffJitter = 0.3 };

        Assert.Multiple(() =>
        {
            Assert.That(options.BackoffDelayMs(1, 0), Is.EqualTo(700));
            Assert.That(options.BackoffDelayMs(1, 0.5), Is.EqualTo(1_000));
            Assert.That(options.BackoffDelayMs(1, 1), Is.EqualTo(1_200));
        });
    }
}