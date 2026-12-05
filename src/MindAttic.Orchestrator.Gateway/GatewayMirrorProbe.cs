using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Gateway;

/// <summary>What starting a mirror probe gave: its session id, or why there's none.</summary>
internal sealed record MirrorProbeStart(bool Ok, string? Session, string Output, bool NotSupported = false);

/// <summary>
/// Mirror probes (M.ORCH-T2784): an unlisted TermHost running a plain echo shell (<c>cmd.exe</c>, no Claude, no login spent) in its
/// own scratch folder, for <c>orchestrator mesh mirror-check</c> to attach to and type into. Never in <c>GET /sessions</c>, the
/// registry, MirrorPeerTabs or mesh_agents: only this ledger knows it. Ended, with its folder removed, on request or once older than
/// <see cref="GatewayOptions.MirrorProbeMaxMinutes"/>.
/// </summary>
internal interface IMirrorProbes
{
    Task<MirrorProbeStart> StartAsync(string by, CancellationToken ct);

    /// <summary>A live probe's record, for the stream; null when it isn't one.</summary>
    TermSessionRecord? Get(string id);

    /// <summary>Ends a probe and removes its folder; false when there's no such probe.</summary>
    bool End(string id);

    /// <summary>Ends every probe older than the limit; how many.</summary>
    int Reap(DateTime nowUtc);
}

/// <summary>No probes: a test's default.</summary>
internal sealed class NoMirrorProbes : IMirrorProbes
{
    public static readonly NoMirrorProbes Instance = new();
    public Task<MirrorProbeStart> StartAsync(string by, CancellationToken ct) =>
        Task.FromResult(new MirrorProbeStart(false, null, "Mirror probes aren't supported here.", NotSupported: true));
    public TermSessionRecord? Get(string id) => null;
    public bool End(string id) => false;
    public int Reap(DateTime nowUtc) => 0;
}

/// <summary>The real probes: TermHost <c>--launch --unlisted</c>, as <c>TermLauncher</c> starts the release smoke's host.</summary>
internal sealed class TermHostMirrorProbes : IMirrorProbes, IDisposable
{
    /// <summary>The command the probe's host runs: cmd with no AutoRun, which echoes what's typed.</summary>
    public const string Shell = "cmd.exe /d /q /k prompt probe$G";

    private sealed record Probe(TermSessionRecord Record, string Folder, DateTime StartedUtc);

    private readonly ConcurrentDictionary<string, Probe> probes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string?> termHostExe;
    private readonly Func<string> root;
    private readonly TimeSpan maxAge;
    private readonly GatewayLog? log;
    private readonly Timer reaper;

