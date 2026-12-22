using Readmd.Terminal;

namespace Readmd.Tests;

public class DocumentFlowTests
{
    [Fact]
    public void StaleWindowReportsCannotEnlargeImagesAfterResize()
    {
        KeyReader.ResetGeometry();
        try
        {
            KeyReader.TryParseReport("[4;760;1080t");
            Assert.Equal((9, 19), KeyReader.Geometry(120, 40));
            KeyReader.ResetGeometry();
            Assert.Null(KeyReader.Geometry(48, 28));
            KeyReader.TryParseReport("[4;760;1080t");
            KeyReader.TryParseReport("[6;19;9t");
            Assert.Equal((9, 19), KeyReader.Geometry(48, 28));
            Assert.Equal((9.0, 19.0), KeyReader.PixelPitch(48, 28, 9, 19));
            KeyReader.TryParseReport("[4;532;450t");
            Assert.Equal((9.375, 19.0), KeyReader.PixelPitch(48, 28, 9, 19));
        }
        finally { KeyReader.ResetGeometry(); }
    }

    [Fact]
    public void ReflowPreservesSelectedParagraphAndBothPartsOfOneSearchHit()
    {
        const string text = "Masrah is a .NET 10 library for interactive terminal applications, procedural graphics and animation.";
        var view = TerminalViewer.CreateHeadless(text, 50, 20);
        view.SelectionBegin(0, 0);
        view.SelectionExtend(2, 20);
        Assert.Equal(text, view.SelectedText());
        view.Resize(80, 20);
        Assert.Equal(text, view.SelectedText());
        view.Press("esc /"); view.Type("interactive terminal");
        Assert.Equal(1, view.SearchHitCount);
        view.Resize(50, 20);
        Assert.Equal(1, view.SearchHitCount);
        Assert.Equal(2, view.Frame().Split("48;2;187;128;9m").Length - 1);
        Assert.Equal(1, view.ParseCount);
        view.LoadMarkdown(view.CurrentPath, "Other text.", false);
        Assert.Equal(0, view.SearchHitCount);
        Assert.Equal(2, view.ParseCount);
    }

    [Fact]
    public void NeverJoinHardBreaksOrNeighboursAndSkipContinuationGutters()
    {
        var v = TerminalViewer.CreateHeadless("- one two three four **five** six 日本語 seven\n- eight\n\nseven  \neight", 21, 18);
        v.Press("/"); v.Type("four five six 日本語");
        Assert.Equal(1, v.SearchHitCount);
        v.Press("esc /"); v.Type("seven eight");
        Assert.Equal(0, v.SearchHitCount);
    }

    [Fact]
    public void LongImageCaptionWrapsBeforeItsSingleAnchorAndKeepsEveryLink()
    {
        var view = TerminalViewer.CreateHeadless("[![An illustrated image with a very long caption and a 日本語 label](art.png)](page.md)", 28, 16);
        var anchor = Assert.Single(view.AllLines, row => row.DiagramKey != null);
        Assert.Same(view.AllLines[^1], anchor);
        Assert.True(view.AllLines.Count >= 3);
        Assert.All(view.AllLines, row =>
        {
            Assert.InRange(TextWidth.Of(row.PlainText), 0, 27);
            Assert.Equal(anchor.BlockId, row.BlockId);
            Assert.Contains(row.Spans, s => s.LinkId == 0);
        });
    }

    [Fact]
    public void RegexBoundariesInsideAnAstralScalarCannotBreakRendering()
    {
        var v = TerminalViewer.CreateHeadless("🚀 日本語 launch");
        v.Press("/.");
        v.Press("ctrl+r");
        Assert.Contains("🚀", v.Frame());
    }

    [Fact]
    public void WrappedLinksRetainTheirTargetAndLongWordsDoNotGainSpaces()
    {
        const string label = "abcdefghijklmnopqrstuvwxyz0123456789";
        var v = TerminalViewer.CreateHeadless($"[{label}](https://example.org)", 21, 10);
        v.Press("/"); v.Type("qrstuvwxyz");
        Assert.Equal(1, v.SearchHitCount);
        Assert.Contains("https://example.org", v.Frame());
        v.SelectionBegin(0, 0); v.SelectionExtend(1, 16);
        Assert.Equal(label, v.SelectedText());
    }
}
