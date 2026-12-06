using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MindAttic.Components.Wpf.Mvvm;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Wpf.ViewModels;

namespace MindAttic.Orchestrator.Wpf;

/// <summary>
/// The dashboard's one compose box for the selected CLI (M.ORCH-T3335, hosting task 7), under its prompt queue
/// (MainWindow.xaml's PromptCompose, MainWindow.PromptCompose.cs): the draft of the next prompt for <see cref="PromptQueueViewModel"/>'s
/// CLI. Enter queues it (<see cref="Submit"/>), Shift+Enter is a newline, Alt+V (or Ctrl+V when the clipboard holds an image and no
/// text) attaches the clipboard's images (<see cref="ClipboardImages"/>): each is stored with <see cref="PromptImages.Put"/> and
/// named in the text by an <c>[Image #k]</c> placeholder, shown as a thumbnail; one over <see cref="OrchestratorSettings.PromptImageMaxKB"/>
/// is refused with <see cref="Message"/> saying so.
/// </summary>
public sealed partial class PromptComposeBox : ObservableObject
{
    private readonly PromptQueueViewModel queue;

    public PromptComposeBox(PromptQueueViewModel queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        this.queue = queue;
        Images.CollectionChanged += (_, _) => Raise(nameof(HasImages));
    }

    /// <summary>The largest image the box takes, in bytes (<see cref="PromptImages.MaxBytes"/> of the saved settings).</summary>
    internal static Func<int> MaxBytes { get; set; } = () =>
        PromptImages.MaxBytes(new JsonStore().TryLoadSettings(out var s) ? s : new OrchestratorSettings());

    /// <summary>Who a prompt queued here is by: this machine, as <c>orchestrator send-keys</c> queues them.</summary>
    internal static Func<string> By { get; set; } = () => Environment.MachineName;

    /// <summary>Where attached images are cached; null is <see cref="PromptImages.CacheDirectory"/> (tests point it at a temp folder).</summary>
    internal static string? CacheDirectory { get; set; }

    private string text = "";

    /// <summary>The draft.</summary>
    public string Text
    {
        get => text;
        set => Set(ref text, value ?? "");
    }

    /// <summary>The images attached to the draft, <c>[Image #k]</c> being the k-th.</summary>
    public ObservableCollection<ComposeImage> Images { get; } = [];

    public bool HasImages => Images.Count > 0;

    /// <summary>Always true: the box shows while a CLI with a queue is selected, and its binding falls back to collapsed when none is.</summary>
    public bool IsShown => true;

    private string message = "";

    /// <summary>Why the last attach or queue didn't do all it was asked (an image over the cap, an unreadable clipboard); empty otherwise.</summary>
    public string Message
    {
        get => message;
        set => Set(ref message, value ?? "");
    }

    /// <summary>"The image is N KB; queued images are held to M KB (PromptImageMaxKB)."</summary>
    internal static string SizeCapMessage(string what, long bytes, int maxBytes) =>
        $"{what} is {Math.Max(1, (bytes + 1023) / 1024)} KB; queued images are held to {maxBytes / 1024} KB (PromptImageMaxKB).";

    /// <summary>Stores each of <paramref name="clips"/> as an image of this CLI's queue and adds it to <see cref="Images"/>; answers
    /// the placeholders to put in the text where the caret is (empty when none was taken). Problems, with
    /// <paramref name="problems"/> already found reading the clipboard, go to <see cref="Message"/>.</summary>
    public string Attach(IReadOnlyList<ClipImage> clips, IReadOnlyList<string> problems, int maxBytes)
    {
        var tags = new List<string>();
        var said = new List<string>(problems);
        foreach (var clip in clips)
        {
            if (clip.Bytes.Length == 0) { said.Add($"{clip.Name} is empty."); continue; }
            if (clip.Bytes.Length > maxBytes) { said.Add(SizeCapMessage(clip.Name, clip.Bytes.Length, maxBytes)); continue; }
            try
            {
                var image = queue.PutImage(clip.Bytes, clip.Ext, maxBytes, CacheDirectory);
                var number = Images.Count + 1;
                Images.Add(new ComposeImage(image, number, Thumbnail(clip.Bytes)));
                tags.Add(ComposeImage.Tag(number));
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
            {
                said.Add($"{clip.Name} couldn't be attached: {ex.Message}");
            }
        }
        Message = string.Join(" ", said);
        return string.Join(" ", tags);
    }

    /// <summary>Queues the draft at the end of the CLI's queue with the images its text still names, renumbered in the order it
    /// names them, then clears the box. False (nothing queued) when the draft is blank.</summary>
    public bool Submit()
    {
        var (prompt, images) = Finish(Text, [.. Images.Select(i => i.Image)]);
        if (string.IsNullOrWhiteSpace(prompt)) return false;
        queue.Add(prompt, By(), images);
        Text = "";
        Images.Clear();
        Message = "";
        return true;
    }

    /// <summary><paramref name="text"/> with its newlines as <c>\n</c> and its <c>[Image #k]</c> placeholders renumbered in the order
    /// they first appear, and the images they name in that order: an image the text no longer names is left out, and a placeholder
    /// past <paramref name="images"/> stays as it is.</summary>
    internal static (string Text, IReadOnlyList<QueuedImage> Images) Finish(string text, IReadOnlyList<QueuedImage> images)
    {
        var numbers = new Dictionary<int, int>();
        var kept = new List<QueuedImage>();
        var result = Placeholder().Replace(text.Replace("\r\n", "\n").Replace('\r', '\n'), m =>
        {
            if (!int.TryParse(m.Groups[1].Value, out var k) || k < 1 || k > images.Count) return m.Value;
            if (!numbers.TryGetValue(k, out var n))
            {
                kept.Add(images[k - 1]);
                numbers[k] = n = kept.Count;
            }
            return ComposeImage.Tag(n);
        });
        return (result, kept);
    }

    [GeneratedRegex(@"\[Image #(\d+)\]")]
    private static partial Regex Placeholder();

    /// <summary>A small, frozen brush of <paramref name="bytes"/>'s picture for the thumbnail; null when WPF can't decode it.</summary>
    internal static Brush? Thumbnail(byte[] bytes)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelHeight = 96;
            bitmap.StreamSource = new MemoryStream(bytes);
            bitmap.EndInit();
            bitmap.Freeze();
            var brush = new ImageBrush(bitmap) { Stretch = Stretch.Uniform };
            brush.Freeze();
            return brush;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException or IOException or COMException)
        {
            return null;
        }
    }
}