    public TermHostMirrorProbes(Func<string?> termHostExe, TimeSpan maxAge, GatewayLog? log = null, Func<string>? root = null)
    {
        this.termHostExe = termHostExe;
        this.maxAge = maxAge;
        this.log = log;
        this.root = root ?? DefaultRoot;
        reaper = new Timer(_ => { try { Reap(DateTime.UtcNow); } catch (Exception ex) { log?.Error(ex, "reaping mirror probes failed; contained"); } },
            null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    /// <summary><c>&lt;temp root&gt;\MirrorProbe</c>: the daemon's temp root (MINDATTIC_TEMP_ROOT) when set, else %TEMP%\MindAttic.</summary>
    public static string DefaultRoot() =>
        Path.Combine(TempRoot.Normalize(Environment.GetEnvironmentVariable(TempRoot.RootVariable)) is { Length: > 0 } top && Directory.Exists(top)
            ? top : Path.Combine(Path.GetTempPath(), "MindAttic"), "MirrorProbe");

    public async Task<MirrorProbeStart> StartAsync(string by, CancellationToken ct)
    {
        Reap(DateTime.UtcNow);
        if (termHostExe() is not { } exe || !File.Exists(exe)) return new MirrorProbeStart(false, null, "The terminal host (TermHost) isn't installed on this machine.");
        var id = TermProtocol.NewSessionId();
        var folder = Path.Combine(root(), TermProtocol.Sanitize(id));
        Directory.CreateDirectory(folder);
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? folder,
        };
        foreach (var arg in new[] { "--launch", "--id", id, "--cwd", folder, "--title", "mirror probe", "--linger", "0", "--unlisted", "--", Shell })
            psi.ArgumentList.Add(arg);
        // No login of any kind reaches the shell.
        foreach (var name in new[] { "CLAUDE_CONFIG_DIR", "ANTHROPIC_API_KEY", "CLAUDE_CODE_OAUTH_TOKEN" }) psi.Environment.Remove(name);
        try
        {
            using var launch = Process.Start(psi) ?? throw new InvalidOperationException($"Couldn't start {exe}.");
            var stdout = launch.StandardOutput.ReadToEndAsync(ct);
            var stderr = launch.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            await launch.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var output = await stdout.ConfigureAwait(false);
            var error = await stderr.ConfigureAwait(false);
            if (launch.ExitCode != 0 || ReadLaunch(output) is not { } launched || TermSessions.HostStartOf(launched.Pid) is not { } hostStart)
            {
                DeleteFolder(folder);
                return new MirrorProbeStart(false, null, $"TermHost --launch failed (exit {launch.ExitCode}): {(error.Trim().Length > 0 ? error.Trim() : output.Trim())}");
            }
            var record = new TermSessionRecord
            {
                Id = launched.Id, HostPid = launched.Pid, HostStartUtc = hostStart, Pipe = launched.Pipe, Title = "mirror probe",
                Cwd = folder, CommandLine = Shell, State = TermSessionStates.Running, StartedUtc = DateTime.UtcNow,
            };
            probes[record.Id] = new Probe(record, folder, DateTime.UtcNow);
            log?.Write($"mirror probe {record.Id} started for {by} (host pid {record.HostPid})");
            return new MirrorProbeStart(true, record.Id, $"Started mirror probe {record.Id}.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException or IOException)
        {
            DeleteFolder(folder);
            return new MirrorProbeStart(false, null, $"The mirror probe didn't start: {ex.Message}");
        }
    }

    public TermSessionRecord? Get(string id) =>
        probes.TryGetValue(id, out var probe) && TermSessions.HostStartOf(probe.Record.HostPid) is not null ? probe.Record : null;

    public bool End(string id)
    {
        if (!probes.TryRemove(id, out var probe)) return false;
        try
        {
            using var host = Process.GetProcessById(probe.Record.HostPid);
            if (TermSessions.HostStartOf(probe.Record.HostPid) == probe.Record.HostStartUtc) { host.Kill(entireProcessTree: true); host.WaitForExit(5000); }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
        DeleteFolder(probe.Folder);
        log?.Write($"mirror probe {probe.Record.Id} ended");
        return true;
    }

    public int Reap(DateTime nowUtc)
    {
        var count = 0;
        foreach (var (id, probe) in probes)
            if (nowUtc - probe.StartedUtc > maxAge && End(id)) count++;
        return count;
    }

    private static void DeleteFolder(string folder)
    {
        // The shell may hold it for a moment after its host is killed.
        for (var attempt = 0; attempt < 10 && Directory.Exists(folder); attempt++)
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(200); }
        }
    }

    /// <summary>The <c>{"id","pid","pipe"}</c> line <c>--launch</c> prints; null when there's none.</summary>
    internal static (string Id, int Pid, string Pipe)? ReadLaunch(string output)
    {
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!line.StartsWith('{')) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                if (r.TryGetProperty("id", out var id) && r.TryGetProperty("pid", out var pid) && r.TryGetProperty("pipe", out var pipe)
                    && id.GetString() is { Length: > 0 } i && pid.TryGetInt32(out var p) && pipe.GetString() is { Length: > 0 } n)
                    return (i, p, n);
            }
            catch (JsonException) { }
        }
        return null;
    }

    public void Dispose()
    {
        reaper.Dispose();
        foreach (var id in probes.Keys) End(id);
    }
}
