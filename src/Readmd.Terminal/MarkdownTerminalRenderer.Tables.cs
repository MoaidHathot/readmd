using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Readmd.Terminal;

public sealed partial class MarkdownTerminalRenderer
{
    /// <summary>&gt; 0 while a pipe/grid table's cells are being converted (code spans un-escape "\|").</summary>
    private int _tableDepth;

    private void RenderTable(Table table, int indent)
    {
        _tableDepth++;
        try { RenderTableCore(table, indent); }
        finally { _tableDepth--; }
    }

    private void RenderTableCore(Table table, int indent)
    {
        EnsureBlankBefore();

        // Column alignment metadata (left/center/right) from the table definition.
        var aligns = new List<TableColumnAlign?>();
        foreach (var def in table.ColumnDefinitions) aligns.Add(def.Alignment);

        // Collect styled spans per row/column.
        var styleRows = new List<List<List<StyledSpan>>>();
        var headerRows = new List<bool>();
        var sourceRows = ReaderStyle ? new List<int>() : null;
        foreach (var rowObj in table)
        {
            if (rowObj is not TableRow row) continue;
            var styled = new List<List<StyledSpan>>();
            foreach (var cellObj in row)
            {
                if (cellObj is not TableCell cell) continue;
                styled.Add(CellToSpans(cell));
                // Grid tables may span columns: repeat an empty cell so column indices stay aligned.
                for (int s = 1; s < Math.Max(1, cell.ColumnSpan); s++) styled.Add([]);
            }
            styleRows.Add(styled);
            headerRows.Add(row.IsHeader);
            sourceRows?.Add(row.Line + 1);
        }
        if (styleRows.Count == 0) return;
        EmitTable(styleRows, headerRows, aligns, indent, sourceRows);
    }

    /// <summary>
    /// Lays out a table (from Markdown or HTML) as a box-drawn grid: columns shrink (widest first)
    /// and cells wrap to fit the width. When even the minimum grid cannot fit — many columns on a
    /// narrow terminal — it falls back to a <em>stacked</em> layout, one "header: value" card per
    /// row, so nothing is clipped off the right edge.
    /// </summary>
    internal void EmitTable(List<List<List<StyledSpan>>> styleRows, List<bool> headerRows, List<TableColumnAlign?> aligns, int indent, List<int>? sourceRows = null)
    {
        int colCount = styleRows.Max(r => r.Count);
        if (colCount == 0) return;
#if MASRAH
        if (ReaderStyle)
        {
            EmitReaderTable(styleRows, headerRows, aligns, indent, sourceRows: sourceRows);
            AddBlank();
            return;
        }
#endif
        var widths = new int[colCount];
        foreach (var r in styleRows)
            for (int c = 0; c < r.Count; c++)
                widths[c] = Math.Max(widths[c], CellWidth(r[c]));

        // Fit to the terminal: shrink the widest columns first (so narrow columns stay intact),
        // then content that still overflows a column wraps onto extra lines instead of truncating.
        int budget = _width - indent - (colCount * 3) - 1;
        if (budget < colCount) budget = colCount;
        int sum = widths.Sum();
        while (sum > budget)
        {
            int widest = 0;
            for (int c = 1; c < colCount; c++) if (widths[c] > widths[widest]) widest = c;
            if (widths[widest] <= 3) break;          // can't shrink further sensibly
            widths[widest]--; sum--;
        }

        // Still too wide for the grid (3 cells per column + borders)? Stack instead of clipping.
        if (sum + colCount * 3 + 1 > _width - indent)
        {
            EmitStackedTable(styleRows, headerRows, indent);
            return;
        }

        string pad = new(' ', indent);
        EmitBorder(pad, widths, Glyphs.BoxTL, Glyphs.BoxTM, Glyphs.BoxTR);
        for (int i = 0; i < styleRows.Count; i++)
        {
            // Pipe tables mark their first row as the header; grid tables flag header rows explicitly
            // (and may have none, in which case every row is body).
            bool header = headerRows[i];
            EmitRowWrapped(pad, widths, styleRows[i], aligns, header);
            bool last = i + 1 >= styleRows.Count;
            if (last) continue;
            // A rule under the header block, and between body rows that contain multi-line content
            // (block cells read badly when rows run together).
            if ((header && !headerRows[i + 1]) || (!header && (HasBlockContent(styleRows[i]) || HasBlockContent(styleRows[i + 1]))))
                EmitBorder(pad, widths, Glyphs.BoxML, Glyphs.BoxMM, Glyphs.BoxMR);
        }
        EmitBorder(pad, widths, Glyphs.BoxBL, Glyphs.BoxBM, Glyphs.BoxBR);
        AddBlank();
    }

