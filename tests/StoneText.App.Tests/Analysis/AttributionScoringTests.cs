using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// The deterministic quote-matching harness feeding the attribution scorer: truth and keys
/// parse from committed text, canned results map to per-quote letters through key
/// occurrences, and the end-to-end run matches a hand-computed verdict.
/// </summary>
public sealed class AttributionScoringTests
{
    private const string TinyAdjudication = """
        | Quote | Speaker | Evidence |
        |---|---|---|
        | 0 | M | opener |
        | 1 | C | demand |
        | 2 | S | aside |
        | 3 | M | closer |
        """;

    private const string TinyKeys = "0\tperfect memory\n1\twithin our budget\n2\tdoesn\u2019t have a Class\n3\tTrust me\n";

    private const string TinyChapter =
        "\u201cHe has perfect memory,\u201d Magda explained. " +
        "\u201cHand it over; it is within our budget.\u201d " +
        "\u201cHe doesn\u2019t have a Class,\u201d Simon muttered. " +
        "\u201cTrust me.\u201d";

    private static readonly IReadOnlyDictionary<string, string> Aliases = new Dictionary<string, string>
    {
        ["Magda"] = "M",
        ["Coil"] = "C",
        ["Simon"] = "S",
    };

    private static AnalysisResult Canned(params (string Id, string Name, (int Start, int End)[] Spans)[] rows)
    {
        string joined = string.Join(",", rows.Select(row =>
        {
            string spans = string.Join(",", row.Spans.Select(span =>
                $"{{\"spine_index\":0,\"source_href\":\"Text/ch01.xhtml\",\"char_start\":{span.Start},\"char_end\":{span.End}}}"));
            return $$"""{"character_id":"{{row.Id}}","display_name":"{{row.Name}}","passage_count":{{row.Spans.Length}},"pronouns":{},"spans":[{{spans}}]}""";
        }));
        return AnalysisResult.FromJson("{\"characters\":[" + joined + "]}", "canned");
    }

    private static (int Start, int End) Occurrence(string key) =>
        (TinyChapter.IndexOf(key, StringComparison.Ordinal),
            TinyChapter.IndexOf(key, StringComparison.Ordinal) + key.Length);

    [Fact]
    public void Adjudication_table_parses_to_index_to_letter_truth()
    {
        IReadOnlyDictionary<int, string> truth = AttributionScoring.ParseTruth(TinyAdjudication);

        Assert.Equal(new Dictionary<int, string> { [0] = "M", [1] = "C", [2] = "S", [3] = "M" }, truth);
    }

    [Fact]
    public void Quote_keys_locate_each_quote_exactly_once()
    {
        IReadOnlyDictionary<int, string> keys = AttributionScoring.ParseQuoteKeys(TinyKeys);

        IReadOnlyDictionary<int, int> offsets = AttributionScoring.LocateQuotes(keys, TinyChapter);

        Assert.Equal(4, offsets.Count);
        Assert.Equal(TinyChapter.IndexOf("perfect memory", StringComparison.Ordinal), offsets[0]);
    }

    [Fact]
    public void Key_occurring_twice_in_chapter_text_fails_with_the_quote_index()
    {
        var keys = new Dictionary<int, string> { [0] = "He" };

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => AttributionScoring.LocateQuotes(keys, TinyChapter));

