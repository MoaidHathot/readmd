using Readmd.Terminal;

namespace Readmd.Tests;

public class CommandEditingTests
{
    [Fact]
    public void EditInTheMiddleAndReplaceAWholeWord()
    {
        var v = TerminalViewer.CreateHeadless("article");
        v.Press(":"); v.Type("theeme light"); v.Press("home right right delete");
        Assert.Equal("theme light", v.CommandText);
        v.Press("end ctrl+left ctrl+delete");
        Assert.Equal("theme ", v.CommandText);
        v.Type("dark"); v.Press("ctrl+w");
        v.Type("light"); v.Press("enter");
        Assert.Contains("light", v.StatusMessage);
    }

    [Fact]
    public void CaretAndSelectionKeepTextElementsAtomicAndLongLinesScroll()
    {
        var v = TerminalViewer.CreateHeadless("x", 22, 8);
        v.Press(":"); v.Type("edit abc👩‍💻界e\u0301.txt");
        v.Press("end ctrl+left right right right delete shift+right shift+right backspace");
        Assert.Equal("edit abc.txt", v.CommandText);
        v.Press("ctrl+a");
        v.Press(new KeyEvent(KeyKind.Paste, Text: "edit " + new string('x', 70) + "tail\nquit"));
        Assert.Contains("tail", v.FrameText()[^1]);
        v.Press("home ctrl+right ctrl+k");
        Assert.Equal("edit", v.CommandText);
    }

    [Fact]
    public void SuggestionsFollowTokenAndRetainSuffixAndHistoryDraft()
    {
        var v = TerminalViewer.CreateHeadless("abc");
        v.Press(":"); v.Type("th light"); v.Press("home right right tab");
        Assert.Equal("theme light", v.CommandText);
        v.Press("enter :"); v.Type("set gra"); v.Press("tab");
        Assert.Equal("set graphics=", v.CommandText);
        v.Type("ki"); Assert.Contains(v.FrameText(), line => line.Contains("kitty"));
        v.Press("down tab"); Assert.Equal("set graphics=kitty", v.CommandText);
        v.Press("ctrl+p"); Assert.Equal("theme light", v.CommandText);
        v.Press("ctrl+n"); Assert.Equal("set graphics=kitty", v.CommandText);
        v.Press("ctrl+u"); Assert.Empty(v.CommandText);
    }
}
