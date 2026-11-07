using System.IO.Compression;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Voice;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>
/// The voice file exchange at the file seam: export zips one package folder, import restores it
/// as a working voice, and every failure names the picked path while importing nothing.
/// </summary>
public sealed class VoiceFileExchangeTests
{
    private const string Provider = "omnivoice";

    private static readonly byte[] FirstClipAudio = [1, 2, 3, 4, 5];

    private static readonly byte[] SecondClipAudio = [6, 7, 8];

    [Fact]
    public void Round_trip_restores_an_available_catalog_row_with_identical_content()
    {
        string work = WorkPaths.NewCaseDirectory("voice-exchange-round-trip");
        string source = WriteSourcePackage(Path.Combine(work, "source"));
        string exportPath = Path.Combine(work, "my-voice" + VoiceFileExchange.FileExtension);
        string area = Area(work);
        VoiceFileExchange.Export(source, exportPath);
        string restored = VoiceFileExchange.Import(exportPath, area);

        Assert.Equal(Path.Combine(area, "my-voice"), restored);
        Assert.True(File.Exists(exportPath));
        CustomVoiceAreaResult result = CustomVoiceCatalog.Read(area, Provider);
        VoiceCatalogRecord record = Assert.Single(result.Records);
        Assert.Equal(new VoiceReference(Provider, "my-voice"), record.Reference);
        Assert.Equal("My Voice", record.DisplayName);
        Assert.Equal("A warm narrator.", record.Description);
        Assert.Equal(VoiceGender.Female, record.Gender);
        Assert.Equal(VoiceAccent.Us, record.Accent);
        Assert.True(record.Available);
        Assert.Null(record.ProblemReason);
        Assert.Equal(File.ReadAllBytes(Path.Combine(source, "voice.json")), File.ReadAllBytes(Path.Combine(restored, "voice.json")));
        Assert.Equal(FirstClipAudio, File.ReadAllBytes(Path.Combine(restored, "clip-000000.wav")));
        Assert.Equal(SecondClipAudio, File.ReadAllBytes(Path.Combine(restored, "clip-000001.wav")));
        Assert.Equal("hello world, this is the golden clip.", File.ReadAllText(Path.Combine(restored, "clip-000000.txt")));
        Assert.Equal("the second clip carries on here.", File.ReadAllText(Path.Combine(restored, "clip-000001.txt")));
    }

    [Fact]
    public void Restored_pool_draws_byte_identical_audio_with_its_transcript()
    {
        string work = WorkPaths.NewCaseDirectory("voice-exchange-pool");
        string source = WriteSourcePackage(Path.Combine(work, "source"));
        string exportPath = Path.Combine(work, "my-voice" + VoiceFileExchange.FileExtension);
        string area = Area(work);

        VoiceFileExchange.Export(source, exportPath);
        VoiceFileExchange.Import(exportPath, area);

        Assert.True(
            new CustomVoicePool(area).TryDraw(new VoiceReference(Provider, "my-voice"), out CustomVoiceReferenceClip? clip));
        Assert.NotNull(clip);
        byte[] audio = File.ReadAllBytes(clip.AudioPath);
        Assert.True(audio.SequenceEqual(FirstClipAudio) || audio.SequenceEqual(SecondClipAudio));
        Assert.Equal(File.ReadAllText(Path.ChangeExtension(clip.AudioPath, ".txt")), clip.Transcript);
    }

    [Fact]
    public void Export_overwrites_the_previous_file()
    {
        string work = WorkPaths.NewCaseDirectory("voice-exchange-overwrite");
        string source = WriteSourcePackage(Path.Combine(work, "source"));
        string exportPath = Path.Combine(work, "my-voice" + VoiceFileExchange.FileExtension);

        VoiceFileExchange.Export(source, exportPath);
        byte[] replacement = [9, 9, 9];
        File.WriteAllBytes(Path.Combine(source, "clip-000000.wav"), replacement);
        VoiceFileExchange.Export(source, exportPath);
        string restored = VoiceFileExchange.Import(exportPath, Area(work));

        Assert.Equal(replacement, File.ReadAllBytes(Path.Combine(restored, "clip-000000.wav")));
    }

