using System.Security.Cryptography;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// The transport a mirror check runs over (M.ORCH-T2783): a probe session on the node under test and gateway viewers attached
/// to it. No network code lives here; <c>orchestrator mesh mirror-check</c> (M.ORCH-T2785) implements it with
/// <see cref="Sessions.GatewayClient"/>, and tests with a fake.
/// </summary>
public interface IMirrorTransport
{
    /// <summary>Starts the probe session on the node and returns its id.</summary>
    Task<string> StartProbeAsync(CancellationToken ct);

    /// <summary>Attaches a viewer to <paramref name="sessionId"/>; <paramref name="label"/> ("A", "B", "replay") names it in logs.</summary>
    Task<IMirrorViewer> AttachAsync(string sessionId, string label, CancellationToken ct);

    /// <summary>Ends the probe session; called once whatever happened, when it started.</summary>
    Task EndProbeAsync(string sessionId, CancellationToken ct);
}

/// <summary>One gateway viewer of the probe session.</summary>
public interface IMirrorViewer : IAsyncDisposable
{
    /// <summary>The machine this viewer's Typing frames name on the other viewers (what comes before the '/' of its viewer id).</summary>
    string Machine { get; }

    /// <summary>The text of the Replay frame the host sent this viewer when it attached.</summary>
    string Replay { get; }

    /// <summary>Sends <paramref name="text"/> as this viewer's keys.</summary>
    Task TypeAsync(string text, CancellationToken ct);

    /// <summary>Waits until this viewer's live Output frames (not its Replay) contain <paramref name="needle"/>: how long after this
    /// call it was seen, or null when it wasn't within <paramref name="timeout"/>.</summary>
    Task<TimeSpan?> WaitForOutputAsync(string needle, TimeSpan timeout, CancellationToken ct);

    /// <summary>Waits for a Typing frame naming another viewer as the typist: the holder it names, or null when none came within
    /// <paramref name="timeout"/> (or only an older host's empty notice did).</summary>
    Task<string?> WaitForTypingAsync(TimeSpan timeout, CancellationToken ct);
}

/// <summary>
/// The mirror check (M.ORCH-T2783, the evaluator under M.ORCH-T2782's <c>mesh mirror-check</c>): proves two viewers of one session
/// on a node see the same terminal. In order: start a probe session, attach viewer A, attach viewer B, type a nonce through A, see
/// it in B's live Output, see it in a fresh attach's Replay, B's Typing frame names A's machine, A's own echo of it comes back
/// within <c>MirrorEchoMaxMs</c>, and end the probe (always, once it started). Each step gets <c>MirrorCheckTimeoutSeconds</c>;
/// the result names the first failing step.
/// </summary>
public static class MirrorCheck
{
    public const string StartStep = "start probe", AttachAStep = "attach A", AttachBStep = "attach B", TypeStep = "type",
        LiveStep = "live output", ReplayStep = "replay", TypingStep = "typing", EchoStep = "echo", EndStep = "end probe";

    /// <summary>Every step's name, in the order they run.</summary>
    public static readonly IReadOnlyList<string> StepNames =
        [StartStep, AttachAStep, AttachBStep, TypeStep, LiveStep, ReplayStep, TypingStep, EchoStep, EndStep];

    /// <summary>One step's result.</summary>
    public sealed record Step(string Name, bool Ok, string Detail);

    /// <summary>The steps that ran, in order (a step after a failure that leaves nothing to check doesn't run; <see cref="EndStep"/>
    /// always does once the probe started), the nonce typed, and A's echo time when it came back.</summary>
    public sealed record Result(IReadOnlyList<Step> Steps, string Nonce, double? EchoMs)
    {
        public bool Ok => Steps.Count > 0 && Steps.All(s => s.Ok);
        public Step? FirstFailed => Steps.FirstOrDefault(s => !s.Ok);
    }

    /// <summary>A fresh nonce, unlikely to appear in a terminal by chance.</summary>
    public static string NewNonce() => "mirror-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();

