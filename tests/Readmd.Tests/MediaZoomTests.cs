using Readmd.Core;
using Readmd.Terminal;
using SkiaSharp;

namespace Readmd.Tests;

public class MediaZoomTests
{
    [Fact]
    public void PrecisionWheelsAndConptyHaveTheSameUnitAsSgr()
    {
        double step = Assert.Single(KeyReader.ParsePortableForTest("\e[<80;24;11M"u8.ToArray())).WheelSteps;
        Assert.Equal(1, step);
        Assert.Equal(step, KeyReader.WindowsWheelSteps(-120));
        Assert.Equal(step, KeyReader.WindowsWheelSteps(128));
        Assert.Equal(step, KeyReader.WindowsWheelSteps(-128));
        Assert.Equal(step / 4, KeyReader.WindowsWheelSteps(30));
        Assert.Equal(step * 3, KeyReader.WindowsWheelSteps(-360));
        Assert.Empty(KeyReader.ParsePortableForTest("\e[<82;24;11M"u8.ToArray()));
    }

    [Fact]
    public void FractionalZoomKeepsBothCoordinatesOfThePointUnderThePointer()
    {
        FocusViewport At(double level, double x = 0, double y = 0) => FocusViewport.Fit(100, 50, 9, 18, 640, 640, level, x, y);
        const double px = 17.5, py = 38.5;
        var view = At(0);
        double level = 0;
        foreach (var delta in new[] { .25, .25, 1.5, 6, 12.5, -15.75, -4.75 })
        {
            var pan = view.ZoomAt(delta, px, py);
            view = At(level += delta, pan.X, pan.Y);
            Assert.Equal(px / 100, (px - view.Left) / view.Width, 10);
            Assert.Equal(py / 50, (py - view.Top) / view.Height, 10);
        }
        Assert.Equal(At(0), view);
        Assert.Equal(25, At(-16).Width);
        Assert.Equal(800, At(24).Width);
        Assert.Equal(0, At(24, -999, -999).Top);
        Assert.Equal(100, At(24, 999).Left + At(24, 999).Width);
    }

    [Fact]
    public void CroppingSamplesTheRightPixelsWithoutScalingTheWholeSourceAtEightTimesFit()
    {
        using var bitmap = new SKBitmap(64, 64);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Red);
            using var paint = new SKPaint { Color = SKColors.Blue };
            canvas.DrawRect(32, 0, 32, 64, paint);
        }
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var source = new DiagramResult("img-one", DiagramStatus.Ready, png.ToArray(), null, 64, 64, null);
        using var texture = new FocusTexture(source);
        var view = FocusViewport.Fit(120, 60, 9, 18, 64, 64, 24, 420, 0);
        var (width, height) = view.Samples(9, 18, false);
        Assert.Equal((1080, 1080), (width, height));
        Assert.True(view.Samples(9, 18, true).Width <= width / 2);
        var right = texture.Render(view, width, height, SKColors.White, false);
        Assert.Equal(SKColors.Blue, right!.GetPixel(540, 540));
        Assert.Same(right, texture.Render(view, width, height, SKColors.White, false));
        var left = texture.Render(view with { PanX = -420 }, width, height, SKColors.White, false);
        Assert.Equal(SKColors.Red, left!.GetPixel(540, 540));
        var extreme = FocusViewport.Fit(500, 260, 36, 72, 4096, 4096, 24, 0, 0).Samples(36, 72, false);
        Assert.InRange((long)extreme.Width * extreme.Height, 1L, 8_388_608L);
    }

