using Readmd.Core;
using SkiaSharp;
using Svg.Skia;

namespace Readmd.Terminal;

/// <summary>Pan and the image footprint are measured in fractional terminal cells. Rounding
/// happens only at the two outer boundaries of the visible bitmap, never at each zoom step.</summary>
internal readonly record struct FocusViewport(int Columns, int Rows, double Width, double Height, double PanX, double PanY)
{
    public double Left => (Columns - Width) / 2 - PanX;
    public double Top => (Rows - Height) / 2 - PanY;
    public int X => Math.Max(0, (int)Math.Floor(Left));
    public int Y => Math.Max(0, (int)Math.Floor(Top));
    public int VisibleColumns => Math.Max(1, Math.Min(Columns, (int)Math.Ceiling(Left + Width)) - X);
    public int VisibleRows => Math.Max(1, Math.Min(Rows, (int)Math.Ceiling(Top + Height)) - Y);
    public static double Magnification(double steps) => Math.Pow(2, steps / 8);

    // Use the full cell pitch at rest. Transports that can stretch a smaller source
    // keep exactly the same destination during a burst, with much less to encode.
    public static int Pixels(int start, int count, double pitch) => (int)Math.Floor((start + count) * pitch) - (int)Math.Floor(start * pitch);

    public (int Width, int Height) Samples(double cellWidth, double cellHeight, bool fast)
    {
#if MASRAH_CONTENT
        return View.Samples(new(cellWidth, cellHeight), fast ? 320_000 : 8_388_608, fast ? .5 : 1);
#else
        int w = Pixels(X, VisibleColumns, cellWidth), h = Pixels(Y, VisibleRows, cellHeight);
        double budget = fast ? 320_000 : 8_388_608;
        double k = Math.Min(fast ? .5 : 1, Math.Sqrt(budget / ((double)w * h)));
        k = Math.Min(k, 8192.0 / Math.Max(w, h));
        return (Math.Max(VisibleColumns, (int)(w * k)), Math.Max(VisibleRows, (int)(h * k)));
#endif
    }
#if MASRAH_CONTENT
    private Masrah.ImageViewport View => new(new(0, 0, Columns, Rows), Width, Height, PanX, PanY);
#endif

    public static FocusViewport Fit(int columns, int rows, double cellWidth, double cellHeight, int pixelWidth, int pixelHeight,
        double steps, double panX, double panY)
    {
#if MASRAH_CONTENT
        var view = Masrah.ImageViewport.Create(new(0, 0, columns, rows), new(cellWidth, cellHeight),
            Math.Max(1, pixelWidth), Math.Max(1, pixelHeight), Magnification(steps), panX, panY);
        return new(columns, rows, view.Width, view.Height, view.PanX, view.PanY);
#else
        double width = Math.Max(1, pixelWidth) / cellWidth, height = Math.Max(1, pixelHeight) / cellHeight;
        double scale = Math.Min(columns / width, rows / height) * Magnification(steps);
        width *= scale; height *= scale;
        double dx = Math.Max(0, (width - columns) / 2), dy = Math.Max(0, (height - rows) / 2);
        return new(columns, rows, width, height, Math.Clamp(panX, -dx, dx), Math.Clamp(panY, -dy, dy));
#endif
    }

    public (double X, double Y) ZoomAt(double delta, double x, double y)
    {
#if MASRAH_CONTENT
        return View.Anchor(Magnification(delta), x, y);
#else
        // Keep the point under the pointer fixed, except where doing so would expose an edge.
        if (x < Left || y < Top || x >= Left + Width || y >= Top + Height) { x = Columns * .5; y = Rows * .5; }
        double factor = Magnification(delta);
        double dx = x - Columns * .5, dy = y - Rows * .5;
        return ((PanX + dx) * factor - dx, (PanY + dy) * factor - dy);
#endif
    }
}

/// <summary>Keep one original raster/vector and one viewport. At 8× magnification the working
/// surface is still bounded by the visible area, rather than 64 times the fitted area.</summary>
internal sealed class FocusTexture : IDisposable
{
    private readonly SKSvg? svg;
    private readonly SKImage? raster;
    private SKBitmap? window;
    private (FocusViewport View, int Width, int Height, SKColor Paper, bool Fast) previous;
    public DiagramResult Source { get; }

    public FocusTexture(DiagramResult source)
    {
        Source = source;
        if (source.Svg is { Length: > 0 } vector)
        {
            try { svg = new SKSvg(); svg.FromSvg(vector); }
            catch (Exception e) when (e is not OutOfMemoryException) { svg?.Dispose(); svg = null; }
        }
        if (svg?.Picture?.CullRect is not { Width: > 0, Height: > 0 } && source.Png != null)
            raster = SKImage.FromEncodedData(source.Png);
    }

    public SKBitmap? Render(FocusViewport view, int width, int height, SKColor paper, bool fast)
    {
        if (raster == null && svg?.Picture?.CullRect is not { Width: > 0, Height: > 0 }) return null;
        var next = (view, width, height, paper, fast);
        if (window != null && previous == next) return window;
        window?.Dispose();
        window = new SKBitmap(width, height);
        previous = next;
        using var canvas = new SKCanvas(window);
        canvas.Clear(paper);
        float sx = width / (float)view.VisibleColumns, sy = height / (float)view.VisibleRows;
        var target = SKRect.Create((float)(view.Left - view.X) * sx, (float)(view.Top - view.Y) * sy,
            (float)view.Width * sx, (float)view.Height * sy);
        if (raster != null)
        {
            var sampling = fast ? new SKSamplingOptions(SKFilterMode.Linear) : new SKSamplingOptions(SKCubicResampler.Mitchell);
            canvas.DrawImage(raster, target, sampling);
        }
        else if (svg?.Picture is { } picture && picture.CullRect is { Width: > 0, Height: > 0 } bounds)
        {
            canvas.Translate(target.Left, target.Top);
            canvas.Scale(target.Width / bounds.Width, target.Height / bounds.Height);
            canvas.Translate(-bounds.Left, -bounds.Top);
            canvas.DrawPicture(picture);
        }
        return window;
    }

    public void Dispose() { window?.Dispose(); raster?.Dispose(); svg?.Dispose(); }
}
