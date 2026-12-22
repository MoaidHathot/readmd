#if MASRAH
using Readmd.Diagrams;
using Readmd.Terminal;
using Readmd.Web;
using SkiaSharp;

namespace Readmd.Tests;

public class MasrahReaderTests
{
    private static TerminalViewer Reader(string text, int width = 120, int height = 40, GraphicsMode mode = GraphicsMode.None) =>
        TerminalViewer.CreateHeadless(text, width, height, options: new TerminalViewerOptions
        {
            UseMasrah = true, GraphicsMode = mode, FilePath = "capture.md", RememberPosition = false,
            SynchronousHighlighting = true, AllowNetwork = false, SolidBackground = true
        });

    [Fact]
    public void ComposedRowCacheRejectsReplacedSpansSelectionAndTerminalPaperChanges()
    {
        var view = Reader("paragraph\n\nsecond line", 60, 12);
        view.Frame();
        Assert.Empty(view.Frame());
        var first = view.AllLines[0];
        first.ReplaceSpans([new StyledSpan("paragraph", Rgb.FromHex("#123456"), CellStyle.Italic)]);
        Assert.Contains("38;2;18;52;86", view.Frame());
        Assert.Empty(view.Frame());
        view.SelectionBegin(0, 0); view.SelectionExtend(0, 4);
        Assert.Contains("48;2;38;79;120", view.Frame());
        view.Press("esc");
        Assert.Contains("38;2;18;52;86", view.Frame());
        view.Press(":set space bg=terminal enter");
        Assert.Contains("\e[49m", view.Frame());
        Assert.Empty(view.Frame());
    }

    [Fact]
    public void StandaloneHalfBlocksUseTextEvenWhenTheScreenIsClipped()
    {
        var screen = new MasrahScreen(30, 8);
        screen.Configure(TerminalTheme.Dark, GraphicsMode.HalfBlock, 10, 20, true);
        screen.BeginFrame();
        screen.DrawImage(new Masrah.RgbImage(10, 10, new byte[300]), new Masrah.Rect(2, -1, 10, 5), 7);
        screen.Flush();
        Assert.Contains('▀', screen.CaptureBuffer);
        Assert.DoesNotContain("\eP", screen.CaptureBuffer);
        Assert.Equal(0, screen.Stats.ImagesSent);
    }

    [Fact]
    public void SearchWritesADeltaAndClearRestoresSelectableDocumentAndLinks()
    {
        var v = Reader("Masrah is a .NET 10 library for interactive terminal applications, procedural graphics and animation.\n\n~~obsolete~~ [link](https://example.org)");
        var initial = v.Frame();
        Assert.Contains("\e[9m", initial);
        Assert.Contains("\e]8;;https://example.org", initial);
        Assert.Empty(v.Frame());
        v.Press("/terminal");
        Assert.Equal(1, v.SearchHitCount);
        var hit = v.Frame();
        Assert.Contains("terminal", hit);
        Assert.DoesNotContain("procedural", hit);
        Assert.DoesNotContain("\e[2J", hit);
        v.Press("esc f");
        Assert.True(v.InHintMode);
        v.Press("esc ?");
        Assert.True(v.InHelpMode);
        v.Press("esc");
        Assert.Contains(v.FrameText(), l => l.Contains("obsolete"));
    }

    [Theory]
    [InlineData(120, true)]
    [InlineData(40, false)]
    public void TableCellsRetainImagesAtTheirOwnCoordinates(int columns, bool sideBySide)
    {
        const string gallery = "| [One](one.md) | Two |\n| --- | --- |\n| [![Sky](one.png)](sky.md) | ![Sea](two.png) |";
        var v = Reader(gallery, columns, mode: GraphicsMode.Sixel);
        var rows = v.AllLines.Where(l => l.Media?.Any(m => m.Top == 0) == true).ToList();
        Assert.Equal(sideBySide ? 1 : 2, rows.Count);
        var items = rows.SelectMany(r => r.Media!).ToList();
        Assert.Equal(2, items.Count);
        Assert.NotNull(items[0].Link);
        Assert.Null(items[1].Link);
        Assert.DoesNotContain(v.AllLines, l => l.PlainText.Contains(".png"));
        Assert.All(items, item => Assert.True(item.Left + item.Width <= columns));
        v.Press("f");
        Assert.Equal(2, v.Hints.Count);
    }

    [Fact]
    public void HtmlAndBadgeLinksSurviveProjectionAndNarrowReflow()
    {
        var v = Reader("<table><tr><td><a href=\"a.md\"><img alt=\"logo\" src=\"logo.png\"></a></td></tr></table>\n\n[![CI](status.svg)](ci.md) [![Docs](docs.svg)](docs.md)", mode: GraphicsMode.Kitty);
        v.Resize(44, 32);
        var media = v.VisibleLines.Where(l => l.Media != null).SelectMany(l => l.Media!).Where(i => i.Top == 0).ToArray();
        Assert.Equal(3, media.Length);
        Assert.Equal(3, media.Select(i => i.Link).Distinct().Count());
        Assert.All(media, entry => Assert.NotNull(entry.Link));
    }

