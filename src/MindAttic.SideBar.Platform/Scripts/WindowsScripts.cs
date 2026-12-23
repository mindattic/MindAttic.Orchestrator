using System.Diagnostics;
using System.Text;

namespace MindAttic.SideBar.Platform.Scripts;

/// <summary>Windows' generated scripts (M.ORCH-T4260): a cmd sign-in opener, a PowerShell statusline and junctions, as they were
/// written before the seam, byte for byte.</summary>
public sealed class WindowsScripts : IGeneratedScripts
{
    public string LoginOpenerName => "open-login.cmd";

    public string LoginOpener(string email, string browserExe, string profileDirectory) =>
        "@echo off\r\n" +
        $"rem Written by MindAttic.Orchestrator for {Cmd(email)}'s own sign-in (M.ORCH-T610); edits are overwritten.\r\n" +
        $"start \"\" \"{browserExe}\" --user-data-dir=\"{profileDirectory}\" --no-first-run --no-default-browser-check " +
        "--new-window %1\r\n";

    public string StatuslineName => "statusline.ps1";

    public string StatuslineCommand(string scriptPath) =>
        $"powershell -NoProfile -ExecutionPolicy Bypass -File \"{scriptPath.Replace('\\', '/')}\"";

    public string Statusline(StatuslineInputs s) => $$"""
        # Written by MindAttic.Orchestrator for {{s.Email}}'s own Claude login (M.ORCH-T559); edits are overwritten.
        $raw = [Console]::In.ReadToEnd()
        try { $j = $raw | ConvertFrom-Json } catch { $j = $null }
        $file = {{Ps(s.UsagePath)}}
        if ($j -and $j.rate_limits) {
          try {
            $new = $j.rate_limits.five_hour
            $stale = $false
            if ($new -and $null -ne $new.resets_at -and [double]$new.resets_at -le [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()) { $stale = $true }
            if (-not $stale -and $new -and $null -ne $new.used_percentage -and (Test-Path -LiteralPath $file)) {
              try {
                $old = (Get-Content -LiteralPath $file -Raw | ConvertFrom-Json).rate_limits.five_hour
                $stale = $old -and "$($old.resets_at)" -eq "$($new.resets_at)" -and [double]$new.used_percentage -le [double]$old.used_percentage
              } catch { }
            }
            $at = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ')
            # A reply naming no 5-hour window doesn't end the one the file holds (M.ORCH-T5575: written over it, the login read as
            # having none, as an Ultra one, and its 5-hour stop let go at 100%). Until that window resets, in the same week (so the
            # same account), it is kept with its own time; only a higher week is taken in.
            if (-not $new -and (Test-Path -LiteralPath $file)) {
              $text = $null
              try { $text = [IO.File]::ReadAllText($file) } catch { $stale = $true }
              try {
                $kept = $text | ConvertFrom-Json
                $old = $kept.rate_limits.five_hour
                $was = $kept.rate_limits.seven_day
                $week = $j.rate_limits.seven_day
                if ($old -and [double]$old.resets_at -gt [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() -and (-not $week -or ($was -and "$($was.resets_at)" -eq "$($week.resets_at)"))) {
                  if ($week -and [double]$week.used_percentage -gt [double]$was.used_percentage) {
                    $j.rate_limits | Add-Member -NotePropertyName five_hour -NotePropertyValue $old -Force
                    $at = $kept.at
                  } else { $stale = $true }
                }
              } catch { }
            }
            if (-not $stale) {
              $usage = [ordered]@{ rate_limits = $j.rate_limits; at = $at } | ConvertTo-Json -Depth 5 -Compress
              [IO.File]::WriteAllText("$file.$PID.tmp", $usage)
              Move-Item -LiteralPath "$file.$PID.tmp" -Destination $file -Force
              # Said on the daemon's status inbox at once (M.ORCH-T892), so dashboards get the reading now rather than at its
              # slow look at the file. Best effort: anything that fails is skipped within ~50ms.
              try {
                $line = [ordered]@{
                  kind = {{Ps(s.InboxKind)}}; v = 1; at = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ'); pid = $PID
                  payload = [ordered]@{ path = $file; email = {{Ps(s.Email)}} }
                } | ConvertTo-Json -Depth 3 -Compress
                $pipe = New-Object IO.Pipes.NamedPipeClientStream('.', {{Ps(s.InboxPipe)}}, [IO.Pipes.PipeDirection]::Out)
                try {
                  $pipe.Connect(50)
                  $bytes = (New-Object Text.UTF8Encoding($false)).GetBytes($line + "`n")
                  $pipe.Write($bytes, 0, $bytes.Length)
                  $pipe.Flush()
                } finally { $pipe.Dispose() }
              } catch { }
            }
          } catch { }
          try { $j.PSObject.Properties.Remove('rate_limits'); $raw = $j | ConvertTo-Json -Depth 20 -Compress } catch { }
        }
        $shared = {{Ps(s.SharedCommand ?? "")}}
        $out = ''
        if ($shared) {
          try {
            $psi = New-Object Diagnostics.ProcessStartInfo 'cmd.exe', ('/d /s /c "' + $shared + '"')
            $psi.UseShellExecute = $false
            $psi.RedirectStandardInput = $true
            $psi.RedirectStandardOutput = $true
            $p = [Diagnostics.Process]::Start($psi)
            $p.StandardInput.Write($raw)
            $p.StandardInput.Close()
            $out = $p.StandardOutput.ReadToEnd().TrimEnd()
            [void]$p.WaitForExit(10000)
          } catch { }
        }
        # The login's name (M.ORCH-T614), read each time so a rename shows at once: its mindattic-account.json's alias while
        # that's for this email, else the email's part before the @.
        $name = {{Ps(s.Name)}}
        try {
          $look = Get-Content -LiteralPath {{Ps(s.LookPath)}} -Raw -ErrorAction Stop | ConvertFrom-Json
          $for = "$($look.email)".Trim()
          if ((-not $for -or $for -eq {{Ps(s.Email)}}) -and "$($look.alias)".Trim()) { $name = "$($look.alias)".Trim() }
        } catch { }
        $tag = "$([char]27)[2m[$name]$([char]27)[0m"
        if ($out) {
          $lines = $out -split "`r?`n"
          $lines[0] = $lines[0] + '  ' + $tag
          $lines | ForEach-Object { Write-Output $_ }
        } else { Write-Output $tag }
        """.Replace("\r\n", "\n");

