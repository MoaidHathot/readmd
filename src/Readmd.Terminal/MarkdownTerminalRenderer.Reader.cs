#if MASRAH
using Markdig.Extensions.Tables;
using Masrah.Markdown;
using static Readmd.Terminal.MasrahScreen;

namespace Readmd.Terminal;

public sealed partial class MarkdownTerminalRenderer
{
    // Reuse the shared table layout. Link ordinals are opaque here: the viewer resolves and
    // confirms URLs using exactly the same policy as ordinary paragraphs.
    private void EmitReaderTable(List<List<List<StyledSpan>>> rows, List<bool> headers, List<TableColumnAlign?> aligns, int indent, bool badges = false, List<int>? sourceRows = null)
    {
        var table = new List<MarkdownTableRow>();
        for (int i = 0; i < rows.Count; i++)
        {
            var cells = new List<MarkdownCell>();
            for (int c = 0; c < rows[i].Count; c++)
            {
                var runs = new List<MarkdownRun>();
                var images = new List<MarkdownImage>();
                foreach (var span in rows[i][c])
                {
                    if (span.ImageSource is { Length: > 0 } src)
                    {
                        var key = ImageKey(src);
                        _pendingImages[key] = src;
                        images.Add(new(key, string.IsNullOrWhiteSpace(span.Text) ? "image" : span.Text, span.LinkId?.ToString()));
                    }
                    else runs.Add(new(span.Text, ToInk(span.Color ?? Theme.Text), (Masrah.CellStyle)span.Style,
                        span.Background is { } bg ? ToInk(bg) : null, span.LinkId?.ToString()));
                }
                var align = aligns.ElementAtOrDefault(c) switch
                {
                    TableColumnAlign.Right => TextAlignment.Right, TableColumnAlign.Center => TextAlignment.Center,
                    _ => TextAlignment.Left
                };
                cells.Add(new(runs, images, align));
            }
            table.Add(new(headers[i], cells) { SourceLine = sourceRows?[i] ?? 0 });
        }
        var options = new MarkdownOptions
        {
            Theme = MarkdownThemes.GitHubDark with { Background = ToInk(Theme.Background), Surface = ToInk(Theme.BackgroundElevated),
                Text = ToInk(Theme.Text), Muted = ToInk(Theme.Muted) },
            MaximumImageRows = badges ? Math.Min(ImageRowLimit, 2) : ImageRowLimit,
            ImageZoom = badges ? 1 : ImageZoom,
            CellAspect = CellAspect,
            Ascii = Glyphs.Ascii
        };
        static Rgb? Color(Masrah.Rgb? c) => c is { } v ? new(v.R, v.G, v.B) : null;
        static int? Id(string? value) => int.TryParse(value, out int id) ? id : null;
        int first = _lines.Count;
        foreach (var row in MarkdownTable.Layout(table, Math.Max(1, _width - indent), options))
        {
            var line = new DisplayLine
            {
                LineBackground = badges ? null : Color(row.Background), SourceLine = row.SourceLine,
                JoinedSource = row.JoinedSource is { } joined ? (joined.Column + indent, joined.Line) : null
            };
            if (indent != 0) line.Spans.Add(new(new string(' ', indent)));
            foreach (var run in row.Runs)
                line.Spans.Add(new(run.Text, Color(run.Ink), (CellStyle)run.Style, Id(run.Link), Color(run.Background)));
            foreach (var p in row.Media)
                (line.Media ??= []).Add(new(p.Image.Source, p.Image.Alt, Id(p.Image.Link), p.Area.X + indent,
                    p.Area.Y, p.Area.Width, p.Area.Height));
            // A media-only row is not a paragraph separator; keep it through trimming and folds.
            if (line.Media != null && line.Spans.Count == 0) line.Spans.Add(new(" "));
            _lines.Add(line);
        }
        if (!badges)
        {
            string tsv = string.Join('\n', rows.Select(row => string.Join('\t', row.Select(cell =>
                string.Concat(cell.Select(s => s.Text)).ReplaceLineEndings(" ").Replace('\t', ' ')))));
            TagBlock(first, BlockKind.Table, 0, text: tsv);
        }
    }
}
#endif
