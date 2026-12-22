#if MASRAH
using System.Buffers.Binary;
using System.Text.RegularExpressions;
using Readmd.Terminal;
using SkiaSharp;

namespace Readmd.Tests;

public sealed class LiveEditorTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("readmd-live-");
    private string FileName => Path.Combine(dir.FullName, "sample.md");
    private const string Original = "# Old title\r\n\r\nOriginal paragraph.\r\n";
    private TerminalViewer Open(int width = 120, string? remote = null, GraphicsMode graphics = GraphicsMode.None)
    {
        File.WriteAllText(FileName, Original);
        return TerminalViewer.CreateHeadless(Original, width, 24, options: new TerminalViewerOptions
        {
            FilePath = FileName, Root = dir.FullName, UseMasrah = true, GraphicsMode = graphics,
            DisplayName = remote, SynchronousHighlighting = true, AllowNetwork = false, RememberPosition = false
        }, path: FileName);
    }

    [Fact]
    public void LiveEditKeepsShortcutsLiteralAndWritesOnlyOnSave()
    {
        var view = Open();
        view.Press("V");
        Assert.Contains(view.FrameText(), line => line.Contains("# Old title"));
        view.Press("i end ctrl+w");
        view.Type("**q:V**");
        var first = view.FrameText();
        Assert.Contains(first, line => line.Contains("Old q:V") && line.Contains("# Old **q:V**"));
        Assert.True(view.IsRunning);
        Assert.Equal(Original, File.ReadAllText(FileName));
        view.Press("ctrl+s");
        Assert.Equal(Original.Replace("title", "**q:V**"), File.ReadAllText(FileName));
        Assert.False(view.Editor!.Modified);
        view.Press("esc");
        Assert.Null(view.Editor);
        Assert.Contains(view.FrameText(), line => line.Contains("# Old **q:V**"));
    }

    [Fact]
    public void UndoRedoResizeAndDiscardNeverSilentlySave()
    {
        var view = Open(48);
        view.RunCommand("edit");
        view.Press("ctrl+a");
        view.Press(new KeyEvent(KeyKind.Paste, Text: "# Unsaved\n\n- [x] done"));
        Assert.Contains(view.FrameText(), line => line.Contains("# Unsaved"));
        view.Press("ctrl+z"); Assert.False(view.Editor!.Modified);
        view.Press("ctrl+y ctrl+p");
        Assert.Contains(view.FrameText(), line => line.Contains("☑"));
        view.Resize(120, 30);
        view.Press("ctrl+p esc");
        Assert.Contains(view.FrameText(), line => line.Contains("Unsaved changes"));
        view.Press("esc"); Assert.True(view.Editor.Modified);
        view.Press("esc d"); Assert.Null(view.Editor);
        Assert.Equal(Original, File.ReadAllText(FileName));
        Assert.Contains(view.FrameText(), line => line.Contains("Old title"));
    }

    [Fact]
    public void ExternalChangeCannotReplaceTheDraftOrBeOverwrittenByIt()
    {
        var view = Open();
        view.Press("i end"); view.Type(" draft");
        view.LoadMarkdown(FileName, "background update", false);
        File.WriteAllText(FileName, "other editor");
        view.Press("ctrl+s");
        Assert.True(view.Editor!.Modified);
        Assert.Contains("draft", view.Editor.Text);
        Assert.Contains(view.FrameText(), line => line.Contains("Save failed"));
        view.Press("esc s");
        Assert.True(view.Editor.Modified);
        view.Press("esc d");
        Assert.Equal("other editor", File.ReadAllText(FileName));
        Assert.Contains(view.FrameText(), line => line.Contains("other editor"));
    }

    [Fact]
    public void RemoteCacheDocumentsStayReadOnly()
    {
        var view = Open(remote: "https://example.test/document.md");
        view.Press("i");
        Assert.Null(view.Editor);
        Assert.Contains("local Markdown", view.StatusMessage);
    }

    private string Assets => Path.Combine(dir.FullName, "assets");
    private static readonly KeyEvent F6 = new(KeyKind.Function, Number: 6);
    private static readonly KeyEvent F7 = new(KeyKind.Function, Number: 7);
    private static EditorImage Picture()
    {
        using var bitmap = new SKBitmap(1200, 900);
        bitmap.Erase(SKColors.Turquoise);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return EditorImage.Decode(png.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClipboardIsExplicitAndPastesAsOneReversibleEditWithAnOfflinePreview(bool ctrlV)
    {
        var view = Open(graphics: GraphicsMode.HalfBlock);
        int reads = 0;
        view.ReadClipboard = request =>
        {
            Assert.Equal(ctrlV ? ClipboardRequest.ImageOrText : ClipboardRequest.Image, request);
            reads++;
            return new(Picture());
        };
        view.Press("i ctrl+a");
        view.Press(new KeyEvent(KeyKind.Paste, Text: "Ocean"));
        view.Press("ctrl+a");
        Assert.Equal(0, reads);
        view.Press(ctrlV ? Assert.Single(KeyReader.ParsePortableForTest([0x16])) : F6);
        Assert.Equal(1, reads);
        var link = view.Editor!.Text;
        Assert.Matches(@"^!\[Ocean\]\(assets/image-[0-9a-f]+\.png\)$", link);
        Assert.Contains(view.FrameText(), row => row.Contains('▀'));
        Assert.Equal(7, view.VisibleLines.Count(l => l.ImageRowOffset > 0));
        var layout = view.AllLines;
        view.Press(new KeyEvent(KeyKind.MouseScrollUp, Ctrl: true, MouseRow: 3, MouseCol: 15) { WheelSteps = 6 });
        Assert.Equal(14, view.VisibleLines.Count(l => l.ImageRowOffset > 0));
        Assert.Same(layout, view.AllLines);
        view.Press(new KeyEvent(KeyKind.MouseScrollDown, Ctrl: true, MouseRow: 3, MouseCol: 15) { WheelSteps = 6 });
        Assert.Equal(7, view.VisibleLines.Count(l => l.ImageRowOffset > 0));
        Assert.Equal(Original, File.ReadAllText(FileName));
        Assert.False(Directory.Exists(Assets));
        view.Press("ctrl+z ctrl+s");
        Assert.Equal("Ocean", File.ReadAllText(FileName));
        Assert.False(Directory.Exists(Assets));
        view.Press("ctrl+y ctrl+s");
        Assert.Equal(link, File.ReadAllText(FileName));
        var file = Assert.Single(Directory.GetFiles(Assets));
        Assert.Contains("(assets/" + Path.GetFileName(file) + ")", link);
        using var image = SKBitmap.Decode(file);
        Assert.Equal(SKColors.Turquoise, image.GetPixel(200, 500));
        view.Press("ctrl+s");
        Assert.Single(Directory.GetFiles(Assets));
        Assert.Equal(1, reads);
    }

    [SkippableFact]
    public void HostedWindowsClipboard()
    {
        // The CI workflow supplies a known bitmap and text in a private hosted VM.
        // Never access a developer's clipboard as part of an ordinary test run.
        Skip.IfNot(Environment.GetEnvironmentVariable("READMD_CLIPBOARD_FIXTURE") == "hosted-windows", "Needs a disposable clipboard fixture");
        Assert.True(OperatingSystem.IsWindows());
        Assert.Equal("github-hosted", Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT"));
        var view = Open();
        view.Press("i ctrl+a ctrl+v");
        Assert.StartsWith("![Pasted image](assets/", view.Editor!.Text);
        view.Press("ctrl+z ctrl+a");
        view.Press(F6);
        view.Press("ctrl+s");
        using var bitmap = SKBitmap.Decode(Assert.Single(Directory.GetFiles(Assets)));
        Assert.Equal((73, 41), (bitmap.Width, bitmap.Height));
        Assert.Equal(SKColors.Turquoise, bitmap.GetPixel(32, 16));
        view.Press(F7);
        view.Press("ctrl+v");
        Assert.Contains(view.FrameText(), row => row.Contains("Image path: fixture.png"));
    }

    [Fact]
    public void ForwardedCtrlVAcceptsUnicodeTextButTerminalPasteNeverReadsTheClipboard()
    {
        var view = Open();
        var requests = new List<ClipboardRequest>();
        var text = Clipboard.DecodeText(System.Text.Encoding.Unicode.GetBytes("First\r\nمرحبا 👋\0unused"));
        view.ReadClipboard = request => { requests.Add(request); return new(Text: text); };
        view.Press("i ctrl+a ctrl+v");
        Assert.Equal("First\nمرحبا 👋", view.Editor!.Text);
        view.Press("ctrl+z");
        Assert.False(view.Editor.Modified);
        view.Press("ctrl+a");
        view.Press(KeyReader.ParsePortableForTest("\e[200~ctrl+v\e[201~"u8.ToArray()).ToArray());
        Assert.Equal("ctrl+v", view.Editor.Text);
        view.Press("ctrl+p ctrl+v esc");
        Assert.Equal([ClipboardRequest.ImageOrText], requests);
        view.Press(F7);
        view.Press("ctrl+v");
        Assert.Contains(view.FrameText(), r => r.Contains("Image path: First"));
        Assert.Equal(ClipboardRequest.Text, requests.Last());
        Assert.Equal("ctrl+v", view.Editor.Text);
        Assert.False(Directory.Exists(Assets));
    }

    [Fact]
    public void EditorAdvertisesFallbacksWhenOpenedAndAfterResizing()
    {
        var view = Open(120);
        view.Press("i");
        var bar = view.FrameText().Last();
        Assert.Contains("F7", bar);
        Assert.Contains("save", bar);
        if (OperatingSystem.IsWindows()) { Assert.Contains("Ctrl+V", bar); Assert.Contains("F6 image", bar); }
        view.Resize(48, 20);
        Assert.Contains("F7", view.FrameText().Last());
        Assert.Contains("F6 image", TerminalViewer.EditorHints(24, true));
        Assert.DoesNotContain("F6", TerminalViewer.EditorHints(128, false));
    }

    [Fact]
    public void ImageFilePromptUsesTheDocumentDirectoryAndDiscardLeavesNoFiles()
    {
        const string name = "ocean view.png";
        File.WriteAllBytes(Path.Combine(dir.FullName, name), Picture().Png);
        var view = Open(64);
        view.Press("i ctrl+a");
        view.Press(F7);
        view.Type("other.png");
        view.Press("esc");
        Assert.False(view.Editor!.Modified);
        view.Press(F7, new KeyEvent(KeyKind.Paste, Text: $"\"{name}\""), new KeyEvent(KeyKind.Enter));
        Assert.StartsWith("![ocean view](assets/", view.Editor.Text);
        view.Press("esc d");
        Assert.Null(view.Editor);
        Assert.Equal(Original, File.ReadAllText(FileName));
        Assert.False(Directory.Exists(Assets));
    }

    [Fact]
    public void InvalidImportsAndUnsavedChangesToTheDiskFileCannotCreateAnAsset()
    {
        var view = Open();
        view.ReadClipboard = _ => new(EditorImage.Decode([1, 2, 3, 4]));
        view.Press("i");
        view.Press(F6);
        Assert.False(view.Editor!.Modified);
        Assert.Contains(view.FrameText(), row => row.Contains("Paste:"));
        view.Press(F7, new KeyEvent(KeyKind.Paste, Text: "https://example.test/picture.png"), new KeyEvent(KeyKind.Enter));
        Assert.False(view.Editor.Modified);
        Assert.Contains(view.FrameText(), row => row.Contains("local image file"));
        view.ReadClipboard = _ => new(Picture());
        view.Press(F6);
        File.WriteAllText(FileName, "Changed elsewhere");
        view.Press("ctrl+s");
        Assert.True(view.Editor.Modified);
        Assert.Contains(view.FrameText(), row => row.Contains("Save failed"));
        Assert.Equal("Changed elsewhere", File.ReadAllText(FileName));
        Assert.False(Directory.Exists(Assets));
    }

    [Fact]
    public void SaveRollsBackOnlyTheNewAssetsWhenAFileAlreadyExistsAndCanRetry()
    {
        var view = Open();
        view.ReadClipboard = _ => new(Picture());
        view.Press("i ctrl+a");
        view.Press(F6);
        view.Press("enter enter");
        view.Press(F6);
        var paths = Regex.Matches(view.Editor!.Text, @"assets/image-[\da-f]+\.png").Select(m => Path.Combine(dir.FullName, m.Value)).ToArray();
        Assert.Equal(2, paths.Length);
        Directory.CreateDirectory(Assets);
        File.WriteAllText(paths[1], "occupied");
        view.Press("ctrl+s");
        Assert.True(view.Editor.Modified);
        Assert.Equal(Original, File.ReadAllText(FileName));
        Assert.False(File.Exists(paths[0]));
        Assert.Equal("occupied", File.ReadAllText(paths[1]));
        File.Delete(paths[1]);
        view.Press("ctrl+s");
        Assert.False(view.Editor.Modified);
        Assert.All(paths, p => Assert.True(File.Exists(p)));
    }

    [Fact]
    public void RemovedImageDestinationsInLiteralCodeAreNotSaved()
    {
        var view = Open();
        view.ReadClipboard = _ => new(Picture());
        view.Press("i ctrl+a");
        view.Press(F6);
        string link = view.Editor!.Text;
        view.Press("ctrl+a");
        view.Press(new KeyEvent(KeyKind.Paste, Text: "`" + link + "`"));
        view.Press("ctrl+s");
        Assert.Equal("`" + link + "`", File.ReadAllText(FileName));
        Assert.False(Directory.Exists(Assets));
    }

    [SkippableFact]
    public void SaveRejectsRedirectedAssetsDirectory()
    {
        var view = Open();
        view.ReadClipboard = _ => new(Picture());
        var target = dir.CreateSubdirectory("unrelated");
        try { Directory.CreateSymbolicLink(Assets, target.FullName); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        { Skip.If(true, "Cannot create a directory symlink on this host"); }
        view.Press("i ctrl+a");
        view.Press(F6);
        view.Press("ctrl+s");
        Assert.Contains(view.FrameText(), row => row.Contains("symbolic link"));
        Assert.Equal(Original, File.ReadAllText(FileName));
        Assert.Empty(target.GetFiles());
    }

    [Fact]
    public void ClipboardDibHandlesPaddedBottomUpAndTopDownWithExplicitAlpha()
    {
        var dib = new byte[48];
        static void Put(byte[] bytes, int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), value);
        Put(dib, 0, 40); Put(dib, 4, 1); Put(dib, 8, 2);
        dib[12] = 1; dib[14] = 24; dib[40] = 255; dib[46] = 255;
        using var rgb = SKBitmap.Decode(EditorImage.DecodeDib(dib).Png);
        Assert.Equal(SKColors.Red, rgb.GetPixel(0, 0));
        Assert.Equal(SKColors.Blue, rgb.GetPixel(0, 1));
        dib[14] = 32; // BI_RGB: zero padding must not erase the entire screenshot.
        using var xrgb = SKBitmap.Decode(EditorImage.DecodeDib(dib).Png);
        Assert.Equal(SKColors.Red, xrgb.GetPixel(0, 0));
        Assert.Throws<InvalidDataException>(() => EditorImage.DecodeDib(dib.AsSpan(0, 47)));
        Put(dib, 4, int.MaxValue);
        Assert.Throws<InvalidDataException>(() => EditorImage.DecodeDib(dib));
        var v5 = new byte[132];
        Put(v5, 0, 124); Put(v5, 4, 1); Put(v5, 8, -2); v5[12] = 1; v5[14] = 32;
        Put(v5, 16, 3); Put(v5, 40, 0xff0000); Put(v5, 44, 0xff00); Put(v5, 48, 0xff); Put(v5, 52, unchecked((int)0xff000000));
        v5[124] = 255; v5[127] = 128; v5[130] = 255; v5[131] = 255;
        using var rgba = SKBitmap.Decode(EditorImage.DecodeDib(v5).Png);
        Assert.Equal(new SKColor(0, 0, 255, 128), rgba.GetPixel(0, 0));
        Assert.Equal(SKColors.Red, rgba.GetPixel(0, 1));
    }

    public void Dispose() => dir.Delete(true);
}
#endif
