using Readmd.Core;
using Readmd.Terminal;

namespace Readmd.Tests;

public class ReadingWidthTests
{
    [Theory]
    [InlineData("auto", 261)]
    [InlineData("full", 269)]
    [InlineData("0", 269)]
    [InlineData("200", 200)]
    [InlineData("90%", 242)]
    [InlineData("100%", 269)]
    [InlineData("1%", 20)]
    public void WidthResolvesAgainstAvailablePane(string spec, int expected)
    {
        Assert.True(ReadingWidth.TryParse(spec, out var size));
        Assert.Equal(expected, size.Resolve(269));
        Assert.InRange(size.Resolve(10), 1, 10);
    }

    [Fact]
    public void ConfigKeepsExplicitZeroAndPercentageAcrossLayers()
    {
        var user = ReadmdConfig.Parse("""{"maxWidth": 140,"maxImageRows":32}""");
        var project = ReadmdConfig.Parse("""{"maxWidth":"85%"}""");
        Assert.Equal(140, user.MaxWidth);
        var merged = user.MergedWith(project);
        Assert.Equal(170, merged.PageWidth!.Value.Resolve(200));
        Assert.Equal(32, merged.MaxImageRows);
        Assert.Equal(200, merged.MergedWith(new ReadmdConfig { MaxWidth = 0 }).PageWidth!.Value.Resolve(200));
        Assert.Equal(141, user.PageWidth!.Value.PrintWidth(null));
        Assert.Equal(80, user.PageWidth.Value.PrintWidth(80));
    }

    [Theory]
    [InlineData("0%")]
    [InlineData("101%")]
    [InlineData("19")]
    [InlineData("-1")]
    [InlineData("giant")]
    public void InvalidWidthsAreRejectedByBothConfigAndCommands(string invalid)
    {
        Assert.False(ReadingWidth.TryParse(invalid, out _));
        Assert.Contains(ConfigValidator.ValidateJson($$"""{"maxWidth":"{{invalid}}"}"""), i => i.Path == "maxWidth");
        var v = TerminalViewer.CreateHeadless("text", 140);
        v.RunCommand("width " + invalid);
        Assert.Equal(139, v.ContentWidth);
    }

    [Fact]
    public void LiveWidthSurvivesSidebarAndResizeAndIgnoresUnchangedMeasurement()
    {
        var v = TerminalViewer.CreateHeadless("# Title\n\nA paragraph", 270, 70);
        v.RunCommand("width 160");
        var rows = v.AllLines;
        v.Resize(275, 72);
        Assert.Same(rows, v.AllLines);
        Assert.Equal(57, v.ContentOffset);
        v.RunCommand("set width=90%");
        v.Press("T");
        Assert.Equal(214, v.ContentWidth);
        Assert.Equal(48, v.ContentOffset);
        v.Press("w");
        Assert.Equal(238, v.ContentWidth);
        v.Press("w");
        Assert.Equal(214, v.ContentWidth);
        v.RunCommand("width reset");
        Assert.Equal(238, v.ContentWidth);
        Assert.Equal(1, v.ParseCount);
    }

#if MASRAH
    [Fact]
    public void SourcePaneWrapsWideGraphemesAndKeepsClickMappingToTableAndFenceLines()
    {
        var code = new string('x', 32) + "👩‍💻code-end";
        var text = $"# Title\n\n```text\nfirst\n{code}\n```\n\n| Heading | Value |\n|---|---|\n| Label | 1234 |\n\n" + new string('y', 1500);
        var v = TerminalViewer.CreateHeadless(text, 80, 15, options: new() { UseMasrah = true, FilePath = "x.md", GraphicsMode = GraphicsMode.None });
        v.Press("V");
        var source = v.FrameText().Select(s => s[39..]).ToList();
        int part = source.FindIndex(s => s.Contains("👩‍💻code-end"));
        Assert.True(part > 4);
        v.Press(new KeyEvent(KeyKind.MouseClick, MouseRow: part, MouseCol: 52));
        Assert.Equal(5, v.VisibleLines[v.Scroll].SourceLine);
        var lines = v.FrameText();
        int table = lines.FindIndex(l => l.Contains("| Label | 1234 |"));
        Assert.True(table >= 0);
        v.Press(new KeyEvent(KeyKind.MouseClick, MouseRow: table, MouseCol: 52));
        Assert.Equal(10, v.VisibleLines[v.Scroll].SourceLine);
        Assert.Contains("Label", v.VisibleLines[v.Scroll].PlainText);
    }

