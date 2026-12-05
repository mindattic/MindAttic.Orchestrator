using System.Diagnostics;
using System.Text;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

// tools/mesh-sync-soak.ps1 (M.ORCH-T2998): it parses, and its pure functions, dot-sourced (which returns before the soak), work.
// Nothing here runs the soak or touches the mesh.
public sealed class MeshSyncSoakScriptTests
{
    private static string SoakScript()
    {
        for (var d = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); d != null; d = d.Parent)
        {
            var path = Path.Combine(d.FullName, "tools", "mesh-sync-soak.ps1");
            if (File.Exists(path) && File.Exists(Path.Combine(d.FullName, "MindAttic.Orchestrator.slnx"))) return path;
        }
        throw new FileNotFoundException("tools/mesh-sync-soak.ps1 not found above the test directory");
    }

    private static string Run(string body)
    {
        var script = "$ErrorActionPreference = 'Stop'\n$ProgressPreference = 'SilentlyContinue'\n" + $". '{SoakScript().Replace("'", "''")}'\n" + body;
        var psi = new ProcessStartInfo("powershell.exe",
            "-NoProfile -NonInteractive -OutputFormat Text -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)))
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
        };
        using var ps = Process.Start(psi)!;
        var stdout = ps.StandardOutput.ReadToEndAsync();
        var stderr = ps.StandardError.ReadToEndAsync();
        if (!ps.WaitForExit(60_000)) ps.Kill(entireProcessTree: true);
        Assert.That(stderr.Result.Trim(), Is.Empty, "the script wrote to standard error");
        return stdout.Result.Replace("\r\n", "\n").Trim();
    }

    [Test]
    public void The_script_parses()
    {
        var output = Run(
            "$e = $null\n" +
            $"[void][System.Management.Automation.Language.Parser]::ParseFile('{SoakScript().Replace("'", "''")}', [ref]$null, [ref]$e)\n" +
            "\"errors=$($e.Count)\"; $e | ForEach-Object { $_.Message }\n");
        Assert.That(output, Does.StartWith("errors=0"), output);
    }

    [Test]
    public void Percentiles_are_nearest_rank_and_empty_gives_none()
    {
        var output = Run(
            "Get-Percentile @(1..20) 95\n" +
            "Get-Percentile @(5, 1, 3) 50\n" +
            "Get-Percentile @(7) 95\n" +
            "if ($null -eq (Get-Percentile @() 95)) { 'none' }\n");
        Assert.That(output.Split('\n'), Is.EqualTo(new[] { "19", "3", "7", "none" }));
    }

    [Test]
    public void The_path_comes_from_tailscale_ping()
    {
        var output = Run(
            "Get-TailscalePath 'pong from omni (100.67.140.16) via DERP(ord) in 25ms'\n" +
            "Get-TailscalePath 'pong from omni (100.67.140.16) via 192.168.1.5:41641 in 3ms'\n" +
            "if ($null -eq (Get-TailscalePath 'ping \"omni\" timed out')) { 'unknown' }\n");
        Assert.That(output.Split('\n'), Is.EqualTo(new[] { "Derp", "Direct", "unknown" }));
    }

    [Test]
    public void A_remote_command_quotes_only_what_needs_it()
    {
        var output = Run("Join-PsCommand @('orchestrator', 'ui', 'set', 'banner/soak-1-0', \"it's a value\", '--string', '')\n");
        Assert.That(output, Is.EqualTo("orchestrator ui set banner/soak-1-0 'it''s a value' --string ''"));
    }

    [Test]
    public void The_keys_are_shared_banner_keys_named_for_the_run()
    {
        var output = Run("Get-SoakKeys 'abc' 3\n");
        Assert.That(output.Split('\n'), Is.EqualTo(new[] { "banner/soak-abc-0", "banner/soak-abc-1", "banner/soak-abc-2" }));
        foreach (var key in output.Split('\n')) Assert.That(MindAttic.Orchestrator.Mesh.MeshUiKeys.IsShared(key), Is.True, key);
    }

    [Test]
    public void A_reader_shows_the_value_on_any_line_of_its_output()
    {
        var output = Run(
            "Test-Shows \"banner text`r`nsoak 1 by omni\" 'soak 1 by omni'\n" +
            "Test-Shows 'soak 1 by omni (old)' 'soak 1 by omni'\n");
        Assert.That(output.Split('\n'), Is.EqualTo(new[] { "True", "False" }));
    }

    [Test]
    public void A_schema_behind_store_is_named_with_setup_node()
    {
        var output = Run(
            "Get-UiFailure 3 'no dbo.mesh_ui_set' 'omni'\n" +
            "if ($null -eq (Get-UiFailure 4 '' 'omni')) { 'no failure' }\n");
        Assert.That(output, Does.Contain("setup-node.ps1").And.Contain("omni").And.EndWith("no failure"));
    }

    [Test]
    public void A_run_is_green_only_when_every_node_converges_within_its_targets()
    {
        const string rounds =
            "function New-Round($w, $r, $apply, $seen, $compare = 0, $doctor = 0) { [pscustomobject]@{ Writer = $w; Reader = $r; ApplyMs = $apply; ConvergeMs = $seen; Compare = $compare; Doctor = $doctor } }\n";
        var output = Run(rounds +
            "$good = @((New-Round 'here' 'omni' 20 300), (New-Round 'omni' 'here' 30 400))\n" +
            "$v = Get-RunVerdict $good @('here', 'omni') 'Direct' 100 500 1000\n" +
            "\"$($v.Green)\"; Format-RunSummary 1 $v 2 'Direct' 100\n" +
            "$slow = @((New-Round 'here' 'omni' 20 700), (New-Round 'omni' 'here' 30 400))\n" +
            "\"$((Get-RunVerdict $slow @('here', 'omni') 'Direct' 100 500 1000).Green)\"\n" +
            "\"$((Get-RunVerdict $slow @('here', 'omni') 'Derp' 100 500 1000).Green)\"\n" +
            "$bad = @((New-Round 'here' 'omni' 150 $null 1 2), (New-Round 'omni' 'here' 30 400))\n" +
            "(Get-RunVerdict $bad @('here', 'omni') 'Derp' 100 500 1000).Reasons\n");
        var lines = output.Split('\n');
        Assert.That(lines[0], Is.EqualTo("True"));
        Assert.That(lines[1], Does.StartWith("run 1 GREEN | 2 rounds, path direct | here local p50/p95/max 20/20/20 ms (<100), seen p50/p95/max 400/400/400 ms (<500); omni local"));
        Assert.That(lines[2], Is.EqualTo("False"), "700 ms is over the direct path's 500 ms p95");
        Assert.That(lines[3], Is.EqualTo("True"), "700 ms is under DERP's 1 s");
        Assert.That(lines.Skip(4), Is.EqualTo(new[]
        {
            "here local p95 150 ms >= 100",
            "omni never saw 1 write(s)",
            "mesh compare differed or failed in 1 round(s)",
            "mesh doctor failed in 1 round(s)",
        }));
    }
}
