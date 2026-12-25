using System.Globalization;
using System.Text;
using System.Text.Json;
using MindAttic.SideBar.Activity;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Scheduling;

/// <summary>Where the last part of a subagent's transcript leaves it.</summary>
public enum TailState
{
    /// <summary>A prompt or a tool result nothing has answered, with no tool call of its own open: the model owes the next
    /// line. The only state a hang is told from.</summary>
    Owes,
    /// <summary>A tool call with no result yet: a long build, its own subagent, a permission prompt, a call the pace holds.</summary>
    RunningTool,
    /// <summary>It handed back, ended its turn (waiting for its background command or finished) or was interrupted.</summary>
    Done,
    /// <summary>The lines read don't say for sure.</summary>
    Unsure,
}

/// <summary>A hang just found: the CLI that owns the agent, the agent, its ticket (null when its prompt names none), how long
/// it has written nothing, and the text left for the CLI.</summary>
public sealed record HungAgent(int Cli, string AgentId, string? TicketId, TimeSpan Silent, string Text);

/// <summary>
/// Finds a subagent that hangs mid-turn (M.ORCH-T5709: two wrote nothing for 10 and 7 hours after a tool result, keeping their
/// tickets and slots) and tells the CLI that owns it, once per hang, through a <c>nudge-&lt;pid&gt;-hung-&lt;agent&gt;.txt</c> its hook
/// adds to its context (<see cref="CliNudges"/>). It never stops the agent, releases its ticket or takes its slot. A false
/// alarm is worse than a late one, so only an agent whose mark and CLI are live, whose transcript ends
/// <see cref="TailState.Owes"/>, whose CLI isn't stopped at a usage limit, and that has been silent for
/// <see cref="OrchestratorSettings.HungSubagentMinutes"/> of time this watch saw pass is told about: a gap between two looks
/// (the PC slept, the daemon stalled or restarted) starts the wait again. A transcript is only listed (time and size) until it
/// has been silent that long, then only its end is read. Keep one instance; not thread-safe.
/// </summary>
public sealed class HungAgentWatch(ContextCycler cycler)
{
    /// <summary>What's been told, kept beside the nudges so a daemon restart doesn't tell it again.</summary>
    internal const string StateFile = "hung-agents.json";

    /// <summary>The context gate's marks of subagents whose CLI is billed elsewhere (its <c>SUBAGENTS_ELSEWHERE</c>).</summary>
    private const string Elsewhere = "subagents-billed-elsewhere";

    private const int TailBytes = 256 * 1024, MaxTailBytes = 8 * 1024 * 1024, HeadBytes = 128 * 1024;

    /// <summary>The tools whose result ends a subagent's run: nothing follows it.</summary>
    private static readonly string[] Finishing = ["SubagentHandback", "StructuredOutput"];

    /// <summary>The session-context folders whose subagent marks are read (seam): this one, and, when it's the machine's own,
    /// every login's (M.ORCH-T1410).</summary>
    internal Func<IEnumerable<string>>? Folders { get; init; }

    /// <summary>Whether a CLI process still runs (seam).</summary>
    internal Func<int, bool> CliRunning { get; init; } = ContextCycler.IsClaude;

    private sealed record Told(long Length, DateTime WrittenUtc, int Cli, string Text)
    {
        public DateTime LeftUtc { get; set; }
        public bool Taken { get; set; }
    }

    private Dictionary<string, Told>? told;
    private readonly Dictionary<string, (long Length, DateTime WrittenUtc, TailState State)> read = new(StringComparer.Ordinal);
    private DateTime lookedUtc, watchingSinceUtc;

