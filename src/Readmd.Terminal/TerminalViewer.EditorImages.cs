#if MASRAH
using System.Runtime.InteropServices;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Masrah;
using Readmd.Core;

namespace Readmd.Terminal;

public sealed partial class TerminalViewer
{
    // Own the bytes for the life of this draft, including entries the user might redo.
    // No clipboard access on launch, normal text paste, or a background preview.
    private readonly Dictionary<string, DiagramResult> _draftImages = new(StringComparer.Ordinal);
    private CommandLineEdit? _imagePath;
    internal Func<ClipboardRequest, EditorPaste> ReadClipboard { get; set; } = Clipboard.ReadForEditor;

    private static bool IsPasteKey(KeyEvent key) => key is
        { Kind: KeyKind.Char, Ctrl: true, Alt: false, Shift: false, Char: 'v' or 'V' };

    private void PasteClipboard(ClipboardRequest request)
    {
        try
        {
            var paste = ReadClipboard(request);
            if (paste.Image != null && request != ClipboardRequest.Text) InsertImage(paste.Image, "Pasted image");
            else if (paste.Text is { Length: > 0 } text && request != ClipboardRequest.Image)
                EditorKey(new KeyEvent(KeyKind.Paste, Text: text));
        }
        catch (Exception e) when (IsImportFailure(e)) { _editorMessage = "Paste: " + e.Message; }
    }

    private static bool IsImportFailure(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or ExternalException or OperationCanceledException or FormatException;

    private void ImagePathKey(KeyEvent key)
    {
        var prompt = _imagePath!;
        _editorMessage = null;
        if (IsPasteKey(key)) { PasteClipboard(ClipboardRequest.Text); return; }
        if (key.Kind == KeyKind.Escape || key is { Ctrl: true, Char: 'c' }) { _imagePath = null; return; }
        if (key.Kind == KeyKind.Enter)
        {
            _imagePath = null;
            var name = prompt.Text.Trim();
            if (name.Length >= 2 && name[0] is '"' or '\'' && name[^1] == name[0]) name = name[1..^1];
            if (name.Length > 0)
            {
                try { InsertImage(ImportImage(name), Path.GetFileNameWithoutExtension(name)); }
                catch (Exception e) when (IsImportFailure(e)) { _editorMessage = "Image: " + e.Message; }
            }
            return;
        }
        if (key.Kind == KeyKind.Paste && key.Text?.Length > 32768) return;
        prompt.Handle(key);
    }

    private EditorImage ImportImage(string name)
    {
        // Only an explicitly chosen local raster file. No URLs, UNC shares, devices,
        // or shell commands. Relative paths start beside the edited document.
        if (name.Contains("://", StringComparison.Ordinal) || name.StartsWith("//", StringComparison.Ordinal) || name.StartsWith(@"\\", StringComparison.Ordinal))
            throw new IOException("Choose a local image file.");
        var path = Path.GetFullPath(name, Path.GetDirectoryName(_currentPath)!);
        if (OperatingSystem.IsWindows() && (path.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Network))
            throw new IOException("Choose a local image file.");
        if (Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpeg" or ".jpg" or ".webp" or ".bmp"))
            throw new IOException("Choose a PNG, JPEG, WebP or BMP image.");
        var info = new FileInfo(path);
        if (!info.Exists || (info.Attributes & (FileAttributes.Device | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("Choose an existing local image file.");
        if (info.Length is 0 or > EditorImage.MaxEncoded) throw new IOException("Empty or oversized file (32 MiB maximum).");
        using var file = info.OpenRead();
        var bytes = new byte[(int)info.Length];
        file.ReadExactly(bytes);
        return EditorImage.Decode(bytes);
    }

    private void InsertImage(EditorImage image, string label)
    {
        if (_draftImages.Count >= 64 || _draftImages.Values.Sum(r => r.Png!.LongLength) + image.Png.Length > 64L * 1024 * 1024)
            throw new IOException("Save or close the draft before adding more images.");
        string url = "assets/image-" + Guid.NewGuid().ToString("N")[..12] + ".png";
        string key = MarkdownTerminalRenderer.ImageKey(url);
        var editor = _editor!;
        if (editor.Selection is { Length: > 0 and <= 100 } selected && !selected.Contains('\n')) label = selected;
        label = new string(label.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '.').ToArray()).Trim();
        if (label.Length == 0) label = "Image";
        if (!editor.Handle(new PasteInput($"![{label}]({url})"))) throw new IOException("Document size limit reached.");
        _draftImages[url] = _diagramResults[key] = new(key, DiagramStatus.Ready, image.Png, null, image.Width, image.Height, null);
        _editorMessage = $"Image staged · {image.Width}×{image.Height} · Ctrl+S saves PNG in assets/";
        _previewAt = 0;
        RefreshDraft(force: true);
    }

    private int SaveWithImages(string draft)
    {
        var file = _editFile!;
        if (_draftImages.Count == 0) { file.Save(draft); return 0; }
        // Check actual Markdown image destinations, not text fragments in comments/code.
        RefreshDraft(force: true);
        var snapshot = _snapshot;
        if (snapshot?.Markdown != draft || snapshot.Path != _currentPath) throw new IOException("Could not verify the draft's images.");
        var used = new HashSet<string>(StringComparer.Ordinal);
        lock (snapshot)
        {
            foreach (var link in snapshot.Ast.Descendants<LinkInline>())
            {
                if (!link.IsImage || link.Url is not { } url) continue;
                if (url.StartsWith("./", StringComparison.Ordinal)) url = url[2..];
                if (_draftImages.ContainsKey(url)) used.Add(url);
            }
        }
        if (used.Count == 0) { file.Save(draft); return 0; }
        if (!file.IsCurrent()) throw new IOException("File changed on disk. Reload before saving.");
        var folder = new DirectoryInfo(Path.Combine(Path.GetDirectoryName(_currentPath)!, "assets"));
        bool create = !folder.Exists;
        var written = new List<string>();
        bool madeFolder = false;
        try
        {
            if (create)
            {
                if (folder.LinkTarget != null) throw new IOException("Cannot save images through a symbolic link.");
                folder.Create();
                madeFolder = true;
            }
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            foreach (string url in used)
            {
                folder.Refresh();
                if (!folder.Exists || (folder.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Cannot save images through a symbolic link.");
                // Only generated names from the staging dictionary can reach this point.
                var destination = Path.Combine(folder.FullName, Path.GetFileName(url));
                using var output = new FileStream(destination, options);
                written.Add(destination);
                output.Write(_draftImages[url].Png!);
                output.Flush(flushToDisk: true);
            }
            file.Save(draft); // revalidates the document and atomically replaces it last
        }
        catch
        {
            folder.Refresh();
            if (folder.Exists && (folder.Attributes & FileAttributes.ReparsePoint) == 0)
            {
                foreach (string path in written)
                    try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                if (madeFolder)
                    try { folder.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            throw;
        }
        foreach (string url in used) _draftImages.Remove(url);
        return used.Count;
    }

    private void DiscardDraftImages()
    {
        foreach (var image in _draftImages.Values)
        {
            _diagramResults.Remove(image.Key);
            _lastKnownRows.Remove(image.Key);
            InvalidateMedia(image.Key);
        }
        _draftImages.Clear();
        _imagePath = null;
    }
}
#endif