    /// <summary>
    /// Narrow-terminal table layout: each body row becomes a card whose lines are
    /// "<c>header:</c> value" (or "<c>#n:</c> value" without headers), separated by a rule.
    /// </summary>
    private void EmitStackedTable(List<List<List<StyledSpan>>> styleRows, List<bool> headerRows, int indent)
    {
        int colCount = styleRows.Max(r => r.Count);
        var header = headerRows.Contains(true) ? styleRows[headerRows.IndexOf(true)] : null;
        var labels = new List<string>();
        for (int c = 0; c < colCount; c++)
        {
            string label = header is not null && c < header.Count ? string.Concat(header[c].Select(s => s.Text)).Replace("\n", " ").Trim() : "";
            if (label.Length == 0) label = $"#{c + 1}";
            labels.Add(label);
        }
        int labelWidth = Math.Min(Math.Max(4, labels.Max(TextWidth.Of)), Math.Max(8, (_width - indent) / 3));

        string pad = new(' ', indent);
        var rule = new DisplayLine();
        rule.Spans.Add(new StyledSpan(pad + new string(Glyphs.Rule, Math.Max(8, _width - indent - 1)), Theme.Rule));
        _lines.Add(rule);
        for (int i = 0; i < styleRows.Count; i++)
        {
            if (headerRows[i]) continue;
            var row = styleRows[i];
            for (int c = 0; c < colCount; c++)
            {
                var cell = c < row.Count ? row[c] : [];
                if (cell.Count == 0 || cell.All(s => string.IsNullOrWhiteSpace(s.Text))) continue;
                var label = TextWidth.TrimToWidth(labels[c], labelWidth);
                // The "label │ " is a hanging gutter: wrapped values align under the first line's value.
                EmitWrapped(new List<StyledSpan>(cell), indent + labelWidth + 3, gutterColor: Theme.Heading,
                    gutter: label.PadRight(labelWidth) + " " + Glyphs.BoxV + " ", repeatGutter: false);
            }
            var sep = new DisplayLine();
            sep.Spans.Add(new StyledSpan(pad + new string(Glyphs.Rule, Math.Max(8, _width - indent - 1)), Theme.Rule));
            _lines.Add(sep);
        }
        AddBlank();
    }

    // Multi-line cells (block content) read better with a rule between rows.
    private static bool HasBlockContent(List<List<StyledSpan>> row) =>
        row.Any(cell => cell.Any(s => s.Text == "\n"));

