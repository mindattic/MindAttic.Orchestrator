using System.ComponentModel;
using System.Windows.Threading;
using MindAttic.Orchestrator.Client;

namespace MindAttic.Orchestrator.WpfShell.Slices;

/// <summary>
/// One contract state path (<c>OrchestratorStatePaths</c>) as a bindable <see cref="Value"/> (M.ORCH-T4369). The watch, the
/// read of the slice as its contract record and the compare with the value read before all run on pool threads; the UI
/// thread only takes the finished value, by <see cref="Dispatcher.BeginInvoke(Delegate, object[])"/>, and raises
/// <see cref="PropertyChanged"/>. Disposing drops the watch, so the path is unsubscribed once nothing else watches it.
/// </summary>
public sealed class SliceViewModel<T> : INotifyPropertyChanged, IDisposable
{
    private static readonly PropertyChangedEventArgs ValueChanged = new(nameof(Value));

    private readonly OrchestratorClient _client;
    private readonly Dispatcher _dispatcher;
    private readonly object _gate = new();
    private IDisposable? _watch;
    private T? _read;
    private volatile bool _disposed;

    public SliceViewModel(OrchestratorClient client, string path, Dispatcher dispatcher)
    {
        _client = client;
        _dispatcher = dispatcher;
        Path = path;
        Task.Run(Watch);
    }

    /// <summary>The state path watched.</summary>
    public string Path { get; }

    /// <summary>The path's last value; default until its first snapshot. Set on the UI thread only.</summary>
    public T? Value { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Task.Run(() =>
        {
            lock (_gate) _watch?.Dispose();
        });
    }

    private void Watch()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _watch = _client.Watch(Path, Read);
        }
        Read();
    }

    /// <summary>On a pool thread: reads the slice and hands a value that differs from the last one read to the UI thread.</summary>
    private void Read()
    {
        lock (_gate)
        {
            if (_disposed) return;
            var value = _client.Slice<T>(Path);
            if (EqualityComparer<T?>.Default.Equals(value, _read)) return;
            _read = value;
            _dispatcher.BeginInvoke(() => Set(value));
        }
    }

    private void Set(T? value)
    {
        if (_disposed) return;
        Value = value;
        PropertyChanged?.Invoke(this, ValueChanged);
    }
}
