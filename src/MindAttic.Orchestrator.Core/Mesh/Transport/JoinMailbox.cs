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
/// join code's) at most, and never read. A source address may make <paramref name="attemptsPerHour"/> new submits an hour across
/// every handle; a collect is free from an address that submitted on that handle and counts as an attempt otherwise. The first
/// mesh to ask after a handle keeps it for the handle's life, so another mesh's issuer can't read its letters.
/// </summary>
public sealed class JoinMailbox(TimeSpan lifetime, int attemptsPerHour = 10, int maxBody = 16 * 1024, int maxHandles = 256,
    TimeProvider? clock = null)
{
    /// <summary>The most letters one handle holds.</summary>
    public const int MaxLettersPerHandle = 8;

    /// <summary>How long a letter the issuer took stays hidden from its next look before it's handed out again.</summary>
    public static readonly TimeSpan Retake = TimeSpan.FromSeconds(30);

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly object gate = new();
    private readonly Dictionary<string, Box> boxes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Queue<DateTimeOffset>> attempts = new(StringComparer.Ordinal);

    public int MaxBody => maxBody;

    /// <summary>Whether <paramref name="handle"/> can name a mailbox: 4 to 64 letters, digits, '-' or '_'.</summary>
    public static bool IsHandle(string? handle) =>
        handle is { Length: >= 4 and <= 64 } h && h.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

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
            if (boxes.TryGetValue(handle, out var box) && box.Letters.FirstOrDefault(l => l.Key == key) is { } held) return (JoinPost.Accepted, held);
            var free = step == JoinStep.Collect && box is not null && box.Submitters.Contains(source);
            if (!free && !Attempt(source, now)) return (JoinPost.Throttled, null);
            if (box is null)
            {
                if (boxes.Count >= maxHandles) return (JoinPost.Full, null);
                boxes[handle] = box = new Box(now + lifetime);
            }
            if (box.Letters.Count >= MaxLettersPerHandle) return (JoinPost.Full, null);
            if (step == JoinStep.Submit) box.Submitters.Add(source);
            var letter = new Waiter(handle, key, new JoinLetter(Guid.NewGuid().ToString("N"), step, Convert.ToBase64String(body)), this);
            box.Letters.Add(letter);
            return (JoinPost.Accepted, letter);
        }
    }

    /// <summary>The letters on <paramref name="handle"/> that <paramref name="meshId"/>'s issuer hasn't answered or just taken; null
    /// when another mesh keeps the handle.</summary>
    public IReadOnlyList<JoinLetter>? Pending(string meshId, string handle)
    {
        if (!IsHandle(handle)) return null;
        var now = clock.GetUtcNow();
        lock (gate)
        {
            Sweep(now);
            if (!boxes.TryGetValue(handle, out var box))
            {
                if (boxes.Count >= maxHandles) return [];
                boxes[handle] = box = new Box(now + lifetime);
            }
            box.MeshId ??= meshId;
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
            Sweep(clock.GetUtcNow());
            if (!boxes.TryGetValue(handle, out var box) || box.MeshId != meshId) return false;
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

    private bool Attempt(string source, DateTimeOffset now)
    {
        if (!attempts.TryGetValue(source, out var times)) attempts[source] = times = new Queue<DateTimeOffset>();
        while (times.Count > 0 && now - times.Peek() >= TimeSpan.FromHours(1)) times.Dequeue();
        if (times.Count >= attemptsPerHour) return false;
        times.Enqueue(now);
        return true;
    }

    private void Sweep(DateTimeOffset now)
    {
        foreach (var (handle, box) in boxes.Where(b => b.Value.Expires <= now).ToList())
        {
            boxes.Remove(handle);
            foreach (var l in box.Letters) l.Answered.TrySetCanceled();
        }
        foreach (var source in attempts.Where(a => a.Value.All(t => now - t >= TimeSpan.FromHours(1))).Select(a => a.Key).ToList())
            attempts.Remove(source);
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
