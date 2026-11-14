using System.Text.Json;
using System.Text.Json.Nodes;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.CarryOver;

/// <summary>
/// The export chain at the workflow seam. A first book's metadata document carries a manual and an
/// automatic voice choice for two characters; a second book with fresh character ids, matched to
/// the first by name alone, applies both choices through the real analysis and conversion. The
/// second book's export keeps the manual choice manual and the automatic choice automatic, and the
/// reader that carries a cast into a third book reads that same export unchanged.
/// </summary>
public sealed class CarryOverExportChainTests
{
    private const string ConversionId = "11711711-1717-1717-1717-117117117117";
    private const string TomId = "1";
    private const string AdaId = "2";
    private const string TomVoiceId = "voice-tom";
    private const string SpareVoiceId = "voice-spare";

    [Fact]
    public async Task A_cast_carried_through_a_second_book_exports_manual_and_automatic_provenance_unchanged()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carryover-export-chain");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        CarryOverSource source = CarryOverSourceReader.Read(FirstBookDocument(caseDirectory));
        var provider = new ScriptedProvider(
            ConversionTestSupport.CatalogFor(
                ReadyBook.NarratorVoice, ReadyBook.UnknownVoice, TomVoiceId, SpareVoiceId),
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        var encoder = new ScriptedOpusEncoder();
        AnalysisResult? canned = null;
        var workflow = BookWorkflowFixture.Open(
            dataRoot,
            () => ConversionId,
            (_, _, _, _) => canned!,
            new TtsProviderRegistry(provider, ScriptedProviderDescriptions.OfflineCastingProvider()),
            exportEncoderFactory: () => encoder);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", ReadyBook.ChapterOne)
            .AddChapter("Text/ch02.xhtml", ReadyBook.ChapterTwo)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "second.epub");
        workflow.Import(epub);
        canned = AnalysisForSecondBook(workflow.ReadSnapshot().Import!.Chapters);
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AttachCarryOver(workflow.ReadSnapshot().Import!.ConversionId, source);
        workflow.Analyze();

        BookSnapshot carried = workflow.ReadSnapshot();
        Assert.Equal(
            new CastAssignment(new VoiceReference(EdgeProvider.ProviderId, TomVoiceId), VoiceProvenance.Manual),
            carried.Cast.StateOf(CharacterRole(carried, TomId))!.Assignment);
        Assert.Equal(
            new CastAssignment(new VoiceReference(EdgeProvider.ProviderId, SpareVoiceId), VoiceProvenance.Automatic),
            carried.Cast.StateOf(CharacterRole(carried, AdaId))!.Assignment);
        AssignStaticRoles(workflow);
        ImportResult import = workflow.ReadSnapshot().Import!;
        await workflow.StartConversionAsync(CancellationToken.None);

        Assert.Equal(ConversionPhase.Completed, workflow.ReadSnapshot().Conversion.Phase);