    /// <summary>
    /// Flattens a table cell's blocks into styled spans. Grid-table cells can hold block content
    /// (several paragraphs, lists, code): paragraphs are separated by a hard break, list items get
    /// their bullet, and code keeps its lines — so nothing silently disappears.
    /// </summary>
    private List<StyledSpan> CellToSpans(TableCell cell)
    {
        var spans = new List<StyledSpan>();
        void Sep() { if (spans.Count > 0 && spans[^1].Text != "\n") spans.Add(new StyledSpan("\n")); }
        void Walk(Block block, string prefix)
        {
            switch (block)
            {
                case ListBlock list:
                {
                    int n = list.IsOrdered && int.TryParse(list.OrderedStart, out var s) ? s : 1;
                    foreach (var item in list.OfType<ListItemBlock>())
                    {
                        Sep();
                        spans.Add(new StyledSpan(prefix + (list.IsOrdered ? $"{n++}. " : Glyphs.Bullet1), Theme.Accent));
                        bool first = true;
                        foreach (var child in item)
                        {
                            if (!first) Sep();
                            if (child is LeafBlock leaf && leaf.Inline is not null)
                                spans.AddRange(InlineToSpans(leaf.Inline, Theme.Text));
                            else Walk(child, prefix + "  ");
                            first = false;
                        }
                    }
                    break;
                }
                case CodeBlock code:
                    foreach (var line in code.Lines.ToString().TrimEnd('\n').Split('\n'))
                    {
                        Sep();
                        spans.Add(new StyledSpan(prefix + line, Theme.Code));
                    }
                    break;
                case LeafBlock leaf when leaf.Inline is not null:
                    Sep();
                    if (prefix.Length > 0) spans.Add(new StyledSpan(prefix));
                    spans.AddRange(InlineToSpans(leaf.Inline, Theme.Text));
                    break;
                case ContainerBlock container:
                    foreach (var child in container) Walk(child, prefix);
                    break;
            }
        }
        foreach (var block in cell) Walk(block, "");
        // A cell with a single paragraph has no leading separator; strip one if a block was first.
        if (spans.Count > 0 && spans[0].Text == "\n") spans.RemoveAt(0);
        return spans;
    }

    private void EmitBorder(string pad, int[] widths, char left, char mid, char right)
    {
        var line = new DisplayLine();
        var sb = new System.Text.StringBuilder();
        sb.Append(pad).Append(left);
        for (int c = 0; c < widths.Length; c++)
        {
            sb.Append(new string(Glyphs.BoxH, widths[c] + 2));
            sb.Append(c == widths.Length - 1 ? right : mid);
        }
        line.Spans.Add(new StyledSpan(sb.ToString(), Theme.Rule));
        _lines.Add(line);
    }

    /// <summary>Emits one logical table row, wrapping each cell to its column width across as many
    /// visual lines as the tallest cell needs, honoring per-column alignment.</summary>
    private void EmitRowWrapped(string pad, int[] widths, List<List<StyledSpan>> cells,
        List<TableColumnAlign?> aligns, bool header)
    {
        // Wrap each cell into lines of styled segments.
        var wrappedCells = new List<List<List<StyledSpan>>>();
        int maxLines = 1;
        for (int c = 0; c < widths.Length; c++)
        {
            var spans = c < cells.Count ? cells[c] : [];
            if (header) spans = spans.Select(s => s with { Style = s.Style | CellStyle.Bold, Color = Theme.Heading }).ToList();
            var wrapped = WrapSpans(spans, widths[c]);
            if (wrapped.Count == 0) wrapped.Add([]);
            wrappedCells.Add(wrapped);
            maxLines = Math.Max(maxLines, wrapped.Count);
        }

        for (int lineIdx = 0; lineIdx < maxLines; lineIdx++)
        {
            var line = new DisplayLine();
            line.Spans.Add(new StyledSpan(pad + Glyphs.BoxV + " ", Theme.Rule));
            for (int c = 0; c < widths.Length; c++)
            {
                var cellLines = wrappedCells[c];
                var segs = lineIdx < cellLines.Count ? cellLines[lineIdx] : [];
                int contentW = segs.Sum(s => DisplayWidth(s.Text));
                int free = Math.Max(0, widths[c] - contentW);

                var align = c < aligns.Count ? aligns[c] : null;
                int leftPad = align switch
                {
                    TableColumnAlign.Right => free,
                    TableColumnAlign.Center => free / 2,
                    _ => 0,
                };
                int rightPad = free - leftPad;

                if (leftPad > 0) line.Spans.Add(new StyledSpan(new string(' ', leftPad)));
                line.Spans.AddRange(segs);
                if (rightPad > 0) line.Spans.Add(new StyledSpan(new string(' ', rightPad)));
                // No trailing space after the last column's rule (keeps the row exactly as wide as
                // the border rows and avoids a stray cell when copying).
                line.Spans.Add(new StyledSpan(c == widths.Length - 1 ? " " + Glyphs.BoxV : " " + Glyphs.BoxV + " ", Theme.Rule));
            }
            _lines.Add(line);
        }
    }

