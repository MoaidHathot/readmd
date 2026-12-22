using System.Runtime.InteropServices;
using System.Text;
using Readmd.Core;
using SkiaSharp;

namespace Readmd.Terminal;

public sealed partial class TerminalViewer
{
    private int ViewportHeight => _screen.Height - 1; // last row is the status bar

    // ---------------- main loop ----------------
    private void RenderLoop()
    {
        // The owner thread handles Ctrl+C too: editing may require an unsaved-changes prompt.
        int interrupted = 0;
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;     // don't hard-kill; let the loop exit and restore the screen
            Interlocked.Exchange(ref interrupted, 1);
        };
        Console.CancelKeyPress += onCancel;
        _screen.OwnerHandlesCancel = true;

        // Note: we deliberately do NOT synchronously query the terminal for its pixel size here.
        // That reply (CSI 4;h;w t) ends in 't' and, if not perfectly drained, could leak in as a
        // keystroke (opening the TOC). The input reader swallows such report sequences instead, and
        // the per-cell size falls back to a sensible estimate (refined on resize).

        // Read keys on a dedicated background thread via the platform key reader (ReadConsoleInput
        // on Windows, Console.ReadKey elsewhere) and hand them to the loop through a queue. This is
        // the reliable path on Windows Terminal and can't go deaf to 'q'.
        var keyQueue = new System.Collections.Concurrent.BlockingCollection<KeyEvent>();
        var batch = new List<KeyEvent>(128);
        KeyReader.ResetGeometry();
        Thread? reader = null;
        if (!Console.IsInputRedirected)
        {
            reader = new Thread(() =>
            {
                foreach (var ev in KeyReader.Read(() => _running))
                    keyQueue.Add(ev);
            })
            {
                IsBackground = true,
                Name = "readmd-input",
            };
            reader.Start();
        }

        // Interrogate the terminal (pixel/cell size, Sixel via DA1, kitty graphics, background colour,
        // synchronized output). Replies are captured + swallowed by the input reader (so they never
        // leak as keystrokes); we read them back on the next ticks and refine graphics/theme choices.
        if (!Console.IsInputRedirected)
            TerminalProbe.Start(_screen);
#if MASRAH
        if (!Console.IsInputRedirected && _screen is MasrahScreen && !_screen.TmuxPassthrough && !Glyphs.Ascii)
        {
            KeyReader.ReportReceived += ReceivePosition;
            _screen.WriteControlNow(Masrah.TextSizingProbe.Query);
            _screen.InvalidateAll();
        }
#endif
        _screen.SetTitle(string.IsNullOrWhiteSpace(_title) ? Path.GetFileName(_currentPath) + " — readmd" : _title + " — readmd");

        // Resize notifications: SIGWINCH on Unix (the Windows reader surfaces WINDOW_BUFFER_SIZE_EVENT
        // through the console-size poll below). Both just mark a check; the reflow is debounced.
        PosixSignalRegistration? winch = null;
        if (!OperatingSystem.IsWindows())
        {
            try { winch = PosixSignalRegistration.Create(PosixSignal.SIGWINCH, _ => _resizePending = true); } catch { /* unsupported */ }
        }

