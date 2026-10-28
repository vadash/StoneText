using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Text;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// Shared fixtures for the conversion tests: pinned-format MP3 byte builders, a scripted speech
/// provider, a progress collector, and the canned analysis used to reach a ready cast without a
/// worker process.
/// </summary>
internal static class ConversionTestSupport
{
    /// <summary>Bytes per MPEG-2 Layer III 24 kHz mono 96 kbps frame: 72 * 96000 / 24000.</summary>
    public const int NativeFrameBytes = 288;

    /// <summary>Seconds per native frame: 576 samples at 24 kHz.</summary>
    public const double NativeFrameSeconds = 576 / 24000.0;

    public const int NativeSampleRateHz = 24000;

    public const int NativeBitrateBps = 96000;

    /// <summary>The pinned native header: MPEG-2, Layer III, no CRC, 96 kbps, 24 kHz, mono.</summary>
    private static ReadOnlySpan<byte> NativeHeader => [0xFF, 0xF3, 0xA4, 0xC0];

    public static byte[] NativeFrames(int frames)
    {
        byte[] audio = new byte[frames * NativeFrameBytes];
        for (int index = 0; index < frames; index++)
            NativeHeader.CopyTo(audio.AsSpan(index * NativeFrameBytes));
        return audio;
    }

    /// <summary>Complete frames followed by a truncated trailing frame: a partial download shape.</summary>
    public static byte[] PartialFrames(int frames)
    {
        byte[] audio = NativeFrames(frames);
        var trailing = new byte[12];
        NativeHeader.CopyTo(trailing);
        return [.. audio, .. trailing];
    }

    /// <summary>MPEG-2 Layer III 24 kHz 96 kbps with stereo mode bits: the wrong channel layout.</summary>
    public static byte[] StereoFrames(int frames)
    {
        byte[] audio = NativeFrames(frames);
        for (int index = 0; index < frames; index++)
            audio[(index * NativeFrameBytes) + 3] = 0x00;
        return audio;
    }

    /// <summary>MPEG-1 Layer III 44.1 kHz mono 96 kbps frames: the wrong sample rate and version.</summary>
    public static byte[] Mpeg1Frames(int frames)
    {
        const int frameBytes = 313;
        byte[] audio = new byte[frames * frameBytes];
        for (int index = 0; index < frames; index++)
        {
            audio[index * frameBytes] = 0xFF;
            audio[(index * frameBytes) + 1] = 0xFB;
            audio[(index * frameBytes) + 2] = 0x70;
            audio[(index * frameBytes) + 3] = 0xC0;
        }
        return audio;
    }

    /// <summary>Bytes per PCM WAV sample frame at the scripted WAV format: mono 16-bit.</summary>
    public const int WavFrameBytes = 2;

    public const int WavSampleRateHz = 24000;