    public string? LinkFolder(string link, string target)
    {
        if (!TryMklinkArguments(link, target, out var cmdLine)) return "the path has a character cmd.exe can't take safely.";
        var psi = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, Arguments = cmdLine };
        try
        {
            using var p = Process.Start(psi)!;
            var error = p.StandardError.ReadToEnd();
            p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode != 0 ? error.Trim() : null;
        }
        catch (System.ComponentModel.Win32Exception ex) { return ex.Message; }
    }

    public void MakeRunnable(string path) { }

    public string UnsetEnv(IReadOnlyCollection<string> names) =>
        $"Remove-Item {string.Join(',', names.Select(v => "Env:" + v))} -ErrorAction SilentlyContinue; ";

    /// <summary>DPAPI in the pane's PowerShell: only the sealed form is ever on its command line.</summary>
    public string? UnsealEnv(string variable, string sealedBase64, string entropy, string onFailure) =>
        $"try {{ Add-Type -AssemblyName System.Security; $env:{variable} = [Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect(" +
        $"[Convert]::FromBase64String({Ps(sealedBase64)}), [Text.Encoding]::UTF8.GetBytes({Ps(entropy)}), 'CurrentUser')) }} " +
        $"catch {{ {onFailure.TrimEnd(' ', ';')} }}; ";

    /// <summary>The cmd.exe command line for <c>mklink /J</c>, with both paths quoted so &amp; ^ | ( ) in a folder name stay data. False
    /// when a path holds a quote, % or ! (cmd expands those even inside quotes).</summary>
    public static bool TryMklinkArguments(string link, string target, out string arguments)
    {
        arguments = "";
        foreach (var c in link + target) if (c is '"' or '%' or '!' or '\r' or '\n') return false;
        arguments = $"/d /c \"mklink /J \"{link}\" \"{target}\"\"";
        return true;
    }

    /// <summary>A PowerShell single-quoted string of <paramref name="text"/>.</summary>
    public static string Ps(string text)
    {
        // PowerShell treats U+2018-U+201B as single-quote delimiters too; doubling any of them stays inside the string.
        var sb = new StringBuilder("'");
        foreach (var c in text)
        {
            sb.Append(c);
            if (c == (char)0x27 || (c >= (char)0x2018 && c <= (char)0x201B)) sb.Append(c);
        }
        return sb.Append((char)0x27).ToString();
    }

    /// <summary>Text safe inside a cmd comment line.</summary>
    private static string Cmd(string text) => text.Replace("%", "%%").Replace("\r", "").Replace("\n", "");
}
