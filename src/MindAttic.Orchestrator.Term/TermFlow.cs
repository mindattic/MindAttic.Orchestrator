using System.Text.Json.Serialization;

namespace MindAttic.Orchestrator.Term;

/// <summary>
/// What has passed through one TermHost since it started (M.ORCH-T3930, docs/electron/flow.md section 4): totals only, as a
/// <c>term-session</c> message's optional <see cref="TermSessionRecord.Flow"/>. The reader works the rates out from two of
/// them and their <see cref="AtUtc"/>. A host from before this sends none, which reads as unknown.
/// </summary>
public sealed record TermFlowCounts
{
    /// <summary>Bytes the CLI wrote to its terminal (the ConPTY's output), and the reads they came in.</summary>
    [JsonPropertyName("cliOutBytes")] public long CliOutBytes { get; init; }
    [JsonPropertyName("cliOutChunks")] public long CliOutChunks { get; init; }

    /// <summary>Bytes written to the CLI's input (typing, pastes, terminal replies), and the writes.</summary>
    [JsonPropertyName("cliInBytes")] public long CliInBytes { get; init; }
    [JsonPropertyName("cliInWrites")] public long CliInWrites { get; init; }

    /// <summary>Bytes of frames written to viewers' pipes, all viewers together, and the frames.</summary>
    [JsonPropertyName("viewerOutBytes")] public long ViewerOutBytes { get; init; }
    [JsonPropertyName("viewerOutFrames")] public long ViewerOutFrames { get; init; }

    /// <summary>Bytes of frames read from viewers' pipes, all viewers together, and the frames.</summary>
    [JsonPropertyName("viewerInBytes")] public long ViewerInBytes { get; init; }
    [JsonPropertyName("viewerInFrames")] public long ViewerInFrames { get; init; }

    /// <summary>Viewer links that failed or were dropped for falling behind.</summary>
    [JsonPropertyName("errors")] public long Errors { get; init; }

    /// <summary>Viewers attached when the totals were taken.</summary>
    [JsonPropertyName("viewers")] public int Viewers { get; init; }

    /// <summary>When the totals were taken (UTC).</summary>
    [JsonPropertyName("atUtc")] public DateTime AtUtc { get; init; }
}

/// <summary>
/// A TermHost's flow totals as it counts them (M.ORCH-T3930). Every CLI's bytes pass the host, so the counting calls only add
/// with <see cref="Interlocked"/>: no lock, no allocation, no lookup. <see cref="Snapshot"/> is for the reporter, off the data
/// path. This library can't reference Core's <c>FlowCounter</c>; Core feeds one from what the host reports.
/// </summary>
public sealed class TermFlowMeter
{
    private long cliOutBytes, cliOutChunks, cliInBytes, cliInWrites, viewerOutBytes, viewerOutFrames, viewerInBytes, viewerInFrames, errors;

    /// <summary>One read of <paramref name="bytes"/> from the CLI's output.</summary>
    public void CliOutput(int bytes)
    {
        Interlocked.Add(ref cliOutBytes, bytes);
        Interlocked.Increment(ref cliOutChunks);
    }

    /// <summary>One write of <paramref name="bytes"/> to the CLI's input.</summary>
    public void CliInput(int bytes)
    {
        Interlocked.Add(ref cliInBytes, bytes);
        Interlocked.Increment(ref cliInWrites);
    }

    /// <summary>One frame of <paramref name="bytes"/> written to a viewer's pipe.</summary>
    public void ViewerSent(int bytes)
    {
        Interlocked.Add(ref viewerOutBytes, bytes);
        Interlocked.Increment(ref viewerOutFrames);
    }

    /// <summary>One frame of <paramref name="bytes"/> read from a viewer's pipe.</summary>
    public void ViewerReceived(int bytes)
    {
        Interlocked.Add(ref viewerInBytes, bytes);
        Interlocked.Increment(ref viewerInFrames);
    }

    /// <summary>One viewer link failed or was dropped.</summary>
    public void Failed() => Interlocked.Increment(ref errors);

    /// <summary>The totals now, with <paramref name="viewers"/> attached.</summary>
    public TermFlowCounts Snapshot(int viewers, DateTime atUtc) => new()
    {
        CliOutBytes = Interlocked.Read(ref cliOutBytes), CliOutChunks = Interlocked.Read(ref cliOutChunks),
        CliInBytes = Interlocked.Read(ref cliInBytes), CliInWrites = Interlocked.Read(ref cliInWrites),
        ViewerOutBytes = Interlocked.Read(ref viewerOutBytes), ViewerOutFrames = Interlocked.Read(ref viewerOutFrames),
        ViewerInBytes = Interlocked.Read(ref viewerInBytes), ViewerInFrames = Interlocked.Read(ref viewerInFrames),
        Errors = Interlocked.Read(ref errors), Viewers = viewers, AtUtc = atUtc,
    };
}
