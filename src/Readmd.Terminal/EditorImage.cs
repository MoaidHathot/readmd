#if MASRAH
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace Readmd.Terminal;

/// <summary>One still image for insertion. Never forward arbitrary clipboard bytes, file
/// metadata or a vector document to the viewer or the output directory.</summary>
internal sealed record EditorImage(byte[] Png, int Width, int Height)
{
    internal const int MaxEncoded = 32 * 1024 * 1024;
    internal const int MaxDib = 128 * 1024 * 1024;

    private static void CheckSize(int width, int height)
    {
        if (width is < 1 or > 32768 || height is < 1 or > 32768 || (long)width * height > 32_000_000)
            throw new InvalidDataException("Invalid or oversized image (32 megapixels maximum).");
    }

    private static EditorImage Encode(SKBitmap bitmap)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        if (png == null || png.Size > MaxEncoded) throw new InvalidDataException("Cannot create PNG (32 MiB maximum).");
        return new(png.ToArray(), bitmap.Width, bitmap.Height);
    }

    internal static EditorImage Decode(byte[] data)
    {
        if (data.Length is 0 or > MaxEncoded) throw new InvalidDataException("Empty or oversized image (32 MiB maximum).");
        using var codec = SKCodec.Create(new SKMemoryStream(data));
        if (codec?.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp or SKEncodedImageFormat.Bmp))
            throw new InvalidDataException("Choose a PNG, JPEG, WebP or BMP image.");
        var info = codec.Info;
        CheckSize(info.Width, info.Height);
        using var bitmap = new SKBitmap(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("Could not decode the whole image.");
        return Encode(bitmap);
    }

    // CF_DIB / CF_DIBV5 begin at the info header, not a BMP file header. Accept the
    // common packed BGR and BGRA formats, including bottom-up and DWORD-padded rows.
    internal static EditorImage DecodeDib(ReadOnlySpan<byte> data)
    {
        static InvalidDataException Invalid() => new("Unsupported clipboard bitmap. Try F7 with a PNG file.");
        static int Int(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadInt32LittleEndian(bytes[offset..]);
        if (data.Length is < 40 or > MaxDib) throw Invalid();
        int header = Int(data, 0), width = Int(data, 4), signedHeight = Int(data, 8);
        if (header is not (40 or 52 or 56 or 108 or 124) || header > data.Length || signedHeight == int.MinValue) throw Invalid();
        int height = Math.Abs(signedHeight);
        CheckSize(width, height);
        int bpp = BinaryPrimitives.ReadUInt16LittleEndian(data[14..]);
        int mode = Int(data, 16), colors = Int(data, 32);
        if (BinaryPrimitives.ReadUInt16LittleEndian(data[12..]) != 1 || bpp is not (24 or 32) || mode is not (0 or 3) || colors is < 0 or > 256)
            throw Invalid();
        if (mode == 3 && (bpp != 32 || data.Length < 52 || Int(data, 40) != 0xff0000 || Int(data, 44) != 0xff00 || Int(data, 48) != 0xff))
            throw Invalid();
        bool alpha = bpp == 32 && header >= 56 && Int(data, 52) == unchecked((int)0xff000000);
        int start = header + (mode == 3 && header == 40 ? 12 : 0) + colors * 4;
        int stride = (width * (bpp / 8) + 3) & ~3;
        if (start + (long)stride * height > data.Length) throw Invalid();
        using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        var pixels = bitmap.GetPixelSpan();
        for (int y = 0; y < height; y++)
        {
            var src = data.Slice(start + (signedHeight < 0 ? y : height - 1 - y) * stride, stride);
            var dest = pixels.Slice(y * bitmap.RowBytes, width * 4);
            if (alpha) { src[..dest.Length].CopyTo(dest); continue; }
            // The fourth byte of BI_RGB is reserved; a zero there does not mean transparent.
            for (int x = 0, i = 0; x < dest.Length; x += 4, i += bpp / 8)
            {
                dest[x] = src[i]; dest[x + 1] = src[i + 1]; dest[x + 2] = src[i + 2]; dest[x + 3] = 255;
            }
        }
        return Encode(bitmap);
    }
}