    [Fact]
    public void Missing_export_source_names_the_picked_path()
    {
        string work = WorkPaths.NewCaseDirectory("voice-exchange-missing-source");
        string missing = Path.Combine(work, "no-such-voice");
        string exportPath = Path.Combine(work, "my-voice" + VoiceFileExchange.FileExtension);

        VoicePackageSaveException failure = Assert.Throws<VoicePackageSaveException>(
            () => VoiceFileExchange.Export(missing, exportPath));

        Assert.StartsWith(exportPath, failure.Message, StringComparison.Ordinal);
        Assert.Contains(missing, failure.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(exportPath));
    }

    [Fact]
    public void Truncated_import_names_the_path_and_creates_nothing()
    {
        string work = WorkPaths.NewCaseDirectory("voice-exchange-truncated");
        string importPath = Path.Combine(work, "my-voice" + VoiceFileExchange.FileExtension);
        File.WriteAllText(importPath, "this is not a voice file");
        string area = Area(work);
        Directory.CreateDirectory(area);

        VoicePackageSaveException failure = ImportFails(importPath, area);

        Assert.Contains("not a voice package", failure.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetDirectories(area));
    }

    [Fact]
    public void Import_without_metadata_names_the_path_and_creates_nothing()
    {
        string work = WorkPaths.NewCaseDirectory("voice-exchange-no-metadata");
        string importPath = Path.Combine(work, "my-voice" + VoiceFileExchange.FileExtension);
        WriteZip(importPath, new Dictionary<string, byte[]> { ["clip-000000.wav"] = FirstClipAudio });
        string area = Area(work);
        Directory.CreateDirectory(area);

        VoicePackageSaveException failure = ImportFails(importPath, area);

        Assert.Contains("voice.json", failure.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetDirectories(area));
    }

    [Fact]
    public void Import_with_malformed_metadata_names_the_path_and_creates_nothing()
    {
        string work = WorkPaths.NewCaseDirectory("voice-exchange-bad-json");
        string importPath = Path.Combine(work, "my-voice" + VoiceFileExchange.FileExtension);
        WriteZip(importPath, new Dictionary<string, byte[]> { ["voice.json"] = "{ not json"u8.ToArray() });
        string area = Area(work);
        Directory.CreateDirectory(area);

        VoicePackageSaveException failure = ImportFails(importPath, area);

        Assert.Contains("voice.json", failure.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetDirectories(area));
    }

    [Theory]
    [InlineData(2, "my-voice", Provider, "My Voice")]
    [InlineData(1, "", Provider, "My Voice")]
    [InlineData(1, "my-voice", "edge", "My Voice")]
    [InlineData(1, "my-voice", Provider, "")]
    public void Import_with_bad_metadata_identity_names_the_path_and_creates_nothing(
        int schema, string id, string provider, string name)
    {
        string work = WorkPaths.NewCaseDirectory("voice-exchange-bad-identity");
        string importPath = Path.Combine(work, "my-voice" + VoiceFileExchange.FileExtension);
        WriteZip(importPath, new Dictionary<string, byte[]>
        {
            ["voice.json"] = System.Text.Encoding.UTF8.GetBytes(PackageJson(schema, id, provider, name)),
            ["clip-000000.wav"] = FirstClipAudio,
            ["clip-000000.txt"] = System.Text.Encoding.UTF8.GetBytes("hello world, this is the golden clip."),
            ["clip-000001.wav"] = SecondClipAudio,
            ["clip-000001.txt"] = System.Text.Encoding.UTF8.GetBytes("the second clip carries on here."),
        });
        string area = Area(work);
        Directory.CreateDirectory(area);

        ImportFails(importPath, area);

        Assert.Empty(Directory.GetDirectories(area));
    }