#if MASRAH
    private const string Gallery = "| A | B |\n|---|---|\n| ![A](a.png) | ![B](b.png) |\n| C | D |\n| ![C](c.png) | [![D](a.png)](doc.md) |\n";

    [Fact]
    public async Task CtrlWheelResizesRealGallerySlotsAndRestoresTheRepeatedImageAtThePointer()
    {
        var text = Gallery + "\n" + string.Concat(Enumerable.Repeat("After.\n\n", 80));
        await using var view = TerminalViewer.CreateHeadless(text, 270, 70, options: new()
        { FilePath = "wide.md", UseMasrah = true, GraphicsMode = GraphicsMode.Sixel, AllowNetwork = false });
        var first = view.AllLines.First(l => l.Media != null);
        Assert.Equal(4, first.Media!.Count);
        Assert.Equal(18, first.Media[0].Height);
        var pointer = new KeyEvent(KeyKind.MouseScrollUp, Ctrl: true, MouseRow: 10, MouseCol: 228);
        view.Press(pointer with { WheelSteps = 6 });
        var after = view.VisibleLines[view.Scroll + 10].Media!;
        Assert.Equal(2, after.Count);
        Assert.Equal("D", after[^1].Alt);
        Assert.Equal(first.Media[^1].Link, after[^1].Link);
        Assert.Equal(36, after[^1].Height);
        Assert.Contains("200%", view.StatusMessage);
        view.RunCommand("zoom reset");
        var down = pointer with { Kind = KeyKind.MouseScrollDown, WheelSteps = .25 };
        view.Press(down, down, down);
        Assert.Equal(18, view.AllLines.First(l => l.Media != null).Media![0].Height);
        view.Press(down, down with { WheelSteps = 2 });
        Assert.Contains("71%", view.StatusMessage);
        Assert.Equal(13, view.AllLines.First(l => l.Media != null).Media![0].Height);
        view.RunCommand("image-rows 46");
        var large = view.AllLines.First(l => l.Media != null).Media!;
        Assert.Equal(2, large.Count);
        Assert.InRange(large[0].Height, 40, 46);
        view.RunCommand("image-rows auto");
        view.RunCommand("goto 5");
        Assert.Equal(5, view.VisibleLines[view.Scroll].JoinedSource?.Line);
        Assert.Equal(1, view.ParseCount);
    }

    [Fact]
    public async Task MouseHandoffStopsViewerGesturesAndReturnsControlOnRequest()
    {
        await using var view = TerminalViewer.CreateHeadless(Gallery, 120, 40, options: new()
        { FilePath = "capture.md", UseMasrah = true, GraphicsMode = GraphicsMode.HalfBlock, AllowNetwork = false });
        var wheel = new KeyEvent(KeyKind.MouseScrollDown, Ctrl: true, MouseRow: 5, MouseCol: 30);
        view.RunCommand("mouse off");
        view.Press(wheel);
        Assert.Contains("released", view.StatusMessage);
        Assert.Equal(13, view.AllLines.First(l => l.Media != null).Media![0].Height);
        view.RunCommand("mouse on");
        view.Press(wheel);
        Assert.Contains("89%", view.StatusMessage);
        Assert.Equal(12, view.AllLines.First(l => l.Media != null).Media![0].Height);
        view.Press("ctrl+0");
        Assert.Equal(13, view.AllLines.First(l => l.Media != null).Media![0].Height);
        view.Type("+++++");
        Assert.Single(view.AllLines.First(l => l.Media != null).Media!);
    }

    [Fact]
    public void WideFocusUsesFullPhysicalWidthAcrossSixelPacketsAndDeduplicatesAStationaryFrame()
    {
        using var screen = new MasrahScreen(270, 70);
        screen.Configure(TerminalTheme.Dark, GraphicsMode.Sixel, 10, 20, true);
        using var bitmap = new SKBitmap(2690, 1380);
        bitmap.Erase(SKColors.Teal);
        void Render()
        {
            screen.BeginFrame();
            screen.DrawFocus(bitmap, new(0, 0, 269, 69), (10, 20));
            screen.Flush();
        }
        Render();
        Assert.Equal(2, screen.Stats.ImagesSent);
        Assert.Contains("\"1;1;2040;1380", screen.CaptureBuffer);
        Assert.Contains("\"1;1;650;1380", screen.CaptureBuffer);
        Render();
        Assert.Empty(screen.CaptureBuffer);
    }
#endif
}
