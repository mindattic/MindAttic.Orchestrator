using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using MindAttic.Orchestrator.FrontendStress.Sampling;

namespace MindAttic.Orchestrator.FrontendStress.Drive;

/// <summary>A frontend the harness started: its process, the loopback port its page is debugged on and its throwaway
/// profile folder. Disposing ends its whole process tree, then the WebView2 browser processes still using the folder (a
/// WebView2 runtime can start them outside the tree), and deletes the folder once they let go of it (M.ORCH-T4792).</summary>
public sealed class LaunchedFrontend(FrontendOptions frontend, Process process, int port, string profileFolder) : IDisposable
{
    public FrontendOptions Frontend => frontend;
    public Process Process => process;
    public int Port => port;
    public string ProfileFolder => profileFolder;

    public void Dispose()
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
        }
        catch (InvalidOperationException) { }
        process.Dispose();
        frontend.UserDataFolder = "";
        if (OperatingSystem.IsWindows()) EndWebViewsOf(profileFolder);
        FrontendLauncher.DeleteProfile(profileFolder);
    }

    /// <summary>Ends every WebView2 browser process whose command line names <paramref name="folder"/>, with its children.</summary>
    static void EndWebViewsOf(string folder)
    {
        foreach (var webView in ProcessSnapshot.Take().Named("msedgewebview2.exe"))
        {
            if (!ProcessSnapshot.CommandLine(webView.Pid).Contains(folder, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var p = Process.GetProcessById(webView.Pid);
                p.Kill(entireProcessTree: true);
                p.WaitForExit(2000);
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }
    }
}

/// <summary>Starts Electron, Tauri or MAUI by name with a debugging port (M.ORCH-T4267).</summary>
public static class FrontendLauncher
{
    /// <summary>Starts the frontend on a free loopback port with a throwaway profile. Null, with the reason written, when
    /// it isn't installed (not measured, which is no failure) or this isn't Windows.</summary>
    public static LaunchedFrontend? Start(FrontendOptions frontend, StressOptions options, TextWriter output)
    {
        if (!OperatingSystem.IsWindows())
        {
            output.WriteLine($"{frontend.Name}: not measured ({Frontends.Platform})");
            return null;
        }
        var exe = StressOptions.ExePath(frontend);
        if (!File.Exists(exe))
        {
            output.WriteLine($"{frontend.Name}: not measured (not installed: {exe})");
            return null;
        }
        // M.ORCH-T4817: the Tauri app, MAUI and the WPF shell are single-instance, so a launch while one is open hands its command
        // line to that one and exits, and no debugging port ever opens; that is a frontend left open, not a build fault.
        if (RunningFrom(exe) is { } running)
        {
            output.WriteLine($"{frontend.Name}: not measured (already open as pid {running}; a second launch hands over to it, so close it first)");
            return null;
        }

        var profile = Path.Combine(options.ProfilesFolder(), $"{frontend.Name}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(profile);
        var port = FreePort();
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" };
        Frontends.Apply(start, frontend, port, profile);
        var process = Process.Start(start) ?? throw new InvalidOperationException($"{exe} did not start");
        // The sampler finds a WebView2 frontend's browser processes by this folder.
        frontend.UserDataFolder = profile;
        return new LaunchedFrontend(frontend, process, port, profile);
    }

    /// <summary>The frontend's page over the DevTools protocol, once its port answers. Null, with the note naming the
    /// switch its build must offer, when it opened none within driveTimeoutSeconds or ended first.</summary>
    public static async Task<CdpSession?> AttachAsync(LaunchedFrontend launched, StressOptions options, TextWriter output, CancellationToken cancel = default)
    {
        var session = await CdpSession.ConnectAsync(launched.Port, TimeSpan.FromSeconds(options.DriveTimeoutSeconds), () => launched.Process.HasExited, cancel);
        if (session is null) output.WriteLine(Frontends.RefusalNote(launched.Frontend));
        return session;
    }

    /// <summary>The id of a process already running from <paramref name="exe"/>, or null when none is.</summary>
    static int? RunningFrom(string exe)
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            using (process)
            {
                try
                {
                    if (string.Equals(process.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) return process.Id;
                }
                catch (System.ComponentModel.Win32Exception) { }
                catch (InvalidOperationException) { }
            }
        return null;
    }

    /// <summary>Deletes a profile folder, trying again while a process that just ended still holds a file in it.</summary>
    internal static void DeleteProfile(string folder, int attempts = DeleteAttempts)
    {
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt < attempts) Thread.Sleep(DeleteRetryMilliseconds);
            }
        }
    }

    /// <summary>How many times, and how far apart, a profile's delete is tried while WebView2 lets go of its files.</summary>
    const int DeleteAttempts = 10;
    const int DeleteRetryMilliseconds = 300;

    static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }
}
