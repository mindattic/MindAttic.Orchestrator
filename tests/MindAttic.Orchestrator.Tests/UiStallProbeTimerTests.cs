using System.Reflection;
using System.Windows.Threading;
using NUnit.Framework;
using MindAttic.Orchestrator.Term.Wpf;

namespace MindAttic.Orchestrator.Tests;

/// <summary>A stalled timer tick is named by the timer's Tick handlers, not WPF's own Restart lambda (M.ORCH-T3558).</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public class UiStallProbeTimerTests
{
    private static void OnTick(object? sender, EventArgs e) { }

    [Test]
    public void A_timer_tick_operation_names_the_timers_handlers_and_interval()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += OnTick;
        timer.Tick += (_, _) => { };
        timer.Start();
        try
        {
            var operation = (DispatcherOperation?)typeof(DispatcherTimer)
                .GetField("_operation", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(timer);

            var name = UiStallProbe.OperationName(operation);

            Assert.That(name, Does.StartWith("DispatcherTimer tick: UiStallProbeTimerTests.OnTick, UiStallProbeTimerTests."));
            Assert.That(name, Does.Contain(" lambda"));
            Assert.That(name, Does.EndWith("(Interval 00:00:05)"));
        }
        finally { timer.Stop(); }
    }

    [Test]
    public void A_timer_with_no_handler_says_so()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        Assert.That(UiStallProbe.TimerName(timer), Is.EqualTo("DispatcherTimer tick: no handler (Interval 00:01:00)"));
    }
}
