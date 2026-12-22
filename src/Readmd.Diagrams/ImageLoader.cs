using System.Collections.Concurrent;
using Readmd.Core;
using SkiaSharp;
using Svg.Skia;

namespace Readmd.Diagrams;

/// <summary>
/// Loads images referenced by markdown (local files or remote URLs) and decodes them to PNG bytes
/// plus pixel dimensions, so the terminal can draw them inline via Sixel — exactly like diagrams.
/// PNG/JPG/GIF/WebP are decoded with SkiaSharp; SVG is rasterized with Svg.Skia. Results are cached.
/// </summary>
public sealed class ImageLoader : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, DiagramResult> _cache = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<DiagramResult>>> _inflight = new();
    private readonly SemaphoreSlim _decoders = new(4);
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly string _rootDirectory;

    /// <summary>Fetch http(s) images. When false (offline mode) remote images report a short notice instead.</summary>
    public bool AllowRemote { get; set; } = true;
    public bool PreserveAnimation { get; init; }

    /// <summary>Largest remote image that will be downloaded (bytes); larger ones are refused.</summary>
    public long MaxRemoteBytes { get; set; } = 10 * 1024 * 1024;

    public ImageLoader(string rootDirectory)
    {
        _rootDirectory = Path.GetFullPath(rootDirectory);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("readmd/1.0");
    }

    public static string KeyFor(string url) => "img-" + Hashing.Sha256Hex(url)[..16];

    public DiagramResult? TryGet(string key) => _cache.Values.FirstOrDefault(result => result.Key == key);

    private async Task<DiagramResult> Once(string cacheKey, Func<Task<DiagramResult>> factory)
    {
        if (_cache.TryGetValue(cacheKey, out var cached)) return cached;
        var pending = _inflight.GetOrAdd(cacheKey, _ => new Lazy<Task<DiagramResult>>(factory));
        try
        {
            var result = await pending.Value;
            if (result.Status == DiagramStatus.Ready)
            {
                if (_cache.Count >= 64) _cache.Clear();
                _cache[cacheKey] = result;
            }
            return result;
        }
        finally { _inflight.TryRemove(new KeyValuePair<string, Lazy<Task<DiagramResult>>>(cacheKey, pending)); }
    }

    private string CacheKey(string url, string file)
    {
        if (IsRemote(url)) return $"{AllowRemote}:{url}";
        // Identical relative URLs in sibling articles can refer to completely different files.
        var path = ResolveLocal(url, file);
        return path == null ? file + "\n" + url : path + "\n" + File.GetLastWriteTimeUtc(path).Ticks + "\n" + url;
    }

    /// <summary>Loads (or returns cached) an image for the given markdown URL relative to a doc path.</summary>
    public Task<DiagramResult> LoadAsync(string url, string currentFileAbsolutePath, CancellationToken ct = default)
    {
        var key = KeyFor(url);
        return Once(CacheKey(url, currentFileAbsolutePath), () => LoadUncachedAsync(key, url, currentFileAbsolutePath, ct));
    }

    /// <summary>
    /// Loads several images and composes them into one horizontal strip (badges side-by-side),
    /// stored under <paramref name="groupKey"/>. Heights are normalised to the tallest image.
    /// </summary>
    public Task<DiagramResult> LoadGroupAsync(string groupKey, IReadOnlyList<string> urls, string currentFile, CancellationToken ct = default)
    {
        return Once(groupKey + string.Join('\n', urls.Select(u => CacheKey(u, currentFile))),
            () => LoadGroupUncachedAsync(groupKey, urls, currentFile, ct));
    }

    private async Task<DiagramResult> LoadGroupUncachedAsync(string groupKey, IReadOnlyList<string> urls, string currentFile, CancellationToken ct)
    {
        try
        {
            var bitmaps = new List<SKBitmap>();
            foreach (var url in urls)
            {
                var r = await LoadAsync(url, currentFile, ct);
                if (r.Status == DiagramStatus.Ready && r.Png is not null)
                {
                    var bmp = SKBitmap.Decode(r.Png);
                    if (bmp is not null) bitmaps.Add(bmp);
                }
            }
            if (bitmaps.Count == 0)
                return DiagramResult.Fail(groupKey, "No images in group could be loaded");

            int gap = 12;                                   // px gap between images
            // Normalise to the SMALLEST image height. Using the tallest would blurrily upscale small
            // images (e.g. a badge next to a logo blows the badge up many times its native size).
            // Downscaling to the common minimum keeps every image crisp. Clamp so a degenerate 1px
            // image can't collapse the whole strip.
            int targetH = Math.Max(8, bitmaps.Min(b => b.Height));

            // Scale each to the common height (skip the resize when already that height to avoid an
            // identity Resize that would alias the source and complicate disposal).
            var scaled = new List<SKBitmap>(bitmaps.Count);
            var scaledOwned = new List<bool>(bitmaps.Count); // true if we own (must dispose) the scaled bitmap
            foreach (var b in bitmaps)
            {
                if (b.Height == targetH)
                {
                    scaled.Add(b);
                    scaledOwned.Add(false);
                    continue;
                }
                int w = Math.Max(1, (int)Math.Round(b.Width * (targetH / (double)b.Height)));
                var rb = b.Resize(new SKImageInfo(w, targetH), SKSamplingOptions.Default);
                if (rb is null) { scaled.Add(b); scaledOwned.Add(false); }
                else { scaled.Add(rb); scaledOwned.Add(true); }
            }
            int totalW = scaled.Sum(b => b.Width) + gap * (scaled.Count - 1);

            using var canvas2 = new SKBitmap(totalW, targetH);
            using (var c = new SKCanvas(canvas2))
            {
                c.Clear(SKColors.Transparent);
                int x = 0;
                foreach (var b in scaled)
                {
                    c.DrawBitmap(b, x, 0);
                    x += b.Width + gap;
                }
            }
            // Dispose only the resized copies we own; the originals are disposed via `bitmaps`.
            for (int i = 0; i < scaled.Count; i++)
                if (scaledOwned[i]) scaled[i].Dispose();
            foreach (var b in bitmaps) b.Dispose();

            using var img = SKImage.FromBitmap(canvas2);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            var result = new DiagramResult(groupKey, DiagramStatus.Ready, data.ToArray(), null, totalW, targetH, null);
            return result;
        }
        catch (Exception ex)
        {
            return DiagramResult.Fail(groupKey, "Image group failed: " + ex.Message);
        }
    }

    private async Task<DiagramResult> LoadUncachedAsync(string key, string url, string currentFile, CancellationToken ct)
    {
        await _decoders.WaitAsync(ct);
        try
        {
            byte[] raw;
            bool isSvg;
            if (IsRemote(url))
            {
                if (!AllowRemote) return DiagramResult.Fail(key, "Remote image not fetched (offline mode)");
                using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                if (resp.Content.Headers.ContentLength is { } len && len > MaxRemoteBytes)
                    return DiagramResult.Fail(key, $"Remote image too large ({len / 1024 / 1024} MB; limit {MaxRemoteBytes / 1024 / 1024} MB)");
                // Stream with a hard cap so a server that lies about (or omits) Content-Length can't
                // make us buffer gigabytes.
                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                using var ms = new MemoryStream();
                var buffer = new byte[64 * 1024];
                int read;
                while ((read = await stream.ReadAsync(buffer, ct)) > 0)
                {
                    ms.Write(buffer, 0, read);
                    if (ms.Length > MaxRemoteBytes) return DiagramResult.Fail(key, $"Remote image too large (limit {MaxRemoteBytes / 1024 / 1024} MB)");
                }
                raw = ms.ToArray();
                isSvg = (resp.Content.Headers.ContentType?.MediaType?.Contains("svg") ?? false)
                        || url.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
                        || LooksLikeSvg(raw);
            }
            else
            {
                var path = ResolveLocal(url, currentFile);
                if (path is null) return DiagramResult.Fail(key, "Image not found or outside the document folder");
                raw = await File.ReadAllBytesAsync(path, ct);
                isSvg = path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
            }

            var (png, w, h, svg) = isSvg ? RasterizeSvg(raw) : DecodeRaster(raw);
            var result = png is null
                ? DiagramResult.Fail(key, "Could not decode image")
                : new DiagramResult(key, DiagramStatus.Ready, png, svg, w, h, null)
                {
#if MASRAH_CONTENT
                    AnimatedWebP = PreserveAnimation && raw.Length <= MaxRemoteBytes && (long)w * h <= 4_000_000 &&
                        raw.Length > 20 && raw.AsSpan().StartsWith("RIFF"u8) && raw.AsSpan(8).StartsWith("WEBPVP8X"u8) && (raw[20] & 2) != 0 ? raw : null,
#endif
                    AnimatedGif = PreserveAnimation && raw.Length <= MaxRemoteBytes && raw.AsSpan().StartsWith("GIF89a"u8)
                        && (long)w * h <= 4_000_000 ? raw : null
                };
            return result;
        }
        catch (Exception ex)
        {
            var fail = DiagramResult.Fail(key, "Image load failed: " + ex.Message);
            _cache[key] = fail;
            return fail;
        }
        finally
        {
            _decoders.Release();
        }
    }

    private static (byte[]? Png, int W, int H, string? Svg) DecodeRaster(byte[] raw)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(raw));
        if (codec == null || (long)codec.Info.Width * codec.Info.Height > 32_000_000) return (null, 0, 0, null);
        using var bmp = SKBitmap.Decode(codec);
        if (bmp is null) return (null, 0, 0, null);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return (data.ToArray(), bmp.Width, bmp.Height, null);
    }

    private static (byte[]? Png, int W, int H, string? Svg) RasterizeSvg(byte[] raw)
    {
        using var svg = new SKSvg();
        using var ms = new MemoryStream(raw);
        if (svg.Load(ms) is null || svg.Picture is null) return (null, 0, 0, null);
        var rect = svg.Picture.CullRect;
        const float scale = 2f; // crisp on high-DPI
        int w = Math.Max(1, (int)(rect.Width * scale));
        int h = Math.Max(1, (int)(rect.Height * scale));
        if ((long)w * h > 32_000_000) return (null, 0, 0, null);
        using var bmp = new SKBitmap(w, h);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(scale);
            canvas.DrawPicture(svg.Picture);
        }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        // Keep the SVG source so the viewer can re-rasterize crisply at any zoom size. Strip a UTF-8
        // BOM if present so the string round-trips cleanly back through the SVG parser.
        var text = System.Text.Encoding.UTF8.GetString(raw);
        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
        return (data.ToArray(), w, h, text);
    }

    private string? ResolveLocal(string url, string currentFile)
    {
        try
        {
            var baseDir = Path.GetDirectoryName(currentFile) ?? _rootDirectory;
            var full = Path.GetFullPath(Uri.UnescapeDataString(url.Split('#')[0]), baseDir);
            // Use a trailing-separator boundary so a sibling dir can't slip past a bare prefix check.
            var rootWithSep = _rootDirectory.EndsWith(Path.DirectorySeparatorChar)
                ? _rootDirectory
                : _rootDirectory + Path.DirectorySeparatorChar;
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            bool inside = string.Equals(full, _rootDirectory, comparison) || full.StartsWith(rootWithSep, comparison);
            if (!inside) return null;
            return File.Exists(full) ? full : null;
        }
        catch { return null; }
    }

    private static bool IsRemote(string url) =>
        url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>Sniffs an SVG document by content (servers often label SVGs as text/plain or octet-stream).</summary>
    private static bool LooksLikeSvg(byte[] raw)
    {
        int n = Math.Min(raw.Length, 512);
        if (n == 0) return false;
        var head = System.Text.Encoding.UTF8.GetString(raw, 0, n).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return head.StartsWith("<svg", StringComparison.OrdinalIgnoreCase)
            || (head.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) && head.Contains("<svg", StringComparison.OrdinalIgnoreCase));
    }

    public ValueTask DisposeAsync()
    {
        _http.Dispose();
        return ValueTask.CompletedTask;
    }
}
