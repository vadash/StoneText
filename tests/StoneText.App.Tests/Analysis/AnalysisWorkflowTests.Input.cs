using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// Included-only input in spine order, review ranking with its stable tie-break, and the exact
/// source spans a passage and its samples map back to.
/// </summary>
public sealed partial class AnalysisWorkflowTests
{
    [Fact]
    public void Analysis_input_is_included_chapters_only_in_spine_order()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-included-only");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        AnalysisJob? seen = null;
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "00000000-0000-0000-0000-000000000000", (job, token, _, _) =>
        {
            seen = job;
            File.WriteAllText(job.ResultFile, "{\"characters\":[]}");
            return AnalysisResult.FromJson("{\"characters\":[]}", job.ResultFile);
        });
        workflow.Import(epub);
        workflow.SetChapterIncluded(workflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1), false);
        ChapterInclusion excluded = workflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 3);
        BookSnapshot published = workflow.SetChapterIncluded(excluded, false);
        Assert.False(published.Chapters.Single(chapter => chapter.SpinePosition == excluded.SpinePosition).Included);
        workflow.Analyze();

        using JsonDocument input = JsonDocument.Parse(File.ReadAllText(seen!.InputFile));
        Assert.Equal(
            [new { spine_index = 1 }],
            input.RootElement.GetProperty("chapters").EnumerateArray().Select(chapter => new
            {
                spine_index = chapter.GetProperty("spine_index").GetInt32(),
            }).ToArray());
        Assert.All(input.RootElement.GetProperty("chapters").EnumerateArray(), chapter => Assert.Equal(
            ["spine_index", "text"],
            chapter.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToArray()));
    }

    [Fact]
    public void Review_ranks_by_passage_count_with_stable_identity_tie_break()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-ranking");
        var workflow = AnalyzedWorkflow(caseDirectory);

        Assert.Equal(
            [("0", "Tom", 2), ("1", "Anna", 2)],
            workflow.ReadSnapshot().Analysis!.Characters.Select(character =>
                (character.CharacterId, character.DisplayName, character.PassageCount)).ToArray());
        // Mention-only Sylas (four mentions, zero passages) appears nowhere.
        Assert.DoesNotContain(workflow.ReadSnapshot().Analysis!.Characters, character => character.CharacterId == "7");
    }

    [Fact]
    public void Equal_counts_rank_by_numeric_identity_with_nonempty_aliases()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-ranking-numeric");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", AnalysisFixtures.RankingChapter1Body)
            .AddChapter("Text/ch02.xhtml", AnalysisFixtures.RankingChapter2Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "ranking.epub");
        var workflow = BookWorkflowFixture.Analyzed(
            epub,
            (job, token, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output_ranking", job, token, progress),
            dataRoot,
            () => "22222222-2222-2222-2222-222222222222",
            importerFactory: AnalysisFixtures.RankingImporter());

        // Counts descend (4, 2, 2, 2); equal counts break numerically (8, 23, 31), never
        // lexicographically ("23" < "31" < "8"). Aliases flow through to the review.
        Assert.Equal(
            [("5", "Zoë", 4), ("8", "Annamary", 2), ("23", "Bea", 2), ("31", "Cy", 2)],
            workflow.ReadSnapshot().Analysis!.Characters.Select(character =>
                (character.CharacterId, character.DisplayName, character.PassageCount)).ToArray());
        // Mention-only Mention Only (nine mentions, zero passages) outranks nothing.
        Assert.DoesNotContain(workflow.ReadSnapshot().Analysis!.Characters, character => character.CharacterId == "40");
    }

    [Fact]
    public void Samples_are_exact_source_spans_across_nonascii_and_astral_text()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-samples-spans");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", AnalysisFixtures.RankingChapter1Body)
            .AddChapter("Text/ch02.xhtml", AnalysisFixtures.RankingChapter2Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "ranking.epub");
        var workflow = BookWorkflowFixture.Analyzed(
            epub,
            (job, token, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output_ranking", job, token, progress),
            dataRoot,
            () => "33333333-3333-3333-3333-333333333333",
            importerFactory: AnalysisFixtures.RankingImporter());

        CharacterReview zoe = workflow.ReadSnapshot().Analysis!.Characters.Single(character => character.CharacterId == "5");
        // Four passages yield at most three samples (the visible cap).
        Assert.Equal(3, zoe.Samples.Count);
        // The astral emoji survives as the book wrote it, not re-spaced token text.
        Assert.Contains("🌻", string.Concat(zoe.Samples), StringComparison.Ordinal);
        // Each sample is the exact source text of its mapped span.
        foreach ((SourceSpan span, string sample) in zoe.Spans.Zip(zoe.Samples))
        {
            Chapter chapter = workflow.ReadSnapshot().Import!.Chapters.Single(candidate => candidate.SpineIndex == span.SpineIndex);
            Assert.Equal(sample, chapter.Text[span.CharStart..span.CharEnd]);
        }
    }

    [Fact]
    public void Passages_map_to_included_chapter_source_spans_exactly()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-spans");
        var workflow = AnalyzedWorkflow(caseDirectory);

        Chapter chapterOne = workflow.ReadSnapshot().Import!.Chapters.Single(chapter => chapter.SpineIndex == 1);
        Chapter chapterTwo = workflow.ReadSnapshot().Import!.Chapters.Single(chapter => chapter.SpineIndex == 2);
        var tom = workflow.ReadSnapshot().Analysis!.Characters.Single(character => character.CharacterId == "0");
        Assert.Equal(
            [(1, "\"Hello there. How are you?\""), (2, "\"Yes.\"")],
            tom.Spans.Select(span => (span.SpineIndex,
                (span.SpineIndex == 1 ? chapterOne.Text : chapterTwo.Text)[span.CharStart..span.CharEnd])).ToArray());
        Assert.Equal(
            [1, 2],
            tom.Spans.Select(span => span.SpineIndex).Distinct().OrderBy(spine => spine).ToArray());
    }
}