    /// <summary>Greedy word-wraps a list of styled spans to a target display width, preserving styles.</summary>
    private static List<List<StyledSpan>> WrapSpans(List<StyledSpan> spans, int width)
    {
        var lines = new List<List<StyledSpan>>();
        var current = new List<StyledSpan>();
        int curW = 0;

        void Flush() { if (current.Count > 0) { lines.Add(current); current = []; curW = 0; } }

        foreach (var span in spans)
        {
            // A hard break (block separator inside a cell) always starts a new visual line.
            if (span.Text == "\n")
            {
                if (current.Count == 0) lines.Add([]); else Flush();
                continue;
            }
            // Split each span into word/space tokens so we can wrap at boundaries but keep style.
            foreach (var token in TokenizeKeepSpaces(span.Text))
            {
                int tw = DisplayWidth(token);
                bool isSpace = token.Length > 0 && char.IsWhiteSpace(token[0]);

                if (tw > width)
                {
                    // A single token longer than the column: hard-break it across lines.
                    Flush();
                    foreach (var chunk in HardChunks(token, width))
                    {
                        lines.Add([span with { Text = chunk }]);
                    }
                    // last chunk becomes the new current line
                    if (lines.Count > 0) { current = lines[^1]; curW = DisplayWidth(string.Concat(current.Select(s => s.Text))); lines.RemoveAt(lines.Count - 1); }
                    continue;
                }

                if (curW + tw > width)
                {
                    if (isSpace) continue;        // don't carry a leading space to the next line
                    Flush();
                }
                if (curW == 0 && isSpace) continue; // skip leading space at line start
                current.Add(span with { Text = token });
                curW += tw;
            }
        }
        Flush();
        return lines;
    }

    private static IEnumerable<string> TokenizeKeepSpaces(string s)
    {
        int i = 0;
        while (i < s.Length)
        {
            bool space = char.IsWhiteSpace(s[i]);
            int j = i;
            while (j < s.Length && char.IsWhiteSpace(s[j]) == space) j++;
            yield return s[i..j];
            i = j;
        }
    }

    private static IEnumerable<string> HardChunks(string s, int width)
    {
        // Break a long token at grapheme boundaries so we never split an emoji/combining sequence,
        // and so each chunk is at most `width` display columns.
        var sb = new System.Text.StringBuilder();
        int w = 0;
        foreach (var g in TextWidth.Graphemes(s))
        {
            int gw = TextWidth.ElementWidth(g);
            if (w + gw > width && sb.Length > 0)
            {
                yield return sb.ToString();
                sb.Clear();
                w = 0;
            }
            sb.Append(g);
            w += gw;
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    /// <summary>Natural width of a cell: the widest of its hard-break-separated lines.</summary>
    private static int CellWidth(List<StyledSpan> spans)
    {
        int best = 0, cur = 0;
        foreach (var s in spans)
        {
            if (s.Text == "\n") { best = Math.Max(best, cur); cur = 0; continue; }
            cur += DisplayWidth(s.Text);
        }
        return Math.Max(best, cur);
    }

    /// <summary>Terminal display width (East-Asian wide / emoji = 2, combining marks = 0).</summary>
    private static int DisplayWidth(string s) => TextWidth.Of(s);
}
