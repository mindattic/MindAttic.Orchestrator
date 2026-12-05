<#
.SYNOPSIS
  Diagnose a kernel token leak (paged-pool tags 'Toke' / 'SeAt') on this node and attribute
  logon-session creation to the accounts and processes behind it (M.ORCH-T2853).

.DESCRIPTION
  1. Samples the paged-pool 'Toke' and 'SeAt' tags every -IntervalSeconds for -DurationMinutes
     through NtQuerySystemInformation(SystemPoolTagInformation = 22), the same numbers poolmon
     shows, plus '\Memory\Pool Paged Bytes' and the live logon-session count (LsaEnumerateLogonSessions).
     Prints the growth and the per-hour leak rate.
  2. When elevated (or with -Elevate, which relaunches through UAC), backs up the audit policy,
     turns on Success auditing for the Logon and Logoff subcategories (events 4624 / 4634), and
     after the window tallies every 4624 by LogonType, account and process, then the ones with no
     matching 4634 (same TargetLogonId) by the end: the top creators of unclosed logon sessions.
     The audit policy is restored from the backup in a finally block, whatever happens.
  3. Also tallies the live logon sessions LSA holds right now by LogonType / account / package
     (only the caller's own unless elevated).

  No source changes; read-only apart from the temporary audit-policy change, which it reports.

.PARAMETER DurationMinutes
  Sampling window. Default 10.

.PARAMETER IntervalSeconds
  Seconds between pool samples. Default 30.

.PARAMETER Top
  How many rows to print per tally. Default 15.

.PARAMETER OutDir
  Where samples.csv, logons.csv, unclosed.csv and the audit backup go. Default $env:ORCH_SCRATCH,
  else %LOCALAPPDATA%\token-leak-probe.

.PARAMETER NoAudit
  Skip the audit-policy change and event attribution; pool sampling only.

.PARAMETER Elevate
  If not elevated, relaunch this script elevated (UAC prompt), wait for it, and print its output.

.EXAMPLE
  .\tools\token-leak-probe.ps1 -Elevate
  .\tools\token-leak-probe.ps1 -DurationMinutes 2 -NoAudit
#>
[CmdletBinding()]
param(
    [double]$DurationMinutes = 10,
    [int]$IntervalSeconds = 30,
    [int]$Top = 15,
    [string]$OutDir,
    [switch]$NoAudit,
    [switch]$Elevate,
    [string]$TranscriptPath
)

$ErrorActionPreference = 'Stop'

if (-not $OutDir) {
    if ($env:ORCH_SCRATCH) { $OutDir = $env:ORCH_SCRATCH }
    else { $OutDir = Join-Path $env:LOCALAPPDATA 'token-leak-probe' }
}
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)

# ---- Relaunch elevated ------------------------------------------------------------------------
if (-not $isAdmin -and $Elevate) {
    $log = Join-Path $OutDir 'token-leak-probe.elevated.log'
    if (Test-Path $log) { Remove-Item $log -Force }
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"",
        '-DurationMinutes', $DurationMinutes, '-IntervalSeconds', $IntervalSeconds, '-Top', $Top,
        '-OutDir', "`"$OutDir`"", '-TranscriptPath', "`"$log`"")
    if ($NoAudit) { $argList += '-NoAudit' }
    Write-Host "Relaunching elevated (UAC prompt); output goes to $log"
    $p = Start-Process -FilePath 'powershell.exe' -ArgumentList $argList -Verb RunAs -Wait -PassThru
    if (Test-Path $log) { Get-Content $log }
    exit $p.ExitCode
}

if ($TranscriptPath) { Start-Transcript -Path $TranscriptPath -Force | Out-Null }

