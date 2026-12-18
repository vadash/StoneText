using System.Text;
using StoneText.App.Phonon;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Phonon;

/// <summary>
/// The Phonon custom voice area at its own seam: real folders under the area root, the tensor
/// identity stripped of its extension and epoch, damaged folders visible with reasons instead of
/// hidden, and a staged ptts catalog whose tensors are derived copies that never touch the source
/// bytes. No safetensors parser runs anywhere in this seam.
/// </summary>
public sealed class PhononCustomVoiceCatalogTests
{
    [Fact]
    public void A_worked_website_tensor_reads_the_stripped_identity_and_raw_accent()
    {
        string area = WorkPaths.NewCaseDirectory("phonon-area-worked");
        WriteVoice(
            area, "Cherie", "ZjWxok9oqU7f1lio.ba7a5a45@300.safetensors",
            provider: "phonon", name: "Cherie (French seductress)", gender: "female", accent: "FR",
            note: "Sultry French whisper with a slow burn.");
        var catalog = new PhononCustomVoiceCatalog(area, StageRoot(area));

        PhononCustomVoiceFolder folder = Assert.Single(catalog.Read());

        Assert.True(folder.IsUsable);
        Assert.Null(folder.ProblemReason);
        Assert.Equal("ZjWxok9oqU7f1lio.ba7a5a45", folder.VoiceId);
        Assert.Equal(
            Path.Combine(area, "Cherie", "ZjWxok9oqU7f1lio.ba7a5a45@300.safetensors"),
            folder.AssetPath);
        Assert.NotNull(folder.Metadata);
        Assert.Equal("Cherie (French seductress)", folder.Metadata.Name);
        Assert.Equal(VoiceGender.Female, folder.Metadata.Gender);
        Assert.Equal(VoiceAccent.Unknown, folder.Metadata.Accent);
        Assert.Equal("FR", folder.Metadata.AccentCode);
        Assert.Equal("Sultry French whisper with a slow burn.", folder.Metadata.Note);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void A_folder_without_exactly_one_tensor_is_unavailable_and_names_the_count(int tensorCount)
    {
        string area = WorkPaths.NewCaseDirectory($"phonon-area-tensors-{tensorCount}");
        string folder = Path.Combine(area, "Broken");
        Directory.CreateDirectory(folder);
        File.WriteAllText(
            Path.Combine(folder, "voice.json"),
            """{"schema_version": 2, "provider": "phonon", "name": "Broken", "gender": "female", "accent": "us", "note": "A note."}""",
            new UTF8Encoding(false));
        for (int index = 0; index < tensorCount; index++)
            File.WriteAllBytes(Path.Combine(folder, $"clone-{index}.safetensors"), [(byte)index]);
        var catalog = new PhononCustomVoiceCatalog(area, StageRoot(area));

        PhononCustomVoiceFolder read = Assert.Single(catalog.Read());

        Assert.False(read.IsUsable);
        Assert.Null(read.VoiceId);
        Assert.Null(read.AssetPath);
        Assert.Contains("exactly one .safetensors", read.ProblemReason, StringComparison.Ordinal);
        Assert.Contains(tensorCount.ToString(), read.ProblemReason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_folder_with_malformed_or_missing_metadata_keeps_its_identity_but_is_unavailable(
        bool writeMalformed)
    {
        string area = WorkPaths.NewCaseDirectory($"phonon-area-metadata-{writeMalformed}");
        string folder = Path.Combine(area, "Halfwritten");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "voice-id.safetensors"), [0x01]);
        File.WriteAllText(
            Path.Combine(folder, "voice.json"),
            writeMalformed ? "{ not json" : "{}",
            new UTF8Encoding(false));
        var catalog = new PhononCustomVoiceCatalog(area, StageRoot(area));

        PhononCustomVoiceFolder read = Assert.Single(catalog.Read());

        Assert.Equal("voice-id", read.VoiceId);
        Assert.NotNull(read.AssetPath);
        Assert.False(read.IsUsable);
        Assert.Null(read.Metadata);
        Assert.Contains("voice.json", read.ProblemReason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_folder_for_another_provider_is_unavailable_with_the_mismatch_named()
    {
        string area = WorkPaths.NewCaseDirectory("phonon-area-provider");
        WriteVoice(area, "Misfiled", "misfiled.safetensors", provider: "omnivoice");
        var catalog = new PhononCustomVoiceCatalog(area, StageRoot(area));

        PhononCustomVoiceFolder folder = Assert.Single(catalog.Read());

        Assert.False(folder.IsUsable);
        Assert.Contains("omnivoice", folder.ProblemReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Folders_sharing_an_internal_id_are_all_unavailable_and_stage_nothing()
    {
        string area = WorkPaths.NewCaseDirectory("phonon-area-duplicate");
        string tensorName = "same-voice-id@40.safetensors";
        WriteVoice(
            area, "Original", tensorName, provider: "phonon", name: "Original",
            accent: "FR", note: "Duplicate description.");
        WriteVoice(
            area, "Copy", tensorName, provider: "phonon", name: "Copy",
            accent: "FR", note: "Duplicate description.");
        var catalog = new PhononCustomVoiceCatalog(area, StageRoot(area));

        IReadOnlyList<PhononCustomVoiceFolder> folders = catalog.Read();

        Assert.Equal(2, folders.Count);
        Assert.All(folders, folder =>
        {
            Assert.Equal("same-voice-id", folder.VoiceId);
            Assert.False(folder.IsUsable);
            Assert.Contains("duplicated", folder.ProblemReason!, StringComparison.Ordinal);
        });
        // No ordinal winner: every folder carries the identical problem naming the ID and both
        // folders, so the read result cannot depend on which folder the scan reached first.
        Assert.Equal(folders[0].ProblemReason, folders[1].ProblemReason);
        Assert.Contains("Original", folders[0].ProblemReason, StringComparison.Ordinal);
        Assert.Contains("Copy", folders[0].ProblemReason, StringComparison.Ordinal);

        PhononCustomVoiceStage stage = catalog.Refresh("sha256:pinned-catalog");
        VoiceCatalogRecord record = Assert.Single(stage.Records);
        Assert.Equal("same-voice-id", record.Reference.VoiceId);
        Assert.False(record.Available);
        Assert.False(string.IsNullOrWhiteSpace(record.ProblemReason));
        Assert.Equal("FR", record.AccentCode);
        Assert.Equal("Duplicate description.", record.Description);
        Assert.Empty(stage.StagedAssets);
        Assert.False(File.Exists(Path.Combine(StageRoot(area), "voices.jsonl")));
    }

    [Fact]
    public void Refresh_stages_one_copy_per_voice_under_the_identity_name_without_touching_the_source()
    {
        string area = WorkPaths.NewCaseDirectory("phonon-area-stage");
        string stage = StageRoot(area);
        WriteVoice(
            area, "Cherie", "ZjWxok9oqU7f1lio.ba7a5a45@300.safetensors",
            provider: "phonon", name: "Cherie (French seductress)", accent: "FR",
            note: "The full description.");
        byte[] source = File.ReadAllBytes(Path.Combine(area, "Cherie", "ZjWxok9oqU7f1lio.ba7a5a45@300.safetensors"));
        var catalog = new PhononCustomVoiceCatalog(area, stage);

        PhononCustomVoiceStage staged = catalog.Refresh("sha256:pinned-catalog");

        string stagedTensor = Path.Combine(stage, "voices", "ZjWxok9oqU7f1lio.ba7a5a45.safetensors");
        Assert.Equal(stagedTensor, staged.StagedAssets["ZjWxok9oqU7f1lio.ba7a5a45"]);
        Assert.Equal(source, File.ReadAllBytes(stagedTensor));
        // The source is the user's file: staging copies it, it never rewrites or re-dates it.
        Assert.Equal(source, File.ReadAllBytes(Path.Combine(area, "Cherie", "ZjWxok9oqU7f1lio.ba7a5a45@300.safetensors")));

        string jsonl = File.ReadAllText(Path.Combine(stage, "voices.jsonl"), Encoding.UTF8);
        string[] lines = jsonl.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string line = Assert.Single(lines);
        Assert.Contains("\"filename\":\"voices/ZjWxok9oqU7f1lio.ba7a5a45.safetensors\"", line, StringComparison.Ordinal);
        Assert.Contains("\"voice_id\":\"ZjWxok9oqU7f1lio.ba7a5a45\"", line, StringComparison.Ordinal);
        Assert.Contains("\"name\":\"Cherie (French seductress)\"", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Refresh_carries_a_replaced_tensor_into_the_stage_without_changing_the_catalog_rows()
    {
        string area = WorkPaths.NewCaseDirectory("phonon-area-replace");
        WriteVoice(area, "Kept", "kept-id@1.safetensors", provider: "phonon", name: "Kept");
        string source = Path.Combine(area, "Kept", "kept-id@1.safetensors");
        var catalog = new PhononCustomVoiceCatalog(area, StageRoot(area));
        PhononCustomVoiceStage first = catalog.Refresh("sha256:pinned-catalog");

        File.WriteAllBytes(source, [0xFF, 0x00, 0xAB, 0xCD]);
        PhononCustomVoiceStage second = catalog.Refresh("sha256:pinned-catalog");

        Assert.Equal(first.Records, second.Records);
        Assert.Equal(
            [0xFF, 0x00, 0xAB, 0xCD],
            File.ReadAllBytes(second.StagedAssets["kept-id"]));
    }

    [Fact]
    public void Refresh_replaces_a_changed_tensor_as_a_new_file_without_leaving_temporary_siblings()
    {
        string area = WorkPaths.NewCaseDirectory("phonon-area-atomic-replace");
        string stage = StageRoot(area);
        WriteVoice(area, "Kept", "kept-id@1.safetensors", provider: "phonon", name: "Kept");
        string source = Path.Combine(area, "Kept", "kept-id@1.safetensors");
        var catalog = new PhononCustomVoiceCatalog(area, stage);
        PhononCustomVoiceStage first = catalog.Refresh("sha256:pinned-catalog");
        string stagedTensor = first.StagedAssets["kept-id"];
        DateTime previousCreation = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        File.SetCreationTimeUtc(stagedTensor, previousCreation);

        File.WriteAllBytes(source, [0xFF, 0x00, 0xAB, 0xCD]);
        PhononCustomVoiceStage second = catalog.Refresh("sha256:pinned-catalog");

        Assert.Equal([0xFF, 0x00, 0xAB, 0xCD], File.ReadAllBytes(second.StagedAssets["kept-id"]));
        Assert.Equal([0xFF, 0x00, 0xAB, 0xCD], File.ReadAllBytes(source));
        Assert.NotEqual(previousCreation, File.GetCreationTimeUtc(stagedTensor));
        Assert.Equal([stagedTensor], Directory.GetFiles(Path.Combine(stage, "voices")));
        Assert.Empty(Directory.GetFiles(stage, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void Refresh_removes_its_temporary_tensor_when_replacement_fails()
    {
        string area = WorkPaths.NewCaseDirectory("phonon-area-stage-failure");
        string stage = StageRoot(area);
        WriteVoice(area, "Blocked", "blocked-id.safetensors", provider: "phonon", name: "Blocked");
        string destination = Path.Combine(stage, "voices", "blocked-id.safetensors");
        Directory.CreateDirectory(destination);
        var catalog = new PhononCustomVoiceCatalog(area, stage);

        PhononCustomVoiceStage staged = catalog.Refresh("sha256:pinned-catalog");

        VoiceCatalogRecord record = Assert.Single(staged.Records);
        Assert.False(record.Available);
        Assert.Empty(staged.StagedAssets);
        Assert.Empty(Directory.GetFiles(Path.Combine(stage, "voices"), "*.tmp"));
    }

    [Fact]
    public void Refresh_marks_a_damaged_folder_unavailable_and_stages_nothing_for_it()
    {
        string area = WorkPaths.NewCaseDirectory("phonon-area-damaged-stage");
        WriteVoice(area, "Whole", "whole-id.safetensors", provider: "phonon", name: "Whole");
        WriteVoice(area, "Torn", "torn-id.safetensors", provider: "phonon", name: "Torn");
        File.WriteAllText(Path.Combine(area, "Torn", "voice.json"), "{ broken", new UTF8Encoding(false));
        var catalog = new PhononCustomVoiceCatalog(area, StageRoot(area));

        PhononCustomVoiceStage staged = catalog.Refresh("sha256:pinned-catalog");

        Assert.Equal(2, staged.Records.Count);
        VoiceCatalogRecord whole = Assert.Single(staged.Records, record => record.Available);
        Assert.Equal("whole-id", whole.Reference.VoiceId);
        Assert.False(whole.BuiltIn);
        VoiceCatalogRecord torn = Assert.Single(staged.Records, record => !record.Available);
        Assert.Equal("torn-id", torn.Reference.VoiceId);
        Assert.False(torn.BuiltIn);
        Assert.False(string.IsNullOrWhiteSpace(torn.ProblemReason));
        Assert.Equal(["whole-id"], staged.StagedAssets.Keys);

        string jsonl = File.ReadAllText(Path.Combine(StageRoot(area), "voices.jsonl"), Encoding.UTF8);
        Assert.Contains("whole-id", jsonl, StringComparison.Ordinal);
        Assert.DoesNotContain("torn-id", jsonl, StringComparison.Ordinal);
    }

    [Fact]
    public void A_missing_area_reads_empty()
    {
        var catalog = new PhononCustomVoiceCatalog(
            Path.Combine(WorkPaths.NewCaseDirectory("phonon-area-absent"), "voices", "phonon"),
            StageRoot(WorkPaths.NewCaseDirectory("phonon-area-absent")));

        Assert.Empty(catalog.Read());
        PhononCustomVoiceStage stage = catalog.Refresh("sha256:pinned-catalog");
        Assert.Empty(stage.Records);
        Assert.Empty(stage.StagedAssets);
    }

    private static string StageRoot(string area) => area + "-catalog";

    internal static void WriteVoice(
        string area,
        string folderName,
        string tensorName,
        string provider,
        string name = "A voice",
        string gender = "female",
        string accent = "us",
        string note = "A note on the voice.")
    {
        string folder = Path.Combine(area, folderName);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, tensorName), [0x01, 0x02]);
        File.WriteAllText(
            Path.Combine(folder, "voice.json"),
            $$"""
            {
              "schema_version": 2,
              "provider": "{{provider}}",
              "name": "{{name}}",
              "gender": "{{gender}}",
              "accent": "{{accent}}",
              "note": "{{note}}"
            }
            """,
            new UTF8Encoding(false));
    }
}
