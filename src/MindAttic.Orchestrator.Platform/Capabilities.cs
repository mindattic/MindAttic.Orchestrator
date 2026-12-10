namespace MindAttic.Orchestrator.Platform;

/// <summary>
/// The features that run only on some OSes (M.ORCH-T3956; docs/electron/cross-platform.md, the "registry, desktop only" seam).
/// Each has a name, the one the renderer's shell capability flags use where it has one (docs/electron/frontends.md, section 3);
/// UiHost's <c>host.info</c> lists the ones this OS has so the UI hides the rest. The code behind each stays in its caller,
/// marked <c>[SupportedOSPlatform("windows")]</c> and fenced by <see cref="OperatingSystem.IsWindows"/>.
/// </summary>
public static class Capabilities
{
    /// <summary>Settings read from the registry: the default browser, TEMP and PATH, the logon Run key.</summary>
    public const string Registry = "registry";

    /// <summary>Listing virtual desktops and moving a window to one (VirtualDesktops).</summary>
    public const string VirtualDesktops = "virtualDesktops";

    /// <summary>Keeping a window on Desktop 1 (DesktopPinWatcher, <c>cmd.desktop.pin</c>).</summary>
    public const string DesktopPin = "desktopPin";

    /// <summary>The dashboard timelapse's screen capture (<c>cmd.timelapse.*</c>).</summary>
    public const string Timelapse = "timelapse";

    /// <summary>The pagefile's size check (MachineHealth.PagefileUnbounded, set-pagefile.ps1).</summary>
    public const string Pagefile = "pagefile";

    /// <summary>Not taking the screen from a full-screen app and giving focus back after a window opens (Foreground).</summary>
    public const string WindowHygiene = "windowHygiene";

    /// <summary>Hub member hosts (M.ORCH-T4262): a TermHost started under a member's own Windows account, that account's stored
    /// password and its pipe and process rules (MemberSessionLauncher, TermMemberCredentials, MemberHost).</summary>
    public const string MemberHosts = "memberHosts";

    /// <summary>What anything that would start or set up a member host answers where <see cref="MemberHosts"/> is missing.</summary>
    public static string MemberHostsRefusal =>
        $"Hub member hosts are Windows-only: a CLI under a member's own Windows account, its stored password and its pipe rules need Windows, and this host runs {Os.Current}.";

    /// <summary>Every capability, in a fixed order.</summary>
    public static IReadOnlyList<string> All { get; } = [Registry, VirtualDesktops, DesktopPin, Timelapse, Pagefile, WindowHygiene, MemberHosts];

    /// <summary>The capabilities <paramref name="os"/> has: every one on Windows, none of these elsewhere yet.</summary>
    public static IReadOnlyList<string> For(OsKind os) => os == OsKind.Windows ? All : [];

    /// <summary>The capabilities this OS has.</summary>
    public static IReadOnlyList<string> Current => For(Os.Current);

    /// <summary>Whether this OS has <paramref name="capability"/>.</summary>
    public static bool Has(string capability) => Current.Contains(capability);
}
