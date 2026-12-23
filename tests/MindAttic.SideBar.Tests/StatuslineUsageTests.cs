using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Platform.Scripts;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>A login's generated statusline keeps the 5-hour reading its CLIs' stop goes by (M.ORCH-T5575): a session whose reply
/// names no 5-hour window wrote over it, so a login at 100% read as having no 5-hour window and its calls were let through.</summary>
[Platform("Win")]
public sealed class StatuslineUsageTests
{
    private string dir = "";
    private string Usage => Path.Combine(dir, "claude-usage.json");
    private static long In(double hours) => DateTimeOffset.UtcNow.AddHours(hours).ToUnixTimeSeconds();
    private static readonly long Week = In(72);

    [SetUp]
    public void SetUp() => Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "orch-statusline-" + Guid.NewGuid().ToString("N")));

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    private void Holds(double five, long resets, double week) =>
        File.WriteAllText(Usage, JsonSerializer.Serialize(new { rate_limits = new { five_hour = new { used_percentage = five, resets_at = resets },
            seven_day = new { used_percentage = week, resets_at = Week } }, at = "2026-12-23T00:14:18Z" }));

    private JsonNode Draw(object limits)
    {
        var script = Path.Combine(dir, "statusline.ps1");
        File.WriteAllText(script, new WindowsScripts().Statusline(new StatuslineInputs("a@x.com", Usage, "usage-written", "no-such-pipe-" + Guid.NewGuid().ToString("N"),
            "a", Path.Combine(dir, "look.json"), null)));
        var psi = new ProcessStartInfo("powershell") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Write(JsonSerializer.Serialize(new { rate_limits = limits }));
        p.StandardInput.Close();
        p.StandardOutput.ReadToEnd();
        Assert.That(p.WaitForExit(30_000), Is.True);
        return JsonNode.Parse(File.ReadAllText(Usage))!;
    }

    private static object WeekOnly(double percent, long? resets = null) => new { seven_day = new { used_percentage = percent, resets_at = resets ?? Week } };

    [Test]
    public void A_reply_with_no_five_hour_window_leaves_the_running_ones_reading()
    {
        Holds(100, In(1), 60);
        var kept = Draw(WeekOnly(59));
        Assert.That((double)kept["rate_limits"]!["five_hour"]!["used_percentage"]!, Is.EqualTo(100));
        Assert.That((double)kept["rate_limits"]!["seven_day"]!["used_percentage"]!, Is.EqualTo(60));
        kept = Draw(WeekOnly(61));
        Assert.That((double)kept["rate_limits"]!["five_hour"]!["used_percentage"]!, Is.EqualTo(100));
        Assert.That((double)kept["rate_limits"]!["seven_day"]!["used_percentage"]!, Is.EqualTo(61), "a higher week is taken in");
        Assert.That((string)kept["at"]!, Is.EqualTo("2026-12-23T00:14:18Z"), "still the 5-hour reading's own time, so it isn't taken for a new one");
    }

    [Test]
    public void A_window_that_reset_or_another_accounts_week_is_replaced()
    {
        Holds(100, In(-0.1), 60);
        Assert.That(Draw(WeekOnly(61))["rate_limits"]!["five_hour"], Is.Null, "its window is over");
        Holds(100, In(1), 60);
        Assert.That(Draw(WeekOnly(3, In(100)))["rate_limits"]!["five_hour"], Is.Null, "another week is another account");
    }
}
