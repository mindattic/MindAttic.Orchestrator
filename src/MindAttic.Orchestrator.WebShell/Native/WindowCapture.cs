using Microsoft.Web.WebView2.Core;
using MindAttic.Components.WebView2.Host;

namespace MindAttic.Orchestrator.WebShell.Native;

/// <summary>
/// The page captured as a PNG in base64 for cmd.timelapse.frame (capture_window), as native.rs captures it. A refusal says
/// the webview couldn't capture, a hidden window included, which doesn't answer: the page turns its timelapse off on it.
/// </summary>
internal static class WindowCapture
{
    /// <summary>How long a capture may take before the webview is taken not to answer.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>Runs on the UI thread the CoreWebView2 belongs to.</summary>
    public static async Task<object?> CaptureAsync(CoreWebView2 core, CancellationToken cancel)
    {
        // Not disposed: a capture that times out may still write to it.
        var png = new MemoryStream();
#if WEBVIEW2_WINRT
        var capture = core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, png.AsRandomAccessStream()).AsTask();
#else
        var capture = core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, png);
#endif
        try
        {
            await capture.WaitAsync(Timeout, cancel);
        }
        catch (TimeoutException)
        {
            throw new WebShellRefusal("The webview didn't capture the window.");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new WebShellRefusal($"The webview didn't capture the window ({e.Message}).");
        }
        if (png.Length == 0) throw new WebShellRefusal("The webview captured nothing.");
        return Convert.ToBase64String(png.GetBuffer(), 0, (int)png.Length);
    }
}
