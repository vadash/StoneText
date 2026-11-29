using System.Text.Json.Nodes;
using StoneText.App.Conversion;
using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Import;

/// <summary>
/// The Book screen's carry-over command reads one exported metadata document, records its path,
/// attaches it before or after analysis while unlocked, replaces it without moving the cast, and
/// clears it on a fresh import or confirmed Replace.
/// </summary>
public sealed class CarryOverSourceTests
{
    private static readonly Action<Action> MarshalInline = action => action();
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static string NewDataRoot(string caseDirectory)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        return dataRoot;
    }

    private static string BookEpub(string caseDirectory, string fileName) => EpubBuilder.Book()
        .AddChapter("Text/ch01.xhtml", "Chapter 1 body")
        .Build(caseDirectory, fileName);

    private static MainWindowViewModel Model(BookWorkflow workflow, TtsProviderRegistry? providers = null) =>
        new(
            workflow,
            providers ?? TtsProviderRegistry.Empty,
            MarshalInline,
            TestSettings.For(workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(workflow.DataRoot));

    /// <summary>
    /// Writes one exported-shape metadata document. <paramref name="extraCharacters"/> adds rows
    /// with fresh identities, so a test can tell a replaced source from a merged one.
    /// </summary>
    private static string SourceDocument(
        string directory,
        string fileName,
        string displayName,
        int passageCount,
        int extraCharacters = 0)
    {
        var characters = new JsonArray(
            new JsonObject
            {
                ["character_id"] = "1",
                ["display_name"] = displayName,
                ["aliases"] = new JsonArray("alias-one"),
                ["preference"] = "male",
                ["passage_count"] = passageCount,
            });
        for (int index = 0; index < extraCharacters; index++)
        {
            characters.Add(new JsonObject
            {
                ["character_id"] = $"extra-{index}",
                ["display_name"] = $"Extra {index}",
                ["aliases"] = new JsonArray(),
                ["preference"] = "female",
                ["passage_count"] = 1,
            });
        }
        var root = new JsonObject
        {
            ["schema_version"] = 7,
            ["characters"] = characters,
            ["assignments"] = new JsonArray(
                new JsonObject
                {
                    ["role"] = "narrator",
                    ["character_id"] = "1",
                    ["provider"] = "edge",
                    ["voice_id"] = "voice-tom",
                    ["provenance"] = "manual",
                }),
        };
        string path = Path.Combine(directory, fileName);
        File.WriteAllText(path, root.ToJsonString());
        return path;
    }

    private static CarryOverSource Source(string fileName) => new(
        fileName,
        [new CarriedCharacter("1", "Tom", ["alias-one"], "male", 12)],
        [new CarriedAssignment("narrator", "1", "edge", "voice-tom", "manual")]);

    [Fact]
    public async Task The_carry_over_button_gates_on_a_live_import()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carry-over-gate-import");
        string epub = BookEpub(caseDirectory, "book.epub");
        BookWorkflow workflow = BookWorkflowFixture.Open(NewDataRoot(caseDirectory));
        MainWindowViewModel model = Model(workflow);

        Assert.False(model.CarryOverCommand.CanExecute(null));

        await model.ImportPathAsync(epub);

        Assert.True(model.CarryOverCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_picked_document_is_read_off_the_caller_thread_and_published()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carry-over-thread");
        string epub = BookEpub(caseDirectory, "book.epub");
        BookWorkflow workflow = BookWorkflowFixture.Open(NewDataRoot(caseDirectory));
        MainWindowViewModel model = Model(workflow);
        await model.ImportPathAsync(epub);
        string document = SourceDocument(caseDirectory, "carried.json", "Tom", 12);
        int callerThread = Environment.CurrentManagedThreadId;
        int readThread = 0;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        CarryOverSource source = Source("carried.json");
        model.PickCarryOverPath = () => document;
        model.ReadCarryOverSource = _ =>
        {
            readThread = Environment.CurrentManagedThreadId;
            entered.Set();
            release.Wait(Wait);
            return source;
        };

        Task read = model.CarryOverAsync();
        Assert.True(entered.Wait(Wait));
        Assert.False(model.CarryOverCommand.CanExecute(null));
        release.Set();
        await read.WaitAsync(Wait);

        Assert.NotEqual(callerThread, readThread);
        Assert.Same(source, workflow.ReadSnapshot().CarryOver);
        Assert.Equal("carried.json", model.CarryOverSourceName);
        Assert.True(model.HasCarryOverSource);
    }

    [Fact]
    public async Task A_rejected_document_keeps_the_previous_source_and_names_the_reason()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carry-over-rejected");
        string epub = BookEpub(caseDirectory, "book.epub");
        BookWorkflow workflow = BookWorkflowFixture.Open(NewDataRoot(caseDirectory));
        MainWindowViewModel model = Model(workflow);
        await model.ImportPathAsync(epub);
        string valid = SourceDocument(caseDirectory, "valid.json", "Tom", 12);
        model.PickCarryOverPath = () => valid;
        await model.CarryOverAsync();
        CarryOverSource attached = workflow.ReadSnapshot().CarryOver!;
        string invalid = Path.Combine(caseDirectory, "no-characters.json");
        File.WriteAllText(invalid, """{ "assignments": [] }""");
        model.PickCarryOverPath = () => invalid;

        await model.CarryOverAsync();

        BookSnapshot after = workflow.ReadSnapshot();
        Assert.Same(attached, after.CarryOver);
        Assert.Equal("valid.json", after.CarryOver!.FileName);
        Assert.Contains(
            "Carry over cast refused: the document has no characters array.",
            model.BookFailureText,
            StringComparison.Ordinal);
        Assert.Equal("book.epub", after.Import!.OriginalFileName);
    }

    [Fact]
    public async Task Picking_again_before_an_analysis_replaces_the_source()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carry-over-replace-source");
        string epub = BookEpub(caseDirectory, "book.epub");
        BookWorkflow workflow = BookWorkflowFixture.Open(NewDataRoot(caseDirectory));
        MainWindowViewModel model = Model(workflow);
        await model.ImportPathAsync(epub);
        string first = SourceDocument(caseDirectory, "first.json", "Tom", 12, extraCharacters: 2);
        string second = SourceDocument(caseDirectory, "second.json", "Ada", 3);

        model.PickCarryOverPath = () => first;
        await model.CarryOverAsync();
        Assert.Equal(3, workflow.ReadSnapshot().CarryOver!.Characters.Count);

        model.PickCarryOverPath = () => second;
        await model.CarryOverAsync();

        CarryOverSource replaced = workflow.ReadSnapshot().CarryOver!;
        Assert.Equal("second.json", replaced.FileName);
        Assert.Equal("Ada", Assert.Single(replaced.Characters).DisplayName);
        Assert.Equal("second.json", model.CarryOverSourceName);
    }

    [Fact]
    public async Task A_new_import_clears_the_source()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carry-over-import-clear");
        string firstEpub = BookEpub(caseDirectory, "first.epub");
        string secondEpub = BookEpub(caseDirectory, "second.epub");
        BookWorkflow workflow = BookWorkflowFixture.Open(NewDataRoot(caseDirectory));
        MainWindowViewModel model = Model(workflow);
        await model.ImportPathAsync(firstEpub);
        model.PickCarryOverPath = () => SourceDocument(caseDirectory, "carried.json", "Tom", 12);
        await model.CarryOverAsync();
        Assert.NotNull(workflow.ReadSnapshot().CarryOver);

        await model.ImportPathAsync(secondEpub);

        Assert.Null(workflow.ReadSnapshot().CarryOver);
        Assert.Equal("", model.CarryOverSourceName);
        Assert.False(model.HasCarryOverSource);
        Assert.Equal("second.epub", workflow.ReadSnapshot().Import!.OriginalFileName);
    }

    [Fact]
    public async Task A_new_import_finishes_while_a_carry_over_read_is_in_flight_and_drops_the_stale_read()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carry-over-import-in-flight");
        string firstEpub = BookEpub(caseDirectory, "first.epub");
        string secondEpub = BookEpub(caseDirectory, "second.epub");
        BookWorkflow workflow = BookWorkflowFixture.Open(NewDataRoot(caseDirectory));
        MainWindowViewModel model = Model(workflow);
        await model.ImportPathAsync(firstEpub);
        string document = SourceDocument(caseDirectory, "carried.json", "Tom", 12);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        CarryOverSource source = Source("carried.json");
        model.PickCarryOverPath = () => document;
        model.ReadCarryOverSource = _ =>
        {
            entered.Set();
            release.Wait(Wait);
            return source;
        };

        Task read = model.CarryOverAsync();
        Assert.True(entered.Wait(Wait));

        await model.ImportPathAsync(secondEpub).WaitAsync(Wait);

        Assert.Equal("second.epub", workflow.ReadSnapshot().Import!.OriginalFileName);
        Assert.False(read.IsCompleted);
        release.Set();
        await read.WaitAsync(Wait);

        Assert.Null(workflow.ReadSnapshot().CarryOver);
    }

    [Fact]
    public async Task A_confirmed_replace_clears_the_source()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carry-over-replace-clear");
        string dataRoot = NewDataRoot(caseDirectory);
        AnalysisResult? canned = null;
        BookWorkflow workflow = BookWorkflowFixture.Open(dataRoot, analyzeRun: (_, _, _, _) => canned!);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", ReadyBook.ChapterOne)
            .AddChapter("Text/ch02.xhtml", ReadyBook.ChapterTwo)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "ready.epub");
        workflow.Import(epub);
        canned = ReadyBook.AnalysisForChapters(workflow.ReadSnapshot().Import!.Chapters);
        string conversionId = workflow.ReadSnapshot().Import!.ConversionId;
        workflow.AttachCarryOver(conversionId, Source("carried.json"));
        workflow.Analyze();
        MainWindowViewModel model = Model(workflow);
        string replacement = BookEpub(caseDirectory, "replacement.epub");

        await model.DropAsync([replacement]);

        Assert.True(model.IsReplaceStaged);
        Assert.NotNull(workflow.ReadSnapshot().CarryOver);

        await model.ReplaceAsync();

        Assert.Null(workflow.ReadSnapshot().CarryOver);
        Assert.Equal("", model.CarryOverSourceName);
        Assert.False(model.HasCarryOverSource);
    }

    [Fact]
    public void The_carry_over_gate_reads_the_checkpoint_and_the_analysis_flight()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carry-over-gate-facts");
        BookWorkflow workflow = BookWorkflowFixture.Open(NewDataRoot(caseDirectory));
        workflow.Import(BookEpub(caseDirectory, "book.epub"));
        BookSnapshot blank = workflow.ReadSnapshot();

        Assert.True(MainWindowViewModel.CanCarryOver(blank, reading: false));
        Assert.False(MainWindowViewModel.CanCarryOver(blank with { ConversionCheckpointed = true }, reading: false));
        Assert.False(MainWindowViewModel.CanCarryOver(blank with { AnalysisInFlight = true }, reading: false));
    }

    [Fact]
    public void The_carry_over_button_stays_enabled_after_an_analysis()
    {
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (_, _, _) => throw new NotSupportedException("The carry-over tests never synthesize."));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("carry-over-gate-analysis"), provider);
        MainWindowViewModel model = Model(ready.Workflow, new TtsProviderRegistry(provider));

        Assert.NotNull(ready.Workflow.ReadSnapshot().Analysis);
        Assert.True(model.CarryOverCommand.CanExecute(null));
    }

    [Fact]
    public void The_reader_records_the_picked_source_path()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carry-over-source-path");
        string path = SourceDocument(caseDirectory, "carried.json", "Tom", 12);

        CarryOverSource source = CarryOverSourceReader.Read(path);

        Assert.Equal(path, source.SourcePath);
        Assert.Equal("carried.json", source.FileName);
    }
}
