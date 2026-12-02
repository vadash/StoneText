using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GoldenCapture;

internal static class JsonIo
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static T Read<T>(string path)
    {
        string json = File.ReadAllText(path, Encoding.UTF8);
        return JsonSerializer.Deserialize<T>(json, Options)
            ?? throw new InvalidOperationException($"JSON file '{path}' is empty or null.");
    }

    public static void Write<T>(string path, T value)
    {
        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string json = JsonSerializer.Serialize(value, Options)
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        File.WriteAllText(fullPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}

internal sealed class Manifest
{
    [JsonPropertyName("runs")]
    public Dictionary<string, string[]> Runs { get; set; } = [];
}

internal sealed class FixtureChapter
{
    [JsonPropertyName("book")]
    public string Book { get; set; } = "";

    [JsonPropertyName("sourceEpub")]
    public string SourceEpub { get; set; } = "";

    [JsonPropertyName("sourceSpine")]
    public int SourceSpine { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("text")]
    public string Text { get; set; } = "";
}

/// <summary>One captured run, in the same key shape as the pre-change baseline files.</summary>
internal sealed class RunDocument
{
    [JsonPropertyName("run")]
    public string Run { get; set; } = "";

    [JsonPropertyName("head")]
    public string Head { get; set; } = "";

    [JsonPropertyName("capturedAt")]
    public DateTimeOffset CapturedAt { get; set; }

    [JsonPropertyName("entries")]
    public EntryRecord[] Entries { get; set; } = [];

    [JsonPropertyName("concurrency")]
    public int Concurrency { get; set; }

    [JsonPropertyName("chapters")]
    public ChapterRecord[] Chapters { get; set; } = [];

    [JsonPropertyName("result")]
    public ResultRecord Result { get; set; } = new();

    [JsonPropertyName("elapsedMs")]
    public long ElapsedMs { get; set; }
}

internal sealed class EntryRecord
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("model")]
    public string Model { get; set; } = "";
}

internal sealed class ChapterRecord
{
    [JsonPropertyName("fixture")]
    public string Fixture { get; set; } = "";

    [JsonPropertyName("sourceSpine")]
    public int SourceSpine { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("index")]
    public int Index { get; set; }

    [JsonPropertyName("keyed")]
    public KeyedRecord[] Keyed { get; set; } = [];
}

internal sealed class KeyedRecord
{
    [JsonPropertyName("text")]
    public string Text { get; set; } = "";

    [JsonPropertyName("spineIndex")]
    public int SpineIndex { get; set; }

    [JsonPropertyName("charStart")]
    public int CharStart { get; set; }

    [JsonPropertyName("charEnd")]
    public int CharEnd { get; set; }
}

internal sealed class ResultRecord
{
    [JsonPropertyName("characters")]
    public CharacterRecord[] Characters { get; set; } = [];

    [JsonPropertyName("unknownSpans")]
    public SpanRecord[] UnknownSpans { get; set; } = [];

    [JsonPropertyName("failedBlocks")]
    public FailedBlockRecord[] FailedBlocks { get; set; } = [];
}

internal sealed class CharacterRecord
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("displayName")]
    public string DisplayName { get; set; } = "";

    [JsonPropertyName("spans")]
    public SpanRecord[] Spans { get; set; } = [];
}

internal sealed class SpanRecord
{
    [JsonPropertyName("spineIndex")]
    public int SpineIndex { get; set; }

    [JsonPropertyName("charStart")]
    public int CharStart { get; set; }

    [JsonPropertyName("charEnd")]
    public int CharEnd { get; set; }
}

internal sealed class FailedBlockRecord
{
    [JsonPropertyName("spineIndex")]
    public int SpineIndex { get; set; }

    [JsonPropertyName("blockIndex")]
    public int BlockIndex { get; set; }
}

internal sealed class IndexDocument
{
    [JsonPropertyName("head")]
    public string Head { get; set; } = "";

    [JsonPropertyName("capturedAt")]
    public DateTimeOffset CapturedAt { get; set; }

    [JsonPropertyName("runs")]
    public IndexRunRecord[] Runs { get; set; } = [];
}

internal sealed class IndexRunRecord
{
    [JsonPropertyName("run")]
    public string Run { get; set; } = "";

    [JsonPropertyName("characters")]
    public int Characters { get; set; }

    [JsonPropertyName("unknownSpans")]
    public int UnknownSpans { get; set; }

    [JsonPropertyName("failedBlocks")]
    public int FailedBlocks { get; set; }

    [JsonPropertyName("elapsedMs")]
    public long ElapsedMs { get; set; }
}
