using Readmd.Core;

namespace Readmd.Terminal;

public sealed partial class TerminalViewer
{
    private readonly record struct Suggestion(string Value, string Hint, string Insert, int From, int To);
    private List<Suggestion>? _suggestions;
    private int _selectedSuggestion = -1, _suggestionFirst, _suggestionTop = int.MaxValue;
    internal string CommandText => _command.Text;
    internal int CommandCaret => _command.Caret;

    private void ResetSuggestions()
    {
        _suggestions = null;
        _selectedSuggestion = -1;
        _suggestionTop = int.MaxValue;
    }

    private void AcceptSuggestion(int index)
    {
        var choices = Suggestions();
        if ((uint)index >= choices.Count) return;
        var choice = choices[index];
        _command.Replace(choice.From, choice.To, choice.Insert);
        _commandHistoryIndex = -1;
        ResetSuggestions();
    }

    private List<Suggestion> Suggestions()
    {
        if (_suggestions != null) return _suggestions;
        var results = _suggestions = [];
        string text = _command.Text;
        int cursor = _command.Caret;
        int start = 0;
        while (start < text.Length && text[start] == ' ') start++;
        if (start > cursor || _command.Left != _command.Right) return results;
        int end = text.IndexOf(' ', start);
        if (end < 0) end = text.Length;
        if (cursor <= end)
        {
            var prefix = text[start..cursor];
            var exact = ResolveCommand(prefix);
            foreach (var cmd in CommandCatalog.OrderBy(c => c.Name == exact ? 0 : c.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? 1 : 2))
            {
                if (!cmd.AllNames.Any(s => s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) continue;
                results.Add(new(cmd.Name, cmd.Desc, cmd.Name + (end == text.Length ? " " : ""), start, end));
            }
            return results;
        }
        string? name = ResolveCommand(text[start..end]);
        start = end + 1;
        while (start < cursor && text[start] == ' ') start++;
        string suffix = "";
        if (name == "set")
        {
            int separator = text.IndexOfAny(['=', ' '], start);
            if (separator >= 0 && separator < cursor)
            {
                name = text[start..separator].ToLowerInvariant() switch
                {
                    "bg" or "background" => "bg", "maxwidth" => "width", "maximagerows" => "image-rows",
                    var option => option
                };
                start = separator + 1;
            }
            else if (separator < 0) suffix = "=";
        }
        end = name == "edit" ? text.Length : text.IndexOfAny([' ', '='], cursor);
        if (end < 0) end = text.Length;
        string arg = text[start..cursor];
        void Add(string value, string hint)
        {
            if (value.StartsWith(arg, StringComparison.OrdinalIgnoreCase)) results.Add(new(value, hint, value + suffix, start, end));
        }
        if (name == "edit")
        {
            if (arg.StartsWith('#'))
                foreach (var item in _toc) Add("#" + item.Id, item.Title);
            else if (arg.Length != 0 && !arg.Contains(':'))
            {
                var dir = Path.GetDirectoryName(_currentPath)!;
                foreach (var file in WikiFiles())
                {
                    var path = Path.GetRelativePath(dir, file.Path).Replace('\\', '/');
                    if (arg.StartsWith("./", StringComparison.Ordinal)) path = "./" + path;
                    Add(path, "Markdown");
                    if (results.Count >= 50) break;
                }
            }
            return results;
        }
        IEnumerable<string> values = name switch
        {
            "theme" => BuiltInThemes.Names.Concat(ThemeCycle).Concat(_options.NamedThemes?.Keys ?? []).Distinct(StringComparer.OrdinalIgnoreCase),
            "graphics" => ["sixel", "kitty", "iterm2", "half-block", "none"],
            "set" => ["theme", "graphics", "width", "image-rows", "bg", "ascii", "wheel"],
            "width" => ["auto", "full", "90%", "80%", "100", "reset"],
            "image-rows" => ["auto", "16", "24", "32", "48"],
            "bg" => ["solid", "terminal"],
            "ascii" or "slides" or "notes" or "mouse" => ["on", "off"],
            "zoom" => ["reset", "-3", "3", "6"],
            "help" => ["commands"], "copy" => ["all"], _ => []
        };
        foreach (var value in values) Add(value, name!);
        return results;
    }

    private int CompletionRows => Math.Min(Suggestions().Count, Math.Min(6, ViewportHeight / 2));

    private void DrawCommandBar()
    {
        int width = _screen.Width;
        var choices = Suggestions();
        int visible = CompletionRows;
        _suggestionTop = ViewportHeight - visible;
        _suggestionFirst = Math.Clamp(_selectedSuggestion - visible / 2, 0, choices.Count - visible);
        int labelWidth = Math.Min(24, Math.Max(9, width / 3));
        for (int i = 0; i < visible; i++)
        {
            int index = _suggestionFirst + i;
            var entry = choices[index];
            bool selected = index == _selectedSuggestion;
            var bg = selected ? _theme.SelectionBackground : _theme.BackgroundElevated;
            string label = TextWidth.TrimToWidth(entry.Value, labelWidth - 2);
            string hint = TextWidth.TrimToWidth(entry.Hint, width - labelWidth - 3);
            _screen.MoveTo(_suggestionTop + i, 0).Reset().SetBackground(bg)
                .SetForeground(selected ? _theme.SelectionForeground : _theme.Link)
                .Write(selected ? "> " : "  ").Write(label).Write(new string(' ', labelWidth - TextWidth.Of(label)))
                .SetForeground(selected ? _theme.SelectionForeground : _theme.Muted.Mix(_theme.Text, .35)).Write(hint)
                .Write(new string(' ', Math.Max(0, width - labelWidth - 2 - TextWidth.Of(hint))));
        }
        DrawPrompt(_command, " :", "Tab complete  ↑↓ choose  Ctrl+P/N history  Esc cancel ");
    }

    private void DrawPrompt(CommandLineEdit edit, string label, string keys)
    {
        var paper = _theme.CodeBackground;
        int width = _screen.Width;
        label = TextWidth.TrimToWidth(label, Math.Max(0, width - 1));
        int col = TextWidth.Of(label), start = edit.VisibleStart(width - col);
        _screen.MoveTo(ViewportHeight, 0).Reset().SetBackground(paper).SetForeground(_theme.Accent).Write(start == 0 || label.Length == 0 ? label : "<" + label[1..]);
        for (int i = start; i <= edit.Text.Length;)
        {
            bool caret = i == edit.Caret, marked = i >= edit.Left && i < edit.Right;
            string glyph = i == edit.Text.Length ? (caret ? Glyphs.Cursor : "") : System.Globalization.StringInfo.GetNextTextElement(edit.Text, i);
            int cells = TextWidth.Of(glyph);
            if (col + cells > width) break;
            _screen.SetBackground(caret ? _theme.Accent : marked ? _theme.SelectionBackground : paper)
                .SetForeground(caret ? _theme.Background : marked ? _theme.SelectionForeground : _theme.Text).Write(glyph);
            col += cells;
            if (i == edit.Text.Length) break;
            i += glyph.Length;
        }
        var guide = col + keys.Length + 2 < width ? keys : "";
        _screen.SetBackground(paper).SetForeground(_theme.Muted).Write(new string(' ', width - col - guide.Length)).Write(guide).Reset();
    }
}
