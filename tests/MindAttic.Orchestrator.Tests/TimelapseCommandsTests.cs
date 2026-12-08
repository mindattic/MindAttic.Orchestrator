using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Electron's timelapse through Core (M.ORCH-T4068): whether a frame is due by the setting, the interval and the newest frame
/// on disk, a frame saved under its time, a finished 5-hour window stitched into its GIF, and what isn't a PNG refused.</summary>
public sealed class TimelapseCommandsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private string root = "";

    [SetUp]
    public void SetUp() => root = Directory.CreateTempSubdirectory("orch-timelapse-cmd-").FullName;

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(root, recursive: true); } catch (IOException) { }
    }

    private static string Png()
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, new byte[4 * 4 * 4], 16)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return Convert.ToBase64String(stream.ToArray());
    }

    private TimelapseCommands Timelapse(bool on = true, Func<DateTime?>? reset = null, Func<DateTimeOffset>? clock = null) =>
        new(root, () => new OrchestratorSettings { Timelapse = on, TimelapseIntervalMinutes = 15 }, reset ?? (() => null), clock ?? (() => Now));

    [Test]
    public async Task Nothing_is_due_while_the_setting_is_off() =>
        Assert.That(await Timelapse(on: false).DueAsync(CancellationToken.None), Is.False);

    [Test]
    public async Task A_frame_is_due_with_none_yet_and_again_an_interval_after_the_last()
    {
        var at = Now;
        var timelapse = Timelapse(clock: () => at);
        Assert.That(await timelapse.DueAsync(CancellationToken.None), Is.True);
        Assert.That(await timelapse.SaveAsync(Png(), CancellationToken.None), Is.True);
        Assert.That(File.Exists(Path.Combine(TimelapseFrames.FramesDir(root), TimelapseFrames.FileName(Now))), Is.True);
        at = Now.AddMinutes(10);
        Assert.That(await timelapse.DueAsync(CancellationToken.None), Is.False);
        at = Now.AddMinutes(15);
        Assert.That(await timelapse.DueAsync(CancellationToken.None), Is.True);
    }

    [Test]
    public async Task A_finished_window_is_stitched_into_its_gif_at_the_reset()
    {
        var at = Now;
        var reset = Now.UtcDateTime.AddHours(1);
        var timelapse = Timelapse(reset: () => reset, clock: () => at);
        await timelapse.SaveAsync(Png(), CancellationToken.None);
        at = Now.AddMinutes(30);
        await timelapse.SaveAsync(Png(), CancellationToken.None);
        Assert.That(await timelapse.DueAsync(CancellationToken.None), Is.True);
        Assert.That(Directory.GetFiles(root, "*.gif"), Is.Empty);

        reset = reset.AddHours(5);
        at = Now.AddHours(1).AddMinutes(1);
        await timelapse.DueAsync(CancellationToken.None);
        var start = new DateTimeOffset(Now.UtcDateTime.AddHours(-4), TimeSpan.Zero);
        Assert.That(File.Exists(Path.Combine(root, TimelapseFrames.GifName(start))), Is.True);
        Assert.That(TimelapseFrames.List(TimelapseFrames.FramesDir(root)), Is.Empty);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("not base64!")]
    [TestCase("aGVsbG8gd29ybGQ=")]
    public void What_isnt_a_png_is_refused(string? text) => Assert.That(TimelapseCommands.Png(text), Is.Null);

    [Test]
    public async Task A_frame_isnt_saved_while_the_setting_is_off()
    {
        Assert.That(await Timelapse(on: false).SaveAsync(Png(), CancellationToken.None), Is.False);
        Assert.That(TimelapseFrames.List(TimelapseFrames.FramesDir(root)), Is.Empty);
    }
}
