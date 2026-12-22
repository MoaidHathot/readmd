#if MASRAH
using Masrah.Clipboard;
using SkiaSharp;

namespace Readmd.Terminal;

/// <summary>One still image for insertion. Never forward arbitrary clipboard bytes, file
/// metadata or a vector document to the viewer or the output directory.</summary>
internal sealed record EditorImage(byte[] Png, int Width, int Height)
{
    internal const int MaxEncoded = 32 * 1024 * 1024;

    internal static EditorImage Decode(byte[] data)
    {
        if (data.Length is 0 or > MaxEncoded) throw new InvalidDataException("Empty or oversized image (32 MiB maximum).");
        using var codec = SKCodec.Create(new SKMemoryStream(data));
        if (codec?.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp or SKEncodedImageFormat.Bmp))
            throw new InvalidDataException("Choose a PNG, JPEG, WebP or BMP image.");
        var info = codec.Info;
        if (info.Width is < 1 or > 32768 || info.Height is < 1 or > 32768 || (long)info.Width * info.Height > 32_000_000)
            throw new InvalidDataException("Invalid or oversized image (32 megapixels maximum).");
        using var bitmap = new SKBitmap(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("Could not decode the whole image.");
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        if (png == null || png.Size > MaxEncoded) throw new InvalidDataException("Cannot create PNG (32 MiB maximum).");
        return new(png.ToArray(), bitmap.Width, bitmap.Height);
    }
}

internal enum ClipboardRequest { Image, ImageOrText, Text }
internal readonly record struct EditorPaste(EditorImage? Image = null, string? Text = null);

internal static partial class Clipboard
{
    private static readonly ClipboardService LocalClipboard = new();

    // Terminal-supplied text bypasses this path. Only a forwarded keystroke requests a read.
    internal static EditorPaste ReadForEditor(ClipboardRequest request)
    {
        var formats = request switch
        {
            ClipboardRequest.Image => ClipboardFormats.Image,
            ClipboardRequest.Text => ClipboardFormats.Text,
            _ => ClipboardFormats.Image | ClipboardFormats.Text
        };
        var paste = LocalClipboard.ReadAsync(formats).GetAwaiter().GetResult();
        if (paste.Png != null) return new(EditorImage.Decode(paste.Png));
        if (paste.Text != null) return new(Text: paste.Text);
        throw new IOException(request == ClipboardRequest.Text ? "Copy a path first." : "No clipboard image. Try F7 for a local image.");
    }
}
#endif
