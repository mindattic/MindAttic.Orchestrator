using System.Globalization;
using MindAttic.Orchestrator.Desktop;
using MindAttic.Vault.Settings;

namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>A window keeping itself on Desktop 1 (M.ORCH-T4066): <paramref name="Hwnd"/> is its native handle in decimal and
/// <paramref name="Mode"/> <see cref="DesktopCommands.SettingMode"/> or <see cref="DesktopCommands.Desktop1Mode"/>.</summary>
public sealed record PinDesktopCommand(string Hwnd, string Mode)
{
    public const string Name = "cmd.desktop.pin";
}

/// <summary>
/// Desktop pinning for a window WPF's <see cref="DesktopPinWatcher"/> doesn't see (M.ORCH-T4066): Electron's main window, whose
/// exe needn't live under the workspace root, hands its own handle over at startup and whenever it comes to the front. The move
/// follows <see cref="DesktopPinPolicy.ShouldPin"/> through <see cref="VirtualDesktops"/>, with Default to Desktop 1 read from
/// Vault's Global settings in the setting mode, as the watcher does.
/// </summary>
public static class DesktopCommands
{
    /// <summary>To Desktop 1 only while Default to Desktop 1 is on.</summary>
    public const string SettingMode = "setting";

    /// <summary>To Desktop 1 regardless of the setting.</summary>
    public const string Desktop1Mode = "desktop1";

    /// <summary>Handles <see cref="PinDesktopCommand"/> on <paramref name="commands"/>.</summary>
    internal static void Add(DashboardCommands commands)
    {
        commands.Declare<PinDesktopCommand, bool>(PinDesktopCommand.Name, "the window's Desktop 1 pin (DesktopPinWatcher)", Problems);
        commands.Handle<PinDesktopCommand, bool>(PinDesktopCommand.Name, p => Pin(p, () => MindAtticGlobalSettings.Store().Load().DefaultToDesktop1));
    }

    /// <summary>Why <paramref name="p"/> can't be carried out; empty when it can.</summary>
    public static IEnumerable<string> Problems(PinDesktopCommand p)
    {
        if (Handle(p.Hwnd) is null) yield return $"Not a window handle: \"{p.Hwnd}\".";
        if (p.Mode is not (SettingMode or Desktop1Mode)) yield return $"Not a pin mode: \"{p.Mode}\" ({SettingMode} or {Desktop1Mode}).";
    }

    /// <summary>Moves <paramref name="p"/>'s window to Desktop 1 when the policy says to; true when it moved. <paramref name="settingOn"/>
    /// reads Default to Desktop 1, and a read that fails leaves the window where it is.</summary>
    public static bool Pin(PinDesktopCommand p, Func<bool> settingOn)
    {
        // Virtual desktops are Windows' own (M.ORCH-T4643): elsewhere the window is left alone.
        if (!OperatingSystem.IsWindows() || !MindAttic.Orchestrator.Platform.Capabilities.Has(MindAttic.Orchestrator.Platform.Capabilities.DesktopPin)) return false;
        if (Handle(p.Hwnd) is not { } hwnd) return false;
        bool on;
        try { on = p.Mode == Desktop1Mode || settingOn(); }
        catch (Exception ex)
        {
            OrchestratorLog.For("DesktopPin").Warning(ex, "cmd.desktop.pin: couldn't read Vault's Global settings; leaving the window alone");
            return false;
        }
        var current = VirtualDesktops.TryGetWindowDesktopNumber(hwnd);
        return DesktopPinPolicy.ShouldPin(on, VirtualDesktops.TryGetDesktopCount(), current) && VirtualDesktops.TryMoveWindowToDesktop(hwnd, 0);
    }

    /// <summary><paramref name="text"/> as a window handle, or null when it isn't a non-zero decimal number.</summary>
    public static IntPtr? Handle(string? text) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value != 0 ? new IntPtr(value) : null;
}