# ---- Native helpers ---------------------------------------------------------------------------
if (-not ('TokenLeakProbe.Native' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace TokenLeakProbe {
    public class PoolTag {
        public string Tag;
        public long PagedAllocs, PagedFrees, PagedUsed, NonPagedAllocs, NonPagedFrees, NonPagedUsed;
        public long PagedLive { get { return PagedAllocs - PagedFrees; } }
    }

    public class LogonSession {
        public long LogonId;
        public string User, Domain, Package;
        public int LogonType, Session;
        public DateTime LogonTime;
    }

    public static class Native {
        [DllImport("ntdll.dll")]
        static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int retLen);

        [DllImport("secur32.dll")]
        static extern int LsaEnumerateLogonSessions(out uint count, out IntPtr luids);
        [DllImport("secur32.dll")]
        static extern int LsaGetLogonSessionData(IntPtr luid, out IntPtr data);
        [DllImport("secur32.dll")]
        static extern int LsaFreeReturnBuffer(IntPtr buf);

        [StructLayout(LayoutKind.Sequential)]
        struct LSA_UNICODE_STRING { public ushort Length, MaximumLength; public IntPtr Buffer; }

        [StructLayout(LayoutKind.Sequential)]
        struct SECURITY_LOGON_SESSION_DATA {
            public uint Size;
            public long LogonId;
            public LSA_UNICODE_STRING UserName, LogonDomain, AuthenticationPackage;
            public uint LogonType, Session;
            public IntPtr Sid;
            public long LogonTime;
        }

        static string Str(LSA_UNICODE_STRING s) {
            return s.Buffer == IntPtr.Zero || s.Length == 0 ? "" : Marshal.PtrToStringUni(s.Buffer, s.Length / 2);
        }

        // SystemPoolTagInformation (22). x64 entry: Tag@0 PagedAllocs@4 PagedFrees@8 PagedUsed@16
        // NonPagedAllocs@24 NonPagedFrees@28 NonPagedUsed@32, 40 bytes; array starts after ULONG Count
        // padded to pointer alignment.
        public static Dictionary<string, PoolTag> PoolTags() {
            int len = 1 << 20;
            for (int attempt = 0; attempt < 8; attempt++) {
                IntPtr buf = Marshal.AllocHGlobal(len);
                try {
                    int ret;
                    int st = NtQuerySystemInformation(22, buf, len, out ret);
                    if (st == unchecked((int)0xC0000004)) { len = Math.Max(len * 2, ret + 65536); continue; }
                    if (st != 0) throw new InvalidOperationException("NtQuerySystemInformation(22) failed: 0x" + st.ToString("X8"));
                    bool x64 = IntPtr.Size == 8;
                    int count = Marshal.ReadInt32(buf);
                    int entry = x64 ? 40 : 28;
                    int off = x64 ? 8 : 4;
                    var map = new Dictionary<string, PoolTag>();
                    for (int i = 0; i < count; i++) {
                        IntPtr e = IntPtr.Add(buf, off + i * entry);
                        byte[] t = new byte[4];
                        Marshal.Copy(e, t, 0, 4);
                        var p = new PoolTag();
                        p.Tag = System.Text.Encoding.ASCII.GetString(t);
                        p.PagedAllocs = (uint)Marshal.ReadInt32(e, 4);
                        p.PagedFrees = (uint)Marshal.ReadInt32(e, 8);
                        if (x64) {
                            p.PagedUsed = Marshal.ReadInt64(e, 16);
                            p.NonPagedAllocs = (uint)Marshal.ReadInt32(e, 24);
                            p.NonPagedFrees = (uint)Marshal.ReadInt32(e, 28);
                            p.NonPagedUsed = Marshal.ReadInt64(e, 32);
                        } else {
                            p.PagedUsed = (uint)Marshal.ReadInt32(e, 12);
                            p.NonPagedAllocs = (uint)Marshal.ReadInt32(e, 16);
                            p.NonPagedFrees = (uint)Marshal.ReadInt32(e, 20);
                            p.NonPagedUsed = (uint)Marshal.ReadInt32(e, 24);
                        }
                        map[p.Tag] = p;
                    }
                    return map;
                } finally { Marshal.FreeHGlobal(buf); }
            }
            throw new InvalidOperationException("NtQuerySystemInformation(22): buffer never large enough");
        }

        // Every logon session LSA knows; details only for those the caller may read (all when elevated).
        public static List<LogonSession> LogonSessions(out int total) {
            var list = new List<LogonSession>();
            uint count; IntPtr luids;
            total = 0;
            if (LsaEnumerateLogonSessions(out count, out luids) != 0) return list;
            total = (int)count;
            try {
                for (int i = 0; i < count; i++) {
                    IntPtr luid = IntPtr.Add(luids, i * 8);
                    IntPtr data;
                    if (LsaGetLogonSessionData(luid, out data) != 0 || data == IntPtr.Zero) continue;
                    try {
                        var d = (SECURITY_LOGON_SESSION_DATA)Marshal.PtrToStructure(data, typeof(SECURITY_LOGON_SESSION_DATA));
                        var s = new LogonSession();
                        s.LogonId = d.LogonId;
                        s.User = Str(d.UserName); s.Domain = Str(d.LogonDomain); s.Package = Str(d.AuthenticationPackage);
                        s.LogonType = (int)d.LogonType; s.Session = (int)d.Session;
                        try { s.LogonTime = DateTime.FromFileTime(d.LogonTime); } catch { }
                        list.Add(s);
                    } finally { LsaFreeReturnBuffer(data); }
                }
            } finally { LsaFreeReturnBuffer(luids); }
            return list;
        }
    }
}
'@
}