internal enum ClipboardRequest { Image, ImageOrText, Text }
internal readonly record struct EditorPaste(EditorImage? Image = null, string? Text = null);

internal static partial class Clipboard
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint handle);

    // Ctrl+V may arrive as a keystroke or as terminal-supplied text. Only an explicit
    // keystroke gets here. Copy one format under a single lock, then decode after release.
    internal static EditorPaste ReadForEditor(ClipboardRequest request)
    {
#if MASRAH_CONTENT
        var formats = request switch
        {
            ClipboardRequest.Image => Masrah.Clipboard.ClipboardFormats.Image,
            ClipboardRequest.Text => Masrah.Clipboard.ClipboardFormats.Text,
            _ => Masrah.Clipboard.ClipboardFormats.Image | Masrah.Clipboard.ClipboardFormats.Text
        };
        var paste = new Masrah.Clipboard.ClipboardService().ReadAsync(formats).GetAwaiter().GetResult();
        if (paste.Png != null) return new(EditorImage.Decode(paste.Png));
        if (paste.Text != null) return new(Text: paste.Text);
        throw new IOException(request == ClipboardRequest.Text ? "Copy a path first." : "No clipboard image. Try F7 for a local image.");
#else
        if (!OperatingSystem.IsWindows()) throw new NotSupportedException("Use terminal paste for text or F7 for an image file.");
        const uint dib = 8, dibV5 = 17;
        uint[] formats = request == ClipboardRequest.Text ? [CF_UNICODETEXT] :
            [RegisterClipboardFormat("PNG"), RegisterClipboardFormat("image/png"), dibV5, dib,
                request == ClipboardRequest.ImageOrText ? CF_UNICODETEXT : 0];
        if (!OpenClipboard(0)) throw new IOException("Clipboard busy. Try again.");
        byte[]? raw = null;
        uint selected = 0;
        try
        {
            foreach (uint format in formats)
            {
                if (format == 0) continue;
                nint handle = GetClipboardData(format);
                if (handle == 0) continue;
                selected = format;
                nuint size = GlobalSize(handle);
                if (size == 0) continue;
                if (format == CF_UNICODETEXT && size > 2 * (Masrah.Markdown.MarkdownEditor.Capacity + 1))
                    throw new InvalidDataException("Clipboard text exceeds the document size limit.");
                if (size > (nuint)(format is dib or dibV5 ? EditorImage.MaxDib : EditorImage.MaxEncoded))
                    throw new InvalidDataException("Clipboard image too large.");
                nint address = GlobalLock(handle);
                if (address == 0) continue;
                try { raw = new byte[(int)size]; Marshal.Copy(address, raw, 0, raw.Length); }
                finally { GlobalUnlock(handle); }
                break;
            }
        }
        finally { CloseClipboard(); }
        if (raw == null) throw new IOException(request switch
        {
            ClipboardRequest.Text => "Copy a file path first.",
            ClipboardRequest.Image => "No clipboard image. Copy a screenshot or use F7 for a file.",
            _ => "No image or text on the clipboard."
        });
        return selected switch
        {
            CF_UNICODETEXT => new(Text: DecodeText(raw)),
            dib or dibV5 => new(EditorImage.DecodeDib(raw)),
            _ => new(EditorImage.Decode(raw))
        };
#endif
    }

    // CF_UNICODETEXT is NUL terminated; the global allocation may include unused bytes.
    internal static string DecodeText(ReadOnlySpan<byte> bytes)
    {
        int end = 0;
        while (end + 1 < bytes.Length && (bytes[end] != 0 || bytes[end + 1] != 0)) end += 2;
        return System.Text.Encoding.Unicode.GetString(bytes[..end]);
    }
}
#endif
