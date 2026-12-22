using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Readmd.Core;

/// <summary>Width relative to the document pane, after the outline, source and scrollbar.</summary>
[JsonConverter(typeof(ReadingWidthConverter))]
public readonly record struct ReadingWidth
{
    private enum Unit { Auto, Columns, Percent }
    private readonly Unit unit;
    private readonly int amount;
    private ReadingWidth(Unit unit, int amount) => (this.unit, this.amount) = (unit, amount);

    public static ReadingWidth Auto => default;
    public static ReadingWidth Full => Columns(0);
    public static ReadingWidth Columns(int count) => new(Unit.Columns, count);
    public int? ColumnLimit => unit == Unit.Columns ? amount : null;
    public const string Help = "auto, full (0), a percentage (1%–100%) or at least 20 columns";

    public static bool TryParse(string? text, out ReadingWidth width)
    {
        width = Auto;
        var s = text.AsSpan().Trim();
        if (s.Equals("auto", StringComparison.OrdinalIgnoreCase)) return true;
        if (s.Equals("full", StringComparison.OrdinalIgnoreCase)) { width = Full; return true; }
        bool percent = s.EndsWith("%");
        if (!int.TryParse(percent ? s[..^1] : s, NumberStyles.None, CultureInfo.InvariantCulture, out int n)) return false;
        if (percent ? n is < 1 or > 100 : n is > 0 and < 20) return false;
        width = percent ? new(Unit.Percent, n) : Columns(n);
        return true;
    }

    public int Resolve(int available, bool gutters = true)
    {
        available = Math.Max(1, available);
        return unit switch
        {
            Unit.Columns when amount >= 20 => Math.Min(available, amount),
            Unit.Percent => Math.Min(available, Math.Max(20, (int)((long)available * amount / 100))),
            Unit.Auto when gutters => available - 2 * Math.Clamp((available - 40) / 32, 0, 4),
            _ => available
        };
    }

    // The print renderer internally reserves its final column. With no TTY an explicit
    // column count supplies the page size; an unbounded pipe still has a sensible fallback.
    public int PrintWidth(int? terminalColumns)
    {
        if (terminalColumns is > 0) return Resolve(terminalColumns.Value - 1, gutters: false) + 1;
        return ColumnLimit is >= 20 ? Math.Min(amount, 16384) + 1 : Resolve(99, gutters: false) + 1;
    }

    public override string ToString() => unit switch
    {
        Unit.Auto => "auto", Unit.Percent => $"{amount}%", _ when amount == 0 => "full",
        _ => amount.ToString(CultureInfo.InvariantCulture)
    };
}

public sealed class ReadingWidthConverter : JsonConverter<ReadingWidth>
{
    public override ReadingWidth Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int n)) return ReadingWidth.Columns(n);
        if (reader.TokenType == JsonTokenType.String && ReadingWidth.TryParse(reader.GetString(), out var width)) return width;
        throw new JsonException("maxWidth must be " + ReadingWidth.Help);
    }

    public override void Write(Utf8JsonWriter writer, ReadingWidth value, JsonSerializerOptions options)
    {
        if (value.ColumnLimit is { } n) writer.WriteNumberValue(n);
        else writer.WriteStringValue(value.ToString());
    }
}