    /// <summary>One look: the hangs newly found, each left for its CLI.</summary>
    public IReadOnlyList<HungAgent> Tick(OrchestratorSettings settings, DateTime nowUtc)
    {
        var limit = TimeSpan.FromMinutes(Math.Max(0, settings.HungSubagentMinutes));
        var records = told ??= Load();
        var before = Text(records);
        // A look that comes this late means nobody watched in between (sleep, a stall, a restart): silence is counted from now.
        var gap = TimeSpan.FromTicks(Math.Max(limit.Ticks / 4, Daemon.MailEvery.Ticks * 20));
        if (lookedUtc == default || nowUtc - lookedUtc > gap) watchingSinceUtc = nowUtc;
        lookedUtc = nowUtc;

        var marks = limit > TimeSpan.Zero ? Marks(nowUtc) : [];
        var found = new List<HungAgent>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        HashSet<int>? stopped = null;
        foreach (var (agent, cli) in marks)
        {
            if (!seen.Add(agent) || !CliRunning(cli)) continue;
            if (SubagentTranscripts.Find(cycler.ProjectsDir, agent) is not { } path) continue;
            var file = new FileInfo(path);
            long length;
            DateTime written;
            try { (length, written) = (file.Length, file.LastWriteTimeUtc); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

            if (records.TryGetValue(agent, out var record))
            {
                if (record.Length == length && record.WrittenUtc == written) continue;
                records.Remove(agent); // it wrote again: a later silence is a new hang
                Delete(record.Cli, agent);
            }
            var since = written > watchingSinceUtc ? written : watchingSinceUtc;
            if (nowUtc - since < limit) continue;
            if (!read.TryGetValue(agent, out var last) || last.Length != length || last.WrittenUtc != written)
                read[agent] = last = (length, written, ReadTail(path));
            if (last.State != TailState.Owes) continue;
            // Its CLI stopped at a usage limit: the agent waits for the reset with it.
            if ((stopped ??= StoppedClis()).Contains(cli)) continue;

            var ticket = TicketOf(path);
            var silent = nowUtc - written;
            var text = Message(agent, ticket, silent);
            record = new Told(length, written, cli, text);
            if (Leave(agent, record, nowUtc))
            {
                records[agent] = record;
                found.Add(new HungAgent(cli, agent, ticket, silent, text));
            }
        }

        // A record whose agent is gone takes its untaken nudge with it; one still standing is left again before the hook
        // would drop it as stale, until the CLI takes it.
        foreach (var (agent, record) in records.ToList())
        {
            if (!seen.Contains(agent))
            {
                records.Remove(agent);
                Delete(record.Cli, agent);
                continue;
            }
            if (record.Taken || found.Any(f => f.AgentId == agent)) continue;
            var fresh = nowUtc - record.LeftUtc < Daemon.MailStale;
            var waiting = File.Exists(NudgePath(record.Cli, agent));
            if (!waiting && fresh) record.Taken = true;
            else if (!fresh) Leave(agent, record, nowUtc);
        }
        foreach (var gone in read.Keys.Where(k => !seen.Contains(k)).ToList()) read.Remove(gone);
        if (Text(records) != before) Save(records);
        return found;
    }

    /// <summary>What the CLI is told.</summary>
    internal static string Message(string agent, string? ticket, TimeSpan silent) =>
        $"[Orchestrator] Subagent {agent}{(ticket is null ? "" : $" (ticket {ticket})")} looks hung: it has written nothing for " +
        $"{(int)silent.TotalMinutes} min, its transcript stops at a prompt or tool result it never answered, and no tool of its own " +
        $"is running. Nothing was stopped and its ticket and slot are unchanged; that's yours to decide: send it a message " +
        $"(SendMessage to {agent}), or stop it (TaskStop {agent}) and dispatch its work again.";

    /// <summary>Every marked subagent with a CLI recorded, in every folder; a mark past its life is a stop that never came.</summary>
    private List<(string Agent, int Cli)> Marks(DateTime nowUtc)
    {
        var marks = new List<(string, int)>();
        foreach (var folder in (Folders ?? DefaultFolders)())
            foreach (var name in (string[])["subagents", Elsewhere])
            {
                try
                {
                    var directory = new DirectoryInfo(Path.Combine(folder, name));
                    if (!directory.Exists) continue;
                    foreach (var mark in directory.EnumerateFiles())
                    {
                        if (nowUtc - mark.LastWriteTimeUtc > ContextCycler.SubagentMarkLife) continue;
                        using var stream = new FileStream(mark.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var reader = new StreamReader(stream);
                        if (int.TryParse(reader.ReadToEnd().Trim(), out var pid) && pid > 0) marks.Add((mark.Name, pid));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        return marks;
    }

    private IEnumerable<string> DefaultFolders()
    {
        yield return cycler.Directory;
        if (!string.Equals(cycler.Directory, new ContextCycler().Directory, StringComparison.OrdinalIgnoreCase)) yield break;
        foreach (var account in new AccountDirs().All()) yield return Path.Combine(account.Directory, "session-context");
    }

    /// <summary>The CLIs whose newest session is stopped at a usage limit.</summary>
    private HashSet<int> StoppedClis()
    {
        try
        {
            return cycler.Load().Where(c => c.Pid is not null).GroupBy(c => c.Pid!.Value)
                .Where(g => g.MaxBy(cycler.Newest)!.LimitStop is not null).Select(g => g.Key).ToHashSet();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    /// <summary>Where <paramref name="path"/>'s end leaves its agent: the last <see cref="TailBytes"/>, more (up to
    /// <see cref="MaxTailBytes"/>) when they don't reach back past the last answer, so none of its tool calls is missed.</summary>
    internal static TailState ReadTail(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            for (long size = TailBytes; ; size *= 8)
            {
                var from = Math.Max(0, stream.Length - size);
                stream.Seek(from, SeekOrigin.Begin);
                var buffer = new byte[stream.Length - from];
                var total = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                var lines = Encoding.UTF8.GetString(buffer, 0, total).Split('\n');
                // The first line of a partial read is cut; the last is empty, or still being written.
                if (Judge(lines.Skip(from > 0 ? 1 : 0), whole: from == 0) is { } state) return state;
                if (from == 0 || size >= MaxTailBytes) return TailState.Unsure;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return TailState.Unsure; }
    }

    /// <summary>What <paramref name="lines"/> say; null when they're the end of a longer file (<paramref name="whole"/> false)
    /// and don't reach back to the answer before the last one.</summary>
    internal static TailState? Judge(IEnumerable<string> lines, bool whole)
    {
        var calls = new Dictionary<string, string>(StringComparer.Ordinal); // tool_use id -> tool
        var open = new HashSet<string>(StringComparer.Ordinal);
        var results = new List<string>(); // answered since the last assistant line
        string? firstAnswer = null, lastAnswer = null;
        var assistantLast = false;
        var interrupted = false;
        var any = false;
        foreach (var line in lines)
        {
            if (line.Length == 0) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var t)) continue;
                var type = t.GetString();
                if (type is not ("user" or "assistant") || !root.TryGetProperty("message", out var message) ||
                    !message.TryGetProperty("content", out var content)) continue;
                any = true;
                assistantLast = type == "assistant";
                if (assistantLast)
                {
                    lastAnswer = message.TryGetProperty("id", out var id) ? id.GetString() : "";
                    firstAnswer ??= lastAnswer;
                    results.Clear();
                    interrupted = false;
                }
                if (content.ValueKind == JsonValueKind.String)
                {
                    if (!assistantLast) interrupted |= content.GetString()!.StartsWith("[Request interrupted", StringComparison.Ordinal);
                    continue;
                }
                foreach (var block in content.EnumerateArray())
                {
                    var kind = block.GetProperty("type").GetString();
                    if (kind == "tool_use" && block.GetProperty("id").GetString() is { } call)
                    {
                        calls[call] = block.GetProperty("name").GetString() ?? "";
                        open.Add(call);
                    }
                    else if (kind == "tool_result" && block.GetProperty("tool_use_id").GetString() is { } done)
                    {
                        open.Remove(done);
                        // A refused hand-back leaves the model to answer.
                        if (!(block.TryGetProperty("is_error", out var error) && error.ValueKind == JsonValueKind.True)) results.Add(done);
                    }
                    else if (kind == "text" && !assistantLast)
                        interrupted |= block.GetProperty("text").GetString()!.StartsWith("[Request interrupted", StringComparison.Ordinal);
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { }
        }
        // Parallel calls are lines of one answer with results between them: read from before it, or one may be missed.
        if (!whole && (lastAnswer is null || lastAnswer == firstAnswer)) return null;
        if (!any) return TailState.Unsure;
        if (open.Count > 0) return TailState.RunningTool;
        if (interrupted || assistantLast) return TailState.Done;
        return results.Any(r => calls.TryGetValue(r, out var tool) && Finishing.Contains(tool)) ? TailState.Done : TailState.Owes;
    }

    /// <summary>The ticket its prompt names, read from the transcript's start; null for none, or a fork (its start is its
    /// parent's).</summary>
    private static string? TicketOf(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[Math.Min(HeadBytes, stream.Length)];
            var total = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            foreach (var line in Encoding.UTF8.GetString(buffer, 0, total).Split('\n'))
            {
                if (line.Contains("\"fork-context-ref\"", StringComparison.Ordinal)) return null;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("type", out var t) || t.GetString() != "user") continue;
                    var content = root.GetProperty("message").GetProperty("content");
                    var prompt = content.ValueKind == JsonValueKind.String ? content.GetString() : string.Join("\n",
                        content.EnumerateArray().Where(b => b.TryGetProperty("text", out _)).Select(b => b.GetProperty("text").GetString()));
                    return prompt is null ? null : TicketAttribution.FromPrompt(prompt)?.Id;
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static string Kind(string agent) => "hung-" + agent;

    private string NudgePath(int cli, string agent) =>
        Path.Combine(cycler.Directory, string.Create(CultureInfo.InvariantCulture, $"{CliNudges.Prefix}{cli}-{Kind(agent)}.txt"));

    private bool Leave(string agent, Told record, DateTime nowUtc)
    {
        if (!CliNudges.Leave(cycler.Directory, record.Cli, Kind(agent), record.Text)) return false;
        record.LeftUtc = nowUtc;
        return true;
    }

    private void Delete(int cli, string agent)
    {
        try { File.Delete(NudgePath(cli, agent)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string Text(Dictionary<string, Told> records) =>
        JsonSerializer.Serialize(records.OrderBy(r => r.Key, StringComparer.Ordinal).ToDictionary(r => r.Key, r => r.Value));

    private Dictionary<string, Told> Load()
    {
        try
        {
            var path = Path.Combine(cycler.Directory, StateFile);
            if (File.Exists(path) && JsonSerializer.Deserialize<Dictionary<string, Told>>(File.ReadAllText(path)) is { } saved)
                return new(saved.Where(r => r.Value?.Text is not null), StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new(StringComparer.Ordinal);
    }

    private void Save(Dictionary<string, Told> records)
    {
        try
        {
            Directory.CreateDirectory(cycler.Directory);
            var path = Path.Combine(cycler.Directory, StateFile);
            File.WriteAllText(path + ".tmp", Text(records));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
