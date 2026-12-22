#if MASRAH
using Masrah;
using Masrah.Markdown;
using static Readmd.Terminal.MasrahScreen;

namespace Readmd.Terminal;

public sealed partial class TerminalViewer
{
    private MarkdownEditor? _editor;
    private MarkdownFile? _editFile;
    private bool _confirmClose, _previewOnly, _previousSource, _previousSidebar;
    private long _previewAt = long.MaxValue;
    private string? _editorMessage;
    internal MarkdownEditor? Editor => _editor;

    private Theme SourceTheme => new(_theme.Name, ToInk(_theme.Background), ToInk(_theme.BackgroundElevated),
        ToInk(_theme.Link), ToInk(_theme.H1), ToInk(_theme.Code), ToInk(_theme.Text), ToInk(_theme.Muted),
        ToInk(_theme.H3), ToInk(_theme.Accent), ToInk(_theme.Accent));

    private void BeginEditing()
    {
        if (!_options.UseMasrah || _slideMode || _options.DisplayName != null || _editor != null)
        { SetStatus("Open a local Markdown file in the Masrah reader to edit."); return; }
        try
        {
            int row = ActiveLineIndex();
            int line = row < 0 ? 1 : Math.Max(1, _lines[row].SourceLine);
            var file = MarkdownFile.Open(_currentPath, _resolver.Root, _currentMarkdown);
            var editor = new MarkdownEditor(file.Text, line, _options.TabSize, TextWidth.ElementWidth);
            _editor = editor; _editFile = file;
            _previousSource = _sourcePane; _previousSidebar = _sidebar;
            _sidebar = false; _sourcePane = true; _previewOnly = _confirmClose = false;
            _hoverLink = -1; _statusMessage = _editorMessage = null;
            _pendingChord.Clear(); _count = 0;
            ClearSearchAndSelection();
            _revision++; // retire background document work before installing an in-memory preview
            ReflowForResize();
            FollowEditor();
            _dirty = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { SetStatus("Read-only: " + ex.Message, 5); }
    }

    private void FollowEditor()
    {
        if (_editor == null) return;
        int source = _editor.Line;
        int row = -1;
        for (int i = 0; i < _lines.Count; i++)
        {
            int line = _lines[i].SourceLine;
            if (line <= 0) continue;
            row = i;
            if (line >= source || _lines[i].JoinedSource?.Line == source) break;
        }
        if (row >= 0 && (row < _scroll || row >= _scroll + ViewportHeight - 1)) ScrollTo(row - ViewportHeight / 3);
    }

    // Debounce parsing independently of the source caret. No external renderer or image
    // loader receives an unsaved revision. Existing cached illustrations remain available.
    private void RefreshDraft(bool force = false)
    {
        if (_editor == null || _previewAt == long.MaxValue || (!force && Environment.TickCount64 < _previewAt)) return;
        lock (_stateLock)
        {
            _previewAt = long.MaxValue;
            try
            {
                var parsed = ParseToLines(_currentPath, _editor.Text);
                ApplyParsed(parsed, keepScrollAnchor: true);
                KickoffHighlights(parsed.PendingHighlights);
                FollowEditor();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            { _editorMessage = "Preview unavailable: " + ex.Message; }
            _dirty = true;
        }
    }

    private bool SaveDraft()
    {
        try
        {
            int images = SaveWithImages(_editor!.Text);
            _currentMarkdown = _editFile!.Text;
            _sourceLines = null;
            _editor.MarkSaved();
            _editorMessage = images == 0 ? "Saved" : $"Saved · {images} image{(images == 1 ? "" : "s")} in assets/";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _editorMessage = "Save failed: " + ex.Message;
            return false;
        }
    }

    private void EndEditing()
    {
        int line = _editor!.Line;
        string restored = _currentMarkdown;
        if (!_editFile!.IsCurrent())
        {
            try { restored = _editFile.ReadCurrent(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { SetStatus("Disk file unavailable: " + ex.Message, 4); }
        }
        DiscardDraftImages();
#if MASRAH_CONTENT
        _editor.Dispose();
#endif
        _editor = null; _editFile = null;
        _confirmClose = _previewOnly = false;
        _sourcePane = _previousSource; _sidebar = _previousSidebar;
        _previewAt = long.MaxValue;
        LoadMarkdown(_currentPath, restored, pushHistory: false);
        GoToSourceLine(line);
    }

    private void EditorKey(KeyEvent key)
    {
        var editor = _editor!;
        _dirty = true;
        if (_imagePath != null) { ImagePathKey(key); return; }
        if (_confirmClose)
        {
            if (key.Kind == KeyKind.Escape) _confirmClose = false;
            else if (key.Kind == KeyKind.Char && key.Plain && key.Char is 's' or 'S' or 'd' or 'D')
            {
                _confirmClose = false;
                if (key.Char is 'd' or 'D' || SaveDraft()) EndEditing();
            }
            return;
        }
        if (key is { Ctrl: true, Char: 's' } or { Kind: KeyKind.Function, Number: 2 }) { SaveDraft(); return; }
        if (key is { Ctrl: true, Char: 'c' or 'x' } && editor.Selection.Length != 0)
        {
            Clipboard.Copy(editor.Selection, _screen);
            if (key.Char == 'c') { _editorMessage = "Copied"; return; }
            key = new KeyEvent(KeyKind.Delete);
        }
        if (key.Kind == KeyKind.Escape || key is { Ctrl: true, Char: 'c' })
        {
            if (_previewOnly) { ToggleEditorPreview(); return; }
            if (editor.Modified) _confirmClose = true;
            else EndEditing();
            return;
        }
        if (key is { Ctrl: true, Char: 'p' } or { Kind: KeyKind.Function, Number: 4 })
        { ToggleEditorPreview(); return; }
        if (key.Ctrl && key.Kind is KeyKind.MouseScrollUp or KeyKind.MouseScrollDown)
        { ZoomWheel(key); _editorMessage = _statusMessage; return; }
        if (_previewOnly)
        {
            switch (key.Kind)
            {
                case KeyKind.Home: ScrollTo(0); break;
                case KeyKind.End: ScrollTo(_lines.Count); break;
                case KeyKind.Down: case KeyKind.MouseScrollDown: ScrollBy(2); break;
                case KeyKind.Up: case KeyKind.MouseScrollUp: ScrollBy(-2); break;
                case KeyKind.PageUp: ScrollBy(-ViewportHeight); break;
                case KeyKind.PageDown: ScrollBy(ViewportHeight); break;
            }
            return;
        }
        if (IsPasteKey(key)) { PasteClipboard(ClipboardRequest.ImageOrText); return; }
        if (key is { Kind: KeyKind.Function, Plain: true, Shift: false, Number: 6 }) { PasteClipboard(ClipboardRequest.Image); return; }
        if (key is { Kind: KeyKind.Function, Plain: true, Shift: false, Number: 7 }) { _imagePath = new(); _editorMessage = null; return; }
        if (DragReader(key)) return;
        if (key.Kind == KeyKind.MouseClick && SourceWidth > 0)
        {
            int divider = _screen.Width - 1 - SourceWidth;
            if (key.MouseCol == divider) { _draggingSource = true; return; }
            if (key.MouseCol < divider)
            {
                int row = _scroll + key.MouseRow;
                if ((uint)row < _lines.Count && _lines[row].SourceLine > 0)
                {
                    var line = _lines[row];
                    editor.GoToLine(line.JoinedSource is { } joined && key.MouseCol - ContentOffset >= joined.Column ? joined.Line : line.SourceLine);
                }
                return;
            }
        }
        if (key.Kind is KeyKind.MouseScrollUp or KeyKind.MouseScrollDown && SourceWidth > 0 && key.MouseCol < _screen.Width - SourceWidth)
        { ScrollBy(key.Kind == KeyKind.MouseScrollDown ? _wheelLines : -_wheelLines); return; }
        var input = EditorInput(key);
        if (input == null) return;
#if MASRAH_CONTENT
        var before = editor.Revision;
#else
        var before = editor.Text;
#endif
        _editorMessage = null;
        if (!editor.Handle(input) && input is PasteInput or KeyInput { IsText: true }) _editorMessage = "Document size limit reached";
#if MASRAH_CONTENT
        if (before != editor.Revision) _previewAt = Environment.TickCount64 + 60;
#else
        if (!ReferenceEquals(before, editor.Text)) _previewAt = Environment.TickCount64 + 60;
#endif
        else if (_previewAt == long.MaxValue) FollowEditor();
    }

    private void ToggleEditorPreview()
    {
        RefreshDraft(force: true);
        _previewOnly = !_previewOnly;
        _sourcePane = !_previewOnly;
        ReflowForResize();
        FollowEditor();
    }

    private static InputEvent? EditorInput(KeyEvent key)
    {
        ConsoleModifiers modifiers = (key.Ctrl ? ConsoleModifiers.Control : 0) | (key.Alt ? ConsoleModifiers.Alt : 0) | (key.Shift ? ConsoleModifiers.Shift : 0);
        if (key.Kind == KeyKind.Paste) return new PasteInput(key.Text ?? "");
        if (IsMouse(key))
        {
            var kind = key.Kind switch
            {
                KeyKind.MouseScrollUp => MouseKind.WheelUp, KeyKind.MouseScrollDown => MouseKind.WheelDown,
                KeyKind.MouseDrag => MouseKind.Move, KeyKind.MouseDragEnd => MouseKind.Release, _ => MouseKind.Press
            };
            return new MouseInput(kind, key.Kind == KeyKind.MouseRightClick ? 2 : 0, key.MouseCol, key.MouseRow, modifiers);
        }
        var code = key.Kind switch
        {
            KeyKind.Enter => ConsoleKey.Enter, KeyKind.Backspace => ConsoleKey.Backspace, KeyKind.Delete => ConsoleKey.Delete,
            KeyKind.Tab => ConsoleKey.Tab, KeyKind.Home => ConsoleKey.Home, KeyKind.End => ConsoleKey.End,
            KeyKind.Left => ConsoleKey.LeftArrow, KeyKind.Right => ConsoleKey.RightArrow, KeyKind.Up => ConsoleKey.UpArrow,
            KeyKind.Down => ConsoleKey.DownArrow, KeyKind.PageUp => ConsoleKey.PageUp, KeyKind.PageDown => ConsoleKey.PageDown,
            KeyKind.Char when char.IsAsciiLetter(key.Char) => (ConsoleKey)char.ToUpperInvariant(key.Char), _ => (ConsoleKey)0
        };
        return new KeyInput(code, key.Char, modifiers) { AssociatedText = key.Text };
    }

    private void DrawEditorStatus()
    {
        var editor = _editor!;
        int width = _screen.Width;
        if (_imagePath != null)
        {
            DrawPrompt(_imagePath, " Image path: ", _editorMessage ?? "Enter import as PNG  Esc cancel ");
            return;
        }
        string prefix = $" EDIT{(editor.Modified ? "*" : "")}  {editor.Line}:{editor.Column}  ";
        string text = _confirmClose ? (width < 48 ? "S save D drop Esc back" : " Unsaved changes   S save & close   D discard   Esc keep editing") :
            _previewOnly ? $" PREVIEW   {_editorMessage ?? "Ctrl+P / Esc return to editing"}" :
            prefix + (_editorMessage ?? EditorHints(width - prefix.Length, OperatingSystem.IsWindows()));
        text = TextWidth.TrimToWidth(text, width);
        _screen.MoveTo(ViewportHeight, 0).Reset().SetForeground(_confirmClose ? _theme.Accent : _theme.Text)
            .SetBackground(_theme.BackgroundElevated).Write(text).Write(new string(' ', width - TextWidth.Of(text))).Reset();
    }

    internal static string EditorHints(int room, bool windows)
    {
        string paste = windows ? "Ctrl+V paste  F6 image  F7 file" : "Terminal paste  F7 image file";
        string image = windows ? "Ctrl+V/F6 image  F7 file" : "F7 image file";
        string[] choices = [
            $"Ctrl+S/F2 save   {paste}   Ctrl+Z/Y undo/redo   Ctrl+P/F4 preview   Esc close",
            $"Ctrl+S save  {paste}  Ctrl+P preview  Esc close",
            $"F2 save  {paste}  F4 preview  Esc",
            $"F2 save  {image}  Esc", image, windows ? "F6 image F7 file" : "F7 image", windows ? "F6 image" : "F7 file"
        ];
        return choices.FirstOrDefault(s => s.Length <= room) ?? "";
    }
}
#endif
