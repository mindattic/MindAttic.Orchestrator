using MindAttic.SideBar.Settings;
using Serilog.Events;

namespace MindAttic.SideBar;

public sealed partial class Daemon
{
    private Health.HealthAlerts? healthAlerts;

    /// <summary>Each health report the hub keeps (M.ORCH-T2039, docs/HEALTH.md section 5): a check instance that turned unhealthy
    /// (<see cref="OrchestratorSettings.HealthFailureThreshold"/> in a row) or recovered (<see cref="OrchestratorSettings.HealthSuccessThreshold"/>
    /// in a row) is alerted once for that transition, and with <see cref="OrchestratorSettings.HealthAlerts"/> on texted to
    /// <see cref="OrchestratorSettings.PsstAlertTo"/> through Psst on its own thread. Degraded never alerts.</summary>
    internal IReadOnlyList<Health.HealthAlert> ReportHealth(Health.HealthReport report)
    {
        if (!store.TryLoadSettings(out var s)) return [];
        healthAlerts ??= new Health.HealthAlerts(store);
        var found = healthAlerts.Take(report, s.HealthFailureThreshold, s.HealthSuccessThreshold);
        foreach (var a in found)
        {
            Say(a.Unhealthy ? LogEventLevel.Warning : LogEventLevel.Information, a.Text);
            Alert(a.Unhealthy ? "Health: unhealthy" : "Health: recovered", a.Text, urgent: a.Unhealthy);
            if (!s.HealthAlerts) continue;
            Owner.Text(s, $"health|{a.Instance}|{a.Unhealthy}", $"SideBar: {a.Text}",
                $"{a.CheckId} {(a.Unhealthy ? "is unhealthy" : "recovered")}", urgent: a.Unhealthy);
        }
        return found;
    }
}
