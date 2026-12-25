using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MindAttic.SideBar;

/// <summary>
/// The last <see cref="Snapshot"/> the status lease holder built, for every other orchestrator process to show
/// instead of building its own (M.ORCH-T115): each open dashboard window and the daemon used to poll every transcript,
/// parse subagents, scan the Launcher's pipes and rewrite the transcript cache on its own timer. Each session's usage events
/// and its ticketed subagents (which plain JSON leaves out) travel alongside, so what's worked out from them (a repo's spend
/// this block, the "while you were away" summary, the tickets subagents are working) comes out the same as in the process that
/// built it.
/// </summary>
/// <remarks>
/// Published in parts (M.ORCH-T2971): one 11 MB file rewritten every refresh was 2 GB of disk writes an hour while little
/// moved. <see cref="Path"/> is the head, written every refresh: the figures (pace, budget, meters, agents, warnings) and the
/// version of each part. Each part (the repos, the ticket graph, the costs, the rest of the snapshot, the events, the ticketed
/// subagents) is its own file named by a digest of its bytes and written only when that digest is new, so an unchanged part
/// costs no write and a reader never sees one out of step with its head. Every file goes to a private temp file and is
/// swapped in, so a reader never sees half of one.
/// </remarks>
public sealed class SnapshotFile(string path)
{
    /// <summary>The published file's format; a file of another version is ignored. Raise it when the snapshot gains a property a
    /// reader acts on: an older holder's file reads it as its default (5: <see cref="Budget.AccountPace.PlanHasNoFiveHourWindow"/>,
    /// M.ORCH-T4803; 4: <see cref="Budget.AccountPace.NoFiveHourWindow"/> and the pace's weekly fields, M.ORCH-T4802).</summary>
    public const int FormatVersion = 5;

    /// <summary>A published snapshot older than this is ignored (its writer stopped or hung) and the reader builds its own.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(1);

