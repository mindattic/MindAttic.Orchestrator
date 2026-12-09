using System.Collections.ObjectModel;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MindAttic.Orchestrator.Client;
using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Shell;

namespace MindAttic.Orchestrator.WpfShell.Notices;

/// <summary>One toast the layer shows: what MaToastHost binds (Title, Body, Accent) and where its Open goes.</summary>
public sealed class ToastItem(string? id, string title, string body, Brush? accent, OrchestratorRoute? route)
{
    /// <summary>The shared notification's id, marked read on Open and Dismiss; null for a toast no row stands behind.</summary>
    public string? Id { get; } = id;

    public string Title { get; } = title;

    public string Body { get; } = body;

    public Brush? Accent { get; } = accent;

    public OrchestratorRoute? Route { get; } = route;

    internal DispatcherTimer? Expiry { get; set; }
}

/// <summary>
/// The host's toast events as kit toasts (M.ORCH-T4490), as Electron's notices\NotificationsStatus.tsx and toastBridge.ts:
/// <c>event.toast</c> shows with its kind's look for its lifetime (5 seconds by default, an "over" toast until dismissed);
/// Open goes to the CLI it names and Dismiss takes it away, both marking its shared row read (cmd.notifications.markRead).
/// <c>event.notify</c> shows as a plain toast, <c>event.focusTab</c> opens that CLI and <c>event.sound</c> plays a system
/// sound. A new toast flashes the taskbar while the window is not active; MaToastHost reads each to screen readers.
/// Events arrive on the socket's thread and only the change to <see cref="Toasts"/> is marshalled to the UI thread.
/// </summary>
public sealed class ToastBridge : IDisposable
{
    /// <summary>How long a toast with no lifetime shows, as the Electron kit's toast default.</summary>
    private static readonly TimeSpan DefaultLifetime = TimeSpan.FromSeconds(5);

    private readonly OrchestratorClient _client;
    private readonly Window _window;
    private readonly IDisposable[] _hearings;

    public ToastBridge(OrchestratorClient client, Window window)
    {
        _client = client;
        _window = window;
        _hearings =
        [
            client.On<ToastEvent>(OrchestratorEventNames.Toast, toast => OnUi(() => Show(FromEvent(toast)))),
            client.On<NotifyEvent>(OrchestratorEventNames.Notify, notify => OnUi(() => Show(new ToastItem(null, notify.Title, notify.Text, null, null)))),
            client.On<FocusTabEvent>(OrchestratorEventNames.FocusTab, focus => OnUi(() => Navigator.Navigate(new OrchestratorRoute.Cli(focus.TabId)))),
            client.On<SoundEvent>(OrchestratorEventNames.Sound, sound => Play(sound.Name)),
        ];
    }

    /// <summary>The toasts showing, newest last. Changed on the UI thread only.</summary>
    public ObservableCollection<ToastItem> Toasts { get; } = [];

    /// <summary>The kit brush for a toast's kind (working, waiting, tickets, quiet, over or other), as toastKindOf.</summary>
    public static string AccentKey(string kind) => kind switch
    {
        "over" => "MaBad",
        "waiting" => "MaWarn",
        "quiet" => "MaGood",
        _ => "MaAccent",
    };

    /// <summary>How long the toast shows: its lifetime in seconds, else the default; null (until dismissed) for an "over" toast.</summary>
    public static TimeSpan? Lifetime(double? seconds, string kind) =>
        seconds is > 0 ? TimeSpan.FromSeconds(seconds.Value) : kind == "over" ? null : DefaultLifetime;

    /// <summary>Where Open goes: the CLI tab that raised the toast, else nowhere, as toastRoute.</summary>
    public static OrchestratorRoute? RouteOf(ToastEvent toast) => toast.Tab is { Length: > 0 } tab ? new OrchestratorRoute.Cli(tab) : null;

    /// <summary>Opens what the toast names, marks it read and takes it away.</summary>
    public void Open(ToastItem toast)
    {
        if (toast.Route is { } route) Navigator.Navigate(route);
        Dismiss(toast);
    }

    /// <summary>Marks the toast read and takes it away.</summary>
    public void Dismiss(ToastItem toast)
    {
        Remove(toast);
        if (toast.Id is not { Length: > 0 } id) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await _client.CallAsync<object>(OrchestratorMethodNames.CmdNotificationsMarkRead, new CmdNotificationsMarkReadParams([id])).ConfigureAwait(false);
            }
            catch (HostCallException)
            {
                // The row stays unread in the notification history; the toast is gone either way, as in Electron.
            }
        });
    }

    public void Dispose()
    {
        foreach (var hearing in _hearings) hearing.Dispose();
        foreach (var toast in Toasts) toast.Expiry?.Stop();
    }

    private static Navigator Navigator => ((App)Application.Current).Navigator;

    private ToastItem FromEvent(ToastEvent toast)
    {
        var item = new ToastItem(toast.Id, toast.Title, toast.Text, _window.TryFindResource(AccentKey(toast.Kind)) as Brush, RouteOf(toast));
        if (Lifetime(toast.Lifetime, toast.Kind) is { } lifetime) item.Expiry = new DispatcherTimer(lifetime, DispatcherPriority.Background, (_, _) => Remove(item), _window.Dispatcher);
        return item;
    }

    private void Show(ToastItem toast)
    {
        // A toast raised again under the same id takes the old one's place, as the kit's toast store does.
        if (toast.Id is { Length: > 0 } && Toasts.FirstOrDefault(shown => shown.Id == toast.Id) is { } old) Remove(old);
        if (toast.Expiry is null && toast.Id is null) toast.Expiry = new DispatcherTimer(DefaultLifetime, DispatcherPriority.Background, (_, _) => Remove(toast), _window.Dispatcher);
        Toasts.Add(toast);
        toast.Expiry?.Start();
        Flash();
    }

    private void Remove(ToastItem toast)
    {
        toast.Expiry?.Stop();
        Toasts.Remove(toast);
    }

    private void OnUi(Action action) => _window.Dispatcher.BeginInvoke(action);

    /// <summary>The Windows sound named, the default beep for any other name.</summary>
    private static void Play(string name)
    {
        var sound = name.ToLowerInvariant() switch
        {
            "asterisk" or "info" => SystemSounds.Asterisk,
            "exclamation" or "warning" => SystemSounds.Exclamation,
            "hand" or "error" => SystemSounds.Hand,
            "question" => SystemSounds.Question,
            _ => SystemSounds.Beep,
        };
        sound.Play();
    }

    /// <summary>Flashes the taskbar button a few times while the window is behind others, so a toast is noticed.</summary>
    private void Flash()
    {
        if (_window.IsActive) return;
        var info = new FlashInfo
        {
            Size = (uint)Marshal.SizeOf<FlashInfo>(),
            Hwnd = new WindowInteropHelper(_window).Handle,
            Flags = FlashTray | FlashTimerNoForeground,
            Count = 3,
        };
        FlashWindowEx(ref info);
    }

    private const uint FlashTray = 0x2, FlashTimerNoForeground = 0xC;

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Hwnd;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FlashInfo info);
}
