using System.Text.Json;

namespace MindAttic.Orchestrator.WebShell.Native;

/// <summary>
/// hostStats.daemonRunning for the host's tray (tray_daemon), read as Electron's daemonStateOf reads it: true running,
/// false down, anything else not read yet. The host is told only when it changes.
/// </summary>
internal sealed class TrayDaemon(Action<bool?> show)
{
    private readonly object _gate = new();
    private bool _told;
    private bool? _shown;

    public object? Set(JsonElement? args)
    {
        var daemonRunning = Args.Bool(args, "daemonRunning");
        lock (_gate)
        {
            if (_told && daemonRunning == _shown) return null;
            _told = true;
            _shown = daemonRunning;
        }
        show(daemonRunning);
        return null;
    }
}
