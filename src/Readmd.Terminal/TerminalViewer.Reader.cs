namespace Readmd.Terminal;

public sealed partial class TerminalViewer
{
    private BlockInfo? _expanded;
    private int _codeX, _codeY;
    private bool _codeWrap;
    private int _codeWidth;
    private List<List<StyledSpan>>? _codeLines;
    private bool _sourcePane;
#if MASRAH
    private Masrah.Markdown.SourceWindow? _sourceLines;
#endif
    private int[] _sourceMap = [];
    private int _hoverLink = -1;
    private TerminalLink? _preview;
    private int? _sourceColumns;
    private bool _draggingSource;
    private int? _scrollGrab;
    private int _widthButton = -1, _widthButtonEnd;
    private int SourceWidth
    {
        get
        {
            int room = _screen.Width - SidebarWidth;
            if (!_sourcePane || _slideMode || room < 74) return 0;
            int preferred = _sourceColumns ?? Math.Min(room / 2, Math.Max(74, room * 2 / 5));
            return Math.Clamp(preferred, 24, room - 33);
        }
    }

    private (int Top, int Length) ScrollThumb(int height)
    {
        int length = Math.Max(1, (int)Math.Round((double)height * height / _lines.Count));
        int range = Math.Max(1, _lines.Count - height);
        return ((int)Math.Round((double)Math.Min(_scroll, range) * (height - length) / range), length);
    }

    // Dragging the source separator previews its size in the footer. Reflow once, on release,
    // so dragging across a large illustrated article cannot enqueue hundreds of resizes.
    private bool DragReader(KeyEvent key)
    {
        if (key.Kind is not (KeyKind.MouseDrag or KeyKind.MouseDragEnd)) return false;
        if (_draggingSource)
        {
            int room = _screen.Width - SidebarWidth;
            if (room < 74 || SourceWidth == 0) { _draggingSource = false; return true; }
            int cols = Math.Clamp(_screen.Width - 1 - key.MouseCol, 24, room - 33);
            if (key.Kind == KeyKind.MouseDragEnd)
            {
                _draggingSource = false;
                _sourceColumns = cols;
                ReflowForResize();
            }
            SetStatus($"Source: {cols} columns · page: {WidthPolicy.Resolve(room - cols - 1)}", 1.4);
            return true;
        }
        if (_scrollGrab is not { } grab) return false;
        if (key.Kind == KeyKind.MouseDragEnd) _scrollGrab = null;
        ScrollFromPointer(key.MouseRow, grab);
        return true;
    }

    private void ScrollFromPointer(int row, int grab)
    {
        int range = _lines.Count - ViewportHeight;
        if (range <= 0) return;
        int travel = Math.Max(1, ViewportHeight - ScrollThumb(ViewportHeight).Length);
        ScrollTo((int)Math.Round((double)Math.Clamp(row - grab, 0, travel) * range / travel));
    }

    private bool ReaderChromeClick(int row, int col)
    {
        _scrollGrab = null; _draggingSource = false;
        if (row == ViewportHeight && _widthButton >= 0 && col >= _widthButton && col < _widthButtonEnd)
        { ToggleWidth(); return true; }
        if (row < 0 || row >= ViewportHeight) return false;
        if (col == _screen.Width - 1 && _options.Scrollbar && _lines.Count > ViewportHeight)
        {
            var (top, length) = ScrollThumb(ViewportHeight);
            bool inside = row >= top && row < top + length;
            _scrollGrab = inside ? row - top : length / 2;
            if (!inside) ScrollFromPointer(row, _scrollGrab.Value);
            return true;
        }
        if (SourceWidth > 0 && col == _screen.Width - 1 - SourceWidth)
        { _draggingSource = true; return true; }
        return false;
    }

    private void Hover(int row, int col)
    {
        col -= ContentOffset;
        int next = -1;
        if (row >= 0 && row < ViewportHeight && _scroll + row < _lines.Count && col >= 0 && col < ContentWidth)
        {
            var line = _lines[_scroll + row];
            col = line.LogicalColumn(col);
            int x = 0;
            foreach (var span in line.Spans)
            {
                x += TextWidth.Of(span.Text);
                if (col < x) { next = span.LinkId ?? -1; break; }
            }
            if (line.Media != null)
                foreach (var m in line.Media)
                    if (col >= m.Left && col < m.Left + m.Width) next = m.Link ?? -1;
        }
        if (_hoverLink != next) { _hoverLink = next; _dirty = true; }
    }

    private void ToggleSourcePane()
    {
        if (!_sourcePane && _screen.Width - SidebarWidth < 74) { SetStatus("Source preview needs 74 columns"); return; }
        lock (_stateLock)
        {
            _sourcePane = !_sourcePane;
            _sourceMap = [];
            _draggingSource = false;
            ReflowForResize();
        }
        SetStatus(_sourcePane ? "Source  ·  i edit  ·  click a line to jump  ·  drag divider  ·  V close" : "Source closed");
    }

