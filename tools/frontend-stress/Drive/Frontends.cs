using System.Diagnostics;
using System.Globalization;

namespace MindAttic.Orchestrator.FrontendStress.Drive;

/// <summary>How each frontend is given a debugging port and a throwaway profile (M.ORCH-T4267). On Windows all four draw
/// in Chromium, Electron in its own and Tauri, MAUI and the WPF shell in WebView2 (M.ORCH-T4537), so one DevTools driver
/// serves them; the comparison is on Windows.</summary>
public static class Frontends
{
    public const string Electron = "electron", WebView2 = "webview2";
    public const string Platform = "the comparison is on Windows";

    const string PortSwitch = "--remote-debugging-port";
    const string WebView2Arguments = "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", WebView2Folder = "WEBVIEW2_USER_DATA_FOLDER";

    public static bool IsEngine(string engine) => engine is Electron or WebView2;

    /// <summary>Gives <paramref name="start"/> the port and profile the way the frontend's engine takes them.</summary>
    public static void Apply(ProcessStartInfo start, FrontendOptions frontend, int port, string profile)
    {
        var portArgument = string.Create(CultureInfo.InvariantCulture, $"{PortSwitch}={port}");
        if (frontend.Engine == Electron)
        {
            start.ArgumentList.Add(portArgument);
            start.ArgumentList.Add($"--user-data-dir={profile}");
        }
        else
        {
            start.Environment[WebView2Arguments] = portArgument;
            start.Environment[WebView2Folder] = profile;
        }
    }

    /// <summary>How the frontend is asked for its port, for the plan.</summary>
    public static string Describe(FrontendOptions frontend) => frontend.Engine == Electron
        ? $"Electron's Chromium: {PortSwitch}=<free loopback port> --user-data-dir=<throwaway folder>"
        : $"WebView2: {WebView2Arguments}={PortSwitch}=<free loopback port>, {WebView2Folder}=<throwaway folder>";

    /// <summary>What a frontend that opened no debugging port is told: the switch its own build must offer for stress runs.
    /// Nothing in a frontend is weakened to get one.</summary>
    public static string RefusalNote(FrontendOptions frontend) => frontend.Engine == Electron
        ? $"{frontend.Name}: not driven. It opened no debugging port; for stress runs its release build must honour {PortSwitch} and --user-data-dir on its command line."
        : $"{frontend.Name}: not driven. It opened no debugging port; for stress runs its release build must let {WebView2Arguments} ({PortSwitch}) and {WebView2Folder} reach its WebView2.";
}
