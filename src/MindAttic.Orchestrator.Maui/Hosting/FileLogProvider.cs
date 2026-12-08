using System.Globalization;
using Microsoft.Extensions.Logging;

namespace MindAttic.Orchestrator.Maui.Hosting;

/// <summary>
/// The MAUI app's log (M.ORCH-T4329): each entry is one line appended to <see cref="BackendOptions.LogPath"/>, since the app
/// references no Core and so not the hosts' MindAttic.Log sink. A file past <paramref name="maxBytes"/> at start is kept as
/// <c>.1</c> and a new one begun. A file that can't be opened or written leaves the app running without a log.
/// </summary>
public sealed class FileLogProvider : ILoggerProvider
{
    private readonly object _gate = new();
    private readonly StreamWriter? _writer;

    public FileLogProvider(string path, long maxBytes)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var file = new FileInfo(path);
            if (file.Exists && file.Length > maxBytes) File.Move(path, path + ".1", overwrite: true);
            _writer = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose()
    {
        lock (_gate) _writer?.Dispose();
    }

    private void Write(string line)
    {
        lock (_gate)
        {
            try { _writer?.WriteLine(line); }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }
    }

    private sealed class FileLogger(FileLogProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var line = $"{DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)}Z [{logLevel}] {category}: {formatter(state, exception)}";
            provider.Write(exception is null ? line : $"{line}{Environment.NewLine}{exception}");
        }
    }
}