    private void DrawSourcePane()
    {
#if MASRAH
        int w = SourceWidth;
        if (w == 0 || _screen is not MasrahScreen presenter) return;
        int left = _screen.Width - 1 - w;
        var canvas = presenter.Grid;
        var area = new Masrah.Rect(left + 1, 0, w - 1, ViewportHeight);
        var theme = SourceTheme;
        canvas.Fill(left, 0, 1, ViewportHeight, theme.Surface, Glyphs.BoxV, _editor != null ? theme.Primary : theme.Muted);
        if (_editor != null)
        {
            _editor.Draw(canvas, area, theme, Glyphs.Ascii);
            return;
        }
        _sourceLines ??= new(_currentMarkdown, _options.TabSize, TextWidth.ElementWidth);
        if (_sourceMap.Length != ViewportHeight) _sourceMap = new int[ViewportHeight];
        int row = ActiveLineIndex();
        int active = Math.Max(1, AnchorForRow(_scroll)?.SourceLine ?? (row >= 0 ? _lines[row].SourceLine : 1));
        var pieces = _sourceLines.Paint(canvas, area, theme, active, Glyphs.Ascii);
        for (int y = 0; y < ViewportHeight; y++) _sourceMap[y] = y < pieces.Count ? pieces[y].Number : 0;
#endif
    }

    private void DrawFootnote(TerminalLink note)
    {
        var colors = Palette();
        int width = Math.Min(70, _screen.Width - 3);
        var rows = WrapPlain(note.Footnote!, width - 4);
        int height = Math.Min(_screen.Height - 1, rows.Count + 3);
        _scrimBgCache = _theme.Background;
        var card = DrawCard(colors, (_screen.Height - height) / 2, (_screen.Width - width) / 2, width, height);
        string title = $" Footnote {note.Url[4..]}  ·  Enter jump  ·  Esc close";
        _screen.MoveTo(card.Top, card.Left).SetBackground(colors.Panel).SetForeground(colors.Accent).Write(TextWidth.TrimToWidth(title, card.Width));
        for (int i = 0; i < Math.Min(rows.Count, card.Height - 1); i++)
            _screen.MoveTo(card.Top + 1 + i, card.Left + 1).SetForeground(colors.Fg).Write(TextWidth.TrimToWidth(rows[i], card.Width - 2));
        _screen.Reset();
    }

    private bool ReaderClick(DisplayLine line, int col, bool ctrl)
    {
        if (line.Media != null)
        {
            foreach (var cell in line.Media)
            {
                if (col < cell.Left || col >= cell.Left + cell.Width) continue;
                if (cell.Link is int id && (uint)id < _links.Count) FollowLink(_links[id], bypassConfirm: ctrl);
                else if (_diagramResults.TryGetValue(cell.Key, out var image) && image.Status == Readmd.Core.DiagramStatus.Ready)
                    OpenFocusViewForKey(cell.Key);
                else SetStatus(cell.Alt);
                return true;
            }
        }
        if (!_blocks.TryGetValue(line.BlockId, out var block) || block.Kind != BlockKind.Code) return false;
        if (line.CopyColumn is { } copy && col >= copy && col < copy + 7)
        {
            Clipboard.Copy(block.Text ?? "", _screen);
            SetStatus("Copied code"); return true;
        }
        if (line.ExpandColumn is { } expand && col >= expand && col < expand + 8)
        { ExpandCode(block); return true; }
        return false;
    }

    private void ExpandCode(BlockInfo block)
    {
        _expanded = block.Kind == BlockKind.Table ? block with { Text = block.Text ?? BlockText(block), Language = "Table" } : block;
        _codeX = _codeY = 0;
        _codeWrap = false;
        _codeLines = null;
        _dirty = true;
    }

    private void CodeKey(KeyEvent key)
    {
        if (key.Kind == KeyKind.Escape || key.Char == 'q') { _expanded = null; _codeLines = null; }
        else if (key.Char == 'y') Clipboard.Copy(_expanded!.Text ?? "", _screen);
        else if (key.Char == 'w') { _codeWrap = !_codeWrap; _codeLines = null; _codeX = 0; }
        else if (key.Kind == KeyKind.Home) _codeY = _codeX = 0;
        else if (key.Kind == KeyKind.End) _codeY = _codeLines?.Count ?? 0;
        else if (key.Kind == KeyKind.Right && !_codeWrap) _codeX += 6;
        else if (key.Kind == KeyKind.Left) _codeX = Math.Max(0, _codeX - 6);
        else if (key.Kind == KeyKind.PageDown) _codeY += Math.Max(1, ViewportHeight - 2);
        else if (key.Kind == KeyKind.PageUp) _codeY -= Math.Max(1, ViewportHeight - 2);
        else if (key.Kind is KeyKind.Down or KeyKind.MouseScrollDown || key.Char == 'j') _codeY++;
        else if (key.Kind is KeyKind.Up or KeyKind.MouseScrollUp || key.Char == 'k') _codeY--;
        else return;
        _dirty = true;
    }

