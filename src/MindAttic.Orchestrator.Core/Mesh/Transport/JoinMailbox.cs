using System.Security.Cryptography;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>Which of the joiner's two enrol steps a letter carries: <c>/mesh/enrol</c>'s body or <c>/mesh/enrol/collect</c>'s.</summary>
public enum JoinStep { Submit, Collect }

/// <summary>What <see cref="JoinMailbox.Post"/> made of a joiner's letter.</summary>
public enum JoinPost { Accepted, BadHandle, TooLarge, Throttled, Full }

/// <summary>A joiner's letter as the issuer takes it: its id, the step and the body, opaque (base64).</summary>
public sealed record JoinLetter(string Id, JoinStep Step, string Body);

/// <summary>The issuer's answer to a letter: the HTTP status its gateway would have given and the body, opaque.</summary>
public sealed record JoinReply(int Status, byte[] Body);

/// <summary>
/// The rendezvous's join mailbox (M.ORCH-T4493, docs/electron/mesh-transport.md section 4): carries join-code enrolment between a
/// joiner and an issuer that can't reach each other. A joiner, which holds no certificate yet, posts its enrol bodies under the
/// code's handle; the issuer, over mutual TLS, takes the letters waiting on that handle and answers them; the answer goes back on
/// the joiner's open request, or to the next post of the same body. Bodies are held opaque, for <paramref name="lifetime"/> (the
/// join code's) at most, and never read. A source (<see cref="Source"/>: an IPv4 address or an IPv6 /64) may make
/// <paramref name="attemptsPerHour"/> new submits an hour across every handle, and all sources together
/// <paramref name="globalAttemptsPerHour"/>, with at most <paramref name="maxSources"/> sources counted at once; a collect is free
/// from a source that submitted on that handle and counts as an attempt otherwise. The first mesh to ask after a handle keeps it
/// for the handle's life, so another mesh's issuer can't read its letters. Of the <paramref name="maxHandles"/> boxes, no mesh's
/// issuers keep more than <paramref name="maxPerMesh"/>, strangers' posts open at most half, and a node opens at most
/// <paramref name="claimsPerHour"/> an hour (M.ORCH-T4551).
/// </summary>
public sealed class JoinMailbox(TimeSpan lifetime, int attemptsPerHour = 10, int maxBody = 16 * 1024, int maxHandles = 256,
    TimeProvider? clock = null, int globalAttemptsPerHour = 1000, int maxSources = 4096, int maxPerMesh = 16, int claimsPerHour = 60)
{
    /// <summary>The most letters one handle holds.</summary>
    public const int MaxLettersPerHandle = 8;

    /// <summary>How long a letter the issuer took stays hidden from its next look before it's handed out again.</summary>
    public static readonly TimeSpan Retake = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Hour = TimeSpan.FromHours(1), SweepEvery = TimeSpan.FromMinutes(1);

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly object gate = new();
    private readonly Dictionary<string, Box> boxes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> perMesh = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Queue<DateTimeOffset>> attempts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Queue<DateTimeOffset>> claims = new(StringComparer.Ordinal);
    private readonly Queue<DateTimeOffset> allAttempts = new();
    private int unclaimed;
    private DateTimeOffset nextSweep;

    public int MaxBody => maxBody;

    /// <summary>Whether <paramref name="handle"/> can name a mailbox: 4 to 64 letters, digits, '-' or '_'.</summary>
    public static bool IsHandle(string? handle) =>
        handle is { Length: >= 4 and <= 64 } h && h.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>What attempts from <paramref name="address"/> count against: the IPv4 address itself, or an IPv6 address's /64,
    /// which one host can rotate through freely.</summary>
    public static string Source(System.Net.IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6) return address.ToString();
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new System.Net.IPAddress(bytes) + "/64";
    }

    /// <summary>Puts <paramref name="body"/> from <paramref name="source"/> on <paramref name="handle"/>. The same body posted again
    /// while its letter is held is the same letter, not a new attempt.</summary>
    public (JoinPost Outcome, Waiter? Letter) Post(string handle, JoinStep step, byte[] body, string source)
    {
        if (!IsHandle(handle)) return (JoinPost.BadHandle, null);
        if (body.Length == 0 || body.Length > maxBody) return (JoinPost.TooLarge, null);
        var now = clock.GetUtcNow();
        var key = $"{step}:{Convert.ToHexString(SHA256.HashData(body))}";
        lock (gate)
        {
            Sweep(now);
            var box = Find(handle, now);
            if (box?.Letters.FirstOrDefault(l => l.Key == key) is { } held) return (JoinPost.Accepted, held);
            var free = step == JoinStep.Collect && box is not null && box.Submitters.Contains(source);
            if (box is null && (boxes.Count >= maxHandles || unclaimed >= maxHandles / 2)) return (JoinPost.Full, null);
            if (!free && !Attempt(source, now)) return (JoinPost.Throttled, null);
            if (box is null)
            {
                boxes[handle] = box = new Box(now + lifetime);
                unclaimed++;
            }
            if (box.Letters.Count >= MaxLettersPerHandle) return (JoinPost.Full, null);
            if (step == JoinStep.Submit) box.Submitters.Add(source);
            var letter = new Waiter(handle, key, new JoinLetter(Guid.NewGuid().ToString("N"), step, Convert.ToBase64String(body)), this);
            box.Letters.Add(letter);
            return (JoinPost.Accepted, letter);
        }
    }

    /// <summary>The letters on <paramref name="handle"/> that <paramref name="meshId"/>'s issuer hasn't answered or just taken; null
    /// when another mesh keeps the handle. Keeping a handle the mesh doesn't hold yet counts against <paramref name="nodeId"/>'s
    /// claims and the mesh's boxes; none is kept, and none listed, past either.</summary>
    public IReadOnlyList<JoinLetter>? Pending(string meshId, string nodeId, string handle)
    {
        if (!IsHandle(handle)) return null;
        var now = clock.GetUtcNow();
        lock (gate)
        {
            Sweep(now);
            var box = Find(handle, now);
            if (box?.MeshId is null)
            {
                if (box is null && boxes.Count >= maxHandles) return [];
                if (perMesh.GetValueOrDefault(meshId) >= maxPerMesh || !Count(claims, nodeId, claimsPerHour, now)) return [];
                if (box is null) boxes[handle] = box = new Box(now + lifetime);
                else unclaimed--;
                box.MeshId = meshId;
                perMesh[meshId] = perMesh.GetValueOrDefault(meshId) + 1;
            }
            if (box.MeshId != meshId) return null;
            var due = box.Letters.Where(l => l.Reply is null && (l.TakenAt is not { } t || now - t >= Retake)).ToList();
            foreach (var l in due) l.TakenAt = now;
            return [.. due.Select(l => l.Letter)];
        }
    }

    /// <summary>Answers letter <paramref name="id"/> on <paramref name="handle"/> for <paramref name="meshId"/>'s issuer: false when the
    /// handle isn't that mesh's, or the letter is gone or already answered.</summary>
    public bool Answer(string meshId, string handle, string id, JoinReply reply)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            Sweep(now);
            if (Find(handle, now) is not { } box || box.MeshId != meshId) return false;
            if (box.Letters.FirstOrDefault(l => l.Letter.Id == id) is not { Reply: null } letter) return false;
            letter.Reply = reply;
            letter.Answered.TrySetResult(reply);
            return true;
        }
    }

    private void Delivered(Waiter letter)
    {
        lock (gate)
            if (boxes.TryGetValue(letter.Handle, out var box)) box.Letters.Remove(letter);
    }

    /// <summary>Counts an attempt from <paramref name="source"/>: false when it, or every source together, is over the hour's
    /// limit, or too many sources are already counted for a new one.</summary>
    private bool Attempt(string source, DateTimeOffset now)
    {
        Drop(allAttempts, now);
        if (allAttempts.Count >= globalAttemptsPerHour) return false;
        if (!attempts.ContainsKey(source) && attempts.Count >= maxSources) return false;
        if (!Count(attempts, source, attemptsPerHour, now)) return false;
        allAttempts.Enqueue(now);
        return true;
    }

    private static bool Count(Dictionary<string, Queue<DateTimeOffset>> counts, string key, int perHour, DateTimeOffset now)
    {
        if (!counts.TryGetValue(key, out var times)) counts[key] = times = new Queue<DateTimeOffset>();
        Drop(times, now);
        if (times.Count >= perHour) return false;
        times.Enqueue(now);
        return true;
    }

    private static void Drop(Queue<DateTimeOffset> times, DateTimeOffset now)
    {
        while (times.Count > 0 && now - times.Peek() >= Hour) times.Dequeue();
    }

    /// <summary>The box on <paramref name="handle"/>, or null; one that has lapsed is dropped here rather than waiting for the sweep.</summary>
    private Box? Find(string handle, DateTimeOffset now)
    {
        if (!boxes.TryGetValue(handle, out var box)) return null;
        if (box.Expires > now) return box;
        Remove(handle, box);
        return null;
    }

    private void Remove(string handle, Box box)
    {
        boxes.Remove(handle);
        if (box.MeshId is null) unclaimed--;
        else if (perMesh[box.MeshId] <= 1) perMesh.Remove(box.MeshId);
        else perMesh[box.MeshId]--;
        foreach (var l in box.Letters) l.Answered.TrySetCanceled();
    }

    /// <summary>Drops lapsed boxes and sources with no attempt in the hour, at most once every <see cref="SweepEvery"/>.</summary>
    private void Sweep(DateTimeOffset now)
    {
        if (now < nextSweep) return;
        nextSweep = now + SweepEvery;
        foreach (var (handle, box) in boxes.Where(b => b.Value.Expires <= now).ToList()) Remove(handle, box);
        foreach (var counts in new[] { attempts, claims })
            foreach (var key in counts.Where(a => a.Value.All(t => now - t >= Hour)).Select(a => a.Key).ToList())
                counts.Remove(key);
    }

    private sealed class Box(DateTimeOffset expires)
    {
        public DateTimeOffset Expires { get; } = expires;
        public string? MeshId { get; set; }
        public HashSet<string> Submitters { get; } = new(StringComparer.Ordinal);
        public List<Waiter> Letters { get; } = [];
    }

    /// <summary>A joiner's letter while the mailbox holds it.</summary>
    public sealed class Waiter
    {
        private readonly JoinMailbox mailbox;

        internal Waiter(string handle, string key, JoinLetter letter, JoinMailbox mailbox)
        {
            Handle = handle;
            Key = key;
            Letter = letter;
            this.mailbox = mailbox;
        }

        internal string Handle { get; }
        internal string Key { get; }
        internal JoinReply? Reply { get; set; }
        internal DateTimeOffset? TakenAt { get; set; }
        internal TaskCompletionSource<JoinReply> Answered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public JoinLetter Letter { get; }

        /// <summary>The issuer's answer within <paramref name="wait"/>, which takes the letter out of the mailbox; null when none came
        /// (the letter stays for the next post of the same body) or the handle lapsed.</summary>
        public async Task<JoinReply?> WaitAsync(TimeSpan wait, CancellationToken ct)
        {
            try
            {
                var reply = await Answered.Task.WaitAsync(wait, ct).ConfigureAwait(false);
                mailbox.Delivered(this);
                return reply;
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { return null; }
        }
    }
}