    [Fact]
    public void AWidthChangeKeepsTheWordAtTheTopOfALongParagraphVisible()
    {
        var v = TerminalViewer.CreateHeadless(string.Join(' ', Enumerable.Range(0, 400).Select(i => $"word{i:000}")), 60, 12,
            options: new() { FilePath = "text.md", UseMasrah = true, GraphicsMode = GraphicsMode.None });
        v.Press("10j");
        var word = v.VisibleLines[v.Scroll].PlainText.Split(' ')[0];
        v.Resize(124, 12);
        Assert.Contains(word, v.VisibleLines[v.Scroll].PlainText);
    }

    [Fact]
    public void DividerDragAndScrollbarUsePaneCoordinatesAndDeferReflowUntilRelease()
    {
        var view = TerminalViewer.CreateHeadless(string.Concat(Enumerable.Range(1, 250).Select(i => $"Paragraph {i}\n\n")),
            270, 70, options: new() { FilePath = "wide.md", UseMasrah = true, GraphicsMode = GraphicsMode.None });
        var status = view.FrameText().Last(s => s.Contains("w width"));
        view.Press(new KeyEvent(KeyKind.MouseClick, MouseRow: 69, MouseCol: status.IndexOf("w width", StringComparison.Ordinal)));
        Assert.Equal(100, view.ContentWidth);
        view.Press("w V");
        var rows = view.AllLines;
        int bar = view.FrameText()[0].IndexOf('│');
        Assert.InRange(bar, 155, 165);
        view.Press(new KeyEvent(KeyKind.MouseClick, MouseCol: bar), new KeyEvent(KeyKind.MouseDrag, MouseCol: 110));
        Assert.Same(rows, view.AllLines);
        view.Press(new KeyEvent(KeyKind.MouseDragEnd, MouseCol: 110));
        Assert.Equal(106, view.ContentWidth);
        Assert.Equal(110, view.FrameText()[0].IndexOf('│'));
        view.Press(new KeyEvent(KeyKind.MouseClick, MouseRow: 68, MouseCol: 269));
        Assert.Contains(view.FrameText(), row => row.Contains("Paragraph 250"));
        view.Press(new KeyEvent(KeyKind.MouseDragEnd, MouseRow: 0, MouseCol: 269));
        Assert.Equal(0, view.Scroll);
        Assert.Equal(1, view.ParseCount);
    }

    [Fact]
    public void UnrelatedMatchesDoNotRetireTheNativeHeading()
    {
        var v = TerminalViewer.CreateHeadless("# Heading\n\nA sentence", 120, 32,
            options: new() { FilePath = "read.md", UseMasrah = true, GraphicsMode = GraphicsMode.Sixel });
        Assert.Contains("\eP0;1;0q", v.Frame());
        v.Press("/sentence");
        var searching = v.Frame();
        Assert.DoesNotContain("Heading", searching);
        v.Press("esc");
        Assert.DoesNotContain("\eP0;1;0q", v.Frame());
    }

    [Fact]
    public void UltrawideImagesUseHeightAndTheSamePlateStaysInViewOnReflow()
    {
        var gallery = "| Field | Sea |\n|---|---|\n| ![Forest](a.png) | ![Waves](b.png) |\n";
        var v = TerminalViewer.CreateHeadless("# Gallery\n\n" + gallery + "\n" + string.Concat(Enumerable.Repeat("After.\n\n", 80)), 270, 70,
            options: new() { FilePath = "wide.md", UseMasrah = true, GraphicsMode = GraphicsMode.Sixel, AllowNetwork = false });
        Assert.Equal(261, v.ContentWidth);
        Assert.Equal(4, v.ContentOffset);
        var first = v.VisibleLines.First(l => l.Media != null).Media!;
        Assert.All(first, p => { Assert.True(p.Width >= 128); Assert.Equal(18, p.Height); });
        v.Press("12j");
        var before = v.VisibleLines[v.Scroll].Media![0];
        v.RunCommand("width 100");
        var after = v.VisibleLines[v.Scroll].Media![0];
        Assert.Equal(before.Key, after.Key);
        Assert.InRange(Math.Abs((double)before.Top / before.Height - (double)after.Top / after.Height), 0, .05);
        v.RunCommand("width 0");
        Assert.Equal(269, v.ContentWidth);
        v.RunCommand("image-rows 12");
        Assert.Equal(12, v.VisibleLines[v.Scroll].Media![0].Height);
        v.RunCommand("width auto");
        v.Press("V T");
        Assert.Equal(134, v.ContentWidth);
        Assert.Equal(1, v.ParseCount);
    }
#endif
}
