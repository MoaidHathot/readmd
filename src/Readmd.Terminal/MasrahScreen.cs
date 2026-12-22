#if MASRAH
using System.Runtime.CompilerServices;
using System.Text;
using Masrah;
using Masrah.Markdown;
using Masrah.Globalization;
using SkiaSharp;
using Ink = Masrah.Rgb;
using Style = Masrah.CellStyle;

namespace Readmd.Terminal;

/// <summary>The viewer retains the terminal lease and input loop. Every drawing operation,
/// including popups and the status bar, ends up in one cell/native composition and one flush.</summary>
internal sealed class MasrahScreen : AnsiScreen
{
    private readonly bool capture;
    private readonly ConditionalWeakTable<SKBitmap, RgbImage> bitmaps = new();
    private sealed record FocusTiles(Rect Area, (double Width, double Height) Pitch, int Limit, Ink Paper, List<ImagePlacement> Pieces);
    private readonly ConditionalWeakTable<SKBitmap, FocusTiles> focus = new();
    private readonly ConditionalWeakTable<DisplayLine, VisualLine> bidi = new();
    // Only cache the document layer. A media frame, a hover, or a new status message can
    // reuse already composed rows without storing a canvas for the entire document.
    private readonly Dictionary<DisplayLine, (int Revision, Cell[] Cells)> rows = [];
    private readonly Queue<DisplayLine> order = [];
    private int cachedCells;
    private bool solidPaper;
    private readonly bool reorder = Environment.GetEnvironmentVariable("READMD_BIDI") != "logical";
    private Cell[] logical = [];
    private int x, y;
    private Ink ink, paper;
    private Style style;
    private bool defaultPaper;
    private string? link;
    private TerminalTheme theme = TerminalTheme.Dark;
    private string last = "";
    private AnsiWriter? writer;
    private GraphicsMode graphics;
    private bool transparentImages;
    private Ink imagePaper;
    private CellPixels cell = new(10, 20);
    internal Canvas Grid { get; private set; } = new(1, 1);
    internal RenderStats Stats => writer?.Stats ?? default;
    internal TextSizingProbe TextSizing { get; } = new();
#if MASRAH_CONTENT
    private readonly bool allowScroll = Environment.GetEnvironmentVariable("READMD_SCROLL_REGIONS") == "1";
    internal void ScrollHint(int rows, int delta)
    {
        if (!allowScroll || TmuxPassthrough || writer == null) return;
        writer.AllowScrollRegions = true;
        Grid.HintScroll(new(0, 0, Width, rows), delta);
    }
#endif
    public override string CaptureBuffer => last;
    public MasrahScreen() { }
    public MasrahScreen(int width, int height) : base(width, height) => capture = true;

    public void Configure(TerminalTheme palette, GraphicsMode mode, int width, int height, bool solid, Rgb? backdrop = null)
    {
        if (!ReferenceEquals(theme, palette) || solidPaper != solid || Grid.Width != Width)
        {
            rows.Clear(); order.Clear(); cachedCells = 0;
        }
        solidPaper = solid;
        theme = palette;
        imagePaper = ToInk(backdrop ?? palette.Background);
        var next = new CellPixels(width, height);
        cell = next.IsValid ? next : new(10, 20);
        graphics = mode;
        transparentImages = !solid && mode is GraphicsMode.Kitty or GraphicsMode.ITerm2;
    }

    public override void BeginFrame()
    {
        writer ??= new(Colors switch
        {
            ColorMode.None => Masrah.ColorMode.None, ColorMode.Ansi16 => Masrah.ColorMode.Ansi16,
            ColorMode.Ansi256 => Masrah.ColorMode.Ansi256, _ => Masrah.ColorMode.TrueColor
        }, Hyperlinks, synchronizedUpdates: true);
        writer.TmuxPassthrough = TmuxPassthrough;
        writer.ImagePixels = cell;
        writer.Protocol = graphics switch
        {
            GraphicsMode.Kitty => ImageProtocol.Kitty, GraphicsMode.ITerm2 => ImageProtocol.ITerm2, _ => ImageProtocol.Sixel
        };
        if (Grid.Width != Width || Grid.Height != Height) Grid = new(Width, Height);
        Grid.WidthPolicy = TextWidth.ElementWidth;
        Grid.NativeImages = graphics is GraphicsMode.Sixel or GraphicsMode.Kitty or GraphicsMode.ITerm2;
        x = y = 0; link = null;
        Reset();
        Grid.Clear(paper, ink, solidPaper ? Style.None : Style.DefaultBackground);
    }

    internal bool RestoreLine(DisplayLine line, int y, int left, int width)
    {
        if (!rows.TryGetValue(line, out var saved) || saved.Revision != line.Revision || saved.Cells.Length != width) return false;
        saved.Cells.CopyTo(Grid.Row(y).Slice(left, width));
        return true;
    }

