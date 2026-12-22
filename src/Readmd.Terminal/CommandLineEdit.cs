using System.Globalization;

namespace Readmd.Terminal;

/// <summary>One line of editable text. Offsets refer to complete text elements, never
/// terminal columns. The same input model is available in the classic and Masrah builds.</summary>
internal sealed class CommandLineEdit
{
    private int anchor;
    private int[] stops = [0];
    private char high;
    public string Text { get; private set; } = "";
    public int Caret { get; private set; }
    public int Left => Math.Min(anchor, Caret);
    public int Right => Math.Max(anchor, Caret);

    public void Set(string text, int? at = null)
    {
        high = default;
        Text = text;
        stops = [.. StringInfo.ParseCombiningCharacters(text), text.Length];
        Move(at ?? text.Length);
    }

    public void Move(int at, bool extend = false)
    {
        int index = Array.BinarySearch(stops, Math.Clamp(at, 0, Text.Length));
        Caret = stops[index < 0 ? ~index : index];
        if (!extend) anchor = Caret;
    }

    public void Replace(int from, int to, string insert) =>
        Set(string.Concat(Text.AsSpan(0, from), insert, Text.AsSpan(to)), from + insert.Length);

    private int Step(int direction, bool word)
    {
        int i = Array.BinarySearch(stops, Caret);
        if (!word) return stops[Math.Clamp(i + direction, 0, stops.Length - 1)];
        if (direction < 0)
        {
            while (i > 0 && char.IsWhiteSpace(Text[stops[i - 1]])) i--;
            while (i > 0 && !char.IsWhiteSpace(Text[stops[i - 1]])) i--;
        }
        else
        {
            while (i + 1 < stops.Length && char.IsWhiteSpace(Text[stops[i]])) i++;
            while (i + 1 < stops.Length && !char.IsWhiteSpace(Text[stops[i]])) i++;
        }
        return stops[i];
    }

    public void Handle(KeyEvent key)
    {
        void Delete(int to) => Replace(Left != Right ? Left : Math.Min(Caret, to), Right != Left ? Right : Math.Max(Caret, to), "");
        void Arrow(int direction, bool word)
        {
            if (!key.Shift && Left != Right) Move(direction < 0 ? Left : Right);
            else Move(Step(direction, word), key.Shift);
        }
        var pending = high;
        high = default;
        switch (key.Kind)
        {
            case KeyKind.Home: Move(0, key.Shift); return;
            case KeyKind.End: Move(Text.Length, key.Shift); return;
            case KeyKind.Left: Arrow(-1, key.Ctrl || key.Alt); return;
            case KeyKind.Right: Arrow(1, key.Ctrl || key.Alt); return;
            case KeyKind.Delete: Delete(Step(1, key.Ctrl || key.Alt)); return;
            case KeyKind.Backspace: Delete(Step(-1, key.Ctrl || key.Alt)); return;
            case KeyKind.Paste when key.Text != null:
                var first = key.Text.Split(['\r', '\n'], 2)[0].Replace('\t', ' ');
                Replace(Left, Right, new string(first.Where(c => !char.IsControl(c)).ToArray()));
                return;
            case KeyKind.Char when key.Ctrl || key.Alt:
                switch (char.ToLowerInvariant(key.Char))
                {
                    case 'a': anchor = 0; Caret = Text.Length; break;
                    case 'e': Move(Text.Length, key.Shift); break;
                    case 'b': Arrow(-1, key.Alt); break;
                    case 'f': Arrow(1, key.Alt); break;
                    case 'd': Delete(Step(1, key.Alt)); break;
                    case 'w': Delete(Step(-1, true)); break;
                    case 'u': Delete(0); break;
                    case 'k': Delete(Text.Length); break;
                }
                return;
            case KeyKind.Char when !char.IsControl(key.Char):
                if (key.Text is { Length: > 0 } full) Replace(Left, Right, full);
                else if (char.IsHighSurrogate(key.Char)) high = key.Char;
                else if (!char.IsLowSurrogate(key.Char)) Replace(Left, Right, key.Char.ToString());
                else if (pending != 0) Replace(Left, Right, new string([pending, key.Char]));
                return;
        }
    }

    // Leave room for the glyph under the block cursor (or one trailing blank).
    public int VisibleStart(int columns)
    {
        int i = Array.BinarySearch(stops, Caret);
        columns -= i + 1 == stops.Length ? 1 : Math.Max(1, TextWidth.ElementWidth(Text[stops[i]..stops[i + 1]]));
        while (i > 0 && (columns -= TextWidth.ElementWidth(Text[stops[i - 1]..stops[i]])) >= 0) i--;
        return stops[i];
    }
}