    private void DrawExpandedCode(BlockInfo block)
    {
        int width = Math.Max(1, _screen.Width - 2);
        int height = Math.Max(1, ViewportHeight - 1);
        if (_codeLines == null || _codeWidth != width)
        {
            _codeWidth = width;
            var original = block.Kind == BlockKind.Table ? ExpandTable(block.Text ?? "") : CodeHighlighter.Highlight(block.Text ?? "", block.Language ?? "", _theme);
            _codeLines = _codeWrap ? original.SelectMany(l => MarkdownTerminalRenderer.WrapCodeSpans(l, width)).ToList() : original;
        }
        _codeY = Math.Clamp(_codeY, 0, Math.Max(0, _codeLines.Count - height));
        if (_codeX > 0) _codeX = Math.Min(_codeX, Math.Max(0, _codeLines.Select(l => l.Sum(s => TextWidth.Of(s.Text))).DefaultIfEmpty().Max() - width));
        _screen.FillBackground(_theme.CodeBackground, _screen.Height, _screen.Width);
        _screen.MoveTo(0, 1).SetForeground(_theme.Heading).SetStyle(CellStyle.Bold).Write(TextWidth.TrimToWidth(block.Language ?? "Code", width));
        for (int y = 0; y < height && _codeY + y < _codeLines.Count; y++)
        {
            int col = 0;
            foreach (var run in _codeLines[_codeY + y])
            {
                int start = col - _codeX;
                col += TextWidth.Of(run.Text);
                if (col <= _codeX) continue;
                if (start >= width) break;
                string text = run.Text;
                if (start < 0)
                {
                    int skip = TextWidth.CharIndexAtColumn(text, -start);
                    if (TextWidth.OfPrefix(text, skip) < -start) skip += System.Globalization.StringInfo.GetNextTextElementLength(text.AsSpan(skip));
                    start += TextWidth.OfPrefix(text, skip);
                    text = text[skip..];
                }
                _screen.MoveTo(y + 1, 1 + start).Reset().SetBackground(_theme.CodeBackground).SetForeground(run.Color ?? _theme.Text)
                    .SetStyle(run.Style).Write(TextWidth.TrimToWidth(text, width - start));
            }
        }
        _screen.MoveTo(ViewportHeight, 1).Reset().SetForeground(_theme.Muted).SetBackground(_theme.CodeBackground)
            .Write(TextWidth.TrimToWidth($"Esc return   y copy   w wrap {(_codeWrap ? "on" : "off")}   arrows pan   {_codeY + 1}/{_codeLines.Count}", width));
        _screen.Reset(); _screen.Flush();
    }

    private List<List<StyledSpan>> ExpandTable(string text)
    {
        var rows = text.Split('\n').Select(row => row.Split('\t')).ToList();
        var widths = new int[rows.Max(r => r.Length)];
        foreach (var row in rows)
            for (int i = 0; i < row.Length; i++) widths[i] = Math.Max(widths[i], TextWidth.Of(row[i]));
        return rows.Select((row, y) => row.Select((s, x) => new StyledSpan(s + new string(' ', widths[x] + 3 - TextWidth.Of(s)),
            y == 0 ? _theme.Heading : _theme.Text, y == 0 ? CellStyle.Bold : CellStyle.None)).ToList()).ToList();
    }

#if MASRAH
    private void DrawTableMedia(MasrahScreen presenter, int height)
    {
        for (int row = 0; row < height && _scroll + row < _lines.Count; row++)
        {
            if (_lines[_scroll + row].Media is not { } cells) continue;
            foreach (var cell in cells)
            {
                if (cell.Top != 0 && row != 0) continue;
                int left = ContentOffset + cell.Left;
                var slot = new Masrah.Rect(left, row + cell.Top, cell.Width, cell.Height);
                _diagramResults.TryGetValue(cell.Key, out var result);
                if (result is not { Status: Readmd.Core.DiagramStatus.Ready, Png: not null })
                {
                    string label = TextWidth.TrimToWidth(cell.Alt, cell.Width);
                    int y = Math.Clamp(slot.Y + slot.Height / 2, 0, height - 1);
                    _screen.MoveTo(y, left + (cell.Width - TextWidth.Of(label)) / 2).SetForeground(_theme.Muted).Write(label).Reset();
                    continue;
                }
                if (DrawAnimation(presenter, result, slot, height)) continue;
                int w = Math.Clamp(cell.Width * _cellWidthPx, 1, 2048);
                int h = Math.Clamp(cell.Height * _cellHeightPx, 1, 2048);
                string key = $"table:{cell.Key}:{w}:{h}";
                if (!_scaledDiagramCache.TryGetValue(key, out var bitmap))
                {
                    double scale = Math.Min((double)w / Math.Max(1, result.PixelWidth), (double)h / Math.Max(1, result.PixelHeight));
                    int contentHeight = Math.Max(1, (int)Math.Round(result.PixelHeight * scale));
                    bitmap = ComposeScaledBitmap(cell.Key, result, Math.Max(1, (int)Math.Round(result.PixelWidth * scale)), contentHeight, contentHeight, true);
                    CacheBitmap(key, bitmap);
                }
                presenter.DrawImage(bitmap, slot, height);
            }
        }
    }
#endif
}
