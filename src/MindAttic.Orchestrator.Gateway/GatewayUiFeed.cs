using System.Diagnostics;
using System.Globalization;
using System.Text;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Gateway;

/// <summary>
/// Feeds <see cref="MeshUiMirror"/> while the gateway serves (M.ORCH-T3044): the gateway can't read the shared database, so it runs
/// <c>orchestrator ui follow</c>, which prints a <see cref="MeshUiStreamBatch"/> per line (a snapshot first, then the rows as they
/// commit), and hands each line to <see cref="Line"/>. A peer's <c>mesh-ui</c> poke reaches it as <see cref="Hint"/>, a line on the
/// command's standard input, so it reads at once rather than at its next poll. When the command exits it is started again, after
/// <see cref="DefaultFirstBackoff"/> doubling to <see cref="DefaultMaxBackoff"/> while runs keep ending without a batch.
/// </summary>
internal sealed class MeshUiFeed(MeshUiMirror mirror, Func<MeshUiFeed, CancellationToken, Task<int>> runOnce, Action<string> log,
    TimeSpan? firstBackoff = null, TimeSpan? maxBackoff = null)
{
    public static readonly TimeSpan DefaultFirstBackoff = TimeSpan.FromSeconds(1), DefaultMaxBackoff = TimeSpan.FromMinutes(5);

    private readonly TimeSpan first = firstBackoff ?? DefaultFirstBackoff, max = maxBackoff ?? DefaultMaxBackoff;
    private readonly Lock gate = new();
    private TextWriter? hints;
    private volatile bool took;
    private int starts;

    /// <summary>How many times the command was started.</summary>
    public int Starts => Volatile.Read(ref starts);

    /// <summary>Takes one line of the command's output into the mirror; false when it isn't a batch.</summary>
    public bool Line(string? line)
    {
        if (line is null || !line.TrimStart().StartsWith('{')) return false;
        if (MeshUiStreamWire.ParseBatch(line) is not { Epoch: >= 0, From: >= 0 } batch || batch.To < batch.From) return false;
        mirror.Take(batch);
        took = true;
        return true;
    }

    /// <summary>Asks the running command to read now; nothing while none runs.</summary>
    public void Hint()
    {
        lock (gate)
        {
            if (hints is null) return;
            try
            {
                hints.WriteLine();
                hints.Flush();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        }
    }

    /// <summary>Where <see cref="Hint"/> writes: the running command's standard input, or null once it ended.</summary>
    internal void Attach(TextWriter? input)
    {
        lock (gate) hints = input;
    }

    /// <summary>Runs the command until <paramref name="ct"/>, starting it again after each exit.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        var wait = first;
        while (!ct.IsCancellationRequested)
        {
            took = false;
            Interlocked.Increment(ref starts);
            int exit;
            try { exit = await runOnce(this, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { log($"the UI stream feed failed: {ex.GetType().Name}: {ex.Message}"); exit = -1; }
            finally { Attach(null); }
            if (ct.IsCancellationRequested) return;
            if (took) wait = first;
            log($"orchestrator ui follow exited with {exit}; starting it again in {wait.TotalSeconds:0.###} s");
            try { await Task.Delay(wait, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            wait = wait * 2 < max ? wait * 2 : max;
        }
    }

    /// <summary><c>orchestrator ui follow</c>'s arguments.</summary>
    internal static IReadOnlyList<string> FollowArguments(int pollMs) => ["ui", "follow", "--poll-ms", pollMs.ToString(CultureInfo.InvariantCulture)];

    /// <summary>The installed CLI's build as its files show it: the write times of <paramref name="exe"/>, the .dll beside it and the
    /// app's <c>.publish.json</c> above its folder, each of which a deploy that installs a new CLI rewrites.</summary>
    internal static string BuildStamp(string exe)
    {
        try
        {
            var dir = Path.GetDirectoryName(exe) ?? "";
            string[] files = [exe, Path.ChangeExtension(exe, ".dll"), Path.Combine(Path.GetDirectoryName(dir) ?? dir, ".publish.json")];
            return string.Join('|', files.Select(f => File.GetLastWriteTimeUtc(f).Ticks));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return ""; }
    }

    /// <summary>One run of <c>orchestrator ui follow</c> here: its output lines to the feed, its errors to <paramref name="log"/>, its
    /// standard input attached for hints; killed when <paramref name="ct"/> fires, or when a deploy replaces the CLI (its
    /// <see cref="BuildStamp"/> changes, checked every <paramref name="pollMs"/>), so the next run is the new build (M.ORCH-T3483).
    /// 127 when the orchestrator CLI isn't installed.</summary>
    public static Func<MeshUiFeed, CancellationToken, Task<int>> Follow(int pollMs, Action<string> log) => async (feed, ct) =>
    {
        if (TicketsRunner.OrchestratorExe() is not { } exe) return 127;
        var built = BuildStamp(exe);
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = TicketsRunner.Folder(null),
        };
        foreach (var a in FollowArguments(pollMs)) psi.ArgumentList.Add(a);
        psi.Environment["NO_COLOR"] = "1";
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("orchestrator ui follow didn't start");
        feed.Attach(p.StandardInput);
        var errors = Task.Run(async () =>
        {
            try
            {
                while (await p.StandardError.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                    if (line.Length > 0) log($"ui follow: {line}");
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
        }, CancellationToken.None);
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var replaced = Task.Run(async () =>
        {
            try
            {
                while (!p.HasExited)
                {
                    await Task.Delay(pollMs, watching.Token).ConfigureAwait(false);
                    if (BuildStamp(exe) == built) continue;
                    log("the orchestrator CLI was redeployed; ending ui follow so it starts again on the new build");
                    p.Kill(entireProcessTree: true);
                    return;
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }, CancellationToken.None);
        try
        {
            while (await p.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                if (!feed.Line(line) && line.Length > 0) log($"ui follow printed a line that isn't a batch: {(line.Length > 200 ? line[..200] : line)}");
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
            await Task.WhenAny(errors, Task.Delay(TimeSpan.FromSeconds(2), CancellationToken.None)).ConfigureAwait(false);
            return p.ExitCode;
        }
        finally
        {
            watching.Cancel();
            await replaced.ConfigureAwait(false);
            feed.Attach(null);
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    };
}
