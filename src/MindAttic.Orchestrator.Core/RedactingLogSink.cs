using MindAttic.Orchestrator.Term;
using Serilog.Core;
using Serilog.Events;
using Serilog.Parsing;

namespace MindAttic.Orchestrator;

/// <summary>
/// Masks every secret shape (<see cref="SecretShapes.MaskLog"/>) in a log entry's message text, string properties (nested ones
/// too) and exception before handing it to <paramref name="inner"/>, so no token, key or OAuth secret reaches the log database
/// (M.ORCH-T3716). <see cref="OrchestratorLog"/> puts it in front of every orchestrator process's sink.
/// </summary>
internal sealed class RedactingLogSink(ILogEventSink inner) : ILogEventSink, IDisposable
{
    private static readonly MessageTemplateParser Parser = new();

    public void Emit(LogEvent logEvent) => inner.Emit(Redact(logEvent));

    public void Dispose() => (inner as IDisposable)?.Dispose();

    /// <summary><paramref name="logEvent"/> with its secrets masked.</summary>
    internal static LogEvent Redact(LogEvent logEvent) => new(
        logEvent.Timestamp,
        logEvent.Level,
        logEvent.Exception is { } exception ? new RedactedException(exception) : null,
        Parser.Parse(SecretShapes.MaskLog(logEvent.MessageTemplate.Text)),
        logEvent.Properties.Select(p => new LogEventProperty(p.Key, Redact(p.Value))));

    private static LogEventPropertyValue Redact(LogEventPropertyValue value) => value switch
    {
        ScalarValue { Value: string text } => new ScalarValue(SecretShapes.MaskLog(text)),
        ScalarValue { Value: Uri uri } => new ScalarValue(SecretShapes.MaskLog(uri.ToString())),
        SequenceValue sequence => new SequenceValue(sequence.Elements.Select(Redact)),
        StructureValue structure => new StructureValue(structure.Properties.Select(p => new LogEventProperty(p.Name, Redact(p.Value))), structure.TypeTag),
        DictionaryValue dictionary => new DictionaryValue(dictionary.Elements.Select(e => new KeyValuePair<ScalarValue, LogEventPropertyValue>(e.Key, Redact(e.Value)))),
        _ => value,
    };

    /// <summary>An exception whose message and text are the original's, masked; the sink writes its <see cref="ToString"/>.</summary>
    private sealed class RedactedException(Exception original) : Exception(SecretShapes.MaskLog(original.Message))
    {
        public override string? StackTrace => original.StackTrace;

        public override string ToString() => SecretShapes.MaskLog(original.ToString());
    }
}