    [Fact]
    public void Import_with_a_missing_clip_names_the_path_and_creates_nothing()
    {
        string work = WorkPaths.NewCaseDirectory("voice-exchange-missing-clip");
        string importPath = Path.Combine(work, "my-voice" + VoiceFileExchange.FileExtension);
        WriteZip(importPath, new Dictionary<string, byte[]>
        {
            ["voice.json"] = System.Text.Encoding.UTF8.GetBytes(PackageJson(1, "my-voice", Provider, "My Voice")),
            ["clip-000000.wav"] = FirstClipAudio,
        });
        string area = Area(work);
        Directory.CreateDirectory(area);

        VoicePackageSaveException failure = ImportFails(importPath, area);

        Assert.Contains("clip-000", failure.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetDirectories(area));
    }
    [Fact]
    public void Import_with_traversal_clip_names_the_path_and_creates_nothing()
    {
        string work = WorkPaths.NewCaseDirectory("voice-exchange-traversal-clip");
        string parent = Path.Combine(work, "voices");
        string area = Path.Combine(parent, Provider);
        Directory.CreateDirectory(area);
        File.WriteAllBytes(Path.Combine(parent, "escape-clip.wav"), FirstClipAudio);
        File.WriteAllText(Path.Combine(parent, "escape-clip.txt"), "escaped transcript.");
        string importPath = Path.Combine(work, "evil" + VoiceFileExchange.FileExtension);
        WriteZip(importPath, new Dictionary<string, byte[]>
        {
            ["voice.json"] = System.Text.Encoding.UTF8.GetBytes(PackageJsonWithClipFile("../../escape-clip.wav")),
        });

        VoicePackageSaveException failure = ImportFails(importPath, area);

        Assert.Contains("escape-clip", failure.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetDirectories(area));
        Assert.False(Directory.Exists(Path.Combine(area, "my-voice")));
    }

    [Fact]
    public void Import_with_absolute_clip_names_the_path_and_creates_nothing()
    {
        string work = WorkPaths.NewCaseDirectory("voice-exchange-absolute-clip");
        string area = Area(work);
        Directory.CreateDirectory(area);
        string outsideAudio = Path.Combine(work, "outside-abs.wav");
        File.WriteAllBytes(outsideAudio, FirstClipAudio);
        File.WriteAllText(Path.ChangeExtension(outsideAudio, ".txt"), "outside transcript.");
        string importPath = Path.Combine(work, "evil" + VoiceFileExchange.FileExtension);
        WriteZip(importPath, new Dictionary<string, byte[]>
        {
            ["voice.json"] = System.Text.Encoding.UTF8.GetBytes(PackageJsonWithClipFile(outsideAudio)),
        });

        VoicePackageSaveException failure = ImportFails(importPath, area);

        Assert.Contains("outside-abs", failure.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetDirectories(area));
        Assert.False(Directory.Exists(Path.Combine(area, "my-voice")));
    }