    [Fact]
    public void CodeCanExpandPanWrapAndCloseWithoutLosingReadingPosition()
    {
        var v = Reader("```text title=\"example.txt\"\n" + new string('a', 100) + "ending\n```", 45, 12);
        var row = v.FrameText()[0];
        Assert.Contains("Copy", row);
        Assert.Contains("example.txt", row);
        v.Press(new KeyEvent(KeyKind.MouseClick, MouseCol: row.IndexOf("Expand", StringComparison.Ordinal)));
        Assert.Contains(v.FrameText(), r => r.Contains("w wrap off"));
        v.Press("w");
        Assert.Contains(v.FrameText(), r => r.Contains("ending"));
        v.Press("esc");
        Assert.Contains("Expand", v.FrameText()[0]);
        Assert.Equal(0, v.Scroll);
    }

    [Fact]
    public void ArabicLinkMovesWithItsTargetAndLogicalSearchStillFindsIt()
    {
        var v = Reader("Try [مرحبا](https://example.org) here.", 80, 18);
        var first = v.FrameText()[0];
        var row = v.AllLines[0];
        int start = first.IndexOf("Try ", StringComparison.Ordinal);
        Assert.True(start >= 0);
        v.Press(new KeyEvent(KeyKind.MouseMove, MouseCol: start + row.VisualColumn(4)));
        Assert.Contains(v.FrameText(), r => r.Contains("https://example.org"));
        v.Press("/"); v.Type("مرحبا");
        Assert.Equal(1, v.SearchHitCount);
        Assert.Equal(4, row.LogicalColumn(row.VisualColumn(4)));
        Assert.Contains("مرحبا", row.PlainText);
    }

    [Fact]
    public void PointerAndFootnotesUseTheActualContentOffset()
    {
        var v = Reader("See [docs](https://example.org), or notes[^a].\n\n[^a]: A short footnote.");
        var first = v.FrameText()[0];
        v.Press(new KeyEvent(KeyKind.MouseMove, MouseCol: first.IndexOf("docs", StringComparison.Ordinal)));
        Assert.Contains(v.FrameText(), r => r.Contains("https://example.org"));
        v.Press(new KeyEvent(KeyKind.MouseClick, MouseCol: first.IndexOf('¹')));
        Assert.Contains(v.FrameText(), r => r.Contains("Footnote 1"));
        v.Press("esc");
        Assert.DoesNotContain(v.FrameText(), r => r.Contains("Footnote 1"));
    }

    [Fact]
    public void SourceAndTabularInspectionStayAttachedToDocument()
    {
        var v = Reader("| Caption | Value |\n| --- | --- |\n| one | two |\n\n## After this table");
        v.Press("V");
        Assert.Contains(v.FrameText(), line => line.Contains("| Caption | Value |"));
        v.Press("E");
        var expanded = v.FrameText();
        Assert.Contains(expanded, line => line.Contains("Table"));
        Assert.Contains(expanded, line => line.Contains("one") && line.Contains("two"));
        v.Press("esc V");
        Assert.DoesNotContain(v.FrameText(), line => line.Contains("| Caption | Value |"));
    }

    [Fact]
    public void AllInteractiveSamplesRenderNarrowWideAndAfterThemeAndGraphicsChanges()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Readmd.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        foreach (var name in new[] { "README.md", "samples/demo.md", "samples/diagrams.md", "samples/slides.md" })
        {
            var text = File.ReadAllText(Path.Combine(root.FullName, name));
            var v = Reader(text);
            foreach (var w in new[] { 40, 80, 132 })
            {
                v.Resize(w, 22);
                v.Press("gg");
                Assert.Contains(v.FrameText(), l => !string.IsNullOrWhiteSpace(l));
                v.Press("G");
                Assert.DoesNotContain('\uFFFD', v.Frame());
            }
            v.Press(":theme space light enter");
            v.Frame();
            Assert.Equal(1, v.ParseCount);
        }
    }

    [Fact]
    public void TitleHasStaticNativePlacementAndFallsBackDuringSearch()
    {
        var v = Reader("# Terminal\n\nBody", mode: GraphicsMode.Sixel);
        Assert.Contains("\eP0;1;0q", v.Frame());
        Assert.Empty(v.Frame());
        v.Press("/Terminal");
        Assert.Contains("Terminal", v.Frame());
        v.Press("esc");
        Assert.Contains("\eP0;1;0q", v.Frame());
    }

    [SkippableFact]
    public async Task InstalledBrowserTypesetsDisplayMathLocallyAndRejectsInvalidInput()
    {
        Skip.IfNot(TerminalMath.Available, "No local Playwright runtime");
        await using var renderer = new TerminalMath();
        var bytes = await renderer.RenderAsync(@"\frac{a}{b}=\sqrt{2}", "#ffffff");
        Assert.True(bytes != null, renderer.LastError);
        using var bitmap = SKBitmap.Decode(bytes);
        Assert.True(bitmap.Width > 50 && bitmap.Height > 30);
        Assert.Null(await renderer.RenderAsync(@"\frac{", "#ffffff"));
    }
}
#endif
