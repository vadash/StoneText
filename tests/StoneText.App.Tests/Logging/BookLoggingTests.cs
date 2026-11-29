using System.Globalization;
using Serilog.Events;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Logging;

/// <summary>
/// The book lifecycle in the log: one import start and end, one analysis start and end, one
/// Information line per review edit, one carry-over read start and end with one refusal Warning, one
/// recovery discovery line per settle, and one restore or discard line. A typed failure owns one
/// line at the workflow or the reader and no end line.
/// </summary>
public sealed class BookLoggingTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    [Fact]
    public void Import_success_logs_one_start_and_one_end_with_the_import_facts()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("book-logging-import");
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello.\"")
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(caseDirectory, "book.epub");
        BookWorkflow workflow = BookWorkflowFixture.Open(Path.Combine(caseDirectory, "data"));
        using var logs = new LogCapture();

        ImportResult result = workflow.Import(epub);

        LogEvent start = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "BookEvent") == "import-start");
        Assert.Equal(epub, Text(start, "Path"));
        Assert.Equal("book.epub", Text(start, "FileName"));

        LogEvent end = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "BookEvent") == "import-complete");
        Assert.Equal(result.ConversionId, Text(end, "ConversionId"));
        Assert.Equal(result.BookStem, Text(end, "BookStem"));
        Assert.Equal(epub, Text(end, "Path"));
        Assert.Equal("book.epub", Text(end, "FileName"));
        Assert.Equal(result.Chapters.Count, Number(end, "Chapters"));
        Assert.Equal(result.IncludedChapters.Count, Number(end, "IncludedChapters"));
        Assert.Equal(result.SourceSha256, Text(end, "SourceSha256"));
        Assert.True(long.TryParse(Text(end, "ElapsedMs"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long elapsedMs));
        Assert.True(elapsedMs >= 0);
        Assert.Empty(logs.AtLevel(LogEventLevel.Error));
    }

    [Fact]
    public void A_missing_epub_logs_one_error_with_the_path_and_no_end()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("book-logging-missing-epub");
        string missing = Path.Combine(caseDirectory, "missing.epub");
        BookWorkflow workflow = BookWorkflowFixture.Open(Path.Combine(caseDirectory, "data"));
        using var logs = new LogCapture();

        Assert.Throws<ImportFailedException>(() => workflow.Import(missing));

        LogEvent error = Assert.Single(logs.AtLevel(LogEventLevel.Error));
        Assert.IsType<ImportFailedException>(error.Exception);
        Assert.Contains(missing, error.RenderMessage(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "BookEvent") == "import-complete");
    }

    [Fact]
    public void Analysis_success_logs_one_start_and_one_end_with_the_analysis_facts()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("book-logging-analysis");
        string dataRoot = Path.Combine(caseDirectory, "data");
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello.\"")
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(caseDirectory, "book.epub");
        AnalysisResult canned = ConversionTestSupport.AnalysisFor(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character("1", "[]", "Tom", passageCount: 2),
                ConversionTestSupport.Character("2", "[]", "Anna", passageCount: 3)));
        BookWorkflow workflow = BookWorkflowFixture.Open(dataRoot, analyzeRun: (_, _, _, _) => canned);
        ImportResult imported = workflow.Import(epub);
        using var logs = new LogCapture();

        AnalysisResult result = workflow.Analyze();

        LogEvent start = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "BookEvent") == "analysis-start");
        Assert.Equal("local", Text(start, "Source"));
        Assert.Equal(imported.ConversionId, Text(start, "ConversionId"));
        Assert.Equal(imported.IncludedChapters.Count, Number(start, "IncludedChapters"));

        LogEvent end = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "BookEvent") == "analysis-complete");
        Assert.Equal("local", Text(end, "Source"));
        Assert.Equal(result.Characters.Count, Number(end, "Characters"));
        Assert.Equal(result.Characters.Sum(character => character.PassageCount), Number(end, "Passages"));
        Assert.True(long.TryParse(Text(end, "ElapsedMs"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long elapsedMs));
        Assert.True(elapsedMs >= 0);
        Assert.DoesNotContain(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "BookEvent") == "carry-over-applied");
        Assert.Empty(logs.AtLevel(LogEventLevel.Error));
    }

    [Fact]
    public void A_typed_analysis_failure_logs_one_error_and_no_end()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("book-logging-analysis-failure");
        string dataRoot = Path.Combine(caseDirectory, "data");
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello.\"")
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(caseDirectory, "book.epub");
        var failure = new AnalysisFailedException("The worker reported a fault.", AnalysisFailureKind.WorkerReported);
        BookWorkflow workflow = BookWorkflowFixture.Open(dataRoot, analyzeRun: (_, _, _, _) => throw failure);
        ImportResult imported = workflow.Import(epub);
        using var logs = new LogCapture();

        Assert.Throws<AnalysisFailedException>(() => workflow.Analyze());

        LogEvent error = Assert.Single(logs.AtLevel(LogEventLevel.Error));
        Assert.Same(failure, error.Exception);
        Assert.Equal(imported.ConversionId, Text(error, "ConversionId"));
        Assert.DoesNotContain(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "BookEvent") == "analysis-complete");
    }

    [Fact]
    public void An_analysis_refusal_logs_one_warning_and_nothing_else()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("book-logging-analysis-refusal");
        BookWorkflow workflow = BookWorkflowFixture.Open(Path.Combine(caseDirectory, "data"));
        using var logs = new LogCapture();

        Assert.Throws<AnalysisFailedException>(() => workflow.Analyze());

        LogEvent warning = Assert.Single(logs.AtLevel(LogEventLevel.Warning));
        Assert.IsType<AnalysisFailedException>(warning.Exception);
        Assert.Empty(logs.AtLevel(LogEventLevel.Error));
        Assert.DoesNotContain(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "BookEvent") == "analysis-start");
    }

    [Fact]
    public void Renaming_a_character_logs_one_information_line_with_the_names_and_count()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("book-logging-rename");
        string dataRoot = Path.Combine(caseDirectory, "data");
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello.\"")
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(caseDirectory, "book.epub");
        AnalysisResult canned = ConversionTestSupport.AnalysisFor(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character("1", "[]", "Tom", passageCount: 2),
                ConversionTestSupport.Character("2", "[]", "Anna", passageCount: 3)));
        BookWorkflow workflow = BookWorkflowFixture.Analyzed(epub, (_, _, _, _) => canned, dataRoot);
        using var logs = new LogCapture();

        AnalysisResult result = workflow.RenameCharacter("1", "Thomas");

        LogEvent line = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "BookEvent") == "review-rename");
        Assert.Equal("1", Text(line, "CharacterId"));
        Assert.Equal("Tom", Text(line, "BeforeName"));
        Assert.Equal("Thomas", Text(line, "AfterName"));
        Assert.Equal(result.Characters.Count, Number(line, "Characters"));
        Assert.Empty(logs.AtLevel(LogEventLevel.Warning));
        Assert.Empty(logs.AtLevel(LogEventLevel.Error));
    }

    [Fact]
    public void Merging_characters_logs_one_information_line_with_the_ids_and_count()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("book-logging-merge");
        string dataRoot = Path.Combine(caseDirectory, "data");
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello.\"")
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(caseDirectory, "book.epub");
        AnalysisResult canned = ConversionTestSupport.AnalysisFor(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character("1", "[]", "Tom", passageCount: 2),
                ConversionTestSupport.Character("2", "[]", "Anna", passageCount: 3)));
        BookWorkflow workflow = BookWorkflowFixture.Analyzed(epub, (_, _, _, _) => canned, dataRoot);
        using var logs = new LogCapture();

        AnalysisResult result = workflow.MergeCharacters("1", "2");

        LogEvent line = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "BookEvent") == "review-merge");
        string ids = Text(line, "MergedIds")!;
        Assert.Contains("1", ids, StringComparison.Ordinal);
        Assert.Contains("2", ids, StringComparison.Ordinal);
        Assert.Equal(result.Characters.Count, Number(line, "Characters"));
        Assert.Empty(logs.AtLevel(LogEventLevel.Warning));
        Assert.Empty(logs.AtLevel(LogEventLevel.Error));
    }

    [Fact]
    public void Renaming_before_analysis_logs_a_warning_that_names_the_missing_analysis()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("book-logging-rename-refusal");
        BookWorkflow workflow = BookWorkflowFixture.Open(Path.Combine(caseDirectory, "data"));
        using var logs = new LogCapture();

        Assert.Throws<ArgumentException>(() => workflow.RenameCharacter("1", "Thomas"));

        LogEvent warning = Assert.Single(logs.AtLevel(LogEventLevel.Warning));
        Assert.Contains("analysis has not run", warning.RenderMessage(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("not a review character", warning.RenderMessage(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(logs.AtLevel(LogEventLevel.Error));
    }

    [Fact]
    public void Merging_before_analysis_logs_a_warning_that_names_the_missing_analysis()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("book-logging-merge-refusal");
        BookWorkflow workflow = BookWorkflowFixture.Open(Path.Combine(caseDirectory, "data"));
        using var logs = new LogCapture();

        Assert.Throws<ArgumentException>(() => workflow.MergeCharacters("1", "2"));

        LogEvent warning = Assert.Single(logs.AtLevel(LogEventLevel.Warning));
        Assert.Contains("analysis has not run", warning.RenderMessage(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "pair of current review characters", warning.RenderMessage(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(logs.AtLevel(LogEventLevel.Error));
    }

    [Fact]
    public void A_carry_over_read_logs_one_start_and_one_end_with_the_row_counts()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("book-logging-carry-over-read");
        string path = Path.Combine(caseDirectory, "cast.json");
        File.WriteAllText(path, """
            {"characters":[{"character_id":"1","display_name":"Tom","aliases":[],"preference":"unrestricted","passage_count":2}],
             "assignments":[{"role":"1","character_id":"1","provider":"edge","voice_id":"voice-tom","provenance":"manual"}]}
            """);
        using var logs = new LogCapture();

        CarryOverSource source = CarryOverSourceReader.Read(path);

        LogEvent start = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "BookEvent") == "carry-over-start");
        Assert.Equal(path, Text(start, "Path"));
        Assert.Equal("cast.json", Text(start, "FileName"));

        LogEvent end = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "BookEvent") == "carry-over-complete");
        Assert.Equal(source.Characters.Count, Number(end, "Characters"));
        Assert.Equal(source.Assignments.Count, Number(end, "Assignments"));
        Assert.Empty(logs.AtLevel(LogEventLevel.Error));
    }

    [Fact]
    public void A_carry_over_refusal_logs_one_warning_with_the_path_and_no_end()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("book-logging-carry-over-refusal");
        string path = Path.Combine(caseDirectory, "cast.json");
        File.WriteAllText(path, "{}");
        using var logs = new LogCapture();

        Assert.Throws<CarryOverSourceException>(() => CarryOverSourceReader.Read(path));

        LogEvent warning = Assert.Single(logs.AtLevel(LogEventLevel.Warning));
        Assert.IsType<CarryOverSourceException>(warning.Exception);
        Assert.Contains(path, warning.RenderMessage(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(logs.AtLevel(LogEventLevel.Error));
        Assert.DoesNotContain(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "BookEvent") == "carry-over-complete");
    }

    [Fact]
    public void Attaching_and_reviewing_a_carry_over_logs_information_lines_with_the_counts()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("book-logging-carry-over-apply");
        string dataRoot = Path.Combine(caseDirectory, "data");
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello.\"")
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(caseDirectory, "book.epub");
        AnalysisResult canned = ConversionTestSupport.AnalysisFor(
            ConversionTestSupport.Characters(ConversionTestSupport.Character("1", "[]", "Tom", passageCount: 2)));
        BookWorkflow workflow = BookWorkflowFixture.Open(dataRoot, analyzeRun: (_, _, _, _) => canned);
        ImportResult imported = workflow.Import(epub);
        var source = new CarryOverSource(
            "cast.json",
            [new CarriedCharacter("1", "Tom", [], "unrestricted", 2)],
            [new CarriedAssignment("1", "1", "edge", "voice-tom", "manual")]);
        using var logs = new LogCapture();

        workflow.AttachCarryOver(imported.ConversionId, source);
        workflow.Analyze();

        LogEvent attached = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "BookEvent") == "carry-over-attached");
        Assert.Equal(imported.ConversionId, Text(attached, "ConversionId"));
        Assert.Equal("cast.json", Text(attached, "SourceFileName"));

        LogEvent reviewed = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "BookEvent") == "carry-over-reviewed");
        Assert.Equal(0, Number(reviewed, "Certain"));
        Assert.Equal(0, Number(reviewed, "Uncertain"));
        Assert.Equal(1, Number(reviewed, "MinorHidden"));
        Assert.Empty(logs.AtLevel(LogEventLevel.Error));
    }

    [Fact]
    public async Task Recovery_discovery_and_discard_log_the_candidate_and_the_tree()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("book-logging-recovery-discard");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        using WorkTreeCapture retained = await FinalizedConversion.RetainAsync(ready);
        using var logs = new LogCapture();

        BookWorkflow workflow = ReadyWorkflow.Open(ready.DataRoot, Scripted());
        workflow.DiscardUnfinishedConversion();

        LogEvent discovery = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "BookEvent") == "recovery-discover");
        Assert.Equal(1, Number(discovery, "CandidateCount"));
        Assert.Equal(ReadyWorkflow.ConversionId, Text(discovery, "ConversionId"));

        LogEvent none = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "BookEvent") == "recovery-discover-none");
        Assert.Equal(Path.Combine(ready.DataRoot, "work"), Text(none, "WorkParent"));
        Assert.DoesNotContain(
            logs.Events,
            logEvent => logEvent.RenderMessage().Contains("chose ()", StringComparison.Ordinal));

        LogEvent discarded = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "BookEvent") == "recovery-discard");
        Assert.Equal(ReadyWorkflow.ConversionId, Text(discarded, "ConversionId"));
        Assert.Equal(ready.Tree.Root, Text(discarded, "TreeRoot"));
        Assert.False(Directory.Exists(ready.Tree.Root));
    }

    [Fact]
    public async Task Restoring_a_snapshot_logs_the_conversion_and_restored_counts()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("book-logging-recovery-restore");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        using var logs = new LogCapture();

        BookWorkflow workflow = ReadyWorkflow.Open(ready.DataRoot, Scripted());
        UnfinishedConversion offer = workflow.ReadSnapshot().Unfinished!;
        await workflow.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait);

        LogEvent restore = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "BookEvent") == "recovery-restore");
        Assert.Equal(ReadyWorkflow.ConversionId, Text(restore, "ConversionId"));
        Assert.Equal(offer.CommittedChunks, Number(restore, "CommittedChunks"));
        Assert.Equal(0, Number(restore, "Parts"));
        Assert.Equal(1, Number(restore, "Characters"));
    }

    private static ScriptedProvider Scripted() =>
        new(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));

    private static string? Text(LogEvent logEvent, string property) =>
        logEvent.Properties.TryGetValue(property, out LogEventPropertyValue? value)
            && value is ScalarValue { Value: not null } scalar
            ? Convert.ToString(scalar.Value, CultureInfo.InvariantCulture)
            : null;

    private static int? Number(LogEvent logEvent, string property) =>
        int.TryParse(Text(logEvent, property), NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)
            ? number
            : null;
}