$logonTypeNames = @{
    0 = 'System'; 2 = 'Interactive'; 3 = 'Network'; 4 = 'Batch'; 5 = 'Service'; 7 = 'Unlock'
    8 = 'NetworkCleartext'; 9 = 'NewCredentials'; 10 = 'RemoteInteractive'; 11 = 'CachedInteractive'
    12 = 'CachedRemoteInteractive'; 13 = 'CachedUnlock'
}
function Get-LogonTypeName([int]$t) { if ($logonTypeNames.ContainsKey($t)) { "$t $($logonTypeNames[$t])" } else { "$t" } }

function Get-PagedPoolBytes {
    try { return [long](Get-Counter '\Memory\Pool Paged Bytes' -ErrorAction Stop).CounterSamples[0].CookedValue }
    catch {
        try { return [long](Get-CimInstance Win32_PerfRawData_PerfOS_Memory).PoolPagedBytes } catch { return $null }
    }
}

function Get-Sample {
    $tags = [TokenLeakProbe.Native]::PoolTags()
    $total = 0
    $null = [TokenLeakProbe.Native]::LogonSessions([ref]$total)
    $row = [ordered]@{ Time = Get-Date; PagedPoolBytes = Get-PagedPoolBytes; LogonSessions = $total }
    foreach ($t in 'Toke', 'SeAt') {
        $p = $tags[$t]
        $row["${t}Live"] = if ($p) { $p.PagedLive } else { 0 }
        $row["${t}Bytes"] = if ($p) { $p.PagedUsed } else { 0 }
        $row["${t}Allocs"] = if ($p) { $p.PagedAllocs } else { 0 }
        $row["${t}Frees"] = if ($p) { $p.PagedFrees } else { 0 }
    }
    [pscustomobject]$row
}

function Format-MB($b) { if ($null -eq $b) { 'n/a' } else { '{0:N1} MB' -f ($b / 1MB) } }

function Show-Tally($rows, [string]$by, [string]$title) {
    Write-Host ""
    Write-Host "== $title =="
    if (-not $rows) { Write-Host '  (none)'; return }
    $rows | Group-Object -Property $by | Sort-Object Count -Descending | Select-Object -First $Top |
        ForEach-Object { '  {0,8}  {1}' -f $_.Count, $_.Name } | Write-Host
}