    [Fact]
    public void Failed_import_leaves_sibling_packages_untouched()
    {
        string work = WorkPaths.NewCaseDirectory("voice-exchange-sibling");
        string area = Area(work);
        WriteSourcePackage(Path.Combine(area, "good-voice"), "good-voice", "Good Voice");
        byte[] before = File.ReadAllBytes(Path.Combine(area, "good-voice", "voice.json"));
        string importPath = Path.Combine(work, "broken" + VoiceFileExchange.FileExtension);
        File.WriteAllText(importPath, "this is not a voice file");

        ImportFails(importPath, area);

        Assert.Equal(["good-voice"], Directory.GetDirectories(area).Select(Path.GetFileName));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(area, "good-voice", "voice.json")));
        VoiceCatalogRecord good = Assert.Single(CustomVoiceCatalog.Read(area, Provider).Records);
        Assert.Equal(new VoiceReference(Provider, "good-voice"), good.Reference);
        Assert.True(good.Available);
    }

    [Fact]
    public void Import_with_a_malformed_clip_entry_names_the_path_and_creates_nothing()
    {
        string work = WorkPaths.NewCaseDirectory("voice-exchange-bad-clip-entry");
        string importPath = Path.Combine(work, "my-voice" + VoiceFileExchange.FileExtension);
        WriteZip(importPath, new Dictionary<string, byte[]>
        {
            ["voice.json"] = System.Text.Encoding.UTF8.GetBytes("""
                {
                  "schema_version": 1,
                  "id": "my-voice",
                  "provider": "omnivoice",
                  "name": "My Voice",
                  "clips": [
                    {"index": 0, "start": 0.0, "duration": 6.0, "golden": true, "file": "clip-000000.wav"}
                  ]
                }
                """),
            ["clip-000000.wav"] = FirstClipAudio,
            ["clip-000000.txt"] = System.Text.Encoding.UTF8.GetBytes("hello world, this is the golden clip."),
        });
        string area = Area(work);
        Directory.CreateDirectory(area);

        VoicePackageSaveException failure = ImportFails(importPath, area);

        Assert.Contains("clip entry", failure.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetDirectories(area));
    }

    private static string Area(string work) => Path.Combine(work, "voices", Provider);
    private static VoicePackageSaveException ImportFails(string importPath, string area)
    {
        VoicePackageSaveException failure = Assert.Throws<VoicePackageSaveException>(
            () => VoiceFileExchange.Import(importPath, area));
        Assert.StartsWith(importPath, failure.Message, StringComparison.Ordinal);
        return failure;
    }

    private static string WriteSourcePackage(string packageDirectory, string id = "my-voice", string name = "My Voice")
    {
        Directory.CreateDirectory(packageDirectory);
        File.WriteAllText(Path.Combine(packageDirectory, "voice.json"), PackageJson(1, id, Provider, name));
        File.WriteAllBytes(Path.Combine(packageDirectory, "clip-000000.wav"), FirstClipAudio);
        File.WriteAllText(Path.Combine(packageDirectory, "clip-000000.txt"), "hello world, this is the golden clip.");
        File.WriteAllBytes(Path.Combine(packageDirectory, "clip-000001.wav"), SecondClipAudio);
        File.WriteAllText(Path.Combine(packageDirectory, "clip-000001.txt"), "the second clip carries on here.");
        return packageDirectory;
    }

    private static string PackageJson(int schema, string id, string provider, string name) =>
        $$"""
        {
          "schema_version": {{schema}},
          "id": "{{id}}",
          "provider": "{{provider}}",
          "name": "{{name}}",
          "gender": "female",
          "accent": "us",
          "note": "A warm narrator.",
          "built_in": false,
          "clips": [
            {"index": 0, "start": 0.0, "duration": 6.0, "transcript": "hello world, this is the golden clip.", "golden": true, "file": "clip-000000.wav"},
            {"index": 1, "start": 6.0, "duration": 6.2, "transcript": "the second clip carries on here.", "golden": false, "file": "clip-000001.wav"}
          ]
        }
        """;

    private static string PackageJsonWithClipFile(string file) =>
        $$"""
        {
          "schema_version": 1,
          "id": "my-voice",
          "provider": "{{Provider}}",
          "name": "My Voice",
          "clips": [
            {"index": 0, "start": 0.0, "duration": 6.0, "transcript": "hello world.", "golden": true, "file": "{{System.Text.Json.JsonEncodedText.Encode(file)}}"}
          ]
        }
        """;

    private static void WriteZip(string path, IReadOnlyDictionary<string, byte[]> entries)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach ((string name, byte[] bytes) in entries)
        {
            ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            using Stream destination = entry.Open();
            destination.Write(bytes, 0, bytes.Length);
        }
    }
}
