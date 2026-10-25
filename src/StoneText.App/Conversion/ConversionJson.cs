using System.Text.Json;
using System.Text.Json.Serialization;

namespace StoneText.App.Conversion;

/// <summary>
/// The one JSON shape of the conversion files: snake_case property names, indented UTF-8 without
/// a BOM, and string enums in snake_case. Every checkpoint, record, and recovery file uses it, so
/// a reader never has to guess between two conventions.
/// </summary>
internal static class ConversionJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public static byte[] SerializeToUtf8<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);
}