        Assert.Contains("0", error.Message);
    }

    [Fact]
    public void Attributed_spans_map_to_letters_and_unmapped_names_stay_unscored()
    {
        IReadOnlyDictionary<int, string> keys = AttributionScoring.ParseQuoteKeys(TinyKeys);
        IReadOnlyDictionary<int, int> offsets = AttributionScoring.LocateQuotes(keys, TinyChapter);
        (int Start, int End) first = Occurrence("perfect memory");
        (int Start, int End) second = Occurrence("within our budget");
        (int Start, int End) third = Occurrence("doesn\u2019t have a Class");
        var analysis = Canned(
            ("7", "Magda", [first, second]),
            ("9", "Unknown_0", [third]));
        var canon = AttributionScoring.DeriveCanon(analysis, Aliases, "S");

        IReadOnlyDictionary<int, string> speakers =
            AttributionScoring.MapSpeakers(analysis, offsets, keys, canon);

        Assert.Equal(new Dictionary<int, string> { [0] = "M", [1] = "M", [2] = "S" }, speakers);
    }

    [Fact]
    public void Spans_outside_every_canon_name_stay_unscored()
    {
        IReadOnlyDictionary<int, string> keys = AttributionScoring.ParseQuoteKeys(TinyKeys);
        IReadOnlyDictionary<int, int> offsets = AttributionScoring.LocateQuotes(keys, TinyChapter);
        (int Start, int End) first = Occurrence("perfect memory");
        var analysis = Canned(("7", "Nobody", [first]));
        var canon = AttributionScoring.DeriveCanon(analysis, Aliases, "S");

        IReadOnlyDictionary<int, string> speakers =
            AttributionScoring.MapSpeakers(analysis, offsets, keys, canon);

        Assert.Empty(speakers);
    }

    [Fact]
    public void Biggest_unknown_row_resolves_per_run_not_hard_coded()
    {
        (int Start, int End) first = Occurrence("perfect memory");
        var firstRun = AnalysisResult.FromJson("{\"characters\":["
            + "{\"character_id\":\"a\",\"display_name\":\"Unknown_0\",\"passage_count\":2,\"pronouns\":{},\"spans\":["
            + $"{{\"spine_index\":0,\"source_href\":\"Text/ch01.xhtml\",\"char_start\":{first.Start},\"char_end\":{first.End}}}"
            + "]},"
            + "{\"character_id\":\"b\",\"display_name\":\"Unknown_1\",\"passage_count\":1,\"pronouns\":{},\"spans\":[]}"
            + "]}", "canned");
        var secondRun = AnalysisResult.FromJson("{\"characters\":["
            + "{\"character_id\":\"b\",\"display_name\":\"Unknown_1\",\"passage_count\":2,\"pronouns\":{},\"spans\":["
            + $"{{\"spine_index\":0,\"source_href\":\"Text/ch01.xhtml\",\"char_start\":{first.Start},\"char_end\":{first.End}}}"
            + "]},"
            + "{\"character_id\":\"a\",\"display_name\":\"Unknown_0\",\"passage_count\":1,\"pronouns\":{},\"spans\":[]}"
            + "]}", "canned");

        Assert.Equal("M", AttributionScoring.DeriveCanon(firstRun, Aliases, "M")["Unknown_0"]);
        Assert.DoesNotContain("Unknown_1", AttributionScoring.DeriveCanon(firstRun, Aliases, "M"));
        Assert.Equal("M", AttributionScoring.DeriveCanon(secondRun, Aliases, "M")["Unknown_1"]);
        Assert.DoesNotContain("Unknown_0", AttributionScoring.DeriveCanon(secondRun, Aliases, "M"));
    }

    [Fact]
    public void End_to_end_harness_matches_the_hand_computed_verdict()
    {
        var fixture = new AttributionCaseInput(TinyAdjudication, TinyKeys, TinyChapter);
        (int Start, int End) first = Occurrence("perfect memory");
        (int Start, int End) second = Occurrence("within our budget");
        (int Start, int End) third = Occurrence("doesn\u2019t have a Class");
        (int Start, int End) fourth = Occurrence("Trust me");
        var baseline = new AttributionRunInput(
            Canned(
                ("7", "Magda", [second, fourth]),
                ("3", "Coil", [first]),
                ("1", "Simon", [third])),
            Aliases, "M");
        var candidate = new AttributionRunInput(
            Canned(
                ("7", "Magda", [first]),
                ("1", "Simon", [third])),
            Aliases, "M");

        AttributionScore score = AttributionScoring.ScoreCase(fixture, baseline, candidate);

        Assert.Equal(1, score.Fixed);
        Assert.Equal(0, score.Regressed);
        Assert.Equal(2, score.BaselineErrors);
        Assert.Equal(50.0, score.FixedPer100);
        Assert.Equal(50.0, score.Net);
        Assert.True(score.PassesCap);
    }

    [Theory]
    [InlineData("archmage-158", "arch158.epub", 83)]
    [InlineData("skypride-051", "sky051.epub", 77)]
    [InlineData("real-book-243", "real243.epub", 117)]
    public void Committed_keys_occur_exactly_once_in_importer_text(
        string fixture, string epub, int quotes)
    {
        string root = WorkPaths.RepoRoot;
        string chapterText = ImportSingleChapterText(Path.Combine(root, "tests", "fixtures", fixture, epub));
        string keysText = File.ReadAllText(Path.Combine(root, "tests", "fixtures", fixture, "quote-keys.txt"));
        IReadOnlyDictionary<int, string> keys = AttributionScoring.ParseQuoteKeys(keysText);

        Assert.Equal(quotes, keys.Count);
        foreach (string key in keys.OrderBy(pair => pair.Key).Select(pair => pair.Value))
        {
            int first = chapterText.IndexOf(key, StringComparison.Ordinal);
            Assert.True(first >= 0, $"Key occurs nowhere: '{key}'.");
            Assert.Equal(-1, chapterText.IndexOf(key, first + 1, StringComparison.Ordinal));
        }
    }

    private static string ImportSingleChapterText(string epubPath)
    {
        string extraction = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            IReadOnlyList<Chapter> chapters = EpubImporter.Import(epubPath, extraction);
            return Assert.Single(chapters).Text;
        }
        finally
        {
            Directory.Delete(extraction, recursive: true);
        }
    }
}
