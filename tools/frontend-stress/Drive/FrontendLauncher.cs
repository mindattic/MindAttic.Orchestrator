using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace MindAttic.Orchestrator.FrontendStress.Drive;

/// <summary>A frontend the harness started: its process, the loopback port its page is debugged on and its throwaway
/// profile folder. Disposing ends its whole process tree and deletes the folder.</summary>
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
        try { Directory.Delete(profileFolder, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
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

    static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }
}