    internal void SaveLine(DisplayLine line, int y, int left, int width)
    {
        if (width <= 0 || width > 2048 || left + width > Grid.Width) return;
        if (rows.TryGetValue(line, out var old))
        {
            if (old.Cells.Length != width) return;
            Grid.Row(y).Slice(left, width).CopyTo(old.Cells);
            rows[line] = (line.Revision, old.Cells);
            return;
        }
        while (order.Count >= 192 || cachedCells + width > 32768)
            if (rows.Remove(order.Dequeue(), out var removed)) cachedCells -= removed.Cells.Length;
        order.Enqueue(line);
        rows.Add(line, (line.Revision, Grid.Row(y).Slice(left, width).ToArray()));
        cachedCells += width;
    }

    private Cell Blank => new(' ', ink, paper, defaultPaper ? Style.DefaultBackground : Style.None);
    internal static Ink ToInk(Rgb c) => new(c.R, c.G, c.B);
    public override void InvalidateAll() => writer?.Invalidate();
    public override AnsiScreen ClearScreen() { InvalidateAll(); return this; }
    public override AnsiScreen HardClear() => ClearScreen();
    public override AnsiScreen MoveTo(int row, int col) { x = col; y = row; return this; }
    public override AnsiScreen ClearLine() { if ((uint)y < Height) Grid.Row(y).Fill(Blank); return this; }
    public override AnsiScreen ClearLineToEnd() { if ((uint)y < Height) Grid.Row(y)[Math.Clamp(x, 0, Width)..].Fill(Blank); return this; }
    public override AnsiScreen FillBackground(Rgb background, int rows, int columns)
    {
        SetBackground(background);
        Array.Fill(Grid.Cells, Blank);
        return this;
    }
    public override AnsiScreen Reset()
    {
        ink = ToInk(theme.Text); paper = ToInk(theme.Background); defaultPaper = true; style = Style.None;
        return this;
    }
    public override AnsiScreen SetForeground(Rgb c) { ink = ToInk(c); return this; }
    public override AnsiScreen SetBackground(Rgb c) { paper = ToInk(c); defaultPaper = false; return this; }
    public override AnsiScreen SetStyle(CellStyle value) { style = (Style)value; return this; }
    public override AnsiScreen BeginHyperlink(string url, string? id = null) { link = Hyperlinks ? url : null; return this; }
    public override AnsiScreen EndHyperlink() { link = null; return this; }
    public override AnsiScreen Write(ReadOnlySpan<char> text) => Write(text.ToString());
    public override AnsiScreen Write(string text)
    {
        if (Grid.Images.Count > 0) Grid.Occlude(new Rect(x, y, TextWidth.Of(text), 1));
        x += Grid.Text(x, y, text, ink, defaultPaper ? style | Style.DefaultBackground : style, Width - x, paper, link);
        return this;
    }

    // Resolve the entire line as one paragraph. Styles, search and OSC links were already
    // assigned in logical order; move those cells with their graphemes, never reverse strings.
    internal void Reorder(DisplayLine line, int left, int top, int width)
    {
        if (!reorder || line.Kind is BlockKind.Code or BlockKind.Math or BlockKind.Table or BlockKind.Rule ||
            TextWidth.AmbiguousWide || line.Media != null || left + width > Grid.Width) return;
        if (!bidi.TryGetValue(line, out var view))
        {
            bool needed = false;
            foreach (var run in line.Spans) if (Bidi.NeedsLayout(run.Text)) { needed = true; break; }
            if (!needed || !Bidi.Available) return;
            var text = line.PlainText;
            if (DisplayText.Sanitize(text) != text) return;
            view = Bidi.Layout(text);
            if (view.Width > width || view.Width != TextWidth.Of(text)) return;
            var from = new int[view.Width]; var to = new int[view.Width];
            foreach (var cluster in view.Clusters)
            {
                int start = TextWidth.OfPrefix(text, cluster.LogicalIndex);
                if (start + cluster.Width > view.Width || TextWidth.Of(cluster.Text) != cluster.Width) return;
                for (int i = 0; i < cluster.Width; i++)
                {
                    from[cluster.Column + i] = start + i;
                    to[start + i] = cluster.Column + i;
                }
            }
            line.LogicalColumns = from; line.VisualColumns = to;
            bidi.Add(line, view);
        }
        if (logical.Length < view.Width) logical = new Cell[view.Width];
        Grid.Row(top).Slice(left, view.Width).CopyTo(logical);
        foreach (var cluster in view.Clusters)
        {
            if (cluster.Width == 0) continue;
            var original = logical[line.LogicalColumn(cluster.Column)];
            Grid.Text(left + cluster.Column, top, cluster.Text, original.Foreground, original.Style, cluster.Width, original.Background, original.Link);
        }
    }

    internal static RgbImage Raster(SKBitmap bitmap, Ink matte)
    {
        using var image = SKImage.FromBitmap(bitmap);
        return Raster(image, new(0, 0, bitmap.Width, bitmap.Height), matte);
    }

