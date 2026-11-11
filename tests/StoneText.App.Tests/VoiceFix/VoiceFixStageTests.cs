using System.Net.Http;
using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.VoiceFix;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.VoiceFix;

/// <summary>
/// The fix-up stage at the workflow seam: the facts the rail and casting gate on, a full pass
/// applying its corrections through the one provenance rewrite, the explicit Skip that settles the
/// uncorrected answer, and a cancel that keeps its validated blocks for the next run. The HTTP
/// client is the scripted one, so each block's reply is the test's, not a provider's.
/// </summary>
public sealed class VoiceFixStageTests
{
    [Fact]
    public void A_book_with_no_loaded_entry_settles_at_construction_and_never_blocks_the_start_gate()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-fix-zero-entries");
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory, WritingProvider());
        BookWorkflow workflow = ready.Workflow;

        BookSnapshot book = workflow.ReadSnapshot();
        Assert.Equal(0, workflow.VoiceFixEntryCount);
        Assert.True(book.VoiceFix.Settled);
        Assert.Equal(VoiceFixPassPhase.NotRun, book.VoiceFix.Phase);
        Assert.Equal("Not run", book.VoiceFix.RailText);

        ConversionStart start = workflow.StartGate(importing: false);
        Assert.True(start.Allowed, start.Message);
        Assert.DoesNotContain(
            start.Problems,
            problem => problem.Contains("voice fix-up", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_loaded_entry_leaves_the_stage_unsettled_until_skip_settles_it()
    {
        using var harness = new StageHarness("unsettled");
        BookWorkflow workflow = harness.Workflow;

        BookSnapshot book = workflow.ReadSnapshot();
        Assert.Equal(1, workflow.VoiceFixEntryCount);
        Assert.False(book.VoiceFix.Settled);
        Assert.Equal(VoiceFixPassPhase.NotRun, book.VoiceFix.Phase);
        Assert.Contains(
            workflow.StartGate(importing: false).Problems,
            problem => problem == "The voice fix-up is unsettled; run it or skip it before starting a conversion.");

        // A correction is a review write, so the casting actions refuse until the stage settles.
        CastRole narrator = book.Cast.Roles.Single(role => role.Kind == CastRoleKind.Narrator);
        var voice = new VoiceReference(StoneText.App.Edge.EdgeProvider.ProviderId, ReadyBook.NarratorVoice);
        InvalidOperationException refusal = Assert.Throws<InvalidOperationException>(
            () => workflow.AssignVoice(narrator, voice));
        Assert.Contains("Assigning a voice", refusal.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => { workflow.Randomize(new AccentSelection(true, true, false)); });

        BookSnapshot skipped = workflow.SkipVoiceFix();
        Assert.True(skipped.VoiceFix.Settled);
        Assert.Equal(VoiceFixPassPhase.Skipped, skipped.VoiceFix.Phase);
        Assert.Equal("Skipped", skipped.VoiceFix.RailText);
        Assert.DoesNotContain(
            workflow.StartGate(importing: false).Problems,
            problem => problem.Contains("voice fix-up", StringComparison.OrdinalIgnoreCase));

        workflow.AssignVoice(narrator, voice);
        Assert.Equal(voice, workflow.ReadSnapshot().Cast.StateOf(narrator)!.Assignment!.Voice);

        // Skip is not relabelled and refuses nothing when pressed again.
        Assert.Equal(skipped.VoiceFix, workflow.SkipVoiceFix().VoiceFix);
        Assert.Equal(skipped.VoiceFix, workflow.ReadSnapshot().VoiceFix);
    }

    [Fact]
    public async Task A_full_pass_corrects_the_analysis_rewrites_provenance_and_settles_corrected()
    {
        using var harness = new StageHarness(
            "full-pass",
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[{\"i\":3,\"code\":\"1\"}]")),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[{\"i\":1,\"code\":\"1\"}]")));
        BookWorkflow workflow = harness.Workflow;
        File.WriteAllText(harness.Tree.Analysis.ResultFile, "{\"sentinel\":true}");
        var reports = new VoiceFixReports();

        bool completed = await workflow.RunVoiceFixAsync(reports, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(completed);
        BookSnapshot book = workflow.ReadSnapshot();
        Assert.True(book.VoiceFix.Settled);
        Assert.Equal(VoiceFixPassPhase.Corrected, book.VoiceFix.Phase);
        Assert.Equal("Corrected (2)", book.VoiceFix.RailText);
        Assert.Equal(2, book.VoiceFix.Progress.BlockCount);
        Assert.Equal(2, book.VoiceFix.Progress.Corrections);
        Assert.Equal("primary", book.VoiceFix.Progress.EntryName);

        // Both unknown passages joined the only roster row, and the row's count is derived.
        CharacterReview row = Assert.Single(book.Analysis!.Characters);
        Assert.Equal(3, row.PassageCount);
        Assert.Empty(book.Analysis.UnknownSpans);

        // The one provenance rewrite replaces the result file with the corrected shape.
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(harness.Tree.Analysis.ResultFile));
        Assert.Equal(3, document.RootElement.GetProperty("characters")[0].GetProperty("passage_count").GetInt32());
        Assert.Empty(document.RootElement.GetProperty("unknown_spans").EnumerateArray());

        // The pane brackets each block, so it names block x of y and the entry in use.
        Assert.Contains(reports.Values, report =>
            report.PaneText.Contains("Block 1 of 2", StringComparison.Ordinal)
            && report.EntryName == "primary");
        Assert.Contains(reports.Values, report =>
            report.PaneText.Contains("Block 2 of 2", StringComparison.Ordinal)
            && report.Corrections == 1);

        // A completed pass is never relabelled by a later Skip.
        Assert.Equal(VoiceFixPassPhase.Corrected, workflow.SkipVoiceFix().VoiceFix.Phase);
    }

    [Fact]
    public async Task Cancel_keeps_validated_blocks_writes_nothing_and_the_next_run_resumes_at_the_first_unvalidated_block()
    {
        using var harness = new StageHarness(
            "cancel",
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[{\"i\":3,\"code\":\"1\"}]")),
            ScriptedReply.Holds(),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[{\"i\":1,\"code\":\"1\"}]")));
        BookWorkflow workflow = harness.Workflow;
        byte[] sentinel = "{\"sentinel\":true}"u8.ToArray();
        File.WriteAllBytes(harness.Tree.Analysis.ResultFile, sentinel);
        AnalysisResult analysisBefore = workflow.ReadSnapshot().Analysis!;

        Task<bool> firstRun = workflow.RunVoiceFixAsync(null, CancellationToken.None);
        await harness.WaitForRequestsAsync(2);
        workflow.CancelVoiceFix();
        Assert.False(await firstRun.WaitAsync(TimeSpan.FromSeconds(30)));

        BookSnapshot cancelled = workflow.ReadSnapshot();
        Assert.False(cancelled.VoiceFix.Settled);
        Assert.Equal(VoiceFixPassPhase.NotRun, cancelled.VoiceFix.Phase);
        Assert.Same(analysisBefore, cancelled.Analysis);
        Assert.Equal(sentinel, File.ReadAllBytes(harness.Tree.Analysis.ResultFile));
        // Cancel settles nothing, so the start gate still refuses.
        Assert.Contains(
            workflow.StartGate(importing: false).Problems,
            problem => problem.Contains("voice fix-up is unsettled", StringComparison.Ordinal));

        bool completed = await workflow.RunVoiceFixAsync(null, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(completed);
        Assert.Equal(VoiceFixPassPhase.Corrected, workflow.ReadSnapshot().VoiceFix.Phase);
        // Two blocks, three requests: the resumed run asked for block 2 again and never block 1.
        Assert.Equal(3, harness.Requests.Count);
        Assert.Contains("Chapter 1", harness.Requests[0].Body, StringComparison.Ordinal);
        Assert.Contains("Chapter 2", harness.Requests[1].Body, StringComparison.Ordinal);
        Assert.Equal(harness.Requests[1].Body, harness.Requests[2].Body);
        Assert.Equal(3, Assert.Single(workflow.ReadSnapshot().Analysis!.Characters).PassageCount);
    }

    [Fact]
    public async Task An_entry_failure_publishes_the_named_error_and_never_corrects_the_analysis()
    {
        using var harness = new StageHarness(
            "entry-failure",
            ScriptedReply.Json(
                System.Net.HttpStatusCode.BadRequest,
                VoiceFixTestData.OpenAiError("invalid_request_error", "model_not_found", "the model is gone")));
        BookWorkflow workflow = harness.Workflow;
        AnalysisResult analysisBefore = workflow.ReadSnapshot().Analysis!;

        bool completed = await workflow.RunVoiceFixAsync(null, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(completed);
        BookSnapshot failed = workflow.ReadSnapshot();
        Assert.Equal(VoiceFixPassPhase.Failed, failed.VoiceFix.Phase);
        Assert.False(failed.VoiceFix.Settled);
        Assert.Equal(failed.VoiceFix.Progress.Error, failed.VoiceFix.RailText);
        Assert.Contains("primary", failed.VoiceFix.RailText, StringComparison.Ordinal);
        Assert.Contains("the model is gone", failed.VoiceFix.RailText, StringComparison.Ordinal);
        Assert.Same(analysisBefore, failed.Analysis);

        // Recovery is another run or Skip, never a relabelled result.
        Assert.Contains(
            workflow.StartGate(importing: false).Problems,
            problem => problem.Contains("voice fix-up is unsettled", StringComparison.Ordinal));
        Assert.Equal(VoiceFixPassPhase.Skipped, workflow.SkipVoiceFix().VoiceFix.Phase);
        Assert.Equal(VoiceFixPassPhase.Skipped, workflow.ReadSnapshot().VoiceFix.Phase);
    }

    [Fact]
    public async Task The_checkpoint_records_the_applied_pass()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-fix-applied");
        string? snapshotPath = null;
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, cancellation) =>
        {
            AssertVoiceFixRecord(snapshotPath!, "applied", "primary", 2, 2);
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(
                request, settings, CancellationToken.None);
        });
        using var client = new VoiceFixClientHarness(
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[{\"i\":3,\"code\":\"1\"}]")),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[{\"i\":1,\"code\":\"1\"}]")));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            provider,
            assignVoices: false,
            analysisFactory: CorrectedFixtureAnalysis,
            voiceFixEntries: [VoiceFixTestData.OpenAiEntry()],
            voiceFixClient: client.Client);
        snapshotPath = ready.Tree.Snapshot;

        Assert.True(await ready.Workflow.RunVoiceFixAsync(null, CancellationToken.None));
        ReadyWorkflow.AssignEveryRole(ready.Workflow);
        await ready.Workflow.StartConversionAsync(CancellationToken.None);
    }

    [Fact]
    public async Task The_checkpoint_records_the_skipped_choice()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-fix-skipped");
        string? snapshotPath = null;
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, cancellation) =>
        {
            AssertVoiceFixRecord(snapshotPath!, "skipped", "", 0, 0);
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(
                request, settings, CancellationToken.None);
        });
        using var client = new VoiceFixClientHarness(
            ScriptedReply.Json(
                System.Net.HttpStatusCode.BadRequest,
                VoiceFixTestData.OpenAiError("invalid_request_error", "unscripted", "no request may run")));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            provider,
            assignVoices: false,
            analysisFactory: CorrectedFixtureAnalysis,
            voiceFixEntries: [VoiceFixTestData.OpenAiEntry()],
            voiceFixClient: client.Client);
        snapshotPath = ready.Tree.Snapshot;

        ready.Workflow.SkipVoiceFix();
        ReadyWorkflow.AssignEveryRole(ready.Workflow);
        await ready.Workflow.StartConversionAsync(CancellationToken.None);
    }

    private static void AssertVoiceFixRecord(
        string snapshotPath, string status, string entryName, int blocks, int corrections)
    {
        Assert.True(File.Exists(snapshotPath), "The checkpoint must land before the first request.");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(snapshotPath));
        JsonElement voiceFix = document.RootElement.GetProperty("voice_fix");
        Assert.Equal(status, voiceFix.GetProperty("status").GetString());
        Assert.Equal(entryName, voiceFix.GetProperty("entry_name").GetString());
        Assert.Equal(blocks, voiceFix.GetProperty("blocks").GetInt32());
        Assert.Equal(corrections, voiceFix.GetProperty("corrections").GetInt32());
    }

    /// <summary>
    /// The ready book's canned analysis with the source hrefs the importer produced. The shared
    /// conversion fixture writes a placeholder href, which no correction could ever bind to, so
    /// this stage's fixture keeps the real ones and the applier can resolve every reply to a span.
    /// </summary>
    private static AnalysisResult CorrectedFixtureAnalysis(
        IReadOnlyList<StoneText.App.BookProcessing.Chapter> chapters)
    {
        StoneText.App.BookProcessing.Chapter first = chapters.Single(chapter => chapter.SpineIndex == 0);
        StoneText.App.BookProcessing.Chapter second = chapters.Single(chapter => chapter.SpineIndex == 1);
        SourceSpan attributed = Locate(first, ReadyBook.ChapterOneDialogue);
        SourceSpan unknown = Locate(first, ReadyBook.ChapterOneUnknown);
        SourceSpan secondUnknown = Locate(second, ReadyBook.ChapterTwoUnknown);
        return ConversionTestSupport.AnalysisFor(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character("1", $"[{SpanJson(attributed)}]", "Tom")),
            $"[{SpanJson(unknown)},{SpanJson(secondUnknown)}]");
    }

    private static SourceSpan Locate(StoneText.App.BookProcessing.Chapter chapter, string text)
    {
        int start = chapter.Text.IndexOf(text, StringComparison.Ordinal);
        if (start < 0)
            throw new InvalidOperationException($"The fixture passage '{text}' is not in chapter {chapter.SpineIndex}.");
        return new SourceSpan(chapter.SpineIndex, chapter.SourceHref, start, start + text.Length);
    }

    private static string SpanJson(SourceSpan span) =>
        $$"""{"spine_index":{{span.SpineIndex}},"source_href":"{{span.SourceHref}}","char_start":{{span.CharStart}},"char_end":{{span.CharEnd}}}""";

    private static ScriptedProvider WritingProvider() =>
        new(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));

    /// <summary>
    /// A ready fixture book whose one LLM entry and one scripted client are wired before the first
    /// import, so the stage starts unsettled the way a configured launch does. The cast is left
    /// unassigned: the casting actions are what the tests drive once the stage settles.
    /// </summary>
    private sealed class StageHarness : IDisposable
    {
        private readonly HttpClient _http;

        internal StageHarness(string label, params ScriptedReply[] replies)
        {
            string caseDirectory = WorkPaths.NewCaseDirectory($"voice-fix-{label}");
            var handler = new ScriptedHttpHandler(replies);
            _http = new HttpClient(handler);
            Handler = handler;
            ReadyWorkflow ready = ReadyWorkflow.Create(
                caseDirectory,
                WritingProvider(),
                assignVoices: false,
                analysisFactory: CorrectedFixtureAnalysis,
                voiceFixEntries: [VoiceFixTestData.OpenAiEntry()],
                voiceFixClient: new VoiceFixClient(_http, VoiceFixClient.AttemptTimeout, (_, _) => Task.CompletedTask));
            Workflow = ready.Workflow;
            Tree = ready.Tree;
        }

        internal ScriptedHttpHandler Handler { get; }

        internal BookWorkflow Workflow { get; }

        internal ConversionWorkTree Tree { get; }

        internal List<RecordedRequest> Requests => Handler.Requests;

        internal async Task WaitForRequestsAsync(int count)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (Requests.Count < count)
                await Task.Delay(10, deadline.Token);
        }

        public void Dispose() => _http.Dispose();
    }

    /// <summary>Collects every stage report on the reporting thread, so the assertions see them.</summary>
    private sealed class VoiceFixReports : IProgress<VoiceFixProgress>
    {
        internal List<VoiceFixProgress> Values { get; } = [];

        public void Report(VoiceFixProgress value) => Values.Add(value);
    }
}