    /// <summary>A complete RIFF/WAVE file of the given sample frames: PCM, 24 kHz, mono, 16-bit.</summary>
    public static byte[] WavFrames(int frames, int sampleRateHz = WavSampleRateHz, int channels = 1)
    {
        int bits = 16;
        int blockAlign = channels * bits / 8;
        int dataBytes = frames * blockAlign;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)channels);
        writer.Write(sampleRateHz);
        writer.Write(sampleRateHz * blockAlign);
        writer.Write((short)blockAlign);
        writer.Write((short)bits);
        writer.Write("data"u8);
        writer.Write(dataBytes);
        writer.Write(new byte[dataBytes]);
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>The duration of a committed native file, measured as the container its provider declares.</summary>
    public static double MeasuredDuration(string path, TtsAudioFormat format) =>
        NativeAudio.Measure(path, format).DurationSeconds;

    /// <summary>
    /// The duration of a committed native file, measured as the container its extension names. A
    /// test that sums a part's source audio uses this so an exported WAV chunk measures as WAV.
    /// </summary>
    public static double MeasuredDurationOf(string path) =>
        NativeAudio.Measure(path, FormatForExtension(Path.GetExtension(path))).DurationSeconds;

    /// <summary>The scripted format of the container an extension names.</summary>
    public static TtsAudioFormat FormatForExtension(string extension) => extension switch
    {
        ".mp3" => EdgeProvider.NativeFormat,
        ".wav" => ScriptedProviderDescriptions.WavFormat,
        _ => throw new ArgumentOutOfRangeException(nameof(extension), extension, "Not a scripted native container."),
    };

    public static int ScalarCount(string text) => UnicodeText.ScalarCount(text);

    public static AnalysisResult AnalysisFor(string characters, string unknownSpans = "[]") =>
        AnalysisResult.FromJson($$"""{"characters":{{characters}},"unknown_spans":{{unknownSpans}}}""", "inline");

    /// <summary>A JSON array of character rows, each built by <see cref="Character"/>.</summary>
    public static string Characters(params string[] rows) => "[" + string.Join(",", rows) + "]";

    public static string Character(
        string id, string spansJson, string displayName = "Name", int passageCount = 1, string aliasesJson = "[]") =>
        $$"""
        {"character_id":"{{id}}","display_name":"{{displayName}}","passage_count":{{passageCount}},"aliases":{{aliasesJson}},"spans":{{spansJson}}}
        """;

    public static string Span(int spineIndex, int charStart, int charEnd) =>
        $$"""
        {"spine_index":{{spineIndex}},"source_href":"h","char_start":{{charStart}},"char_end":{{charEnd}}}
        """;

    /// <summary>An Edge catalog holding the named voices, all built-in and available.</summary>
    public static TtsCatalogResult CatalogFor(params string[] voiceIds) =>
        CatalogForProvider(EdgeProvider.ProviderId, voiceIds);

    /// <summary>A catalog holding the named voices of one provider, all built-in and available.</summary>
    public static TtsCatalogResult CatalogForProvider(string providerId, params string[] voiceIds) => new(
        voiceIds.Select(voiceId => new VoiceCatalogRecord(
            new VoiceReference(providerId, voiceId),
            BuiltIn: true,
            voiceId,
            Description: null,
            VoiceGender.Unknown,
            VoiceAccent.Us,
            SourceRevision: "fixture-catalog-1",
            Available: true,
            ProblemReason: null)).ToArray(),
        SourceRevision: "fixture-catalog-1",
        RetrievedAt: DateTimeOffset.UnixEpoch);

    public static string Sha256Of(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static string Sha256OfFile(string path) => Sha256Of(File.ReadAllBytes(path));

    /// <summary>A work-tree JSON document, parsed whole so a test can edit one field and write it back.</summary>
    public static JsonNode ReadNode(string path) => JsonNode.Parse(File.ReadAllBytes(path))!;

    public static void WriteJson(string path, JsonNode node) =>
        File.WriteAllText(path, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

    /// <summary>The exported part file names in this conversion's book folder, in name order.</summary>
    public static string[] PartFiles(ReadyWorkflow ready)
    {
        string folder = Path.Combine(
            ready.DataRoot, "books", BookOutput.FolderName("ready", ReadyWorkflow.ConversionId));
        return Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*.opus")
                .Select(path => Path.GetFileName(path)!)
                .Order(StringComparer.Ordinal)
                .ToArray()
            : [];
    }

    /// <summary>The part entries of the recovery record, or an empty list when it names none.</summary>
    public static RecoveryPart[] RecordedParts(ReadyWorkflow ready) => RecordedPartsFrom(ready.Tree.Root);

    /// <summary>
    /// The part entries of the recovery record at a work root, or an empty list when it names none.
    /// A run that cleaned up has no record left, so a test reads this from a captured copy of the
    /// tree taken at the <c>"finalized"</c> report.
    /// </summary>
    public static RecoveryPart[] RecordedPartsFrom(string workRoot)
    {
        string recoveryPath = ConversionWorkTree.Open(workRoot).Recovery;
        if (!File.Exists(recoveryPath))
            return [];
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(recoveryPath));
        if (document.RootElement.TryGetProperty("parts", out JsonElement parts)
            && parts.ValueKind == JsonValueKind.Array)
        {
            return parts.Deserialize<RecoveryPart[]>(ConversionJson.Options) ?? [];
        }
        return [];
    }

    /// <summary>The finished book folder: <c>&lt;DATA&gt;/books/&lt;stem&gt;--&lt;id&gt;</c>.</summary>
    public static string BookFolder(ReadyWorkflow ready) =>
        Path.Combine(ready.DataRoot, "books", BookOutput.FolderName("ready", ReadyWorkflow.ConversionId));

    /// <summary>The two exported metadata copies of the finished book, read as raw bytes.</summary>
    public static (byte[] Audio, byte[] Parent) MetadataCopies(ReadyWorkflow ready)
    {
        string booksParent = Path.Combine(ready.DataRoot, "books");
        string folder = BookOutput.FolderName("ready", ReadyWorkflow.ConversionId);
        return (
            File.ReadAllBytes(BookOutput.AudioMetadataPath(booksParent, folder)),
            File.ReadAllBytes(BookOutput.ParentMetadataPath(booksParent, folder)));
    }

    /// <summary>
    /// The parts the exported metadata records, read from the surviving copy beside the audio. It
    /// is the durable part identity once cleanup has removed the work tree and its recovery record.
    /// </summary>
    public static ExportedPart[] ExportedParts(ReadyWorkflow ready)
    {
        string booksParent = Path.Combine(ready.DataRoot, "books");
        string folder = BookOutput.FolderName("ready", ReadyWorkflow.ConversionId);
        using JsonDocument document = JsonDocument.Parse(
            File.ReadAllBytes(BookOutput.AudioMetadataPath(booksParent, folder)));
        return document.RootElement.GetProperty("parts").Deserialize<ExportedPart[]>(ConversionJson.Options)
            ?? [];
    }

    /// <summary>Every completed part's hash and write time, keyed by file name, in name order.</summary>
    public static Dictionary<string, (string Hash, DateTime Written)> PartState(string bookFolder) =>
        Directory.GetFiles(bookFolder, "*.opus")
            .Order(StringComparer.Ordinal)
            .ToDictionary(
                path => Path.GetFileName(path)!,
                path => (Sha256OfFile(path), File.GetLastWriteTimeUtc(path)));

    /// <summary>Asserts every recorded part is still present with its original bytes and write time.</summary>
    public static void AssertPartsUnchanged(
        Dictionary<string, (string Hash, DateTime Written)> before, string bookFolder)
    {
        foreach ((string name, (string hash, DateTime written)) in before)
        {
            string path = Path.Combine(bookFolder, name);
            Assert.True(File.Exists(path), path);
            Assert.Equal(hash, Sha256OfFile(path));
            Assert.Equal(written, File.GetLastWriteTimeUtc(path));
        }
    }
}