    private static readonly JsonSerializerOptions Json = new()
    {
        // GetTypeInfo below runs before any serialization has filled in a resolver, so name the reflection one (else it throws NotSupportedException).
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new ReadOnlySetConverter() },
    };

    /// <summary>The figures <see cref="Status.SnapshotFigures"/> carries: the snapshot's properties that stay in the head.</summary>
    private static readonly HashSet<string> HeadProperties =
    [
        nameof(Snapshot.TakenUtc), nameof(Snapshot.Warnings), nameof(Snapshot.Budget), nameof(Snapshot.Pace), nameof(Snapshot.Utilization),
        nameof(Snapshot.ProviderUsage), nameof(Snapshot.Accounts), nameof(Snapshot.Agents), nameof(Snapshot.Moves), nameof(Snapshot.Billing),
        nameof(Snapshot.Account), nameof(Snapshot.GlobalEmail), nameof(Snapshot.OwnLogins),
    ];

    /// <summary>The part every snapshot property neither in the head nor in another part goes to.</summary>
    internal const string StatePart = "state";

    /// <summary>The parts beside the snapshot itself: its sessions' events and ticketed subagents.</summary>
    internal const string EventsPart = "events", SubagentsPart = "subagents";

    /// <summary>The snapshot's parts beside <see cref="StatePart"/>, by the properties each holds.</summary>
    private static readonly (string Name, string[] Properties)[] SnapshotParts =
    [
        ("repos", [nameof(Snapshot.Repos), nameof(Snapshot.History), nameof(Snapshot.UsageToday), nameof(Snapshot.Working),
            nameof(Snapshot.Waiting), nameof(Snapshot.LiveHosts), nameof(Snapshot.OpenTickets)]),
        ("tickets", [nameof(Snapshot.LinkedRepos), nameof(Snapshot.Requires), nameof(Snapshot.Approved), nameof(Snapshot.Epics),
            nameof(Snapshot.Containers), nameof(Snapshot.Levels), nameof(Snapshot.Roles), nameof(Snapshot.OwnerWaiting), nameof(Snapshot.PartOf),
            nameof(Snapshot.Priorities), nameof(Snapshot.GraphWeights), nameof(Snapshot.Names), nameof(Snapshot.Milestones),
            nameof(Snapshot.MilestoneScopes), nameof(Snapshot.Assignees), nameof(Snapshot.Reservations), nameof(Snapshot.AutoFiled),
            nameof(Snapshot.Proposals)]),
        ("costs", [nameof(Snapshot.Costs)]),
    ];

    /// <summary>The snapshot's own parts, in the order their versions make <see cref="Snapshot.RestVersion"/>.</summary>
    private static readonly string[] OwnParts = [StatePart, .. SnapshotParts.Select(p => p.Name)];

    /// <summary>Every part.</summary>
    internal static readonly string[] Parts = [.. OwnParts, EventsPart, SubagentsPart];

    private static readonly Dictionary<string, string> PartOfProperty = SnapshotParts
        .SelectMany(p => p.Properties.Select(x => (Property: x, p.Name))).ToDictionary(t => t.Property, t => t.Name);

    /// <summary>The published snapshot's head file.</summary>
    public string Path { get; } = path;

    /// <summary>How long a part the latest head no longer names is kept before it's deleted, for a reader that read an older
    /// head to finish with it (the <c>SnapshotPartKeepSeconds</c> setting).</summary>
    public TimeSpan KeepParts { get; set; } = TimeSpan.FromSeconds(120);

    private DateTime readStamp;
    private long readLength = -1;
    private Snapshot? last;
    // Each part as last read, by name: its version and bytes, so an unchanged part isn't read again.
    private readonly Dictionary<string, (string Version, byte[] Bytes)> readParts = [];

    // Events per repo, per session, in snapshot order, as [ticks, input, cache write, cache read, output].
    // Ticketed subagents per repo, per session, likewise (M.ORCH-T255 reads them to tell what a live subagent is working).
    private sealed record Published(int Version, int Pid, Snapshot Snapshot, List<List<long[][]>> Events, List<List<PublishedSubagent[]>>? Subagents = null);

    private sealed record PublishedSubagent(string AgentId, string TicketId, string? TicketType, string Cwd, long[][] Events, string[]? Also = null);

    private static long[] Pack(UsageEvent e) => [e.AtUtc.Ticks, e.Usage.Input, e.Usage.CacheCreation, e.Usage.CacheRead, e.Usage.Output];

    private static UsageEvent Unpack(long[] e) => new(new DateTime(e[0], DateTimeKind.Utc), new TokenUsage(e[1], e[2], e[3], e[4]));

    /// <summary>Where version <paramref name="version"/> of the part <paramref name="name"/> is published.</summary>
    internal string PartPath(string name, string version) =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path) ?? "",
            $"{System.IO.Path.GetFileNameWithoutExtension(Path)}.{name}.{version}{System.IO.Path.GetExtension(Path)}");

    private static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes), 0, 16);

    /// <summary>The digest of everything in the snapshot beyond its figures (<see cref="Snapshot.RestVersion"/>), made from its
    /// parts' versions rather than by serializing it again.</summary>
    internal static string RestOf(IReadOnlyDictionary<string, string> versions) =>
        Digest(Encoding.UTF8.GetBytes(string.Join('|', OwnParts.Select(p => versions[p]))));

    /// <summary>
    /// Publishes <paramref name="snapshot"/> with its sessions' events and ticketed subagents: each part whose version is new is
    /// written beside <see cref="Path"/>, then the head naming them all is swapped in. Returns the digest of everything beyond
    /// the figures (<see cref="Snapshot.RestVersion"/>), or null when it couldn't be written.
    /// </summary>
    public string? Write(Snapshot snapshot)
    {
        var events = snapshot.Repos.Select(r => r.Sessions.Select(s => s.Events.Select(Pack).ToArray()).ToList()).ToList();
        var subagents = snapshot.Repos.Select(r => r.Sessions.Select(s => s.TicketedSubagents
            .Select(a => new PublishedSubagent(a.AgentId, a.TicketId, a.TicketType, a.Cwd, [.. a.Events.Select(Pack)],
                a.Also is { Count: > 0 } also ? [.. also] : null)).ToArray()).ToList()).ToList();
        var buffers = Parts.ToDictionary(p => p, _ => new ArrayBufferWriter<byte>());
        var writers = buffers.ToDictionary(kv => kv.Key, kv => new Utf8JsonWriter(kv.Value));
        var headBuffer = new ArrayBufferWriter<byte>();
        try
        {
            using var head = new Utf8JsonWriter(headBuffer);
            head.WriteStartObject();
            head.WriteNumber(nameof(Published.Version), FormatVersion);
            head.WriteNumber(nameof(Published.Pid), Environment.ProcessId);
            head.WriteStartObject(nameof(Published.Snapshot));
            foreach (var w in writers.Values) w.WriteStartObject();
            // Each property serialized once, straight into the file it belongs to.
            foreach (var p in Json.GetTypeInfo(typeof(Snapshot)).Properties)
            {
                if (p.Get is null) continue;
                var value = p.Get(snapshot);
                if (p.ShouldSerialize is { } should && !should(snapshot, value)) continue;
                var to = HeadProperties.Contains(p.Name) ? head : writers[PartOfProperty.GetValueOrDefault(p.Name, StatePart)];
                to.WritePropertyName(p.Name);
                JsonSerializer.Serialize(to, value, p.PropertyType, Json);
            }
            writers[EventsPart].WritePropertyName(nameof(Published.Events));
            JsonSerializer.Serialize(writers[EventsPart], events, Json);
            writers[SubagentsPart].WritePropertyName(nameof(Published.Subagents));
            JsonSerializer.Serialize(writers[SubagentsPart], subagents, Json);
            foreach (var w in writers.Values) { w.WriteEndObject(); w.Flush(); }
            head.WriteEndObject();

            var versions = new Dictionary<string, string>();
            head.WriteStartObject("Parts");
            foreach (var part in Parts)
            {
                var bytes = buffers[part].WrittenSpan;
                var version = versions[part] = Digest(bytes);
                var file = PartPath(part, version);
                if (!File.Exists(file)) Swap(file, bytes);
                head.WriteString(part, version);
            }
            head.WriteEndObject();
            head.WriteEndObject();
            head.Flush();
            Swap(Path, headBuffer.WrittenSpan);
            Sweep(versions);
            return RestOf(versions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        finally { foreach (var w in writers.Values) w.Dispose(); }
    }

    /// <summary>Writes <paramref name="bytes"/> to a private temp file and moves it over <paramref name="file"/>.</summary>
    private static void Swap(string file, ReadOnlySpan<byte> bytes)
    {
        var temp = $"{file}.{Environment.ProcessId}.tmp";
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None)) stream.Write(bytes);
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>When each part file was first seen no longer named by the head (bughunt M.ORCH-T5465): a part unchanged for
    /// longer than <see cref="KeepParts"/> was deleted the moment it was superseded, under a reader of the old head.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> superseded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Deletes the parts the head just written doesn't name once they've been superseded for <see cref="KeepParts"/>.</summary>
    private void Sweep(IReadOnlyDictionary<string, string> versions)
    {
        var dir = System.IO.Path.GetDirectoryName(Path) is { Length: > 0 } d ? d : ".";
        var stem = System.IO.Path.GetFileNameWithoutExtension(Path) + ".";
        var ext = System.IO.Path.GetExtension(Path);
        var now = DateTime.UtcNow;
        foreach (var file in Directory.EnumerateFiles(dir, $"{stem}*{ext}"))
        {
            var name = System.IO.Path.GetFileName(file);
            if (name.Length <= stem.Length + ext.Length) continue;
            if (name[stem.Length..^ext.Length].Split('.') is not [var part, var version] ||
                !versions.TryGetValue(part, out var current) || version.Length != current.Length) continue;
            // Named again (a part that changed back): its grace starts over the next time it's superseded.
            if (version == current) { superseded.TryRemove(file, out _); continue; }
            var since = superseded.GetOrAdd(file, now);
            try
            {
                if (now - since <= KeepParts) continue;
                File.Delete(file);
                superseded.TryRemove(file, out _);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>How long ago the published head was last written; null when there is none.</summary>
    public TimeSpan? Age(DateTime nowUtc)
    {
        try
        {
            var info = new FileInfo(Path);
            return info.Exists ? nowUtc - info.LastWriteTimeUtc : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The published snapshot when there's one younger than <see cref="MaxAge"/>; reread only when the head changed,
    /// and of its parts only those whose version moved.</summary>
    public Snapshot? Read(DateTime nowUtc)
    {
        try
        {
            var info = new FileInfo(Path);
            if (!info.Exists) return null;
            if (last is null || info.LastWriteTimeUtc != readStamp || info.Length != readLength)
            {
                last = Load(File.ReadAllBytes(Path));
                (readStamp, readLength) = (info.LastWriteTimeUtc, info.Length);
            }
        }
        catch (FileNotFoundException) when (last is not null)
        {
            // A part swept away under a head that was just replaced: keep the last, and read the new head next time.
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException
                                       or IndexOutOfRangeException or ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            last = null;
            readLength = -1;
        }
        return last is not null && nowUtc - last.TakenUtc <= MaxAge ? last : null;
    }

    /// <summary>The snapshot the head <paramref name="headBytes"/> names, its parts laid back in; null for a head of another format.</summary>
    private Snapshot? Load(byte[] headBytes)
    {
        using var doc = JsonDocument.Parse(headBytes);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(nameof(Published.Version), out var v) ||
            v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var format) || format != FormatVersion ||
            !root.TryGetProperty("Parts", out var named) || named.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(nameof(Published.Snapshot), out var head) || head.ValueKind != JsonValueKind.Object)
            return null;
        var versions = Parts.ToDictionary(p => p, p => named.GetProperty(p).GetString() ?? throw new FormatException($"the head names no {p} part"));
        // Each part is one JSON object: their members laid one after another make the file a single write used to be.
        var whole = new MemoryStream();
        void Put(string text) => whole.Write(Encoding.UTF8.GetBytes(text));
        void Members(ReadOnlySpan<byte> obj, ref bool first)
        {
            if (obj.Length < 2 || obj[0] != (byte)'{' || obj[^1] != (byte)'}') throw new FormatException("a snapshot part isn't a JSON object");
            if (obj.Length == 2) return;
            if (!first) whole.WriteByte((byte)',');
            whole.Write(obj[1..^1]);
            first = false;
        }
        Put($"{{\"{nameof(Published.Version)}\":{FormatVersion},\"{nameof(Published.Pid)}\":");
        Put(root.TryGetProperty(nameof(Published.Pid), out var pid) && pid.ValueKind == JsonValueKind.Number ? pid.GetRawText() : "0");
        Put($",\"{nameof(Published.Snapshot)}\":{{");
        var first = true;
        Members(Encoding.UTF8.GetBytes(head.GetRawText()), ref first);
        foreach (var part in OwnParts) Members(Part(part, versions[part]), ref first);
        whole.WriteByte((byte)'}');
        first = false;
        Members(Part(EventsPart, versions[EventsPart]), ref first);
        Members(Part(SubagentsPart, versions[SubagentsPart]), ref first);
        whole.WriteByte((byte)'}');
        var published = JsonSerializer.Deserialize<Published>(whole.GetBuffer().AsSpan(0, (int)whole.Length), Json);
        // "Snapshot": null (or no Events) threw NullReferenceException out of Restore (M.ORCH-T1969).
        return published is { Version: FormatVersion, Snapshot: not null, Events: not null }
            ? Restore(published) with { RestVersion = RestOf(versions) }
            : null;
    }

    /// <summary>Version <paramref name="version"/> of the part <paramref name="name"/>: from memory when it's the one last read.</summary>
    private byte[] Part(string name, string version)
    {
        if (readParts.TryGetValue(name, out var held) && held.Version == version) return held.Bytes;
        var bytes = File.ReadAllBytes(PartPath(name, version));
        readParts[name] = (version, bytes);
        return bytes;
    }

    private static Snapshot Restore(Published p)
    {
        var s = p.Snapshot;
        var repos = s.Repos.Select((r, i) => r with
        {
            Sessions = [.. r.Sessions.Select((x, j) => x with
            {
                Events = [.. p.Events[i][j].Select(Unpack)],
                TicketedSubagents = p.Subagents is null ? [] : [.. p.Subagents[i][j].Select(a =>
                    new TicketedSubagent(a.AgentId, a.TicketId, a.TicketType, a.Cwd, [.. a.Events.Select(Unpack)], Also: a.Also))],
            })],
        }).ToList();
        // Lookups are case-insensitive where they're built; JSON brings back plain ordinal ones.
        return s with
        {
            Repos = repos,
            LinkedRepos = s.LinkedRepos.ToDictionary(kv => kv.Key,
                kv => (IReadOnlySet<string>)new HashSet<string>(kv.Value, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase),
            Requires = s.Requires.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
            PartOf = (s.PartOf ?? new Dictionary<string, IReadOnlyList<string>>()).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
            Approved = new HashSet<string>(s.Approved, StringComparer.OrdinalIgnoreCase),
            Epics = new HashSet<string>(s.Epics ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase),
            Containers = new HashSet<string>(s.Containers ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase),
            Levels = (s.Levels ?? new Dictionary<string, string>()).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
            Roles = (s.Roles ?? new Dictionary<string, string>()).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
            OwnerWaiting = new HashSet<string>(s.OwnerWaiting ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase),
            AutoFiled = new HashSet<string>(s.AutoFiled ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase),
            Priorities = s.Priorities.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
            GraphWeights = s.GraphWeights?.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
            Names = s.Names?.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
            Milestones = s.Milestones?.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
            Assignees = s.Assignees.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
            Reservations = s.Reservations.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
        };
    }

    /// <summary>System.Text.Json writes an <see cref="IReadOnlySet{T}"/> but can't make one: read it back as a case-insensitive set.</summary>
    internal sealed class ReadOnlySetConverter : JsonConverter<IReadOnlySet<string>>
    {
        public override IReadOnlySet<string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            new HashSet<string>(JsonSerializer.Deserialize<List<string>>(ref reader, options) ?? [], StringComparer.OrdinalIgnoreCase);

        public override void Write(Utf8JsonWriter writer, IReadOnlySet<string> value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.ToList(), options);
    }
}
