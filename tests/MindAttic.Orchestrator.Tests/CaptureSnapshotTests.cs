using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using NUnit.Framework;
using MindAttic.Orchestrator.Wpf.Services;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The dashboard capture draws the window 1:1 even when something is drawn far outside it (M.ORCH-T3543: a headless
/// terminal's off-screen rows shrank SnowCrash's capture into a corner).</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public class CaptureSnapshotTests
{
    [Test]
    public void Content_drawn_outside_the_window_does_not_shrink_the_capture()
    {
        var canvas = new Canvas { Width = 100, Height = 100, Background = Brushes.Black };
        var red = new Rectangle { Width = 50, Height = 50, Fill = Brushes.Red };
        var far = new Rectangle { Width = 10, Height = 10, Fill = Brushes.Blue };
        Canvas.SetLeft(far, 2000);
        Canvas.SetTop(far, 2000);
        canvas.Children.Add(red);
        canvas.Children.Add(far);
        canvas.Measure(new Size(100, 100));
        canvas.Arrange(new Rect(0, 0, 100, 100));

        var bounds = new Rect(0, 0, 100, 100);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) dc.DrawRectangle(TimelapseCapture.Snapshot(canvas, bounds), null, bounds);
        var bitmap = new RenderTargetBitmap(100, 100, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        Assert.Multiple(() =>
        {
            Assert.That(Pixel(bitmap, 40, 40), Is.EqualTo(Colors.Red), "the 50x50 square still fills its own corner");
            Assert.That(Pixel(bitmap, 75, 75), Is.EqualTo(Colors.Black), "nothing else is squeezed in");
        });
    }

    private static Color Pixel(BitmapSource bitmap, int x, int y)
    {
        var px = new byte[4];
        bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), px, 4, 0);
        return Color.FromArgb(px[3], px[2], px[1], px[0]);
    }
}
