using System.Security.Cryptography;
using System.Text;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Voice;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>
/// The custom voice area reader at its own seam: real area folders, hand-written voice.json
/// bytes, valid packages as usable records, malformed ones as named unavailable records.
/// </summary>
public sealed class CustomVoiceCatalogTests
{
    private const string ProviderId = "edge";

    [Fact]
    public void Valid_package_normalizes_with_note_and_revision()
    {
        string area = WorkPaths.NewCaseDirectory("custom-voice-valid");
        const string json = """
            {
              "schema_version": 1,
              "id": "my-voice",
              "provider": "edge",
              "name": "My Voice",
              "gender": "female",
              "accent": "us",
              "note": "A warm narrator.",
              "built_in": false,
              "clips": []
            }
            """;
        WritePackage(area, "my-voice", json);
        File.WriteAllBytes(Path.Combine(area, "my-voice", "clip-000000.wav"), Pcm16Wav.Encode(new short[2400]));
        File.WriteAllText(Path.Combine(area, "my-voice", "clip-000000.txt"), "My voice.");

        CustomVoiceAreaResult result = CustomVoiceCatalog.Read(area, ProviderId);

        VoiceCatalogRecord record = Assert.Single(result.Records);
        Assert.Equal(new VoiceReference(ProviderId, "my-voice"), record.Reference);
        Assert.False(record.BuiltIn);
        Assert.Equal("My Voice", record.DisplayName);
        Assert.Equal("A warm narrator.", record.Description);
        Assert.Equal(VoiceGender.Female, record.Gender);
        Assert.Equal(VoiceAccent.Us, record.Accent);
        Assert.True(record.Available);
        Assert.Null(record.ProblemReason);
        string expected = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        Assert.Equal(expected, record.SourceRevision);
        Assert.Equal(expected, result.Revision);
    }