/// <summary>One image attached to a <see cref="PromptComposeBox"/> draft: the stored image, its number in the draft and its thumbnail.</summary>
public sealed record ComposeImage(QueuedImage Image, int Number, Brush? Thumbnail)
{
    internal static string Tag(int number) => $"[Image #{number}]";

    /// <summary>"[Image #k]", as the draft's text names it.</summary>
    public string Label => Tag(Number);

    /// <summary>The label and its size, for the thumbnail's tooltip.</summary>
    public string ToolTip => $"{Label}, {Math.Max(1, (Image.Bytes + 1023) / 1024)} KB";
}

/// <summary>One image read off the clipboard: its bytes, file extension and what to call it in a message.</summary>
public sealed record ClipImage(byte[] Bytes, string Ext, string Name);

/// <summary>Reads images off the clipboard for the compose box (M.ORCH-T3335): its PNG data first (what a screenshot tool or a
/// browser's copy puts there, transparency kept), then a file drop list's image files, then a bitmap encoded as PNG. The clipboard
/// belongs to whichever app holds it, so a read can fail with <see cref="ExternalException"/>; that becomes a problem to say.</summary>
public static class ClipboardImages
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff",
    };

    /// <summary>Whether the clipboard holds an image and no text (so Ctrl+V attaches it rather than pasting text).</summary>
    public static bool HasImageOnly()
    {
        try
        {
            return !Clipboard.ContainsText() && (Clipboard.ContainsData("PNG") || Clipboard.ContainsImage()
                || (Clipboard.ContainsFileDropList() && Clipboard.GetFileDropList().Cast<string?>().Any(IsImageFile)));
        }
        catch (ExternalException) { return false; }
    }

    private static bool IsImageFile(string? path) => !string.IsNullOrEmpty(path) && ImageExtensions.Contains(Path.GetExtension(path));

    /// <summary>The clipboard's images, and what kept any from being read. A file over <paramref name="maxBytes"/> is not read at all.</summary>
    public static (IReadOnlyList<ClipImage> Images, IReadOnlyList<string> Problems) Read(int maxBytes)
    {
        var images = new List<ClipImage>();
        var problems = new List<string>();
        try
        {
            if (Clipboard.ContainsData("PNG") && Bytes(Clipboard.GetData("PNG")) is { Length: > 0 } png)
                images.Add(new(png, "png", "The image"));
            else if (Clipboard.ContainsFileDropList())
            {
                foreach (var path in Clipboard.GetFileDropList().Cast<string?>())
                {
                    if (string.IsNullOrEmpty(path)) continue;
                    var name = Path.GetFileName(path);
                    if (!IsImageFile(path)) { problems.Add($"{name} isn't an image."); continue; }
                    try
                    {
                        var length = new FileInfo(path).Length;
                        if (length > maxBytes) { problems.Add(PromptComposeBox.SizeCapMessage(name, length, maxBytes)); continue; }
                        images.Add(new(File.ReadAllBytes(path), Path.GetExtension(path), name));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        problems.Add($"{name} couldn't be read: {ex.Message}");
                    }
                }
            }
            else if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } bitmap)
                images.Add(new(EncodePng(bitmap), "png", "The image"));
            else
                problems.Add("The clipboard holds no image.");
        }
        catch (ExternalException ex)
        {
            problems.Add($"The clipboard couldn't be read ({ex.Message}); try again.");
        }
        return (images, problems);
    }

    private static byte[]? Bytes(object? data) => data switch
    {
        byte[] bytes => bytes,
        MemoryStream memory => memory.ToArray(),
        Stream stream => Copy(stream),
        _ => null,
    };

    private static byte[] Copy(Stream stream)
    {
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    /// <summary><paramref name="bitmap"/> as PNG bytes.</summary>
    internal static byte[] EncodePng(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var memory = new MemoryStream();
        encoder.Save(memory);
        return memory.ToArray();
    }
}