# ---- Audit policy -----------------------------------------------------------------------------
$logonGuid = '{0CCE9215-69AE-11D9-BED3-505054503030}'   # Logon  -> 4624 / 4625
$logoffGuid = '{0CCE9216-69AE-11D9-BED3-505054503030}'  # Logoff -> 4634 / 4647
$auditBackup = Join-Path $OutDir 'auditpol-before.csv'
$auditOn = $false
$canAudit = $isAdmin -and -not $NoAudit

function Get-AuditSetting {
    $csv = auditpol /get /subcategory:"$logonGuid,$logoffGuid" /r | Where-Object { $_ -match '\S' } | ConvertFrom-Csv
    $csv | ForEach-Object { '{0} = {1}' -f $_.Subcategory, $_.'Inclusion Setting' }
}

$start = Get-Date
$samples = New-Object System.Collections.Generic.List[object]
try {
    Write-Host "token-leak-probe on $env:COMPUTERNAME  (elevated: $isAdmin, window: $DurationMinutes min every $IntervalSeconds s, out: $OutDir)"

    if ($canAudit) {
        $before = Get-AuditSetting
        Write-Host "Audit policy before: $($before -join '; ')"
        auditpol /backup /file:"$auditBackup" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "auditpol /backup failed ($LASTEXITCODE)" }
        auditpol /set /subcategory:"$logonGuid" /success:enable | Out-Null
        auditpol /set /subcategory:"$logoffGuid" /success:enable | Out-Null
        $auditOn = $true
        Write-Host "Audit policy during: $((Get-AuditSetting) -join '; ')"
    } elseif (-not $NoAudit) {
        Write-Warning 'Not elevated: skipping 4624/4634 attribution (rerun with -Elevate). Pool sampling only.'
    }

    $start = Get-Date
    $end = $start.AddMinutes($DurationMinutes)
    while ($true) {
        $s = Get-Sample
        $samples.Add($s)
        Write-Host ('{0:HH:mm:ss}  Toke live {1,9:N0} {2,10}  SeAt live {3,9:N0} {4,10}  paged pool {5,10}  logon sessions {6}' -f
            $s.Time, $s.TokeLive, (Format-MB $s.TokeBytes), $s.SeAtLive, (Format-MB $s.SeAtBytes), (Format-MB $s.PagedPoolBytes), $s.LogonSessions)
        if ((Get-Date) -ge $end) { break }
        Start-Sleep -Seconds ([Math]::Max(1, [Math]::Min($IntervalSeconds, ($end - (Get-Date)).TotalSeconds)))
    }
    $samples | Export-Csv -NoTypeInformation -Path (Join-Path $OutDir 'samples.csv')

    $first = $samples[0]; $last = $samples[$samples.Count - 1]
    $hours = [Math]::Max(1e-6, ($last.Time - $first.Time).TotalHours)
    Write-Host ""
    Write-Host "== Pool growth over $('{0:N1}' -f ($hours * 60)) min =="
    foreach ($t in 'Toke', 'SeAt') {
        $dl = $last."${t}Live" - $first."${t}Live"
        $da = $last."${t}Allocs" - $first."${t}Allocs"
        $df = $last."${t}Frees" - $first."${t}Frees"
        Write-Host ('  {0}: live {1:N0} -> {2:N0} ({3:+#,0;-#,0;0}), {4} -> {5}; allocs {6:N0}, frees {7:N0}; net {8:N0}/hour, {9}/hour' -f
            $t, $first."${t}Live", $last."${t}Live", $dl, (Format-MB $first."${t}Bytes"), (Format-MB $last."${t}Bytes"),
            $da, $df, ($dl / $hours), (Format-MB (($last."${t}Bytes" - $first."${t}Bytes") / $hours)))
    }
    Write-Host ('  Logon sessions: {0} -> {1}' -f $first.LogonSessions, $last.LogonSessions)

    # Live logon sessions LSA holds right now (all of them when elevated).
    $total = 0
    $live = [TokenLeakProbe.Native]::LogonSessions([ref]$total) | ForEach-Object {
        [pscustomobject]@{
            LogonType = Get-LogonTypeName $_.LogonType
            Account   = "$($_.Domain)\$($_.User)"
            Package   = $_.Package
            Key       = '{0} | {1}\{2} | {3}' -f (Get-LogonTypeName $_.LogonType), $_.Domain, $_.User, $_.Package
        }
    }
    Show-Tally $live 'Key' "Live logon sessions now: $total total, $(@($live).Count) readable (type | account | package)"

    if ($auditOn) {
        Write-Host ""
        Write-Host 'Reading Security log 4624 / 4634 for the window...'
        $events = @(Get-WinEvent -FilterHashtable @{ LogName = 'Security'; Id = 4624, 4634; StartTime = $start } -ErrorAction SilentlyContinue)
        $logons = New-Object System.Collections.Generic.List[object]
        $closed = New-Object 'System.Collections.Generic.HashSet[string]'
        foreach ($e in $events) {
            $x = [xml]$e.ToXml()
            $d = @{}
            foreach ($n in $x.Event.EventData.Data) { $d[$n.Name] = $n.'#text' }
            if ($e.Id -eq 4634) { [void]$closed.Add([string]$d['TargetLogonId']); continue }
            $proc = if ($d['ProcessName'] -and $d['ProcessName'] -ne '-') { $d['ProcessName'] } else { "pid $([Convert]::ToInt64($d['ProcessId'], 16))" }
            $logons.Add([pscustomobject]@{
                Time        = $e.TimeCreated
                LogonId     = [string]$d['TargetLogonId']
                LogonType   = Get-LogonTypeName ([int]$d['LogonType'])
                Account     = "$($d['TargetDomainName'])\$($d['TargetUserName'])"
                Process     = $proc
                LogonProcess = ($d['LogonProcessName'] -replace '\s+$', '')
                Package     = $d['AuthenticationPackageName']
                Subject     = "$($d['SubjectDomainName'])\$($d['SubjectUserName'])"
                Elevated    = $d['ElevatedToken']
            })
        }
        $unclosed = @($logons | Where-Object { -not $closed.Contains($_.LogonId) })
        $logons | Export-Csv -NoTypeInformation -Path (Join-Path $OutDir 'logons.csv')
        $unclosed | Export-Csv -NoTypeInformation -Path (Join-Path $OutDir 'unclosed.csv')
        foreach ($r in $logons) { $r | Add-Member -NotePropertyName Creator -NotePropertyValue ('{0} | {1} | {2}' -f $r.LogonType, $r.Account, $r.Process) }

        Write-Host ('4624 logons: {0}  4634 logoffs: {1}  unclosed at end: {2}  ({3:N0}/hour unclosed)' -f
            $logons.Count, $closed.Count, $unclosed.Count, ($unclosed.Count / $hours))
        Show-Tally $logons 'LogonType' 'All logons by LogonType'
        Show-Tally $logons 'Account' 'All logons by account'
        Show-Tally $logons 'Process' 'All logons by process'
        Show-Tally $unclosed 'LogonType' 'Unclosed logons by LogonType'
        Show-Tally $unclosed 'Account' 'Unclosed logons by account'
        Show-Tally $unclosed 'Process' 'Unclosed logons by process'
        Show-Tally $unclosed 'Creator' 'TOP CREATORS OF UNCLOSED LOGON SESSIONS (type | account | process)'
    }
}
finally {
    if ($auditOn) {
        auditpol /restore /file:"$auditBackup" | Out-Null
        Write-Host ""
        Write-Host "Audit policy restored from $auditBackup (exit $LASTEXITCODE): $((Get-AuditSetting) -join '; ')"
    }
    if ($TranscriptPath) { Stop-Transcript | Out-Null }
}
