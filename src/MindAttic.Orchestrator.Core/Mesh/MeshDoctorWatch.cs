using System.Text.Json;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh;

public static partial class MeshDoctor
{
    /// <summary>One run of the doctor: when it ran and what each check found.</summary>
    public sealed record Result(DateTime RanUtc, IReadOnlyList<Check> Checks);

    /// <summary>The daemon's last result, beside settings.json, which the status snapshot reads its warnings from.</summary>
    public const string FileName = "mesh-doctor.json";

    /// <summary>The dashboard's warning line for each check that isn't ok: its name, its one-line detail and its fix.</summary>
    public static IReadOnlyList<string> Warnings(IEnumerable<Check> checks) => [.. checks.Where(c => c.Verdict != Verdict.Ok).Select(Warning)];

    public static string Warning(Check c) =>
        $"{LinePrefix}{c.Name} {(c.Verdict == Verdict.Fail ? "failed" : "warns")}: {c.Detail}" + (c.Fix is { Length: > 0 } fix ? $" Fix: {fix}" : "");

    private const string LinePrefix = "mesh doctor, ";

    /// <summary>The verdict of a snapshot warning <see cref="Warning"/> wrote, so the dashboard lists a fail in red and a warn in
    /// orange under its own Mesh heading (M.ORCH-T2731); null for any other warning.</summary>
    public static Verdict? VerdictOf(string line)
    {
        if (!line.StartsWith(LinePrefix, StringComparison.Ordinal)) return null;
        var colon = line.IndexOf(": ", LinePrefix.Length, StringComparison.Ordinal);
        if (colon < 0) return null;
        var head = line[..colon];
        return head.EndsWith(" failed", StringComparison.Ordinal) ? Verdict.Fail : head.EndsWith(" warns", StringComparison.Ordinal) ? Verdict.Warn : null;
    }

    public static void Save(string path, Result result)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(result));
        File.Move(temp, path, overwrite: true);
    }

    public static Result? Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<Result>(File.ReadAllText(path)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return null; }
    }

    /// <summary>The warnings of the result saved at <paramref name="path"/>; none while the daemon's runs are off
    /// (<paramref name="intervalMinutes"/> 0) or once the result is older than two intervals (the daemon stopped running it).</summary>
    public static IReadOnlyList<string> SavedWarnings(string path, int intervalMinutes, DateTime nowUtc) =>
        intervalMinutes > 0 && Load(path) is { } r && nowUtc - r.RanUtc <= TimeSpan.FromMinutes(2 * intervalMinutes) ? Warnings(r.Checks) : [];

    /// <summary>The daemon's side (M.ORCH-T2710): every <c>MeshDoctorIntervalMinutes</c> (Vault) on a mesh machine, a background
    /// task runs every check (the firewall's takes seconds, so never on a caller's thread), keeps the result as <see cref="Last"/>,
    /// hands it to <c>save</c>, and logs the problems when they change.</summary>
    public sealed class Watch(Func<OrchestratorSettings, Func<IReadOnlyList<Check>>?>? runFor = null, Action<Result>? save = null)
    {
        private readonly object gate = new();
        private readonly List<(bool, string)> pending = [];
        private Task? pass;
        private DateTime last = DateTime.MinValue;
        private IReadOnlyList<string> said = [];

        /// <summary>The last run's result; null before the first finishes.</summary>
        public Result? Last { get; private set; }

        /// <summary>Starts a run when one is due and none is running, and hands back the lines finished ones left.</summary>
        public IReadOnlyList<(bool Warn, string Line)> Tick(OrchestratorSettings settings, DateTime nowUtc)
        {
            if (settings.MeshDoctorIntervalMinutes > 0 && (pass is null || pass.IsCompleted)
                && nowUtc - last >= TimeSpan.FromMinutes(settings.MeshDoctorIntervalMinutes)
                && (runFor ?? RunFor)(settings) is { } run)
            {
                last = nowUtc;
                pass = Task.Run(() => Pass(run, nowUtc));
            }
            lock (gate)
            {
                var lines = pending.ToList();
                pending.Clear();
                return lines;
            }
        }

        /// <summary>Waits for a running run (tests and shutdown).</summary>
        public void Wait() => pass?.Wait();

        /// <summary>One run, synchronously: each problem is logged when its check first warns or fails (its detail may change
        /// between runs without a new line), and once when they all clear.</summary>
        public void Pass(Func<IReadOnlyList<Check>> run, DateTime ranUtc)
        {
            Result result;
            try { result = new(ranUtc, run()); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                lock (gate) pending.Add((true, "mesh doctor: the run itself failed: " + OneLine(ex)));
                return;
            }
            Last = result;
            var lines = new List<(bool, string)>();
            try { save?.Invoke(result); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { lines.Add((true, "mesh doctor: couldn't save its result: " + OneLine(ex))); }
            var problems = result.Checks.Where(c => c.Verdict != Verdict.Ok).ToList();
            lines.AddRange(problems.Where(c => !said.Contains(c.Name + "|" + c.Verdict)).Select(c => (true, Warning(c))));
            if (problems.Count == 0 && said.Count > 0) lines.Add((false, "mesh doctor: every check is ok again"));
            said = [.. problems.Select(c => c.Name + "|" + c.Verdict)];
            lock (gate) pending.AddRange(lines);
        }

        private static Func<IReadOnlyList<Check>>? RunFor(OrchestratorSettings settings) =>
            MeshConfig.Load() is not null ? () => Run(new Probes(), settings) : null;
    }
}
