using System.Text;

namespace Readmd.Terminal;

public sealed partial class TerminalViewer
{
    private readonly record struct Fragment(DisplayLine Line, int Start, int Length);
    private readonly record struct Flow(string Text, Fragment[] Parts);
    private readonly record struct Highlight(int Col, int End, int Hit);
    private List<Flow>? _flows;

    // Text anchors cannot distinguish two blank rows in the same plate. Anchor reflow to
    // the particular occurrence of the leftmost visible picture, at the same relative height.
    private readonly record struct MediaAnchor(string Key, int Occurrence, double Fraction, int ScreenRow, bool Standalone);
    private MediaAnchor? CaptureMediaAnchor(int row = 0, int? column = null)
    {
        int index = _scroll + row;
        if ((uint)index >= _lines.Count) return null;
        var line = _lines[index];
        if (line.ImageRowOffset > 0 && AnchorForRow(index)?.DiagramKey is { } key)
        {
            int same = 0;
            for (int i = 0; i < index - line.ImageRowOffset; i++) if (_lines[i].DiagramKey == key) same++;
            return new(key, same, (line.ImageRowOffset - .5) / Math.Max(1, line.DiagramRows), row, true);
        }
        if (line.Media is not { Count: > 0 } items) return null;
        var cell = column.HasValue ? items.FirstOrDefault(m => column >= m.Left && column < m.Left + m.Width) : items[0];
        if (cell.Height <= 0) return null;
        int occurrence = 0;
        for (int i = 0; i < index + cell.Top; i++)
            if (_lines[i].Media is { } media)
                foreach (var item in media) if (item.Top == 0 && item.Key == cell.Key) occurrence++;
        foreach (var item in items) if (item.Left < cell.Left && item.Key == cell.Key) occurrence++;
        return new(cell.Key, occurrence, (.5 - cell.Top) / cell.Height, row, false);
    }

    private void RestoreMediaAnchor(MediaAnchor anchor)
    {
        int skip = anchor.Occurrence;
        for (int i = 0; i < _lines.Count; i++)
        {
            if (anchor.Standalone)
            {
                if (_lines[i].DiagramKey == anchor.Key && skip-- == 0 && _diagramResults.TryGetValue(anchor.Key, out var image))
                {
                    int rows = DiagramRows(image);
                    ScrollTo(i + 1 + Math.Clamp((int)(anchor.Fraction * rows), 0, rows - 1) - anchor.ScreenRow);
                    return;
                }
                continue;
            }
            if (_lines[i].Media is not { } row) continue;
            foreach (var item in row)
                if (item.Top == 0 && item.Key == anchor.Key && skip-- == 0)
                {
                    ScrollTo(i + Math.Clamp((int)(anchor.Fraction * item.Height), 0, item.Height - 1) - anchor.ScreenRow);
                    return;
                }
        }
    }

    // Materialize on first search/selection. A hard break or a different list item starts a
    // new flow. Folding doesn't alter the searchable document.
    private List<Flow> Flows()
    {
        if (_flows != null) return _flows;
        var result = new List<Flow>();
        var parts = new List<Fragment>();
        var text = new StringBuilder();
        for (int i = 0; i < _allLines.Count;)
        {
            parts.Clear(); text.Clear();
            do
            {
                var line = _allLines[i++];
                var raw = line.PlainText;
                int length = raw.Length - line.ContinuationPrefix - line.TrailingDecoration;
                text.Append(line.JoinBefore);
                parts.Add(new(line, text.Length, length));
                text.Append(raw, line.ContinuationPrefix, length);
            } while (i < _allLines.Count && _allLines[i].JoinBefore != null);
            if (text.Length > 0) result.Add(new(text.ToString(), parts.ToArray()));
        }
        return _flows = result;
    }

    private void AddHit(Flow flow, int start, int length)
    {
        int hit = _searchHits.Count;
        int lo = 0, hi = flow.Parts.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            var f = flow.Parts[mid];
            if (f.Start + f.Length <= start) lo = mid + 1; else hi = mid;
        }
        for (int i = lo; i < flow.Parts.Length; i++)
        {
            var f = flow.Parts[i];
            if (f.Start >= start + length) break;
            int left = Math.Max(start, f.Start), right = Math.Min(start + length, f.Start + f.Length);
            if (right <= left) continue;
            string row = f.Line.PlainText;
            int offset = f.Line.ContinuationPrefix + left - f.Start;
            int col = TextWidth.OfPrefix(row, offset);
            int end = TextWidth.OfPrefix(row, offset + right - left);
            if (hit == _searchHits.Count) _searchHits.Add(f.Line);
            if (!_hitLines.TryGetValue(f.Line, out var marks)) _hitLines.Add(f.Line, marks = []);
            marks.Add(new(col, Math.Max(col + 1, end), hit));
        }
    }

    // Text and occurrence disambiguate identical paragraphs even when a table or heading
    // above the selection changes its row count.
    private readonly record struct TextPoint(string Text, int Occurrence, int Offset);
    private TextPoint? CapturePoint((int Line, int Col) point)
    {
        if ((uint)point.Line >= _lines.Count) return null;
        var line = _lines[point.Line];
        var flows = Flows();
        for (int i = 0; i < flows.Count; i++)
        {
            var flow = flows[i];
            foreach (var f in flow.Parts)
            {
                if (f.Line != line) continue;
                int occurrence = 0;
                for (int j = 0; j < i; j++) if (flows[j].Text == flow.Text) occurrence++;
                int col = TextWidth.CharIndexAtColumn(line.PlainText, point.Col);
                return new(flow.Text, occurrence, f.Start + Math.Clamp(col - line.ContinuationPrefix, 0, f.Length));
            }
        }
        return null;
    }

    private (int Line, int Col)? RestorePoint(TextPoint point)
    {
        int n = point.Occurrence;
        foreach (var flow in Flows())
        {
            if (flow.Text != point.Text || n-- > 0) continue;
            foreach (var part in flow.Parts)
            {
                if (part.Start + part.Length < point.Offset) continue;
                int line = VisibleIndexOf(part.Line);
                int offset = part.Line.ContinuationPrefix + Math.Max(0, point.Offset - part.Start);
                return line < 0 ? null : (line, TextWidth.OfPrefix(part.Line.PlainText, offset));
            }
        }
        return null;
    }
}
