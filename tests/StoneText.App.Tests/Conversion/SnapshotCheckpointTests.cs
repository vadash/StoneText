using System.Security.Cryptography;
using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The conversion checkpoint at the workflow seam: the snapshot lands before the first synthesis
/// request and freezes the exact book, cast, identity, and output policy; a blocked write is a
/// typed checkpoint failure that starts no request; an unready cast is refused before any work;
/// and a started conversion never needs the EPUB or the analysis files again.
/// </summary>
public sealed class SnapshotCheckpointTests
{
    [Fact]
    public async Task The_checkpoint_lands_before_the_first_request_and_frees_the_ready_book()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-snapshot");
        ConversionWorkTree? tree = null;
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, _) =>
        {
            // The checkpoint must exist before the provider is asked for any audio.
            Assert.True(File.Exists(tree!.Snapshot));
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, CancellationToken.None);
        });
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider, assignVoices: false);
        tree = ready.Tree;
        BookWorkflow workflow = ready.Workflow;
        // The accent selection is written only by a randomize pass that changes the cast, so the
        // four static rows are chosen by hand and the pass is left one character to fill; the
        // character is then pinned manually so the checkpoint sees only manual choices.
        CastRole narrator = workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == CastRoleKind.Narrator);
        CastRole unknown = workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == CastRoleKind.UnknownSpeaker);
        CastRole fallbackFemale = workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == CastRoleKind.FallbackFemale);
        CastRole fallbackMale = workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == CastRoleKind.FallbackMale);
        CastRole onlyCharacter = workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == CastRoleKind.Character);
        var edge = new VoiceReference(StoneText.App.Edge.EdgeProvider.ProviderId, ReadyBook.TomVoice);
        VoiceReference narratorVoice = new(StoneText.App.Edge.EdgeProvider.ProviderId, ReadyBook.NarratorVoice);
        VoiceReference unknownVoice = new(StoneText.App.Edge.EdgeProvider.ProviderId, ReadyBook.UnknownVoice);
        var offlineFemale = new VoiceReference(ScriptedProviderDescriptions.WavProviderId, ScriptedProviderDescriptions.FemaleFallbackVoice);
        var offlineMale = new VoiceReference(ScriptedProviderDescriptions.WavProviderId, ScriptedProviderDescriptions.MaleFallbackVoice);
        workflow.AssignVoice(narrator, narratorVoice, CastingChoices.None);
        workflow.AssignVoice(unknown, unknownVoice, CastingChoices.None);
        workflow.AssignVoice(fallbackFemale, offlineFemale, CastingChoices.None);
        workflow.AssignVoice(fallbackMale, offlineMale, CastingChoices.None);
        workflow.Randomize(new CastingChoices(new AccentSelection(Us: true, Uk: false, Other: true)));
        workflow.AssignVoice(onlyCharacter, edge, CastingChoices.None);
        // Completion clears the live import, so the facts the checkpoint froze are captured here.
        string bookStem = workflow.ReadSnapshot().Import!.BookStem;
        string firstChapterText = workflow.ReadSnapshot().Import!.Chapters[0].Text;
        int castRound = workflow.ReadSnapshot().Cast.Round;
        Assert.True(castRound > 0, "The randomize pass above must have advanced the cast round.");

        // The checkpoint is only observable while the run holds it, so it is copied aside at the
        // "finalized" report, the last moment before cleanup removes the tree.
        using var retained = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "retained-work"));
        await workflow.StartConversionAsync(CancellationToken.None, retained.AtFinalized);

        string snapshotPath = ConversionWorkTree.Open(retained.CopyRoot).Snapshot;
        byte[] bytes = File.ReadAllBytes(snapshotPath);
        using JsonDocument document = JsonDocument.Parse(bytes);
        JsonElement root = document.RootElement;

        Assert.Equal(8, root.GetProperty("schema_version").GetInt32());
        Assert.Equal(ReadyWorkflow.ConversionId, root.GetProperty("conversion_id").GetString());
        Assert.NotEqual(0xEF, bytes[0]);

        JsonElement book = root.GetProperty("book");
        Assert.Equal("ready.epub", book.GetProperty("source_file_name").GetString());
        Assert.Equal(bookStem, book.GetProperty("book_stem").GetString());
        Assert.Equal(
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(ready.EpubPath))),
            book.GetProperty("source_sha256").GetString());

        JsonElement revisions = root.GetProperty("revisions");
        Assert.Equal("calibre-txt-v2", revisions.GetProperty("extraction").GetString());
        Assert.Equal("calibre-booknlp-attribution-v1", revisions.GetProperty("analysis").GetString());
        Assert.Equal("booknlp-big", revisions.GetProperty("model").GetString());
        Assert.Equal("calibre-chunk-v1", revisions.GetProperty("chunking").GetString());
        Assert.Equal("automatic-casting-v1", revisions.GetProperty("casting").GetString());
        Assert.Equal("provider-native-formats-v1", revisions.GetProperty("profile").GetString());
        Assert.Equal("fixture-catalog-1", revisions.GetProperty("package").GetString());
        Assert.Equal(
            $"{ScriptedProviderDescriptions.EdgeRuntimeRevision}+{ScriptedProviderDescriptions.OfflineRuntimeRevision}",
            revisions.GetProperty("runtime").GetString());

        JsonElement[] chapters = Array(root, "chapters");
        Assert.Equal([0, 1], chapters.Select(chapter => chapter.GetProperty("spine_index").GetInt32()).ToArray());
        Assert.All(chapters, chapter => Assert.True(chapter.GetProperty("included").GetBoolean()));
        Assert.Equal("Ignored Heading", chapters[0].GetProperty("title").GetString());
        Assert.All(chapters, chapter => Assert.Equal(
            ["included", "spine_index", "title"],
            chapter.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToArray()));

        JsonElement[] chunks = Array(root, "chunks");
        Assert.Equal(10, chunks.Length);
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7, 8, 9], chunks.Select(chunk => chunk.GetProperty("index").GetInt32()).ToArray());
        Assert.Equal("chunk-000000", chunks[0].GetProperty("chunk_id").GetString());
        Assert.Equal(
            firstChapterText,
            string.Concat(chunks
                .Where(chunk => chunk.GetProperty("spine_index").GetInt32() == 0)
                .Select(chunk => chunk.GetProperty("text").GetString())));
        Assert.Equal(
            Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(chunks[0].GetProperty("text").GetString()!))),
            chunks[0].GetProperty("text_sha256").GetString());
        // The planner's seam class is frozen as a readable value; the chapter's last chunk closes the chapter.
        Assert.Equal("sentence", chunks[1].GetProperty("seam").GetString());
        Assert.Equal("chapter", chunks[^1].GetProperty("seam").GetString());
        ConversionSnapshot frozen = JsonSerializer.Deserialize<ConversionSnapshot>(bytes, ConversionJson.Options)!;
        Assert.Equal(SeamClass.Sentence, frozen.Chunks[1].Seam);
        Assert.Equal(SeamClass.Chapter, frozen.Chunks[^1].Seam);

        JsonElement character = Assert.Single(Array(root, "characters"));
        Assert.Equal("1", character.GetProperty("character_id").GetString());
        Assert.Equal("Tom", character.GetProperty("display_name").GetString());
        Assert.Empty(Array(character, "aliases"));
        Assert.Equal(["1"], Array(character, "original_ids").Select(id => id.GetString()!).ToArray());
        Assert.Equal("unrestricted", character.GetProperty("preference").GetString());
        Assert.Equal(1, character.GetProperty("passage_count").GetInt32());

        JsonElement[] assignments = Array(root, "assignments");
        Assert.Equal(["narrator", "fallback-female", "fallback-male", "unknown-speaker", "1"],
            assignments.Select(row => row.GetProperty("role").GetString()!).ToArray());
        // The two fixed fallback rows are the only Phonon assignments; every other row is Edge.
        Assert.All(assignments, row => Assert.Equal("manual", row.GetProperty("provenance").GetString()));
        Assert.Equal(
            ["edge", "phonon", "phonon", "edge", "edge"],
            assignments.Select(row => row.GetProperty("provider").GetString()!).ToArray());
        Assert.Equal(
            [ReadyBook.NarratorVoice, ScriptedProviderDescriptions.FemaleFallbackVoice,
                ScriptedProviderDescriptions.MaleFallbackVoice, ReadyBook.UnknownVoice, ReadyBook.TomVoice],
            assignments.Select(row => row.GetProperty("voice_id").GetString()!).ToArray());
        Assert.Null(assignments[0].GetProperty("character_id").GetString());
        Assert.Null(assignments[1].GetProperty("character_id").GetString());
        Assert.Null(assignments[2].GetProperty("character_id").GetString());
        Assert.Equal("1", assignments[4].GetProperty("character_id").GetString());
        Assert.Equal(castRound, root.GetProperty("cast_round").GetInt32());

        JsonElement accents = root.GetProperty("accents");
        Assert.True(accents.GetProperty("us").GetBoolean());
        Assert.False(accents.GetProperty("uk").GetBoolean());
        Assert.True(accents.GetProperty("other").GetBoolean());

        JsonElement synthesis = root.GetProperty("synthesis");
        Assert.Equal(2, synthesis.GetProperty("requested_concurrency").GetInt32());
        // Two providers participate: the Edge voices every speaking role holds and the offline
        // provider the two fallback rows hold. The effective width is the summed group summary,
        // which may exceed the configured number because each group runs its own batch.
        Assert.Equal(
            ScriptedProviderDescriptions.Edge.UsableConcurrency + ScriptedProviderDescriptions.Wav.UsableConcurrency,
            synthesis.GetProperty("effective_concurrency").GetInt32());
        Assert.False(synthesis.GetProperty("concurrency_capped").GetBoolean());
        Assert.Equal("provider-defaults", synthesis.GetProperty("settings").GetString());
        JsonElement[] providers = Array(synthesis, "providers");
        Assert.Equal(["edge", "phonon"], providers.Select(section => section.GetProperty("provider_id").GetString()!).ToArray());
        JsonElement section = providers[0];
        Assert.Equal(2000, section.GetProperty("chunk_limit_characters").GetInt32());
        Assert.Equal("fixture-catalog-1", section.GetProperty("package_revision").GetString());
        Assert.Equal(ScriptedProviderDescriptions.EdgeRuntimeRevision, section.GetProperty("runtime_revision").GetString());
        Assert.Equal(JsonValueKind.Null, section.GetProperty("device").ValueKind);
        JsonElement native = section.GetProperty("native_format");
        Assert.Equal("mp3", native.GetProperty("container").GetString());
        Assert.Equal(24000, native.GetProperty("sample_rate_hz").GetInt32());
        Assert.Equal(1, native.GetProperty("channels").GetInt32());
        Assert.Equal(96000, native.GetProperty("target_bitrate_bps").GetInt32());
        Assert.Equal(JsonValueKind.Null, native.GetProperty("bits_per_sample").ValueKind);
        // The fallback rows' offline provider keeps its own chunk limit and PCM WAV format, so one
        // provider's ceiling and container never leak into another's section.
        JsonElement offline = providers[1];
        Assert.Equal(1200, offline.GetProperty("chunk_limit_characters").GetInt32());
        Assert.Equal("fixture-catalog-1", offline.GetProperty("package_revision").GetString());
        Assert.Equal(ScriptedProviderDescriptions.OfflineRuntimeRevision, offline.GetProperty("runtime_revision").GetString());
        Assert.Equal(ScriptedProviderDescriptions.OfflineDevice, offline.GetProperty("device").GetString());
        JsonElement wav = offline.GetProperty("native_format");
        Assert.Equal("wav", wav.GetProperty("container").GetString());
        Assert.Equal(16, wav.GetProperty("bits_per_sample").GetInt32());
        Assert.Equal(JsonValueKind.Null, wav.GetProperty("target_bitrate_bps").ValueKind);

        JsonElement policy = root.GetProperty("output_policy");
        Assert.Equal("ogg_opus", policy.GetProperty("container").GetString());
        Assert.Equal("vbr", policy.GetProperty("rate_control").GetString());
        Assert.Equal("mono", policy.GetProperty("channels").GetString());
        Assert.Equal(48000, policy.GetProperty("nominal_bitrate_bps").GetInt32());
        Assert.Equal(7, policy.GetProperty("compression_level").GetInt32());
        Assert.Equal("numeric", policy.GetProperty("naming_scheme").GetString());
        Assert.Equal(6, policy.GetProperty("naming_width").GetInt32());
        Assert.Equal(100, policy.GetProperty("chapter_step").GetInt32());

        Assert.False(workflow.ReadSnapshot().ConversionCheckpointed);
        Assert.Equal(ConversionPhase.Completed, workflow.ReadSnapshot().Conversion.Phase);
        Assert.Equal(10, workflow.ReadSnapshot().Conversion.CompletedChunks);
        Assert.Equal(10, workflow.ReadSnapshot().Conversion.TotalChunks);
        Assert.False(Directory.Exists(ready.Tree.Root));
    }

    [Fact]
    public async Task A_blocked_checkpoint_write_is_a_typed_failure_that_starts_no_request()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-blocked-checkpoint");
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);
        BookWorkflow workflow = ready.Workflow;
        Directory.CreateDirectory(ready.Tree.Snapshot);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => workflow.StartConversionAsync(CancellationToken.None));

        Assert.Equal(ConversionStage.Checkpoint, failure.Stage);
        Assert.Empty(provider.Requests);
        Assert.False(workflow.ReadSnapshot().ConversionCheckpointed);
        Assert.False(File.Exists(ready.Tree.Recovery));
        Assert.Equal(ConversionPhase.Failed, workflow.ReadSnapshot().Conversion.Phase);
        Assert.Equal(ConversionStage.Checkpoint, workflow.ReadSnapshot().Conversion.Failure!.Stage);

        // Nothing is frozen: the cast and review state stay usable, so a retry is allowed.
        workflow.RenameCharacter("1", "Tommy");
        Assert.Equal("Tommy", workflow.ReadSnapshot().Analysis!.Characters[0].DisplayName);
    }

    [Fact]
    public async Task An_unready_cast_is_refused_before_any_work()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-unready");
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider, assignVoices: false);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        Assert.Empty(provider.Requests);
        Assert.Equal(ConversionPhase.Idle, ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.False(File.Exists(ready.Tree.Snapshot));
    }

    [Fact]
    public async Task A_book_without_analysis_is_refused_before_any_work()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-unanalyzed");
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        string epub = Fixtures.EpubBuilder.Book()
            .AddChapter("Text/ch.xhtml", ReadyBook.ChapterOne)
            .Build(caseDirectory, "plain.epub");
        var workflow = BookWorkflowFixture.Open(
            Path.Combine(caseDirectory, "data"), () => "ignored", (_, _, _, _) => null!, new TtsProviderRegistry(provider));
        workflow.Import(epub);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => workflow.StartConversionAsync(CancellationToken.None));

        Assert.Empty(provider.Requests);
        Assert.False(workflow.ReadSnapshot().ConversionCheckpointed);
    }

    [Fact]
    public async Task A_started_conversion_needs_neither_the_epub_nor_the_analysis_files()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-self-contained");
        int analysisRuns = 0;
        string? epubPath = null;
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, _) =>
        {
            // The EPUB is deleted again inside the first request; synthesis never reads it.
            if (epubPath is not null)
                File.Delete(epubPath);
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, CancellationToken.None);
        });
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider, analyzeRan: () => analysisRuns++);
        BookWorkflow workflow = ready.Workflow;
        epubPath = ready.EpubPath;

        File.Delete(ready.EpubPath);
        Directory.Delete(ready.Tree.AnalysisDirectory, recursive: true);

        using var retained = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "retained-work"));
        await workflow.StartConversionAsync(CancellationToken.None, retained.AtFinalized);

        Assert.Equal(1, analysisRuns);
        string native = ConversionWorkTree.Open(retained.CopyRoot).Native;
        Assert.Equal(10, Directory.GetFiles(native, "*.mp3").Length);
        Assert.Equal(10, Directory.GetFiles(native, "*.json").Length);
        Assert.True(File.Exists(ConversionWorkTree.Open(retained.CopyRoot).Recovery));
        Assert.Equal(10, workflow.ReadSnapshot().Conversion.CompletedChunks);
        Assert.Equal(ConversionPhase.Completed, workflow.ReadSnapshot().Conversion.Phase);
    }

    [Fact]
    public async Task The_output_policy_is_frozen_into_the_checkpoint()
    {
        string firstCase = WorkPaths.NewCaseDirectory("conversion-policy-a");
        ReadyWorkflow first = ReadyWorkflow.Create(
            firstCase,
            new ScriptedProvider(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)),
            outputPolicy: OutputPolicy.Create(64000, 9, 200, 600));
        using var firstRetained = new WorkTreeCapture(
            first.Tree.Root, Path.Combine(firstCase, "retained-work"));
        await first.Workflow.StartConversionAsync(CancellationToken.None, firstRetained.AtFinalized);

        using JsonDocument document = JsonDocument.Parse(
            File.ReadAllBytes(ConversionWorkTree.Open(firstRetained.CopyRoot).Snapshot));
        JsonElement policy = document.RootElement.GetProperty("output_policy");
        Assert.Equal(64000, policy.GetProperty("nominal_bitrate_bps").GetInt32());
        Assert.Equal(9, policy.GetProperty("compression_level").GetInt32());
        Assert.Equal(1500, policy.GetProperty("chapter_gap_ms").GetInt32());
        Assert.Equal(1200, policy.GetProperty("heading_gap_ms").GetInt32());
        Assert.Equal(2000, policy.GetProperty("scene_break_gap_ms").GetInt32());
        Assert.Equal(180, policy.GetProperty("role_switch_gap_ms").GetInt32());

        string secondCase = WorkPaths.NewCaseDirectory("conversion-policy-b");
        ReadyWorkflow second = ReadyWorkflow.Create(
            secondCase,
            new ScriptedProvider(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)));
        using var secondRetained = new WorkTreeCapture(
            second.Tree.Root, Path.Combine(secondCase, "retained-work"));
        await second.Workflow.StartConversionAsync(CancellationToken.None, secondRetained.AtFinalized);

        Assert.NotEqual(
            File.ReadAllBytes(ConversionWorkTree.Open(firstRetained.CopyRoot).Snapshot),
            File.ReadAllBytes(ConversionWorkTree.Open(secondRetained.CopyRoot).Snapshot));
    }

    [Fact]
    public async Task Excluded_chapters_are_recorded_but_never_chunked()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-excluded-chapter");
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            new ScriptedProvider(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)));
        ready.Workflow.SetChapterIncluded(ready.Workflow.ReadSnapshot().Chapters[1], false);

        using var retained = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "retained-work"));
        await ready.Workflow.StartConversionAsync(CancellationToken.None, retained.AtFinalized);

        using JsonDocument document = JsonDocument.Parse(
            File.ReadAllBytes(ConversionWorkTree.Open(retained.CopyRoot).Snapshot));
        JsonElement[] chapters = Array(document.RootElement, "chapters");
        Assert.Equal([true, false], chapters.Select(chapter => chapter.GetProperty("included").GetBoolean()).ToArray());
        JsonElement[] chunks = Array(document.RootElement, "chunks");
        Assert.Equal(6, chunks.Length);
        Assert.All(chunks, chunk => Assert.Equal(0, chunk.GetProperty("spine_index").GetInt32()));
        Assert.Equal(6, ready.Workflow.ReadSnapshot().Conversion.TotalChunks);
    }

    [Fact]
    public async Task Serialized_chunks_pin_their_property_name_contract()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-chunk-names");
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            new ScriptedProvider(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)));
        using var retained = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "retained-work"));
        await ready.Workflow.StartConversionAsync(CancellationToken.None, retained.AtFinalized);

        using JsonDocument document = JsonDocument.Parse(
            File.ReadAllBytes(ConversionWorkTree.Open(retained.CopyRoot).Snapshot));
        JsonElement[] chunks = Array(document.RootElement, "chunks");
        Assert.NotEmpty(chunks);
        string[] expected =
        [
            "chunk_id",
            "index",
            "role",
            "seam",
            "spine_index",
            "text",
            "text_sha256",
        ];
        foreach (JsonElement chunk in chunks)
        {
            Assert.Equal(
                expected,
                chunk.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray());
            Assert.False(chunk.TryGetProperty("chapter_spine_index", out _));
        }
    }

    [Fact]
    public async Task A_merged_character_row_freezes_its_membership_aliases_and_preference()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-merged-character");
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            provider,
            assignVoices: false,
            analysisFactory: chapters =>
            {
                string text = chapters[0].Text;
                int first = text.IndexOf(ReadyBook.ChapterOneDialogue, StringComparison.Ordinal);
                int second = text.IndexOf(ReadyBook.ChapterOneUnknown, StringComparison.Ordinal);
                return ConversionTestSupport.AnalysisFor(
                    ConversionTestSupport.Characters(
                        ConversionTestSupport.Character(
                            "1",
                            $"[{ConversionTestSupport.Span(0, first, first + ReadyBook.ChapterOneDialogue.Length)}]",
                            "Tom",
                            aliasesJson: "[\"Tommy\",\"T\"]"),
                        ConversionTestSupport.Character(
                            "2",
                            $"[{ConversionTestSupport.Span(0, second, second + ReadyBook.ChapterOneUnknown.Length)}]",
                            "Thomas")),
                    "[]");
            });
        BookWorkflow workflow = ready.Workflow;
        workflow.MergeCharacters("1", "2");
        workflow.SetCastingPreference("1", CastingPreference.Male);
        ReadyWorkflow.AssignEveryRole(workflow);

        using var retained = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "retained-work"));
        await workflow.StartConversionAsync(CancellationToken.None, retained.AtFinalized);

        using JsonDocument document = JsonDocument.Parse(
            File.ReadAllBytes(ConversionWorkTree.Open(retained.CopyRoot).Snapshot));
        JsonElement character = Assert.Single(Array(document.RootElement, "characters"));
        Assert.Equal("1", character.GetProperty("character_id").GetString());
        Assert.Equal(["1", "2"], Array(character, "original_ids").Select(id => id.GetString()!).ToArray());
        Assert.Contains("Tommy", Array(character, "aliases").Select(alias => alias.GetString()));
        Assert.Equal("male", character.GetProperty("preference").GetString());
        Assert.Equal(2, character.GetProperty("passage_count").GetInt32());
        Assert.Equal(["narrator", "fallback-female", "fallback-male", "unknown-speaker", "1"],
            Array(document.RootElement, "assignments").Select(row => row.GetProperty("role").GetString()!).ToArray());
    }

    [Fact]
    public async Task The_checkpoint_freezes_epub_metadata_and_cover_fields()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-book-metadata");
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            provider,
            bookBuilder: builder => builder
                .WithMetadata("Meta Title", "urn:uuid:meta-snapshot", author: "Meta Author", language: "de", publisher: "Meta Publisher")
                .AddCover("Images/cover.png", "image/png", "meta-cover-bytes")
                .AddChapter("Text/ch01.xhtml", ReadyBook.ChapterOne)
                .AddChapter("Text/ch02.xhtml", ReadyBook.ChapterTwo)
                .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml"));

        using var retained = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "retained-work"));
        await ready.Workflow.StartConversionAsync(CancellationToken.None, retained.AtFinalized);

        using JsonDocument document = JsonDocument.Parse(
            File.ReadAllBytes(ConversionWorkTree.Open(retained.CopyRoot).Snapshot));
        JsonElement book = document.RootElement.GetProperty("book");
        Assert.Equal("Meta Title", book.GetProperty("book_title").GetString());
        Assert.Equal("Meta Author", book.GetProperty("author").GetString());
        Assert.Equal("de", book.GetProperty("language").GetString());
        Assert.Equal("Meta Publisher", book.GetProperty("publisher").GetString());
        Assert.Equal("cover.png", book.GetProperty("cover_image_path").GetString());
        Assert.Equal("image/png", book.GetProperty("cover_media_type").GetString());
        Assert.Equal(
            System.Text.Encoding.UTF8.GetBytes("meta-cover-bytes"),
            File.ReadAllBytes(Path.Combine(retained.CopyRoot, "cover.png")));
    }

    [Fact]
    public async Task A_book_without_a_title_falls_back_to_the_book_stem_in_the_checkpoint()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-book-title-fallback");
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            provider,
            bookBuilder: builder => builder
                .WithMetadata("", "urn:uuid:no-title-snapshot", author: "Anon Author")
                .AddChapter("Text/ch01.xhtml", ReadyBook.ChapterOne)
                .AddChapter("Text/ch02.xhtml", ReadyBook.ChapterTwo)
                .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml"));

        using var retained = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "retained-work"));
        await ready.Workflow.StartConversionAsync(CancellationToken.None, retained.AtFinalized);

        using JsonDocument document = JsonDocument.Parse(
            File.ReadAllBytes(ConversionWorkTree.Open(retained.CopyRoot).Snapshot));
        JsonElement book = document.RootElement.GetProperty("book");
        Assert.Equal("ready", book.GetProperty("book_title").GetString());
        Assert.Equal("Anon Author", book.GetProperty("author").GetString());
    }

    [Fact]
    public void A_book_record_without_metadata_fields_loads_with_null_metadata()
    {
        const string json = """{"source_file_name":"old.epub","book_stem":"old","source_sha256":"abc"}""";

        SnapshotBook book = JsonSerializer.Deserialize<SnapshotBook>(json, ConversionJson.Options)!;

        Assert.Null(book.BookTitle);
        Assert.Null(book.Author);
        Assert.Null(book.Language);
        Assert.Null(book.Publisher);
        Assert.Null(book.CoverImagePath);
        Assert.Null(book.CoverMediaType);
    }

    private static JsonElement[] Array(JsonElement parent, string name) =>
        parent.GetProperty(name).EnumerateArray().ToArray();
}
