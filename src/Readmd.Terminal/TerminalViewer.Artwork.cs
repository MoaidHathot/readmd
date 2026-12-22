#if MASRAH
using Masrah;
using Masrah.Globalization;
using Masrah.Imaging.Stb;
using Readmd.Core;
using SkiaSharp;

namespace Readmd.Terminal;

public sealed partial class TerminalViewer
{
#if MASRAH_CONTENT
    private Masrah.Media.Typography? _typography;
#endif
    private readonly Dictionary<(string, int, int, int, Rgb, Rgb, bool), RgbImage> _titles = [];
    private readonly Dictionary<(string, Rgb, Rgb), RgbImage?> _formulas = [];
    private readonly HashSet<(string, Rgb, Rgb)> _typesetting = [];
    private bool _animationPaused = Environment.GetEnvironmentVariable("NO_MOTION") != null ||
        Environment.GetEnvironmentVariable("REDUCE_MOTION") != null;
    private long _nextAnimation = long.MaxValue;
    private readonly Dictionary<string, Clip> _clips = [];

    private void ReceivePosition(string report)
    {
        if (report.StartsWith('[') && _screen is MasrahScreen screen && screen.TextSizing.Accept(report.AsSpan(1)) && screen.TextSizing.Scale == true)
            _dirty = true;
    }

    private void DrawTypography(MasrahScreen screen, int height)
    {
        if (Glyphs.Ascii) return;
        for (int y = 0; y < height && y + _scroll < _lines.Count; y++)
        {
            var line = _lines[y + _scroll];
            if (line.Formula is { } latex && screen.Grid.NativeImages)
            {
                if (!NeedsText(_scroll + y, line.FormulaRows)) DrawFormula(screen, latex, y, line.FormulaRows, height);
                continue;
            }
            if (line.HeadingLevel is not (1 or 2) || y + 1 >= height || line.Spans.Any(s => s.LinkId != null) || NeedsText(_scroll + y, 2)) continue;
            // Only replace an unwrapped title followed by its own rule. The native text
            // remains the selection, search, scroll and low-capability representation.
            if (!_blocks.TryGetValue(line.BlockId, out var block) || block.Text != line.PlainText ||
                y + _scroll + 1 >= _lines.Count || _lines[y + _scroll + 1].BlockId != line.BlockId) continue;
            var text = DisplayText.Sanitize(line.PlainText);
            if (text.Length == 0) continue;
            if (line.HeadingLevel == 1 && screen.TextSizing.Scale == true && TextWidth.Of(text) * 2 <= ContentWidth &&
                screen.Grid.TryScaledText(ContentOffset, y, text, 2, MasrahScreen.ToInk(_theme.Text), MasrahScreen.ToInk(_theme.Background),
                    Masrah.CellStyle.Bold | (_solidBackground ? 0 : Masrah.CellStyle.DefaultBackground))) continue;
            if (!screen.Grid.NativeImages || _cellWidthPx < 4 || _cellHeightPx is < 8 or > 128) continue;
            bool alpha = !_solidBackground && _graphicsMode is GraphicsMode.Kitty or GraphicsMode.ITerm2;
            var key = (text, line.HeadingLevel, _cellWidthPx, _cellHeightPx, _theme.Text, ImagePaper, alpha);
            if (!_titles.TryGetValue(key, out var image))
            {
                // Use shaped visual order for mixed Arabic/Latin captions. If the font lacks a
                // glyph, let the terminal's normal fallback fonts display the whole title.
                string visual = Bidi.NeedsLayout(text) ? Bidi.Visual(text) : text;
                using var face = SKTypeface.FromFamilyName(OperatingSystem.IsWindows() ? "Segoe UI" : "sans-serif", SKFontStyle.Bold);
                using var font = new SKFont(face, _cellHeightPx * (line.HeadingLevel == 1 ? 1.55f : 1.21f)) { Edging = SKFontEdging.Antialias };
#if !MASRAH_CONTENT
                if (!font.ContainsGlyphs(visual)) continue;
#endif
                font.MeasureText(visual, out SKRect bounds);
                int cols = (int)Math.Ceiling((bounds.Width + 6) / _cellWidthPx);
                int h = _cellHeightPx * 2;
                if (cols < 1 || cols > ContentWidth || cols * _cellWidthPx > 2048 || bounds.Height > h) continue;
#if MASRAH_CONTENT
                _typography ??= new();
                image = _typography.Rasterize(text, cols * _cellWidthPx, h, MasrahScreen.ToInk(_theme.Text), MasrahScreen.ToInk(ImagePaper),
                    new(face.FamilyName, font.Size, Bold: true, Transparent: alpha));
#else
                using var bmp = new SKBitmap(cols * _cellWidthPx, h);
                using var canvas = new SKCanvas(bmp);
                canvas.Clear(alpha ? SKColors.Transparent : ToSkColor(ImagePaper));
                using var paint = new SKPaint { IsAntialias = true, Color = ToSkColor(_theme.Text) };
                canvas.DrawText(visual, 2 - bounds.Left, (h - bounds.Height) / 2 - bounds.Top, SKTextAlign.Left, font, paint);
                image = MasrahScreen.Raster(bmp, MasrahScreen.ToInk(ImagePaper));
#endif
                if (_titles.Count >= 16) _titles.Clear();
                _titles.Add(key, image);
            }
            if (image.Width / _cellWidthPx > ContentWidth) continue;
            // A proportional heading can be narrower than the cell fallback (e.g. many i's).
            screen.Grid.Row(y).Slice(ContentOffset, Math.Min(ContentWidth, TextWidth.Of(line.PlainText))).Fill(
                new Cell(' ', default, MasrahScreen.ToInk(ImagePaper), _solidBackground ? 0 : Masrah.CellStyle.DefaultBackground));
            screen.Grid.ImageWindow(new(ContentOffset, y, image.Width / _cellWidthPx, 2), image,
                new(_cellWidthPx, _cellHeightPx), matte: MasrahScreen.ToInk(ImagePaper), terminalBackground: alpha);
        }
    }