        try
        {
            var probeDeadline = DateTime.UtcNow.AddSeconds(2);
            DateTime? resizeAt = null;
            while (_running)
            {
                if (Interlocked.Exchange(ref interrupted, 0) != 0)
                {
#if MASRAH
                    if (_editor != null) EditorKey(new(KeyKind.Char, 'c', Ctrl: true));
                    else
#endif
                        break;
                }
                // Console size is a syscall; sample it once per tick. Reflow only once the size has
                // been stable for a moment (drag-resizing fires dozens of changes per second).
                if (_screen.RefreshSize() || _resizePending)
                {
                    _resizePending = false;
                    resizeAt = DateTime.UtcNow.AddMilliseconds(60);
                    _dirty = true;
                }
                if (resizeAt is { } at && DateTime.UtcNow >= at)
                {
                    resizeAt = null;
                    _screen.RefreshSize();
                    // A window resize changes the physical window too. Keep the last reliable
                    // cell pitch until a fresh report for the new grid arrives.
                    KeyReader.ResetGeometry();
                    _screen.WriteControlNow("\e[14t\e[16t");
                    probeDeadline = DateTime.UtcNow.AddSeconds(2);
                    ReflowForResize();
                }

                // Probe replies arrive shortly after startup; apply them as they land.
                if (DateTime.UtcNow < probeDeadline)
                {
                    if (resizeAt == null) RefreshCellSize();
                    ApplyProbeResults();
                }

#if MASRAH
                RefreshDraft();
                if (Environment.TickCount64 >= _nextAnimation) _dirty = true;
#endif
                if (_focusSettleAt != 0 && Environment.TickCount64 >= _focusSettleAt)
                {
                    _focusSettleAt = 0;
                    _dirty = true;
                }
                if (resizeAt == null && (_dirty || _forceRepaintNextFrame))
                {
                    _forceRepaintNextFrame = false;
                    _dirty = false;
                    Draw();
                }

                if (keyQueue.TryTake(out var key, 16))
                {
                    // Wake immediately for input and coalesce a bounded wheel/key burst into
                    // one composition. A continuously busy producer cannot starve the painter.
                    batch.Clear();
                    batch.Add(key);
                    while (batch.Count < 128 && keyQueue.TryTake(out key)) batch.Add(key);
                    for (int i = 0; _running && i < batch.Count; i++)
                    {
                        key = batch[i];
                        // Reflow an illustrated page only once for a burst at the same
                        // pointer. Don't merge changes of direction, position, or mode.
                        if (key.Ctrl && key.Kind is KeyKind.MouseScrollUp or KeyKind.MouseScrollDown && !_commandMode && !_tocMode && !_helpMode && !_paletteMode && _expanded == null)
                        {
                            double steps = key.WheelSteps;
                            while (i + 1 < batch.Count && batch[i + 1] == key) { steps += key.WheelSteps; i++; }
                            if (steps != key.WheelSteps) key = key with { WheelSteps = steps };
                        }
                        lock (_stateLock) HandleKeyEvent(key);
                    }
                }
                TickPendingChord();
                TickSlides();
                if (_statusMessage is not null && DateTime.UtcNow > _statusUntil)
                {
                    _statusMessage = null;
                    _dirty = true;
                }
            }
        }
        finally
        {
            if (_terminalMouse) SetTerminalMouse(false);
            _running = false;
            _screen.OwnerHandlesCancel = false;
            winch?.Dispose();
#if MASRAH
            KeyReader.ReportReceived -= ReceivePosition;
#endif
            Console.CancelKeyPress -= onCancel;
        }
    }

    private volatile bool _resizePending;
    private bool _probeGraphicsApplied, _probeThemeApplied;
    private Rgb? _terminalPaper;
    private Rgb ImagePaper => !_solidBackground && _terminalPaper is { } paper ? paper : _theme.Background;

    /// <summary>
    /// Applies what the terminal told us: a better graphics protocol than the heuristic guess, and
    /// (for an "auto" theme) a light/dark palette matching the real background colour.
    /// </summary>
    private void ApplyProbeResults()
    {
        if (!_graphicsAutoDisabled && !_probeGraphicsApplied && _options.GraphicsAuto && (TerminalProbe.Kitty is not null || TerminalProbe.Sixel is not null))
        {
            var refined = TerminalProbe.Refine(_graphicsMode);
            // Only decide once both answers (or the definitive kitty OK) are in, to avoid flip-flops.
            if (TerminalProbe.Kitty == true || TerminalProbe.Sixel is not null)
            {
                _probeGraphicsApplied = true;
                if (refined is { } mode && mode != _graphicsMode)
                {
                    lock (_stateLock)
                    {
                        _graphicsMode = mode;
                        ClearDiagramCaches();
                        foreach (var (key, result) in _diagramResults)
                            if (result.Status == DiagramStatus.Ready) ReserveDiagramRows(key, result);
                        _forceHardClear = true;
                        _dirty = true;
                    }
                }
            }
        }
        if (!_probeThemeApplied && TerminalProbe.Background is { } bg)
        {
            _probeThemeApplied = true;
            lock (_stateLock)
            {
                var old = ImagePaper;
                _terminalPaper = bg;
                if (old != ImagePaper) { ClearDiagramCaches(); _dirty = true; }
            }
            if (_options.ThemeAuto && _options.Theme is null)
            {
                bool dark = bg.Luma < 128;
                if (dark != _theme.IsDark)
                {
                    lock (_stateLock)
                    {
                        _theme = TerminalTheme.For(dark);
                        _diagramTheme = dark ? DiagramTheme.Dark : DiagramTheme.Light;
                        ClearDiagramCaches();
                        Relayout();
                        foreach (var key in _pendingDiagrams.Keys) _diagramRequested.Remove(key);
                        _forceHardClear = true;
                    }
                    KickoffDiagramRenders(forceDiagramRerender: true);
                }
            }
        }
    }

    /// <summary>
    /// Prefer a direct cell-size report; use only fresh window pixel dimensions as a fallback.
    /// </summary>
    private void RefreshCellSize()
    {
        if (KeyReader.Geometry(_screen.Width, _screen.Height) is not { } size) return;
        var (cw, ch) = size;
        var pitch = KeyReader.PixelPitch(_screen.Width, _screen.Height, cw, ch);
        if (_measuredPitch != pitch) { _measuredPitch = pitch; if (_focusMode) _dirty = true; }
        if (cw == _cellWidthPx && ch == _cellHeightPx) return;

        lock (_stateLock)
        {
            _cellWidthPx = cw;
            _cellHeightPx = ch;
            ClearDiagramCaches();
            _forceHardClear = true;
            if (_options.UseMasrah && _pendingImages.Count > 0 && _measured.Aspect != CurrentMetrics.Aspect)
            {
                Relayout();
                return;
            }
            // Re-reserve rows for all ready diagrams at the new cell size.
            foreach (var (key, result) in _diagramResults)
                if (_graphicsMode != GraphicsMode.None && result.Status == DiagramStatus.Ready)
                    ReserveDiagramRows(key, result);
            _dirty = true;
        }
    }

    private void ReflowForResize()
    {
        lock (_stateLock)
        {
            // Moving the same fixed-width page within a wider window does not affect its
            // text, highlights, measurements or raster sizes. Keep those objects alive.
            var next = CurrentMetrics;
            bool media = _graphicsMode != GraphicsMode.None && (_pendingImages.Count + _pendingImageGroups.Count + _pendingDiagrams.Count > 0);
            if (!_slideMode && next.Width == _measured.Width && (!media || next == _measured))
            {
                _scroll = Math.Clamp(_scroll, 0, Math.Max(0, _lines.Count - ViewportHeight));
                _dirty = true;
                return;
            }
            // Masrah's bounded raster cache uses pixel dimensions as identity. Reuse previous
            // widths when toggling panes, and do not restart a running animation on reflow.
            if (!_options.UseMasrah) ClearDiagramCaches();
            _forceHardClear = true;
            Relayout();
        }
    }

    // ---------------- drawing ----------------
    private bool _diagramsOnScreenLastFrame;
    private bool _overlayOpenLastFrame;
    private int _lastDrawScroll = -1;
    private volatile bool _forceHardClear;
    // Set only by an explicit refresh ('r') to perform a clean wipe: one diagram-free frame followed
    // by a repaint, guaranteeing stubborn Sixel artifacts are cleared. Not used for theme/bg/zoom
    // toggles (those would blink). See the clean-wipe logic in Draw().
    private volatile bool _refreshWipe;
    // Forces one extra repaint after a clean-wipe frame (which actually draws the diagrams) even
    // though the loop resets _dirty after Draw().
    private bool _forceRepaintNextFrame;

    private void Draw()
    {
        lock (_stateLock)
        {
#if MASRAH
            if (_screen is MasrahScreen presenter)
            {
                presenter.Configure(_theme, _graphicsMode, _cellWidthPx, _cellHeightPx, _solidBackground, ImagePaper);
                _nextAnimation = long.MaxValue;
                foreach (var clip in _clips.Values) clip.Visible = false;
            }
#endif
            _screen.BeginFrame();
#if MASRAH
            if (_editor != null && !_previewOnly && SourceWidth == 0 && _screen is MasrahScreen single)
            {
                _editor.Draw(single.Grid, new(0, 0, _screen.Width - 1, ViewportHeight), SourceTheme, Glyphs.Ascii);
                DrawEditorStatus(); _screen.Flush(); return;
            }
#endif
            if (_expanded != null) { DrawExpandedCode(_expanded); return; }

            // Focused single-image view takes over the whole screen (its own clear + hint bar).
            if (_focusMode)
            {
                DrawFocusView();
                _screen.Reset();
                _screen.Flush();
                return;
            }

            // Clip native pictures at the suggestion list before encoding them. Painting
            // commands on top of an existing placement would degrade the whole image.
            int height = ViewportHeight - (_options.UseMasrah && _commandMode ? CompletionRows : 0);
            int width = _screen.Width;

            // Sixel graphics aren't erased by per-line text clears, so when the view scrolled and a
            // diagram is (or just was) on screen, hard-clear once to wipe leftover image pixels.
            // Also hard-clear when an overlay (help/TOC) opens or closes so diagrams don't bleed
            // through the panel, or when the cell size changed (font zoom).
            CollectVisibleMedia(height);
            bool anyDiagramVisible = _visibleMedia.Count != 0;
            bool overlayOpen = _helpMode || _tocMode || _paletteMode || (_commandMode && !_options.UseMasrah) || (_slideMode && _showNotes);
            bool scrolled = _scroll != _lastDrawScroll;
#if MASRAH_CONTENT
            if (scrolled && _lastDrawScroll >= 0 && !overlayOpen && _screen is MasrahScreen moving)
                moving.ScrollHint(height, _scroll - _lastDrawScroll);
#endif
            bool overlayChanged = overlayOpen != _overlayOpenLastFrame;
            // An explicit refresh ('r') performs a "clean wipe": render ONE diagram-free frame (text
            // + hard clear only), flush it, then repaint the images on the next frame over a
            // verified-empty buffer. This reliably clears stubborn Sixel artifacts on Windows
            // Terminal that ED (\e[2J) leaves behind. We DON'T do this on theme/background/zoom
            // toggles — there it would cause a visible one-frame blink of the diagrams/images, and a
            // normal hard clear is enough for those. The user can press 'r' if anything lingers.
            bool cleanWipe = _refreshWipe;
            _refreshWipe = false;
            bool suppressDiagramsThisFrame = false;
            if (_options.UseMasrah) _forceHardClear = false; // image retirement is part of the native frame diff
            if (_forceHardClear || cleanWipe || (!_options.UseMasrah && (scrolled || overlayChanged) && (anyDiagramVisible || _diagramsOnScreenLastFrame)))
            {
                _screen.HardClear();
                _forceHardClear = false;
                if (cleanWipe)
                {
                    suppressDiagramsThisFrame = true;
                    _forceRepaintNextFrame = true;   // follow-up frame paints the diagrams over the cleared buffer
                }
            }
            _diagramsOnScreenLastFrame = anyDiagramVisible;
            _overlayOpenLastFrame = overlayOpen;
            _lastDrawScroll = _scroll;

            // Paint the whole screen with the solid background first (overrides terminal
            // transparency, like OpenCode). When solid mode is off, we just clear normally so
            // the terminal's own background shows through.
            if (_solidBackground && !_options.UseMasrah)
                _screen.FillBackground(_theme.Background, _screen.Height, _screen.Width);
            _screen.MoveTo(0, 0);

            for (int row = 0; row < height; row++)
            {
                if (!_options.UseMasrah)
                {
                    _screen.MoveTo(row, 0);
                    if (_solidBackground) { _screen.SetBackground(_theme.Background); _screen.ClearLineToEnd(); }
                    else _screen.ClearLine();
                }
                int lineIndex = _scroll + row;
                if (lineIndex < _lines.Count)
                    DrawLine(_lines[lineIndex], lineIndex, row, width);
            }

            // Don't draw Sixel diagrams while an overlay panel is open — they'd bleed through it.
            // Also skip on the single clear-only frame after a deep clear (see above).
            if (!overlayOpen && _preview == null && !suppressDiagramsThisFrame)
            {
                DrawDiagrams(height);
#if MASRAH
                if (_screen is MasrahScreen rich) DrawTypography(rich, height);
#endif
            }
#if MASRAH
            if (_clips.Count != 0)
                foreach (var key in _clips.Where(pair => !pair.Value.Visible).Select(pair => pair.Key).ToArray())
                    if (_clips.Remove(key, out var old)) old.Dispose();
#endif
            DrawSidebar();
            DrawSourcePane();
            DrawScrollbar(height);
            DrawHintLabels();
            DrawStatusBar();

            if (_slideMode && _showNotes) DrawNotesOverlay();
            if (_tocMode) DrawTocOverlay();
            if (_paletteMode) DrawPaletteOverlay();
            if (_helpMode) DrawHelpOverlay();
            if (_preview != null) DrawFootnote(_preview);

            _screen.Reset();
            _screen.Flush();
        }
    }

    private readonly List<(int Anchor, string Key, DiagramResult Result)> _visibleMedia = [];

    // A visible reserved row tells us its anchor in O(1), including when the caption is above
    // the viewport. Repeated images have independent placements and share one decoded raster.
    private void CollectVisibleMedia(int height)
    {
        _visibleMedia.Clear();
        if (_graphicsMode == GraphicsMode.None || _diagramResults.Count == 0) return;
        for (int i = _scroll; i < Math.Min(_lines.Count, _scroll + height); i++)
        {
            var line = _lines[i];
            if (line.ImageRowOffset == 0 || (i != _scroll && line.ImageRowOffset != 1)) continue;
            int anchor = i - line.ImageRowOffset;
            if (anchor >= 0 && _lines[anchor].DiagramKey is { } key && !ShowsSource(key) &&
                _diagramResults.TryGetValue(key, out var result) && result is { Status: DiagramStatus.Ready, Png: not null })
                _visibleMedia.Add((anchor, key, result));
        }
    }

    /// <summary>A one-column scrollbar at the right edge (track + proportional thumb) when the document overflows.</summary>
    private void DrawScrollbar(int height)
    {
        if (!_options.Scrollbar || _lines.Count <= height || height < 3) return;
        int col = _screen.Width - 1;
        var (top, thumb) = ScrollThumb(height);
        for (int row = 0; row < height; row++)
        {
            bool isThumb = row >= top && row < top + thumb;
            _screen.MoveTo(row, col);
            if (_solidBackground) _screen.SetBackground(_theme.Background);
            _screen.SetForeground(isThumb ? _theme.Accent : _theme.Rule).Write(isThumb ? Glyphs.ScrollThumb : Glyphs.ScrollTrack);
        }
        _screen.Reset();
    }

    private void DrawLine(DisplayLine line, int lineIndex, int row, int width)
    {
        int offset = ContentOffset;
#if MASRAH
        var cache = _screen as MasrahScreen;
        if (_hitLines.ContainsKey(line) || LineInSelection(lineIndex)) cache = null;
        else if (_activeLinkOrdinal >= 0 || _hoverLink >= 0)
            foreach (var run in line.Spans)
                if (run.LinkId == _activeLinkOrdinal || run.LinkId == _hoverLink) { cache = null; break; }
        if (cache != null && cache.RestoreLine(line, row, offset, ContentWidth)) return;
#endif
        // If the line wants a full-width background (e.g. code blocks), paint it first.
        if (!_options.UseMasrah && line.LineBackground is { } lineBg)
        {
            _screen.MoveTo(row, offset).SetBackground(lineBg).ClearLineToEnd();
        }

        _screen.MoveTo(row, offset);
        int col = 0;
        width = Math.Max(1, Math.Min(ContentWidth, width - offset));
        bool lineSelected = _selAnchor is not null && LineInSelection(lineIndex);
        _hitLines.TryGetValue(line, out var marks);
        int activeLink = _hoverLink >= 0 ? _hoverLink : _activeLinkOrdinal;
        foreach (var span in line.Spans)
        {
            if (col >= width) break;
            var text = span.Text;
            // Clip by display width so wide/emoji glyphs (which occupy two terminal cells) don't
            // overrun the viewport, and so `col` stays aligned with the real terminal cursor.
            int spanWidth = TextWidth.Of(text);
            if (col + spanWidth > width) { text = TextWidth.TrimToWidth(text, Math.Max(0, width - col)); spanWidth = TextWidth.Of(text); }

            if (marks != null || lineSelected)
            {
                DrawMarkedSpan(line, lineIndex, span, text, marks, ref col);
                continue;
            }

            _screen.Reset();
            var bg = span.Background ?? line.LineBackground ?? (_solidBackground ? _theme.Background : (Rgb?)null);
            // The Tab-cycled active link is drawn inverted so it's obvious which link Enter will open.
            if (activeLink >= 0 && span.LinkId == activeLink) bg = _theme.SelectionBackground;
            if (bg is { } b) _screen.SetBackground(b);
            if (activeLink >= 0 && span.LinkId == activeLink) _screen.SetForeground(_theme.SelectionForeground);
            else if (span.Color is { } c) _screen.SetForeground(c);
            else _screen.SetForeground(_theme.Text);
            if (span.Style != CellStyle.None) _screen.SetStyle(span.Style);
            // OSC 8: real clickable hyperlinks in terminals that support them (Ctrl/Cmd+click).
            string? href = span.LinkId is { } lid && lid < _links.Count ? HyperlinkTarget(_links[lid].Url) : null;
            if (href is not null) _screen.BeginHyperlink(href, "l" + span.LinkId);
            _screen.Write(text);
            if (href is not null) _screen.EndHyperlink();
            col += spanWidth;
        }

        // Pad the rest of a backgrounded line so the block fills the full width.
#if MASRAH
        if (_screen is MasrahScreen bidi) bidi.Reorder(line, offset, row, width);
#endif
        if (line.LineBackground is { } fill && col < width)
        {
            _screen.Reset();
            _screen.SetBackground(fill);
            _screen.Write(new string(' ', width - col));
        }
#if MASRAH
        cache?.SaveLine(line, row, offset, width);
#endif
        _screen.Reset();
    }

    /// <summary>
    /// The URL to embed as an OSC 8 hyperlink for a Markdown link: absolute http(s)/mailto targets
    /// as-is, local files as file:// URIs, nothing for in-document anchors (the terminal can't act on them).
    /// </summary>
    private string? HyperlinkTarget(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.StartsWith('#')) return null;
        if (LinkResolver.IsExternal(url)) return url;
        var resolved = _resolver.Resolve(url, _currentPath);
        if (resolved.AbsolutePath is { } abs)
        {
            try { return new Uri(abs).AbsoluteUri; } catch { return null; }
        }
        return null;
    }

    private void DrawMarkedSpan(DisplayLine line, int lineIndex, StyledSpan span, string text, List<Highlight>? marks, ref int col)
    {
        int next = 0, start = 0, previous = -1;
        string? href = span.LinkId is { } id && id < _links.Count ? HyperlinkTarget(_links[id].Url) : null;
        if (href != null) _screen.BeginHyperlink(href, "l" + span.LinkId);
        for (int i = 0; i < text.Length;)
        {
            while (marks != null && next < marks.Count && marks[next].End <= col) next++;
            int kind = IsSelected(lineIndex, col) ? 3 : marks != null && next < marks.Count && marks[next].Col <= col
                ? marks[next].Hit == _searchHitIndex ? 2 : 1 : 0;
            if (kind != previous)
            {
                if (i > start) _screen.Write(text.AsSpan(start, i - start));
                start = i; previous = kind;
                _screen.Reset();
                var paper = kind switch
                {
                    1 => _theme.SearchBg,
                    2 => _theme.SearchActiveBg,
                    3 => _theme.IsDark ? new Rgb(38, 79, 120) : new Rgb(173, 214, 255),
                    _ => span.Background ?? line.LineBackground ?? (_solidBackground ? _theme.Background : (Rgb?)null)
                };
                if (paper is { } bg) _screen.SetBackground(bg);
                _screen.SetForeground(kind switch
                {
                    1 or 2 => new Rgb(0, 0, 0),
                    3 => _theme.IsDark ? new Rgb(245, 248, 252) : new Rgb(16, 18, 24),
                    _ => span.Color ?? _theme.Text
                });
                if (span.Style != CellStyle.None) _screen.SetStyle(span.Style);
            }
            int length = System.Globalization.StringInfo.GetNextTextElementLength(text.AsSpan(i));
            col += length == 1 && text[i] is >= ' ' and <= '~' ? 1 : TextWidth.ElementWidth(text.Substring(i, length));
            i += length;
        }
        if (start < text.Length) _screen.Write(text.AsSpan(start));
        if (href != null) _screen.EndHyperlink();
    }

    // ---------------- diagrams (Sixel) ----------------
    // Diagrams render at a FIXED size (scaled once to fit). When scrolling, we crop the source
    // bitmap to just the visible row-window and draw that — so the image scrolls smoothly like a
    // browser instead of resizing. Scaled bitmaps are cached per (key, theme, width).
    private readonly Dictionary<string, SKBitmap> _scaledDiagramCache = new();
    private readonly Dictionary<string, string> _sixelCache = new();
    private readonly Dictionary<string, IReadOnlyList<string>> _halfBlockCache = new();

    private FocusTexture? _focusTexture;
    private void ClearFocusTexture()
    {
        _focusTexture?.Dispose();
        _focusTexture = null;
    }

    private void ClearDiagramCaches()
    {
#if MASRAH
        ClearAnimation();
#endif
        foreach (var bmp in _scaledDiagramCache.Values) bmp.Dispose();
        _scaledDiagramCache.Clear();
        _sixelCache.Clear();
        _halfBlockCache.Clear();
        ClearFocusTexture();
    }

    private void InvalidateMedia(string key)
    {
        foreach (var name in _scaledDiagramCache.Keys.Where(k => k.StartsWith(key + "-", StringComparison.Ordinal) || k.StartsWith("table:" + key + ":", StringComparison.Ordinal)).ToArray())
            if (_scaledDiagramCache.Remove(name, out var bitmap)) bitmap.Dispose();
        foreach (var name in _sixelCache.Keys.Where(k => k.StartsWith(key + "-", StringComparison.Ordinal)).ToArray()) _sixelCache.Remove(name);
        foreach (var name in _halfBlockCache.Keys.Where(k => k.StartsWith(key + "-", StringComparison.Ordinal)).ToArray()) _halfBlockCache.Remove(name);
        _lightCardDecision.Remove(key);
        if (key == _focusKey) ClearFocusTexture();
    }

    // High-quality resampler for the PNG fallback (Mitchell cubic): far smoother than the default
    // nearest/box sampling when a raster diagram/image has to be scaled up for a zoomed view.
    private static readonly SKSamplingOptions _highQualitySampling = new(SKCubicResampler.Mitchell);

    private SKBitmap GetScaledDiagram(string key, DiagramResult result)
    {
        int indent = IndentFor(key);
        // Size from the source pixel dimensions (same aspect as the SVG, when present).
        int srcW = result.PixelWidth > 0 ? result.PixelWidth : 1;
        int srcH = result.PixelHeight > 0 ? result.PixelHeight : 1;
        var (w, h) = ScaledSize(srcW, srcH, indent);
        var cacheKey = $"{key}-{w}x{h}-{_cellHeightPx}";
        if (_scaledDiagramCache.TryGetValue(cacheKey, out var cached) && !cached.IsNull) return cached;
        // Snap height UP to a whole number of cell rows so every scroll crop aligns exactly to a
        // row boundary — otherwise the partial last row makes the image jitter while scrolling.
        int rows = Math.Max(1, (int)Math.Ceiling(h / (double)_cellHeightPx));
        int snappedH = rows * _cellHeightPx;

        bool isImage = key.StartsWith("img-") || key.StartsWith("imgrp-");
        var scaled = ComposeScaledBitmap(key, result, w, h, snappedH, isImage);
        CacheBitmap(cacheKey, scaled);
        return scaled;
    }

    private void CacheBitmap(string key, SKBitmap bitmap)
    {
        // Bound the decoded working set independently of the encoded-packet caches.
        long bytes = bitmap.ByteCount;
        foreach (var other in _scaledDiagramCache.Values) bytes += other.ByteCount;
        while (_scaledDiagramCache.Count > 0 && (bytes > 64L * 1024 * 1024 || _scaledDiagramCache.Count >= 64))
        {
            var oldest = _scaledDiagramCache.First();
            _scaledDiagramCache.Remove(oldest.Key);
            bytes -= oldest.Value.ByteCount;
            oldest.Value.Dispose();
        }
        _scaledDiagramCache[key] = bitmap;
    }

    /// <summary>The column an image/diagram is drawn at: its first anchor's block indentation.</summary>
    private int IndentFor(string key)
    {
        if (_diagramIndents.TryGetValue(key, out var indent)) return Math.Max(0, Math.Min(indent, _screen.Width / 2));
        foreach (var line in _lines)
            if (line.DiagramKey == key) return Math.Max(0, Math.Min(line.DiagramIndent, _screen.Width / 2));
        return 0;
    }

    /// <summary>
    /// Renders a diagram/image's content at (<paramref name="w"/>, <paramref name="h"/>) and composes
    /// it — centered, over the theme (or light-card) backdrop — onto a (w × snappedH) canvas. Content
    /// is rasterized fresh from the SVG when available (crisp at any zoom), otherwise the PNG is
    /// resized with high-quality cubic sampling.
    /// </summary>
    private SKBitmap ComposeScaledBitmap(string key, DiagramResult result, int w, int h, int snappedH, bool isImage)
    {
        var content = RenderContentToFit(result, w, h);

        // Dark, transparent images (logos/icons, e.g. a black SVG mark) would vanish when flattened
        // onto the dark theme background. For *images* (not diagrams, which are theme-aware), give
        // such content a light "card" backdrop so it stays visible — like GitHub does in dark mode.
        bool lightCard = _theme.IsDark && isImage && content is not null && NeedsLightCard(key, content);
        var scaled = new SKBitmap(w, snappedH);
        using (var canvas = new SKCanvas(scaled))
        {
            canvas.Clear(MediaPaper(lightCard));
            if (content is not null)
            {
                // Center within the snapped canvas (fit may leave a hair of slack on one axis).
                float left = (w - content.Width) / 2f;
                float top = (snappedH - content.Height) / 2f;
                canvas.DrawBitmap(content, left, top);
            }
        }
        content?.Dispose();
        return scaled;
    }

    /// <summary>
    /// Produces the diagram/image content bitmap at ~(<paramref name="w"/>, <paramref name="h"/>):
    /// crisp SVG rasterization when a vector source exists, else a cubic-resampled PNG. Caller disposes.
    /// </summary>
    private static SKBitmap? RenderContentToFit(DiagramResult result, int w, int h)
    {
        if (result.Svg is { Length: > 0 } svg)
        {
            var svgBmp = Readmd.Diagrams.SvgRasterizer.RenderToFit(svg, w, h);
            if (svgBmp is not null) return svgBmp;   // fall through to PNG on parse failure
        }
        if (result.Png is null) return null;
        using var bmp = SKBitmap.Decode(result.Png);
        if (bmp is null) return null;
        return bmp.Resize(new SKImageInfo(w, h), _highQualitySampling);
    }


    private readonly Dictionary<string, bool> _lightCardDecision = new();

    /// <summary>
    /// Decides whether an image needs a light backdrop in dark mode: true when it has meaningful
    /// transparency AND its visible (opaque) pixels are predominantly dark, so flattening onto the
    /// dark theme background would make it disappear. Sampled and cached per image key.
    /// </summary>
    private bool NeedsLightCard(string key, SKBitmap bmp)
    {
        if (_lightCardDecision.TryGetValue(key, out var cachedDecision)) return cachedDecision;

        long opaque = 0, transparent = 0;
        double lumaSum = 0;
        int stepX = Math.Max(1, bmp.Width / 64);
        int stepY = Math.Max(1, bmp.Height / 64);
        for (int y = 0; y < bmp.Height; y += stepY)
        for (int x = 0; x < bmp.Width; x += stepX)
        {
            var c = bmp.GetPixel(x, y);
            if (c.Alpha < 32) { transparent++; continue; }
            opaque++;
            // Rec. 601 luma, weighted by alpha (semi-transparent edges count less).
            double luma = 0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue;
            lumaSum += luma * (c.Alpha / 255.0);
        }

        long total = opaque + transparent;
        bool decision = false;
        if (total > 0 && opaque > 0)
        {
            double transparentFrac = transparent / (double)total;
            double avgLuma = lumaSum / opaque;
            // Significant transparency (it's a logo/icon, not a photo) AND dark visible content.
            decision = transparentFrac > 0.15 && avgLuma < 110;
        }
        _lightCardDecision[key] = decision;
        return decision;
    }


    private static SKColor ToSkColor(Rgb c) => new(c.R, c.G, c.B);

    private SKColor MediaPaper(bool lightCard) => lightCard ? new SKColor(0xf6, 0xf8, 0xfa) :
        !_solidBackground && _graphicsMode is GraphicsMode.Kitty or GraphicsMode.ITerm2 ? SKColors.Transparent : ToSkColor(ImagePaper);

    private void DrawDiagrams(int height)
    {
        if (_graphicsMode == GraphicsMode.None) return; // captions only; nothing to draw
#if MASRAH
        if (_screen is MasrahScreen tableScreen) DrawTableMedia(tableScreen, height);
#endif

        foreach (var (anchorIndex, key, result) in _visibleMedia)
        {
            var scaled = GetScaledDiagram(key, result);
            int imgRows = (int)Math.Ceiling(scaled.Height / (double)_cellHeightPx);
            int drawCol = 1 + IndentFor(key) + ContentOffset;
#if MASRAH
            if (_screen is MasrahScreen presenter)
            {
                int cols = Math.Max(1, (scaled.Width + _cellWidthPx - 1) / _cellWidthPx);
                int x = drawCol + Math.Max(0, ContentWidth - IndentFor(key) - 1 - cols) / 2;
                var slot = new Masrah.Rect(x, anchorIndex + 1 - _scroll, cols, imgRows);
                if (!DrawAnimation(presenter, result, slot, height)) presenter.DrawImage(scaled, slot, height);
                continue;
            }
#endif

            int imageTopRow = anchorIndex + 1 - _scroll;
            int topCropRows = Math.Max(0, -imageTopRow);
            int drawRow = Math.Max(0, imageTopRow);
            int visibleRows = Math.Min(imageTopRow + imgRows, height) - drawRow;
            if (visibleRows < 1) continue;
            int srcY = topCropRows * _cellHeightPx;
            int srcH = Math.Min(visibleRows * _cellHeightPx, scaled.Height - srcY);
            if (srcH < 1) continue;
            if (_graphicsMode == GraphicsMode.HalfBlock)
            {
                DrawHalfBlockSlice(key, scaled, srcY, srcH, drawRow, topCropRows, drawCol);
                continue;
            }
            var cacheKey = $"{key}-{(_theme.IsDark ? "d" : "l")}-{_screen.Width}-{srcY}-{srcH}-{_graphicsMode}";
            if (!_sixelCache.TryGetValue(cacheKey, out var sixel))
            {
                sixel = BuildCroppedGraphics(scaled, srcY, srcH, cacheKey, visibleRows);
                if (_sixelCache.Count >= 32 || _sixelCache.Values.Sum(packet => (long)packet.Length) + sixel.Length > 8 * 1024 * 1024)
                    _sixelCache.Clear();
                if (sixel.Length <= 8 * 1024 * 1024) _sixelCache[cacheKey] = sixel;
            }
            _screen.MoveTo(drawRow, drawCol);
            _screen.WriteEscape(sixel);
        }
    }

    /// <summary>Encodes a visible slice of a scaled bitmap in the active graphics protocol.</summary>
    private string BuildCroppedGraphics(SKBitmap scaled, int srcY, int srcH, string cacheKey, int rows)
    {
        if (_graphicsMode == GraphicsMode.Sixel) return BuildCroppedSixel(scaled, srcY, srcH);
        int cols = Math.Max(1, (int)Math.Ceiling(scaled.Width / (double)_cellWidthPx));
        if (srcY == 0 && srcH == scaled.Height)
            return _graphicsMode == GraphicsMode.Kitty
                ? KittyEncoder.Encode(scaled, cols, rows, KittyEncoder.IdFor(cacheKey))
                : ITerm2Encoder.Encode(scaled, cols, rows);
        using var crop = new SKBitmap(scaled.Width, srcH);
        using (var canvas = new SKCanvas(crop))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(scaled, new SKRect(0, srcY, scaled.Width, srcY + srcH), new SKRect(0, 0, scaled.Width, srcH));
        }
        return _graphicsMode == GraphicsMode.Kitty
            ? KittyEncoder.Encode(crop, cols, rows, KittyEncoder.IdFor(cacheKey))
            : ITerm2Encoder.Encode(crop, cols, rows);
    }

    /// <summary>
    /// Draws a vertical slice of a scaled diagram as half-block text. Each terminal row maps to one
    /// cell height of pixels; the slice is rendered to two-pixels-per-row half-block lines and the
    /// visible rows are placed starting at <paramref name="drawRow"/>.
    /// </summary>
    private void DrawHalfBlockSlice(string key, SKBitmap scaled, int srcY, int srcH, int drawRow, int topCropRows, int drawCol = 1)
    {
        var cacheKey = $"{key}-{(_theme.IsDark ? "d" : "l")}-{_screen.Width}-{_cellHeightPx}-{_diagramZoom}-hb";
        if (!_halfBlockCache.TryGetValue(cacheKey, out var rowLines))
        {
            rowLines = BuildHalfBlockRows(scaled);
            _halfBlockCache[cacheKey] = rowLines;
        }

        int visibleRows = (srcH + _cellHeightPx - 1) / _cellHeightPx;
        for (int r = 0; r < visibleRows; r++)
        {
            int rowIndex = topCropRows + r;
            if (rowIndex < 0 || rowIndex >= rowLines.Count) continue;
            _screen.MoveTo(drawRow + r, drawCol);
            _screen.WriteEscape(rowLines[rowIndex]);
        }
    }

    /// <summary>
    /// Builds one half-block text line per terminal row for a scaled diagram. The bitmap is
    /// re-sampled to two pixel rows per terminal row so each ▀ cell shows the right vertical detail.
    /// </summary>
    private IReadOnlyList<string> BuildHalfBlockRows(SKBitmap scaled)
    {
        int rows = Math.Max(1, scaled.Height / _cellHeightPx);
        int targetH = rows * 2;                 // two pixel rows per terminal row
        int targetW = Math.Max(1, scaled.Width * targetH / Math.Max(1, scaled.Height));
        targetW = Math.Min(targetW, Math.Max(1, _screen.Width - 1));

        using var resized = scaled.Resize(new SKImageInfo(targetW, targetH), SKSamplingOptions.Default) ?? scaled;
        return HalfBlockEncoder.Encode(resized, _theme.Background, _screen.Colors);
    }

    /// <summary>
    /// Computes the scaled pixel size of a diagram so it fits the available width and a given number
    /// of terminal rows of height.
    /// </summary>
    private (int Width, int Height) ScaledSize(int pxWidth, int pxHeight, int indent = 0)
    {
        int maxWidthPx = Math.Max(_cellWidthPx, (ContentWidth - 1 - indent) * _cellWidthPx);
        int maxHeightPx = BaseImageRows * _cellHeightPx;
        // Base fit scale (never upscales past the source at zoom 0), then apply the zoom factor.
        double fit = Math.Min(maxWidthPx / (double)pxWidth, maxHeightPx / (double)pxHeight);
        double scale = Math.Min(1.0, fit) * MediaScale;
        // Do not multiply the height budget and then the fitted result by the same zoom.
        scale = Math.Min(scale, Math.Min(maxWidthPx, 4096) / (double)pxWidth);
        scale = Math.Min(scale, Math.Min(ImageRows * _cellHeightPx, 4096) / (double)pxHeight);
        int w = Math.Max(1, (int)(pxWidth * scale));
        int h = Math.Max(1, (int)(pxHeight * scale));
        return (w, h);
    }

    /// <summary>Encodes a vertical slice [srcY, srcY+srcH) of a pre-scaled bitmap as Sixel.</summary>
    private string BuildCroppedSixel(SKBitmap scaled, int srcY, int srcH)
    {
        if (srcY == 0 && srcH == scaled.Height)
            return SixelEncoder.Encode(scaled, _theme.Background);

        using var crop = new SKBitmap(scaled.Width, srcH);
        using (var canvas = new SKCanvas(crop))
        {
            canvas.DrawBitmap(scaled, new SKRect(0, srcY, scaled.Width, srcY + srcH),
                new SKRect(0, 0, scaled.Width, srcH));
        }
        return SixelEncoder.Encode(crop, _theme.Background);
    }

    private int DiagramRows(DiagramResult result)
    {
        if (result.Png is null || result.PixelWidth <= 0 || result.PixelHeight <= 0) return 1;
        var (_, h) = ScaledSize(result.PixelWidth, result.PixelHeight, IndentFor(result.Key));
        return Math.Max(1, (int)Math.Ceiling(h / (double)_cellHeightPx));
    }

    // ---------------- status bar ----------------
    private void DrawStatusBar()
    {
#if MASRAH
        if (_editor != null) { DrawEditorStatus(); return; }
#endif
        int row = _screen.Height - 1;
        _screen.MoveTo(row, 0).ClearLine();
        _screen.SetBackground(_theme.BackgroundElevated);
        _screen.SetForeground(_theme.Muted);

        string left;
        if (_searchMode)
        {
            string flags = (_searchRegex ? " re" : "") + (EffectiveCaseSensitive ? " Aa" : "");
            left = $" /{_searchQuery}{Glyphs.Cursor}";
            if (flags.Length > 0) left += $" [{flags.Trim()}]";
            if (_searchError is not null) left += "  (invalid: " + Truncate(_searchError, 30) + ")";
            else if (_searchHits.Count > 0) left += $"  [{_searchHitIndex + 1}/{_searchHits.Count}]";
            else if (_searchQuery.Length > 0) left += "  (no matches)";
        }
        else if (_commandMode)
        {
            DrawCommandBar();
            return;
        }
        else if (_hintMode)
        {
            left = $" link hints: type a label{(_hintTyped.Length > 0 ? " (" + _hintTyped + "…)" : "")}  esc cancels";
        }
        else if (_pendingExternalUrl == null && (uint)_hoverLink < _links.Count)
        {
            left = " " + _links[_hoverLink].Url;
        }
        else if (_statusMessage is not null)
        {
            left = " " + _statusMessage;
        }
        else if (_slideMode)
        {
            left = SlideStatus();
        }
        else
        {
            int pct = _lines.Count <= ViewportHeight ? 100
                : (int)(100.0 * _scroll / Math.Max(1, _lines.Count - ViewportHeight));
            left = $" {Breadcrumb()}  {pct}%";
            if (_searchHits.Count > 0 && _searchHitIndex >= 0) left += $"  /{Truncate(_searchQuery, 16)} {_searchHitIndex + 1}/{_searchHits.Count}";
            if (_selectionMode) left += "  [SELECT]";
            if (_terminalMouse) left += "  [mouse off]";
            if (_follow) left += "  [FOLLOW]";
            else if (_watchPaused) left += "  [paused]";
            if (_count > 0) left += $"  {_count}";
            if (_pendingChord.Count > 0) left += "  " + string.Join("", _pendingChord);
        }

        // Pick a help hint that fits the available width (vim keys shown when there's room). Built
        // from the live key map so remapped keys are reflected.
        int width = _screen.Width;
        var k = _keyMap;
        string j = k.Label(EditorAction.ScrollDown, "j"), kk = k.Label(EditorAction.ScrollUp, "k");
        string find = k.Label(EditorAction.Search, "/"), toc = k.Label(EditorAction.Toc, "t"), quit = k.Label(EditorAction.Quit, "q");
        string f = k.Label(EditorAction.LinkHints, "f"), y = k.Label(EditorAction.Yank, "y"), m = k.Label(EditorAction.ToggleSelectionMode, "m");
        string q = k.Label(EditorAction.Help, "?"), o = k.Label(EditorAction.OpenInBrowser, "o"), n = k.Label(EditorAction.SearchNext, "n");
        string files = k.Label(EditorAction.QuickOpen, "Ctrl-p"), cmd = k.Label(EditorAction.Command, ":");
        // Candidate hints, widest first; the first one that fits beside the left text wins, so a
        // long breadcrumb degrades the hint gracefully instead of hiding it altogether.
        string widthHint = $"{k.Label(EditorAction.ToggleWidth, "w")} width";
        string[] hints = _slideMode ? [SlideHelpHint(width)] : _options.UseMasrah ?
        [$"{find} find   {toc} contents   {widthHint} {ContentWidth}   V source   i edit   {(_terminalMouse ? ":mouse on" : "Ctrl+wheel images")}   v inspect   {q} help   {quit} quit ",
         $"{find} find   {toc} contents   {widthHint} {ContentWidth}   V source   i edit   {q} help   {quit} quit ",
         $"{find} find   {widthHint}   {q} help ", $"{q} help "] :
        [
            $"{j}/{kk} gg/G move  Ctrl+f/b page  {find}:search {n}/N  {toc}:toc  {f}:links  {m}:mark  {y}:copy  za:fold  {files}:files  {cmd}{(cmd == ":" ? " " : ":")}cmd  {o}:browser  {q}:help  {quit}:quit ",
            $"{j}/{kk}·gg/G move  Ctrl+f/b·d/u page  {find}:search {n}/N  {toc}:toc  {f}:links  {y}:copy  {m}:mark  za:fold  {k.Label(EditorAction.ToggleTheme, "[")}:theme  {o}:browser  {q}:help  {quit}:quit ",
            $"{j}/{kk} gg/G  Ctrl+f/b page  {find}:find  {toc}:toc  {f}:links  {m}:mark  {q}:help  {quit}:quit ",
            $"{j}/{kk}  Ctrl+f/b  {find}:find  {toc}:toc  {f}:links  {m}:mark  {q}:help  {quit}:quit ",
            $"{j}/{kk} {find}:find {toc}:toc {q}:help {quit}:quit ",
        ];
        int leftW = TextWidth.Of(left);
        string help = hints.FirstOrDefault(h => leftW + TextWidth.Of(h) <= width) ?? "";
        var sb = new StringBuilder();
        sb.Append(left);
        int helpW = TextWidth.Of(help);
        int hintIndex = help.IndexOf(widthHint, StringComparison.Ordinal);
        _widthButton = hintIndex < 0 ? -1 : width - helpW + TextWidth.OfPrefix(help, hintIndex);
        _widthButtonEnd = _widthButton + TextWidth.Of(widthHint);
        int padding = width - leftW - helpW;
        if (padding > 0) sb.Append(new string(' ', padding));
        sb.Append(help);
        var text = TextWidth.TrimToWidth(sb.ToString(), width);
        _screen.Write(text);
        _screen.Reset();
    }
    // Invalidated on projection or insertion of reserved rows, never on ordinary scrolling.
    private Dictionary<string, int>? _frameHeadingRows;
    private readonly List<(int Row, string Crumb, string Title)> _breadcrumbs = [];

    private Dictionary<string, int> HeadingRows()
    {
        if (_frameHeadingRows is not null) return _frameHeadingRows;
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < _lines.Count; i++)
            if (_lines[i].HeadingId is { } id) map.TryAdd(id, i);
        _breadcrumbs.Clear();
        var trail = new List<TocEntry>();
        foreach (var entry in _toc)
        {
            if (!map.TryGetValue(entry.Id, out int row)) continue;
            while (trail.Count > 0 && trail[^1].Level >= entry.Level) trail.RemoveAt(trail.Count - 1);
            trail.Add(entry);
            _breadcrumbs.Add((row, string.Join(Glyphs.Crumb, trail.Select(t => t.Title)), entry.Title));
        }
        return _frameHeadingRows = map;
    }

    /// <summary>"file.md › Section › Subsection" for the heading the viewport is in.</summary>
    private string Breadcrumb()
    {
        var name = _options.DisplayName ?? Path.GetFileName(_currentPath);
        if (_toc.Count == 0) return name;
        HeadingRows();
        int lo = 0, hi = _breadcrumbs.Count;
        while (lo < hi)
        {
            int middle = (lo + hi) / 2;
            if (_breadcrumbs[middle].Row <= _scroll) lo = middle + 1; else hi = middle;
        }
        if (lo == 0) return name;
        var current = _breadcrumbs[lo - 1];
        int room = Math.Max(20, _screen.Width / 2);
        var crumb = name + Glyphs.Crumb + current.Crumb;
        return TextWidth.Of(crumb) <= room ? crumb : Glyphs.Ellipsis + Glyphs.Crumb + Truncate(current.Title, room - 6);
    }

    // ---------------- focused image view ----------------
    // Zoom/pan affect the transform, never the size of the backing store. Always measure the
    // original, even after a sharper Mermaid render arrives with slightly different rounding.
    private void DrawFocusView()
    {
        _forceHardClear = false;
        if (!_options.UseMasrah) _screen.HardClear();
        if (_solidBackground) _screen.FillBackground(_theme.Background, _screen.Height, _screen.Width);

        DiagramResult? baseResult = null;
        if (_focusKey is not null) _diagramResults.TryGetValue(_focusKey, out baseResult);

        if (baseResult is null || baseResult.Status != DiagramStatus.Ready || baseResult.Png is null)
        {
            _screen.MoveTo(0, 0).SetForeground(_theme.Muted).Write("Image not available — press esc to close.");
            DrawFocusHint();
            return;
        }
        if (_graphicsMode == GraphicsMode.None)
        {
            _screen.MoveTo(0, 0).SetForeground(_theme.Muted).Write("Inline graphics are disabled in this terminal.");
            DrawFocusHint();
            return;
        }

        var key = _focusKey!;
        var result = FocusSource(key, baseResult);
        var view = FocusGeometry(baseResult);
        _focusPanCols = view.PanX;
        _focusPanRows = view.PanY;
        bool fast = _focusSettleAt != 0;
        var pitch = FocusPitch;
        if (!fast) MaybeRequestFocusHiRes(key, baseResult, (int)Math.Round(view.Width * pitch.Width));
        if (!ReferenceEquals(_focusTexture?.Source, result))
        {
            ClearFocusTexture();
            _focusTexture = new FocusTexture(result);
        }
        if (_theme.IsDark && FocusLabel(key) == "image" && !_lightCardDecision.ContainsKey(key))
        {
            using var sample = RenderContentToFit(result, 64, 64);
            if (sample != null) NeedsLightCard(key, sample);
        }
        bool blocks = _graphicsMode == GraphicsMode.HalfBlock;
        bool stretch = _options.UseMasrah || _graphicsMode != GraphicsMode.Sixel;
        var (w, h) = view.Samples(pitch.Width, pitch.Height, fast && stretch && !blocks);
        var crop = _focusTexture!.Render(view, w, h, MediaPaper(_theme.IsDark && _lightCardDecision.GetValueOrDefault(key)), fast);
        if (crop == null)
        {
            _screen.MoveTo(0, 0).SetForeground(_theme.Muted).Write("Image could not be decoded.");
            DrawFocusHint();
            return;
        }
#if MASRAH
        if (_screen is MasrahScreen presenter)
        {
            presenter.DrawFocus(crop, new(view.X, view.Y, view.VisibleColumns, view.VisibleRows), pitch);
            DrawFocusHint();
            return;
        }
#endif
        if (blocks)
        {
            var lines = HalfBlockEncoder.Encode(crop, ImagePaper, _screen.Colors);
            for (int i = 0; i < lines.Count && view.Y + i < ViewportHeight; i++)
            {
                _screen.MoveTo(view.Y + i, view.X);
                _screen.WriteEscape(lines[i]);
            }
        }
        else
        {
            _screen.MoveTo(view.Y, view.X);
            _screen.WriteEscape(_graphicsMode switch
            {
                GraphicsMode.Kitty => KittyEncoder.Encode(crop, view.VisibleColumns, view.VisibleRows, KittyEncoder.IdFor("focus")),
                GraphicsMode.ITerm2 => ITerm2Encoder.Encode(crop, view.VisibleColumns, view.VisibleRows),
                _ => SixelEncoder.Encode(crop, ImagePaper),
            });
        }

        DrawFocusHint();
    }

    /// <summary>Returns the best-available render for the focused key: the hi-res one when ready, else the base.</summary>
    private DiagramResult FocusSource(string key, DiagramResult baseResult)
    {
        if (_focusHiResKey == key && _focusHiResResult is { Status: DiagramStatus.Ready, Png: not null } hi)
            return hi;
        return baseResult;
    }

    /// <summary>
    /// When the focused mermaid diagram would be upscaled at the current zoom (mermaid is PNG-only),
    /// kicks off a crisper re-render at a higher device scale in the background and swaps it in when
    /// ready. Vector diagrams (SVG) and raster images don't need this — the former re-rasterize
    /// locally, the latter can't exceed their native resolution.
    /// </summary>
    private void MaybeRequestFocusHiRes(string key, DiagramResult baseResult, int displayWidthPx)
    {
        if (baseResult.Svg is not null || baseResult.PixelWidth <= 0) return;
        if (!_pendingDiagrams.TryGetValue(key, out var req) || req.Kind != DiagramKind.Mermaid) return;

        int haveWidth = (_focusHiResKey == key && _focusHiResResult is { PixelWidth: > 0 } hi)
            ? hi.PixelWidth : baseResult.PixelWidth;
        if (haveWidth >= displayWidthPx) return;   // already sharp enough for this zoom

        double needed = displayWidthPx / (double)baseResult.PixelWidth;
        double bucket = NextScaleBucket(needed);
        if (bucket <= _focusHiResScale || _focusHiResInFlight > 0) return;

        _focusHiResInFlight = bucket;
        var theme = _diagramTheme;
        _ = Task.Run(async () =>
        {
            try
            {
                var hires = await _diagrams.RenderAtScaleAsync(req, theme, bucket, _lifetimeCts.Token);
                lock (_stateLock)
                {
                    if (!_focusMode || _focusKey != key || _focusHiResInFlight != bucket) return;
                    _focusHiResInFlight = 0;
                    if (hires.Status == DiagramStatus.Ready && hires.Png is not null && _diagramTheme == theme &&
                        ReferenceEquals(_diagramResults.GetValueOrDefault(key), baseResult))
                    {
                        _focusHiResKey = key;
                        _focusHiResResult = hires;
                        _focusHiResScale = bucket;
                        ClearFocusTexture();
                        _forceHardClear = true;
                        _dirty = true;
                    }
                }
            }
            catch { lock (_stateLock) { if (_focusKey == key && _focusHiResInFlight == bucket) _focusHiResInFlight = 0; } }
        });
    }

    /// <summary>Rounds a required scale up to the next discrete bucket, so we re-render a bounded number of times.</summary>
    private static double NextScaleBucket(double needed)
    {
        foreach (var b in FocusScaleBuckets)
            if (b >= needed) return b;
        return FocusScaleBuckets[^1];
    }
    private static readonly double[] FocusScaleBuckets = { 1.5, 2, 3, 4, 6, 8 };

    private void DrawFocusHint()
    {
        int row = _screen.Height - 1;
        _screen.MoveTo(row, 0).ClearLine();
        _screen.SetBackground(_theme.IsDark ? new Rgb(22, 27, 34) : new Rgb(246, 248, 250));
        _screen.SetForeground(_theme.Muted);

        // Surface a transient status message (e.g. "Opened in browser") on the left; otherwise show
        // the focus label + zoom level. The render loop clears expired messages and marks dirty.
        string left;
        if (_statusMessage is not null && DateTime.UtcNow <= _statusUntil)
        {
            left = " " + _statusMessage;
        }
        else
        {
            string kind = _focusKey is not null ? FocusLabel(_focusKey) : "image";
            string zoom = _focusZoom == 0 ? "fit 100%" : $"{Math.Round(FocusViewport.Magnification(_focusZoom) * 100)}%";
            string sharpening = _focusHiResInFlight > 0 ? "  sharpening…" : "";
            left = $" Focus {kind}  [{zoom}]{sharpening}";
        }
        int width = _screen.Width;
        var gallery = ReadyImageKeysInOrder();
        int current = _focusKey == null ? -1 : gallery.IndexOf(_focusKey);
        string count = current < 0 ? "" : $" {current + 1}/{gallery.Count} ";
        string[] hints = [ _focusZoom <= 0 ? "←/→ or p/n prev/next  wheel or +/- zoom  0 fit  o app  b browser  Esc close " :
            "p/n prev/next  drag or arrows pan  wheel or +/- zoom  0 fit  Esc close ", "p/n prev/next  +/- zoom  0 fit  Esc close ", "p/n  +/-  0 fit  Esc ", "Esc " ];
        int available = width - count.Length - Math.Min(25, TextWidth.Of(left));
        string help = hints.FirstOrDefault(h => TextWidth.Of(h) < available) ?? "";
        int room = width - TextWidth.Of(help) - count.Length;
        string label = TextWidth.TrimToWidth(left, room);
        _screen.SetForeground(_theme.Accent).SetStyle(CellStyle.Bold).Write(count).SetStyle(CellStyle.None)
            .SetForeground(_theme.Text).Write(label).Write(new string(' ', Math.Max(0, room - TextWidth.Of(label))))
            .SetForeground(_theme.Link).Write(help);
        _screen.Reset();
    }

    private static string FocusLabel(string key) =>
        key.StartsWith("img-") || key.StartsWith("imgrp-") ? "image" : "diagram";

}