    /// <summary>Runs the check over <paramref name="transport"/>; <paramref name="timeout"/> bounds each step and
    /// <paramref name="echoMaxMs"/> is the most A's echo may take. Never throws for a step's failure: it becomes that step's detail.</summary>
    public static async Task<Result> RunAsync(IMirrorTransport transport, TimeSpan timeout, double echoMaxMs, string? nonce = null,
        CancellationToken ct = default)
    {
        nonce ??= NewNonce();
        var steps = new List<Step>();
        double? echoMs = null;
        string? session = null;
        IMirrorViewer? a = null, b = null;
        try
        {
            var start = await Try(() => transport.StartProbeAsync(ct), timeout, ct).ConfigureAwait(false);
            if (start.Value is not { Length: > 0 } id)
            {
                steps.Add(new(StartStep, false, start.Error ?? "no session id came back"));
                return new(steps, nonce, null);
            }
            session = id;
            steps.Add(new(StartStep, true, $"session {id}"));

            var attachA = await Try(() => transport.AttachAsync(id, "A", ct), timeout, ct).ConfigureAwait(false);
            a = attachA.Value;
            steps.Add(a is null ? new(AttachAStep, false, attachA.Error ?? "no viewer") : new(AttachAStep, true, $"on {a.Machine}"));
            if (a is null) return new(steps, nonce, null);

            var attachB = await Try(() => transport.AttachAsync(id, "B", ct), timeout, ct).ConfigureAwait(false);
            b = attachB.Value;
            steps.Add(b is null ? new(AttachBStep, false, attachB.Error ?? "no viewer") : new(AttachBStep, true, $"on {b.Machine}"));
            if (b is null) return new(steps, nonce, null);

            // Every wait starts before the keys go, so none can miss them and A's echo is timed from the typing.
            var echo = Guard(a.WaitForOutputAsync(nonce, timeout, ct), timeout, ct);
            var live = Guard(b.WaitForOutputAsync(nonce, timeout, ct), timeout, ct);
            var typing = Guard(b.WaitForTypingAsync(timeout, ct), timeout, ct);

            var typed = await Try(async () => { await a.TypeAsync(nonce + "\r", ct).ConfigureAwait(false); return true; }, timeout, ct)
                .ConfigureAwait(false);
            steps.Add(typed.Value ? new(TypeStep, true, $"typed {nonce} through A") : new(TypeStep, false, typed.Error ?? "the keys weren't sent"));
            if (!typed.Value) return new(steps, nonce, null);

            var seen = await live.ConfigureAwait(false);
            steps.Add(seen.Value is { } liveAfter
                ? new(LiveStep, true, $"B saw {nonce} in {liveAfter.TotalMilliseconds:0} ms")
                : new(LiveStep, false, seen.Error ?? $"B's live output never showed {nonce} in {timeout.TotalSeconds:0} s"));

            steps.Add(await ReplayAsync(transport, id, nonce, timeout, ct).ConfigureAwait(false));

            var holder = await typing.ConfigureAwait(false);
            steps.Add(holder.Value is not { Length: > 0 } named
                ? new(TypingStep, false, holder.Error ?? $"B got no Typing frame naming the typist in {timeout.TotalSeconds:0} s")
                : SameMachine(named, a.Machine)
                    ? new(TypingStep, true, $"B's Typing frame names {named}")
                    : new(TypingStep, false, $"B's Typing frame names {named}, not A's machine {a.Machine}"));

            var echoed = await echo.ConfigureAwait(false);
            if (echoed.Value is { } echoAfter)
            {
                echoMs = echoAfter.TotalMilliseconds;
                steps.Add(echoMs <= echoMaxMs
                    ? new(EchoStep, true, $"A's echo came back in {echoMs:0} ms (at most {echoMaxMs:0})")
                    : new(EchoStep, false, $"A's echo took {echoMs:0} ms, over the {echoMaxMs:0} ms MirrorEchoMaxMs"));
            }
            else steps.Add(new(EchoStep, false, echoed.Error ?? $"A's own output never echoed {nonce} in {timeout.TotalSeconds:0} s"));

            return new(steps, nonce, echoMs);
        }
        finally
        {
            await Dispose(b).ConfigureAwait(false);
            await Dispose(a).ConfigureAwait(false);
            if (session is not null)
            {
                var end = await Try(async () => { await transport.EndProbeAsync(session, ct).ConfigureAwait(false); return true; }, timeout, ct)
                    .ConfigureAwait(false);
                steps.Add(end.Value ? new(EndStep, true, $"session {session} ended") : new(EndStep, false, end.Error ?? "not ended"));
            }
        }
    }

    /// <summary>The first failing step's line, "step: detail", or null when every step passed.</summary>
    public static string? Failure(Result result) => result.FirstFailed is { } f ? $"{f.Name}: {f.Detail}" : null;

    private static async Task<Step> ReplayAsync(IMirrorTransport transport, string session, string nonce, TimeSpan timeout, CancellationToken ct)
    {
        var fresh = await Try(() => transport.AttachAsync(session, "replay", ct), timeout, ct).ConfigureAwait(false);
        if (fresh.Value is not { } viewer) return new(ReplayStep, false, "a fresh attach failed: " + (fresh.Error ?? "no viewer"));
        try
        {
            return viewer.Replay.Contains(nonce, StringComparison.Ordinal)
                ? new(ReplayStep, true, $"a fresh attach's Replay holds {nonce}")
                : new(ReplayStep, false, $"a fresh attach's Replay ({viewer.Replay.Length} chars) doesn't hold {nonce}");
        }
        finally { await Dispose(viewer).ConfigureAwait(false); }
    }

    private static bool SameMachine(string holder, string machine) =>
        string.Equals(holder.Trim(), machine.Trim(), StringComparison.OrdinalIgnoreCase);

    private readonly record struct Outcome<T>(T? Value, string? Error);

    /// <summary>Runs <paramref name="run"/> within <paramref name="timeout"/>; an overrun or a throw becomes the error.</summary>
    private static Task<Outcome<T>> Try<T>(Func<Task<T>> run, TimeSpan timeout, CancellationToken ct)
    {
        Task<T> task;
        try { task = run(); }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            return Task.FromResult(new Outcome<T>(default, OneLine(ex.Message)));
        }
        return Guard(task, timeout, ct);
    }

    private static async Task<Outcome<T>> Guard<T>(Task<T> task, TimeSpan timeout, CancellationToken ct)
    {
        try { return new(await task.WaitAsync(timeout + TimeSpan.FromSeconds(1), ct).ConfigureAwait(false), null); }
        catch (TimeoutException) { return new(default, $"no answer in {timeout.TotalSeconds:0} s"); }
        catch (Exception ex) when (ex is not OutOfMemoryException && !(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            return new(default, OneLine(ex.Message));
        }
    }

    private static async Task Dispose(IMirrorViewer? viewer)
    {
        if (viewer is null) return;
        try { await viewer.DisposeAsync().ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    private static string OneLine(string text) =>
        string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}