    private bool NeedsText(int first, int count)
    {
        if (_selAnchor == null && _hitLines.Count == 0) return false;
        for (int i = first; i < first + count && i < _lines.Count; i++)
            if (LineInSelection(i) || _hitLines.ContainsKey(_lines[i])) return true;
        return false;
    }

    private void DrawFormula(MasrahScreen screen, string latex, int y, int rows, int height)
    {
        var key = (latex, _theme.Text, Background: ImagePaper);
        if (_formulas.TryGetValue(key, out var image))
        {
            if (image != null)
            {
                // Mask the Unicode approximation even when the centered raster is narrower.
                for (int i = y; i < Math.Min(height, y + rows); i++)
                    screen.Grid.Row(i).Slice(ContentOffset, ContentWidth).Fill(new Cell(' ', default, MasrahScreen.ToInk(ImagePaper),
                        _solidBackground ? 0 : Masrah.CellStyle.DefaultBackground));
                screen.DrawImage(image, new(ContentOffset, y, ContentWidth, rows), height);
            }
            return;
        }
        if (IsEditing || _options.RenderFormula == null || _typesetting.Count >= 4 || !_typesetting.Add(key)) return;
        var token = _lifetimeCts.Token;
        _ = Task.Run(async () =>
        {
            RgbImage? result = null;
            try
            {
                var ink = key.Text;
                var png = await _options.RenderFormula(latex, $"#{ink.R:x2}{ink.G:x2}{ink.B:x2}", token);
                if (png != null)
                {
                    using var bitmap = SKBitmap.Decode(png);
                    if (bitmap != null) result = MasrahScreen.Raster(bitmap, MasrahScreen.ToInk(key.Background));
                }
            }
            catch (Exception) { /* Keep the native Unicode row if local typesetting fails. */ }
            lock (_stateLock)
            {
                _typesetting.Remove(key);
                if (token.IsCancellationRequested) return;
                if (_formulas.Count >= 32) _formulas.Remove(_formulas.Keys.First());
                _formulas[key] = result;
                _dirty = true;
            }
        });
    }

    // One streaming decoder per visible animation, no collection of full-resolution frames.
    private sealed class Clip(byte[] data, Masrah.Rgb matte) : IDisposable
    {
        public byte[] Source => data;
        private IEnumerator<AnimationFrame>? frames;
        private int count;
        public bool Visible;
        public long Due { get; private set; }
        public RgbImage? Image { get; private set; }
        public void Advance(long now)
        {
            if (now < Due) return;
            try
            {
                frames ??= Frames().GetEnumerator();
                if (!frames.MoveNext())
                {
                    frames.Dispose(); frames = null;
                    if (count < 2) { Due = long.MaxValue; return; }
                    count = 0;
                    frames = Frames().GetEnumerator();
                    if (!frames.MoveNext()) { Due = long.MaxValue; return; }
                }
                Image = frames.Current.Image;
                Due = now + Math.Max(80, (long)frames.Current.Delay.TotalMilliseconds);
                count++;
            }
            catch (Exception) { Dispose(); Due = long.MaxValue; }
        }
        private IEnumerable<AnimationFrame> Frames()
        {
#if MASRAH_CONTENT
            if (data.AsSpan().StartsWith("RIFF"u8))
            {
                var decoder = new Masrah.Media.SkiaDecoder { ContrastCards = false };
                var info = decoder.Probe(data);
                return decoder.Frames(data, new("webp", info.Width, info.Height, matte)).Select(f => new AnimationFrame(f.Image, f.Duration));
            }
#endif
            return StbImage.Gif(data, matte);
        }
        public void Dispose() { frames?.Dispose(); frames = null; }
    }

    private void ClearAnimation()
    {
        foreach (var clip in _clips.Values) clip.Dispose();
        _clips.Clear(); _nextAnimation = long.MaxValue;
    }

    private bool DrawAnimation(MasrahScreen screen, DiagramResult result, Rect box, int height)
    {
#if MASRAH_CONTENT
        if ((result.AnimatedGif ?? result.AnimatedWebP) is not { } gif || Glyphs.Ascii) return false;
#else
        if (result.AnimatedGif is not { } gif || Glyphs.Ascii) return false;
#endif
        if (!_clips.TryGetValue(result.Key, out var clip) || clip.Source != gif)
        {
            clip?.Dispose();
            if (_animationPaused || _clips.Count >= 4) return false;
            _clips[result.Key] = clip = new(gif, MasrahScreen.ToInk(ImagePaper));
        }
        clip.Visible = true;
        if (!_animationPaused)
        {
            clip.Advance(Environment.TickCount64);
            _nextAnimation = Math.Min(_nextAnimation, clip.Due);
        }
        if (clip.Image == null) return false;
        screen.DrawImage(clip.Image, box, height);
        return true;
    }
}
#endif
