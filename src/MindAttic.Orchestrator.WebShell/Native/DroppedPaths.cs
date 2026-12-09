using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using MindAttic.Components.WebView2.Host;

namespace MindAttic.Orchestrator.WebShell.Native;

/// <summary>
/// The local paths of files dropped on the page (M.ORCH-T4607), which WebView2 gives only to the host: the page posts
/// <c>{ orchestratorDrop: nonce }</c> with the dropped <c>File</c>s through <c>chrome.webview.postMessageWithAdditionalObjects</c>,
/// the host reads each one's <see cref="CoreWebView2File.Path"/>, and the page's <c>dropped_paths { nonce }</c> takes them. The kit's
/// own messages carry its <c>mindattic</c> field, so it leaves this one alone. Only messages from the app's origin count.
/// </summary>
internal sealed class DroppedPaths
{
    /// <summary>How long dropped_paths waits for the drop message it names.</summary>
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(3);

    private readonly ConcurrentDictionary<string, TaskCompletionSource<string[]>> pending = new(StringComparer.Ordinal);
    private readonly Uri origin;

    public DroppedPaths(Uri origin) => this.origin = origin;

    public void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!Uri.TryCreate(e.Source, UriKind.Absolute, out var source) || source.Scheme != origin.Scheme
            || !string.Equals(source.Authority, origin.Authority, StringComparison.OrdinalIgnoreCase)) return;
        string? nonce;
        try
        {
            using var message = JsonDocument.Parse(e.WebMessageAsJson);
            if (message.RootElement.ValueKind != JsonValueKind.Object
                || !message.RootElement.TryGetProperty("orchestratorDrop", out var value) || value.ValueKind != JsonValueKind.String) return;
            nonce = value.GetString();
        }
        catch (JsonException) { return; }
        if (string.IsNullOrEmpty(nonce)) return;
        var paths = new List<string>();
        if (e.AdditionalObjects is { } objects)
            foreach (var item in objects)
                if (item is CoreWebView2File file && !string.IsNullOrEmpty(file.Path)) paths.Add(file.Path);
        Slot(nonce).TrySetResult([.. paths]);
    }

    /// <summary>dropped_paths <c>{ nonce }</c>: the paths of that drop, in the order dropped.</summary>
    public async Task<object?> TakeAsync(JsonElement? args, CancellationToken cancel)
    {
        var nonce = Args.Text(args, "nonce") ?? throw new WebShellRefusal("A drop needs its nonce.");
        var slot = Slot(nonce);
        try
        {
            return await slot.Task.WaitAsync(Wait, cancel).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new WebShellRefusal("The host didn't get the dropped files.");
        }
        finally
        {
            pending.TryRemove(nonce, out _);
        }
    }

    private TaskCompletionSource<string[]> Slot(string nonce) =>
        pending.GetOrAdd(nonce, _ => new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously));
}