        string folderName = BookOutput.FolderName(import.BookStem, import.ConversionId);
        string metadataPath = BookOutput.AudioMetadataPath(BookOutput.BooksParent(dataRoot), folderName);
        using (JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(metadataPath)))
        {
            JsonElement root = document.RootElement;
            Assert.Equal(ExportedBookMetadata.CurrentSchemaVersion, root.GetProperty("schema_version").GetInt32());
            Assert.Equal(
                [TomId, AdaId],
                root.GetProperty("characters").EnumerateArray()
                    .Select(character => character.GetProperty("character_id").GetString()!)
                    .Order(StringComparer.Ordinal)
                    .ToArray());
            JsonElement[] assignments = root.GetProperty("assignments").EnumerateArray().ToArray();
            AssertAssignment(assignments, TomId, TomVoiceId, "manual");
            AssertAssignment(assignments, AdaId, SpareVoiceId, "auto");
        }

        CarryOverSource exported = CarryOverSourceReader.Read(metadataPath);
        AssertCarriedAssignment(exported, TomId, TomVoiceId, "manual");
        AssertCarriedAssignment(exported, AdaId, SpareVoiceId, "auto");
    }

    private static void AssertAssignment(
        JsonElement[] assignments, string role, string voiceId, string provenance)
    {
        JsonElement assignment = Assert.Single(
            assignments, candidate => candidate.GetProperty("role").GetString() == role);
        Assert.Equal(EdgeProvider.ProviderId, assignment.GetProperty("provider").GetString());
        Assert.Equal(voiceId, assignment.GetProperty("voice_id").GetString());
        Assert.Equal(provenance, assignment.GetProperty("provenance").GetString());
    }

    private static void AssertCarriedAssignment(
        CarryOverSource source, string role, string voiceId, string provenance)
    {
        CarriedAssignment assignment = Assert.Single(
            source.Assignments, candidate => candidate.Role == role);
        Assert.Equal(EdgeProvider.ProviderId, assignment.Provider);
        Assert.Equal(voiceId, assignment.VoiceId);
        Assert.Equal(provenance, assignment.Provenance);
    }

    private static void AssignStaticRoles(BookWorkflow workflow)
    {
        IReadOnlyList<CastRole> roles = workflow.ReadSnapshot().Cast.Roles;
        workflow.AssignVoice(
            roles.Single(role => role.Kind == CastRoleKind.Narrator),
            new VoiceReference(EdgeProvider.ProviderId, ReadyBook.NarratorVoice));
        workflow.AssignVoice(
            roles.Single(role => role.Kind == CastRoleKind.UnknownSpeaker),
            new VoiceReference(EdgeProvider.ProviderId, ReadyBook.UnknownVoice));
        workflow.AssignVoice(
            roles.Single(role => role.Kind == CastRoleKind.FallbackFemale),
            new VoiceReference(
                ScriptedProviderDescriptions.WavProviderId,
                ScriptedProviderDescriptions.FemaleFallbackVoice));
        workflow.AssignVoice(
            roles.Single(role => role.Kind == CastRoleKind.FallbackMale),
            new VoiceReference(
                ScriptedProviderDescriptions.WavProviderId,
                ScriptedProviderDescriptions.MaleFallbackVoice));
    }

    private static CastRole CharacterRole(BookSnapshot book, string characterId) =>
        book.Cast.Roles.Single(role =>
            role.Kind == CastRoleKind.Character && role.CharacterId == characterId);

    private static AnalysisResult AnalysisForSecondBook(IReadOnlyList<Chapter> chapters)
    {
        Chapter first = chapters.Single(chapter => chapter.SpineIndex == 0);
        int start = first.Text.IndexOf(ReadyBook.ChapterOneDialogue, StringComparison.Ordinal);
        if (start < 0)
        {
            throw new InvalidOperationException(
                $"The fixture passage '{ReadyBook.ChapterOneDialogue}' is not in chapter {first.SpineIndex}.");
        }
        var span = new SourceSpan(
            first.SpineIndex, first.SourceHref, start, start + ReadyBook.ChapterOneDialogue.Length);
        return ConversionTestSupport.AnalysisFor(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character(TomId, $"[{SpanJson(span)}]", "Tom"),
                ConversionTestSupport.Character(AdaId, "[]", "Ada", passageCount: 0)));
    }

    private static string SpanJson(SourceSpan span) =>
        $$"""
        {"spine_index":{{span.SpineIndex}},"source_href":"{{span.SourceHref}}","char_start":{{span.CharStart}},"char_end":{{span.CharEnd}}}
        """;

    /// <summary>
    /// The first book's exported metadata document: two characters with their own ids, a manual
    /// choice for Tom, and an automatic choice for Ada. The second book carries this cast by name.
    /// </summary>
    private static string FirstBookDocument(string directory)
    {
        var characters = new JsonArray(
            new JsonObject
            {
                ["character_id"] = "old-tom",
                ["display_name"] = "Tom",
                ["aliases"] = new JsonArray(),
                ["original_ids"] = new JsonArray(),
                ["preference"] = "unrestricted",
                ["passage_count"] = 1,
            },
            new JsonObject
            {
                ["character_id"] = "old-ada",
                ["display_name"] = "Ada",
                ["aliases"] = new JsonArray(),
                ["original_ids"] = new JsonArray(),
                ["preference"] = "unrestricted",
                ["passage_count"] = 1,
            });
        var assignments = new JsonArray(
            new JsonObject
            {
                ["role"] = "old-tom",
                ["character_id"] = "old-tom",
                ["provider"] = EdgeProvider.ProviderId,
                ["voice_id"] = TomVoiceId,
                ["provenance"] = "manual",
            },
            new JsonObject
            {
                ["role"] = "old-ada",
                ["character_id"] = "old-ada",
                ["provider"] = EdgeProvider.ProviderId,
                ["voice_id"] = SpareVoiceId,
                ["provenance"] = "auto",
            });
        var document = new JsonObject
        {
            ["schema_version"] = ExportedBookMetadata.CurrentSchemaVersion,
            ["characters"] = characters,
            ["assignments"] = assignments,
        };
        string path = Path.Combine(directory, "first-book.json");
        File.WriteAllText(path, document.ToJsonString());
        return path;
    }
}
