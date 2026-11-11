using System.Net;
using System.Net.Http;
using System.Text;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Tests.VoiceFix;
using StoneText.App.ViewModels;
using StoneText.App.VoiceFix;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

/// <summary>
/// The Fix-up rail stop at the ViewModel seam: its place between Review and Carry-over, the Run
/// and Skip gates, the silent zero-entry pass, the progress and error lines a reader sees, the
/// Casting line Skip leaves behind, and the cancel that keeps its validated blocks for the next
/// run. Every workflow is the scripted fixture, so no provider answers.
/// </summary>
public sealed class VoiceFixScreenTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private static readonly Action<Action> MarshalInline = action => action();

    private static string NewDataRoot(string label)
    {
        string dataRoot = Path.Combine(WorkPaths.NewCaseDirectory(label), "data");
        Directory.CreateDirectory(dataRoot);
        return dataRoot;
    }

    private static MainWindowViewModel ModelFor(BookWorkflow workflow, ITtsProvider? provider = null) =>
        new(
            workflow,
            provider is null ? TtsProviderRegistry.Empty : new TtsProviderRegistry(provider),
            MarshalInline,
            TestSettings.For(workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(workflow.DataRoot));

    private static ScriptedProvider WritingProvider() =>
        new(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));

    /// <summary>Synthesizes only once the test releases it, so the lock is readable mid-run.</summary>
    private static ScriptedProvider GatedProvider(
        TaskCompletionSource entered,
        TaskCompletionSource release) => new(
        ReadyWorkflow.Catalog(),
        (request, settings, cancellation) =>
        {
            entered.TrySetResult();
            release.Task.Wait(CancellationToken.None);
            cancellation.ThrowIfCancellationRequested();
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(
                request, settings, cancellation);
        },
        ScriptedProviderDescriptions.EdgeWithConcurrency(1));

    /// <summary>Cancels the gated run and waits for the workflow's own settlement.</summary>
    private static async Task CancelAndSettleAsync(GatedConversion gated)
    {
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gated.Workflow.ConversionSettled += () => settled.TrySetResult();
        gated.Model.CancelConversionCommand.Execute(null);
        gated.Release.TrySetResult();
        await settled.Task.WaitAsync(Wait);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string description)
    {
        using var deadline = new CancellationTokenSource(Wait);
        while (!condition())
        {
            try
            {
                await Task.Delay(10, deadline.Token);
            }
            catch (OperationCanceledException)
            {
                Assert.Fail($"the test timed out waiting until {description}");
            }
        }
    }

    [Fact]
    public void The_stop_sits_between_review_and_carry_over_and_reads_not_run()
    {
        BookWorkflow workflow = BookWorkflowFixture.Open(
            NewDataRoot("voice-fix-stop"),
            voiceFixEntries: [VoiceFixTestData.OpenAiEntry()]);
        MainWindowViewModel model = ModelFor(workflow);

        Assert.True((int)AppScreen.Review < (int)AppScreen.FixUp);
        Assert.True((int)AppScreen.FixUp < (int)AppScreen.CarryOver);
        Assert.False(model.IsVoiceFixActive);
        Assert.Equal("Not run", model.VoiceFixScreenStatus);

        model.ShowVoiceFixCommand.Execute(null);

        Assert.Equal(AppScreen.FixUp, model.ActiveScreen);
        Assert.True(model.IsVoiceFixActive);
        Assert.Equal("Not run", model.VoiceFixScreenStatus);
        Assert.Contains("1 LLM entry", model.VoiceFixEntryText, StringComparison.Ordinal);
        Assert.Equal(1, model.VoiceFixEntryCount);

        // The stop enters the screen-name mapping the bottom line speaks through.
        model.NoteFailure(AppScreen.FixUp, "the fix-up failed");
        model.ShowBookCommand.Execute(null);
        Assert.Contains("Latest failure on Fix-up: the fix-up failed", model.BottomStatusText);
    }

    [Fact]
    public void Zero_entries_redirect_to_carry_over_silently_and_never_disable_conversion()
    {
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("voice-fix-zero-entries"),
            WritingProvider());
        MainWindowViewModel model = ModelFor(ready.Workflow);

        Assert.False(model.HasVoiceFixEntries);
        Assert.True(model.StartConversionCommand.CanExecute(null));

        model.ShowVoiceFixCommand.Execute(null);

        Assert.Equal(AppScreen.CarryOver, model.ActiveScreen);
        Assert.False(model.IsVoiceFixActive);
        Assert.Equal("Not run", model.VoiceFixScreenStatus);
        Assert.False(model.HasVoiceFixError);
        Assert.True(model.StartConversionCommand.CanExecute(null));
    }

    [Fact]
    public async Task Run_needs_an_analysis_an_unlocked_book_an_entry_and_no_staged_merge()
    {
        // The entry is loaded, but no analysis is committed, so there is nothing to correct.
        BookWorkflow blank = BookWorkflowFixture.Open(
            NewDataRoot("voice-fix-no-analysis"),
            voiceFixEntries: [VoiceFixTestData.OpenAiEntry()]);
        MainWindowViewModel withoutAnalysis = ModelFor(blank);
        Assert.True(withoutAnalysis.HasVoiceFixEntries);
        Assert.False(withoutAnalysis.RunVoiceFixCommand.CanExecute(null));

        // With the analysis, an entry, and an unlocked book the press is live; a staged merge
        // holds it until the prompt is dismissed, because leaving Review would clear it. The rows
        // exist only because this model ran the analysis, exactly as a user's would.
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-fix-merge-gate");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        AnalysisResult? canned = null;
        var workflow = BookWorkflowFixture.Open(
            dataRoot,
            analyzeRun: (_, _, _) => canned!,
            voiceFixEntries: [VoiceFixTestData.OpenAiEntry()]);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", ReadyBook.ChapterOne)
            .AddChapter("Text/ch02.xhtml", ReadyBook.ChapterTwo)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "ready.epub");
        workflow.Import(epub);
        canned = TwoCharacterAnalysis(workflow.ReadSnapshot().Import!.Chapters);
        MainWindowViewModel model = ModelFor(workflow);
        await model.AnalyzeAsync();
        Assert.True(model.RunVoiceFixCommand.CanExecute(null));
        Assert.Equal(2, model.ReviewRows.Count);

        model.StageMergeCommand.Execute(model.ReviewRows.Take(2).ToList());

        Assert.True(model.IsMergeStaged);
        Assert.False(model.RunVoiceFixCommand.CanExecute(null));

        model.DismissMergeCommand.Execute(null);

        Assert.False(model.IsMergeStaged);
        Assert.True(model.RunVoiceFixCommand.CanExecute(null));

        // Under the conversion lock the same press is refused; the stage is settled first so the
        // conversion start gate itself is open.
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedProvider provider = GatedProvider(entered, release);
        ReadyWorkflow locked = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("voice-fix-lock-gate"),
            provider,
            requestedConcurrency: 1,
            assignVoices: false,
            voiceFixEntries: [VoiceFixTestData.OpenAiEntry()]);
        locked.Workflow.SkipVoiceFix();
        ReadyWorkflow.AssignEveryRole(locked.Workflow);
        MainWindowViewModel lockedModel = ModelFor(locked.Workflow, provider);
        Assert.True(lockedModel.RunVoiceFixCommand.CanExecute(null));

        lockedModel.StartConversionCommand.Execute(null);
        await entered.Task.WaitAsync(Wait);
        var gated = new GatedConversion(locked.Workflow, lockedModel, entered, release);
        try
        {
            Assert.True(lockedModel.HasBookLock);
            Assert.False(lockedModel.RunVoiceFixCommand.CanExecute(null));
        }
        finally
        {
            await CancelAndSettleAsync(gated);
        }
    }

    [Fact]
    public void Skip_settles_advances_and_names_the_uncorrected_voices_on_casting()
    {
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("voice-fix-skip"),
            WritingProvider(),
            assignVoices: false,
            voiceFixEntries: [VoiceFixTestData.OpenAiEntry()]);
        MainWindowViewModel model = ModelFor(ready.Workflow);

        Assert.False(model.Casting.HasVoiceFixText);
        Assert.False(model.StartConversionCommand.CanExecute(null));

        model.ShowVoiceFixCommand.Execute(null);
        Assert.True(model.SkipVoiceFixCommand.CanExecute(null));

        model.SkipVoiceFixCommand.Execute(null);
        ReadyWorkflow.AssignEveryRole(ready.Workflow);

        Assert.Equal(AppScreen.CarryOver, model.ActiveScreen);
        Assert.Equal("Skipped", model.VoiceFixScreenStatus);
        Assert.True(model.Casting.HasVoiceFixText);
        Assert.Equal("voices: uncorrected (fix-up skipped)", model.Casting.VoiceFixText);
        Assert.True(model.StartConversionCommand.CanExecute(null));
        Assert.False(model.SkipVoiceFixCommand.CanExecute(null));
    }

    [Fact]
    public void An_unsettled_stage_refuses_conversion_start_while_casting_stays_readable()
    {
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("voice-fix-unsettled"),
            WritingProvider(),
            assignVoices: false,
            voiceFixEntries: [VoiceFixTestData.OpenAiEntry()]);
        MainWindowViewModel model = ModelFor(ready.Workflow);

        Assert.False(model.StartConversionCommand.CanExecute(null));

        model.ShowCastingCommand.Execute(null);

        Assert.True(model.IsCastingActive);
        Assert.NotEmpty(model.Casting.RoleRows);
        Assert.False(string.IsNullOrWhiteSpace(model.Casting.ReadinessText));
        Assert.False(model.StartConversionCommand.CanExecute(null));

        model.ShowBookCommand.Execute(null);

        Assert.True(model.IsBookActive);
        Assert.False(model.HasBookFailure);
    }

    [Fact]
    public async Task A_full_pass_reports_blocks_settles_corrected_applies_corrections_and_advances()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new GatedReplyHandler(
            [
                "{\"corrections\":[{\"i\":3,\"code\":\"1\"}]}",
                "{\"corrections\":[{\"i\":1,\"code\":\"1\"}]}",
            ],
            gate.Task));
        var client = new VoiceFixClient(http, VoiceFixClient.AttemptTimeout, (_, _) => Task.CompletedTask);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("voice-fix-full-pass-screen"),
            WritingProvider(),
            assignVoices: false,
            analysisFactory: CorrectedFixtureAnalysis,
            voiceFixEntries: [VoiceFixTestData.OpenAiEntry()],
            voiceFixClient: client);
        MainWindowViewModel model = ModelFor(ready.Workflow);
        model.ShowVoiceFixCommand.Execute(null);
        Assert.True(model.RunVoiceFixCommand.CanExecute(null));

        model.RunVoiceFixCommand.Execute(null);

        await WaitUntilAsync(
            () => model.VoiceFixPaneText.Contains("Block 2 of 2", StringComparison.Ordinal),
            "the pane reports block 2 of 2");
        Assert.Contains("1 corrections", model.VoiceFixPaneText, StringComparison.Ordinal);
        Assert.Contains("primary", model.VoiceFixPaneText, StringComparison.Ordinal);
        Assert.Equal("Block 2 of 2", model.VoiceFixScreenStatus);
        Assert.True(model.IsVoiceFixRunning);
        Assert.True(model.CancelVoiceFixCommand.CanExecute(null));
        Assert.False(model.CanEditReview);
        Assert.False(model.Casting.IsEditable);
        Assert.False(model.HasVoiceFixError);

        gate.SetResult();

        await WaitUntilAsync(
            () => model.ActiveScreen == AppScreen.CarryOver,
            "the completed pass advances to Carry-over");
        Assert.Equal("Corrected (2)", model.VoiceFixScreenStatus);
        Assert.Equal("Corrected (2) — primary", model.VoiceFixPaneText);
        Assert.False(model.IsVoiceFixRunning);
        Assert.False(model.HasVoiceFixError);
        Assert.True(model.CanEditReview);
        Assert.Equal(3, Assert.Single(ready.Workflow.ReadSnapshot().Analysis!.Characters).PassageCount);
    }

    [Fact]
    public async Task Cancel_returns_to_idle_keeps_the_validated_block_and_the_next_run_requests_only_the_rest()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[{\"i\":3,\"code\":\"1\"}]")),
            ScriptedReply.Holds(),
            ScriptedReply.Ok(VoiceFixTestData.OpenAiReply("[{\"i\":1,\"code\":\"1\"}]")));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("voice-fix-cancel"),
            WritingProvider(),
            assignVoices: false,
            analysisFactory: CorrectedFixtureAnalysis,
            voiceFixEntries: [VoiceFixTestData.OpenAiEntry()],
            voiceFixClient: harness.Client);
        AnalysisResult analysisBefore = ready.Workflow.ReadSnapshot().Analysis!;
        MainWindowViewModel model = ModelFor(ready.Workflow);
        model.ShowVoiceFixCommand.Execute(null);

        model.RunVoiceFixCommand.Execute(null);
        await WaitUntilAsync(() => harness.Requests.Count >= 2, "the pass asks for block 2");
        Assert.True(model.IsVoiceFixRunning);
        Assert.True(model.CancelVoiceFixCommand.CanExecute(null));

        model.CancelVoiceFixCommand.Execute(null);

        await WaitUntilAsync(() => !model.IsVoiceFixRunning, "the cancelled pass returns to idle");
        Assert.Equal(AppScreen.FixUp, model.ActiveScreen);
        Assert.Equal("Not run", model.VoiceFixScreenStatus);
        Assert.False(ready.Workflow.ReadSnapshot().VoiceFix.Settled);
        Assert.Same(analysisBefore, ready.Workflow.ReadSnapshot().Analysis);
        Assert.True(model.RunVoiceFixCommand.CanExecute(null));
        Assert.False(model.CancelVoiceFixCommand.CanExecute(null));

        model.RunVoiceFixCommand.Execute(null);

        await WaitUntilAsync(
            () => model.ActiveScreen == AppScreen.CarryOver,
            "the resumed pass advances");
        Assert.Equal(3, harness.Requests.Count);
        Assert.Equal(harness.Requests[1].Body, harness.Requests[2].Body);
        Assert.Equal("Corrected (2)", model.VoiceFixScreenStatus);
        Assert.Equal(3, Assert.Single(ready.Workflow.ReadSnapshot().Analysis!.Characters).PassageCount);
    }

    [Fact]
    public async Task A_failed_reply_leaves_the_named_error_on_the_pane_and_the_stage_unsettled()
    {
        using var harness = new VoiceFixClientHarness(
            ScriptedReply.Json(
                HttpStatusCode.BadRequest,
                VoiceFixTestData.OpenAiError("invalid_request_error", "model_not_found", "the model is gone")));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("voice-fix-failed-screen"),
            WritingProvider(),
            assignVoices: false,
            analysisFactory: CorrectedFixtureAnalysis,
            voiceFixEntries: [VoiceFixTestData.OpenAiEntry()],
            voiceFixClient: harness.Client);
        MainWindowViewModel model = ModelFor(ready.Workflow);
        model.ShowVoiceFixCommand.Execute(null);

        model.RunVoiceFixCommand.Execute(null);

        await WaitUntilAsync(() => model.HasVoiceFixError, "the failure reaches the pane");
        Assert.Contains("primary", model.VoiceFixErrorText, StringComparison.Ordinal);
        Assert.Contains("the model is gone", model.VoiceFixErrorText, StringComparison.Ordinal);
        Assert.Equal(model.VoiceFixErrorText, model.VoiceFixScreenStatus);
        Assert.False(model.IsVoiceFixRunning);
        Assert.Equal(AppScreen.FixUp, model.ActiveScreen);
        Assert.False(ready.Workflow.ReadSnapshot().VoiceFix.Settled);
        Assert.False(model.StartConversionCommand.CanExecute(null));
    }

    /// <summary>
    /// The ready book's canned analysis with the importer's real hrefs, so a correction resolves
    /// to its span and the pass can apply it. Two blocks, one per chapter.
    /// </summary>
    private static AnalysisResult CorrectedFixtureAnalysis(IReadOnlyList<Chapter> chapters)
    {
        Chapter first = chapters.Single(chapter => chapter.SpineIndex == 0);
        Chapter second = chapters.Single(chapter => chapter.SpineIndex == 1);
        SourceSpan attributed = Locate(first, ReadyBook.ChapterOneDialogue);
        SourceSpan unknown = Locate(first, ReadyBook.ChapterOneUnknown);
        SourceSpan secondUnknown = Locate(second, ReadyBook.ChapterTwoUnknown);
        return ConversionTestSupport.AnalysisFor(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character("1", $"[{SpanJson(attributed)}]", "Tom")),
            $"[{SpanJson(unknown)},{SpanJson(secondUnknown)}]");
    }

    /// <summary>Two review rows over the fixture chapters, so a merge can actually be staged.</summary>
    private static AnalysisResult TwoCharacterAnalysis(IReadOnlyList<Chapter> chapters)
    {
        Chapter first = chapters.Single(chapter => chapter.SpineIndex == 0);
        Chapter second = chapters.Single(chapter => chapter.SpineIndex == 1);
        SourceSpan firstSpan = Locate(first, ReadyBook.ChapterOneDialogue);
        SourceSpan secondSpan = Locate(second, ReadyBook.ChapterTwoUnknown);
        return ConversionTestSupport.AnalysisFor(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character("1", $"[{SpanJson(firstSpan)}]", "Tom"),
                ConversionTestSupport.Character("2", $"[{SpanJson(secondSpan)}]", "Anna")));
    }

    private static SourceSpan Locate(Chapter chapter, string text)
    {
        int start = chapter.Text.IndexOf(text, StringComparison.Ordinal);
        if (start < 0)
            throw new InvalidOperationException($"The fixture passage '{text}' is not in chapter {chapter.SpineIndex}.");
        return new SourceSpan(chapter.SpineIndex, chapter.SourceHref, start, start + text.Length);
    }

    private static string SpanJson(SourceSpan span) =>
        $$"""{"spine_index":{{span.SpineIndex}},"source_href":"{{span.SourceHref}}","char_start":{{span.CharStart}},"char_end":{{span.CharEnd}}}""";

    /// <summary>
    /// Answers the first request at once and holds every later one until the test releases it, so
    /// a pass can be read mid-block without a sleeping test.
    /// </summary>
    private sealed class GatedReplyHandler(string[] contents, Task gate) : HttpMessageHandler
    {
        private int _requests;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int index = Interlocked.Increment(ref _requests) - 1;
            if (index > 0)
                await gate.WaitAsync(cancellationToken);
            string content = contents[Math.Min(index, contents.Length - 1)];
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    VoiceFixTestData.OpenAiReply(content), Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed record GatedConversion(
        BookWorkflow Workflow,
        MainWindowViewModel Model,
        TaskCompletionSource Entered,
        TaskCompletionSource Release);
}
