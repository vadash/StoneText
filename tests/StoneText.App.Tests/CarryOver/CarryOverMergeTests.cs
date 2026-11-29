using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.CarryOver;

public sealed class CarryOverMergeTests
{
    private const string ConversionId = "12012012-0120-0120-0120-012012012012";
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");

    [Fact]
    public void Merge_moves_a_manual_assignment_without_a_carried_layer()
    {
        BookWorkflow workflow = Analyze(
            Character("1", "Tom", passageCount: 5),
            Character("2", "Anna", passageCount: 2));
        BookSnapshot before = workflow.ReadSnapshot();
        workflow.AssignVoice(Role(before, "2"), Aria, CastingChoices.None);

        workflow.MergeCharacters("1", "2");

        BookSnapshot merged = workflow.ReadSnapshot();
        Assert.Null(merged.CarriedCast);
        Assert.Equal(
            new CastAssignment(Aria, VoiceProvenance.Manual),
            merged.Cast.StateOf(Role(merged, "1"))!.Assignment);
        Assert.DoesNotContain(merged.Cast.Roles, role => role.RoleKey == "2");
    }

    private static BookWorkflow Analyze(params string[] characters)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carryover-merge");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello.\"")
            .Build(caseDirectory, "book.epub");
        int conversion = 0;
        string analysisJson = "{\"characters\":[" + string.Join(",", characters) + "]}";
        BookWorkflow workflow = BookWorkflowFixture.Imported(
            epub,
            dataRoot,
            () => $"{ConversionId}-{++conversion}",
            (_, _, _, _) => AnalysisResult.FromJson(analysisJson, "inline"),
            providers: ScriptedProviderDescriptions.CastingRegistry(
                new ScriptedProvider(Catalog(), NoSynthesis)));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.Analyze();
        return workflow;
    }

    private static string Character(string id, string name, int passageCount = 1) =>
        $$"""
        {"character_id":"{{id}}","display_name":"{{name}}","passage_count":{{passageCount}},"pronouns":{},"spans":[]}
        """;

    private static VoiceCatalogRecord Record(string voiceId) =>
        new(
            new VoiceReference("edge", voiceId),
            BuiltIn: true,
            voiceId,
            Description: null,
            VoiceGender.Unknown,
            VoiceAccent.Us,
            SourceRevision: "fixture-catalog",
            Available: true,
            ProblemReason: null);

    private static TtsCatalogResult Catalog() => new(
        [Record(Aria.VoiceId)],
        "fixture-catalog",
        DateTimeOffset.UnixEpoch);

    private static TtsSynthesisResult NoSynthesis(
        TtsSynthesisRequest request,
        TtsSynthesisSettings settings,
        CancellationToken cancellation) =>
        throw new NotSupportedException("A merge test never synthesizes.");

    private static CastRole Role(BookSnapshot book, string roleKey) =>
        book.Cast.Roles.Single(role => role.RoleKey == roleKey);
}