    private static RgbImage Raster(SKImage image, Rect crop, Ink matte)
    {
        using var rgba = new SKBitmap(new SKImageInfo(crop.Width, crop.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        if (!image.ReadPixels(rgba.Info, rgba.GetPixels(), rgba.RowBytes, crop.X, crop.Y)) throw new InvalidDataException("Could not read image pixels");
        return RgbImage.FromRgba(rgba.Width, rgba.Height, rgba.GetPixelSpan(), matte);
    }

    internal void DrawImage(SKBitmap bitmap, Rect slot, int height)
    {
        if (!bitmaps.TryGetValue(bitmap, out var image))
        {
            if (transparentImages && (bitmap.Width % cell.Width != 0 || bitmap.Height % cell.Height != 0))
            {
                // Preserve alpha at the native pitch: transparent cell padding instead of
                // resampling an already flattened RGB fallback.
                int w = (bitmap.Width + cell.Width - 1) / cell.Width * cell.Width;
                int h = (bitmap.Height + cell.Height - 1) / cell.Height * cell.Height;
                using var exact = new SKBitmap(w, h);
                using var c = new SKCanvas(exact);
                c.Clear(SKColors.Transparent);
                c.DrawBitmap(bitmap, (w - bitmap.Width) / 2, (h - bitmap.Height) / 2);
                image = Raster(exact, imagePaper);
            }
            else image = Raster(bitmap, imagePaper);
            bitmaps.Add(bitmap, image);
        }
        DrawImage(image, slot, height);
    }

    internal void DrawImage(RgbImage image, Rect slot, int height)
    {
        Grid.PushClip(new(0, 0, Width, height));
        try
        {
            if (graphics == GraphicsMode.HalfBlock)
            {
                var box = ImageGeometry.Fit(slot, image.Width, image.Height);
                var visible = box.Intersect(Grid.Clip);
                if (visible.IsEmpty) return;
                var scaled = image.Resize(box.Width, box.Height * 2, ImageFit.Contain, imagePaper);
                for (int iy = visible.Y; iy < visible.Bottom; iy++)
                for (int ix = visible.X; ix < visible.Right; ix++)
                {
                    int sx = ix - box.X, sy = (iy - box.Y) * 2;
                    Grid.Set(ix, iy, '▀', scaled.GetPixel(sx, sy), scaled.GetPixel(sx, sy + 1));
                }
            }
            else DocumentImage.Draw(Grid, slot, image, cell, writer!.Protocol, imagePaper, transparentImages);
        }
        finally { Grid.PopClip(); }
    }

    // A focused crop is already fitted. Do not fit it a second time: a 270-column
    // monitor can exceed a single Sixel packet. Split only at whole cell boundaries.
    internal void DrawFocus(SKBitmap bitmap, Rect area, (double Width, double Height) pitch)
    {
        if (!Grid.NativeImages) { DrawImage(bitmap, area, Height - 1); return; }
        int limit = writer!.Protocol == ImageProtocol.Sixel ? ImageGeometry.SixelLimit : ImageGeometry.RasterLimit;
        if (!focus.TryGetValue(bitmap, out var tiles) || tiles.Area != area || tiles.Pitch != pitch || tiles.Limit != limit || tiles.Paper != imagePaper)
        {
            // Keep just the tile pixels, not a second, unsplit copy. Stable tile identities
            // let a hint or status change repaint without retransmitting the whole image.
            tiles = new(area, pitch, limit, imagePaper, []);
            using var image = SKImage.FromBitmap(bitmap);
            int cols = Math.Max(1, (int)(limit / pitch.Width)), rows = Math.Max(1, (int)(limit / pitch.Height));
            int width = FocusViewport.Pixels(area.X, area.Width, pitch.Width), height = FocusViewport.Pixels(area.Y, area.Height, pitch.Height);
            for (int y = 0; y < area.Height; y += rows)
            for (int x = 0; x < area.Width; x += cols)
            {
                int w = Math.Min(cols, area.Width - x), h = Math.Min(rows, area.Height - y);
                int px = FocusViewport.Pixels(area.X, x, pitch.Width), py = FocusViewport.Pixels(area.Y, y, pitch.Height);
                int pw = FocusViewport.Pixels(area.X + x, w, pitch.Width), ph = FocusViewport.Pixels(area.Y + y, h, pitch.Height);
                int sx = px * bitmap.Width / width, sy = py * bitmap.Height / height;
                var crop = new Rect(sx, sy, (px + pw) * bitmap.Width / width - sx, (py + ph) * bitmap.Height / height - sy);
                tiles.Pieces.Add(new ImagePlacement(area.X + x, area.Y + y, w, h, Raster(image, crop, imagePaper), ImageFit.FastStretch, imagePaper)
                    { SixelSize = (pw, ph) });
            }
            focus.AddOrUpdate(bitmap, tiles);
        }
        // The inspector owns a freshly cleared screen. Preserve its default background
        // for transparent Kitty/iTerm2 frames instead of filling under the image.
        Grid.Images.AddRange(tiles.Pieces);
    }

    public override void Flush()
    {
        var delta = writer!.RenderUtf8(Grid);
        if (capture) last = Encoding.UTF8.GetString(delta);
        else Present(delta);
    }
}
#endif