    [Fact]
    public void Schema_1_folder_uses_its_folder_name_and_ignores_legacy_id_and_clips()
    {
        string area = WorkPaths.NewCaseDirectory("custom-voice-legacy-identity");
        WritePackage(area, "narrator", """
            {
              "schema_version": 1,
              "id": "narrator-v2",
              "provider": "edge",
              "name": "Narrator",
              "gender": "female",
              "accent": "us",
              "note": "A warm voice.",
              "clips": [{"file": "missing.wav", "transcript": "ignored"}]
            }
            """);
        File.WriteAllBytes(Path.Combine(area, "narrator", "clip-000002.wav"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(area, "narrator", "clip-000002.txt"), "Hello.");

        VoiceCatalogRecord record = Assert.Single(CustomVoiceCatalog.Read(area, ProviderId).Records);

        Assert.Equal(new VoiceReference(ProviderId, "narrator"), record.Reference);
        Assert.Equal("Narrator", record.DisplayName);
        Assert.False(record.Available);
        Assert.Contains("clip-000002.wav", record.ProblemReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Schema_2_folder_reports_missing_transcripts_without_hiding_usable_clips()
    {
        string area = WorkPaths.NewCaseDirectory("custom-voice-schema-two");
        WritePackage(area, "narrator", """
            {
              "schema_version": 2,
              "provider": "edge",
              "name": "Narrator",
              "gender": "female",
              "accent": "us",
              "note": "A warm voice."
            }
            """);
        File.WriteAllBytes(Path.Combine(area, "narrator", "clip-000002.wav"), Pcm16Wav.Encode(new short[240]));
        File.WriteAllText(Path.Combine(area, "narrator", "clip-000002.txt"), "Hello.");
        File.WriteAllBytes(Path.Combine(area, "narrator", "clip-000007.wav"), Pcm16Wav.Encode(new short[480]));

        VoiceCatalogRecord record = Assert.Single(CustomVoiceCatalog.Read(area, ProviderId).Records);

        Assert.Equal(new VoiceReference(ProviderId, "narrator"), record.Reference);
        Assert.True(record.Available);
        Assert.Contains("clip-000007.txt", record.ProblemReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_area_reads_empty()
    {
        string missing = Path.Combine(WorkPaths.NewCaseDirectory("custom-voice-missing"), "no-such-area");

        CustomVoiceAreaResult result = CustomVoiceCatalog.Read(missing, ProviderId);

        Assert.Empty(result.Records);
        Assert.Equal("", result.Revision);
    }

    [Fact]
    public void Empty_area_reads_empty()
    {
        string area = WorkPaths.NewCaseDirectory("custom-voice-empty");

        CustomVoiceAreaResult result = CustomVoiceCatalog.Read(area, ProviderId);

        Assert.Empty(result.Records);
        Assert.Equal("", result.Revision);
    }

    [Fact]
    public void Malformed_package_reports_its_name_while_a_valid_sibling_still_converts()
    {
        string area = WorkPaths.NewCaseDirectory("custom-voice-malformed");
        WritePackage(area, "good-voice", ValidJson("good-voice", "Good Voice"));
        File.WriteAllBytes(Path.Combine(area, "good-voice", "clip-000000.wav"), Pcm16Wav.Encode(new short[2400]));
        File.WriteAllText(Path.Combine(area, "good-voice", "clip-000000.txt"), "Good voice.");
        Directory.CreateDirectory(Path.Combine(area, "broken-voice"));
        File.WriteAllText(Path.Combine(area, "broken-voice", "voice.json"), "{ not json");

        CustomVoiceAreaResult result = CustomVoiceCatalog.Read(area, ProviderId);

        Assert.Equal(2, result.Records.Count);
        VoiceCatalogRecord broken = Assert.Single(result.Records, record => record.Reference.VoiceId == "broken-voice");
        Assert.False(broken.Available);
        Assert.Contains("broken-voice", broken.ProblemReason, StringComparison.Ordinal);
        VoiceCatalogRecord good = Assert.Single(result.Records, record => record.Reference.VoiceId == "good-voice");
        Assert.True(good.Available);
        Assert.Null(good.ProblemReason);
    }

    [Fact]
    public void Package_folder_without_metadata_reports_its_name()
    {
        string area = WorkPaths.NewCaseDirectory("custom-voice-no-metadata");
        Directory.CreateDirectory(Path.Combine(area, "ghost-voice"));

        CustomVoiceAreaResult result = CustomVoiceCatalog.Read(area, ProviderId);

        VoiceCatalogRecord record = Assert.Single(result.Records);
        Assert.False(record.Available);
        Assert.Contains("ghost-voice", record.ProblemReason, StringComparison.Ordinal);
        Assert.Equal("", record.SourceRevision);
        Assert.Equal("", result.Revision);
    }

    [Fact]
    public void Package_for_another_provider_reports_its_name()
    {
        string area = WorkPaths.NewCaseDirectory("custom-voice-provider");
        WritePackage(area, "foreign-voice", ValidJson("foreign-voice", "Foreign Voice", provider: "other"));

        CustomVoiceAreaResult result = CustomVoiceCatalog.Read(area, ProviderId);

        VoiceCatalogRecord record = Assert.Single(result.Records);
        Assert.False(record.Available);
        Assert.Contains("foreign-voice", record.ProblemReason, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Records, record => record.Available);
    }

    [Fact]
    public void Area_revision_is_stable_across_reads()
    {
        string area = WorkPaths.NewCaseDirectory("custom-voice-revision");
        string jsonA = ValidJson("a-voice", "A Voice");
        string jsonB = ValidJson("b-voice", "B Voice");
        WritePackage(area, "b-voice", jsonB);
        WritePackage(area, "a-voice", jsonA);

        CustomVoiceAreaResult first = CustomVoiceCatalog.Read(area, ProviderId);
        CustomVoiceAreaResult second = CustomVoiceCatalog.Read(area, ProviderId);

        byte[] aBytes = Encoding.UTF8.GetBytes(jsonA);
        byte[] bBytes = Encoding.UTF8.GetBytes(jsonB);
        byte[] sortedPayload = new byte[aBytes.Length + bBytes.Length];
        Buffer.BlockCopy(aBytes, 0, sortedPayload, 0, aBytes.Length);
        Buffer.BlockCopy(bBytes, 0, sortedPayload, aBytes.Length, bBytes.Length);
        string expected = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(sortedPayload));
        Assert.Equal(expected, first.Revision);
        Assert.Equal(first.Revision, second.Revision);
    }

    [Fact]
    public void Unknown_gender_and_accent_stay_available_as_unknown()
    {
        string area = WorkPaths.NewCaseDirectory("custom-voice-unknown-enums");
        WritePackage(area, "strange-voice", ValidJson("strange-voice", "Strange Voice", gender: "nonbinary", accent: "en-au", note: ""));
        File.WriteAllBytes(Path.Combine(area, "strange-voice", "clip-000000.wav"), Pcm16Wav.Encode(new short[2400]));
        File.WriteAllText(Path.Combine(area, "strange-voice", "clip-000000.txt"), "Strange voice.");

        CustomVoiceAreaResult result = CustomVoiceCatalog.Read(area, ProviderId);

        VoiceCatalogRecord record = Assert.Single(result.Records);
        Assert.True(record.Available);
        Assert.Null(record.ProblemReason);
        Assert.Equal(VoiceGender.Unknown, record.Gender);
        Assert.Equal(VoiceAccent.Unknown, record.Accent);
        Assert.Null(record.Description);
    }

    private static string ValidJson(string id, string name, string provider = ProviderId, string gender = "female", string accent = "us", string note = "A note.") =>
        $$"""
        {
          "schema_version": 1,
          "id": "{{id}}",
          "provider": "{{provider}}",
          "name": "{{name}}",
          "gender": "{{gender}}",
          "accent": "{{accent}}",
          "note": "{{note}}",
          "built_in": false,
          "clips": []
        }
        """;

    private static void WritePackage(string area, string folder, string json)
    {
        Directory.CreateDirectory(Path.Combine(area, folder));
        File.WriteAllText(Path.Combine(area, folder, "voice.json"), json);
    }

    [Fact]
    public void Package_with_transcript_only_clips_reports_its_name_while_a_valid_sibling_still_converts()
    {
        string area = WorkPaths.NewCaseDirectory("custom-voice-bad-clips");
        WritePackage(area, "good-voice", ValidJson("good-voice", "Good Voice"));
        File.WriteAllBytes(Path.Combine(area, "good-voice", "clip-000000.wav"), Pcm16Wav.Encode(new short[2400]));
        File.WriteAllText(Path.Combine(area, "good-voice", "clip-000000.txt"), "Good voice.");
        WritePackage(area, "bad-clips-voice", """
            {
              "schema_version": 1,
              "id": "bad-clips-voice",
              "provider": "edge",
              "name": "Bad Clips Voice",
              "gender": "female",
              "accent": "us",
              "note": "A note."
            }
            """);
        File.WriteAllText(Path.Combine(area, "bad-clips-voice", "clip-000000.txt"), "Bad clips voice.");

        CustomVoiceAreaResult result = CustomVoiceCatalog.Read(area, ProviderId);

        Assert.Equal(2, result.Records.Count);
        VoiceCatalogRecord bad = Assert.Single(result.Records, record => record.Reference.VoiceId == "bad-clips-voice");
        Assert.False(bad.Available);
        Assert.Contains("bad-clips-voice", bad.ProblemReason, StringComparison.Ordinal);
        Assert.Contains("clip-000000.txt", bad.ProblemReason, StringComparison.Ordinal);
        VoiceCatalogRecord good = Assert.Single(result.Records, record => record.Reference.VoiceId == "good-voice");
        Assert.True(good.Available);
        Assert.Null(good.ProblemReason);
    }
}
