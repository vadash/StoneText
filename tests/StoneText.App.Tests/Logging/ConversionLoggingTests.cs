using System.Globalization;
using Serilog.Events;
using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Logging;

/// <summary>
/// The conversion lifecycle in the log: one attempt start, one entry and one exit per phase, one
/// completion, and no per-chunk Information line. A failed attempt owns one Error and no
/// completion line; a cancelled attempt owns one cancellation line; a kept pop names each chunk at
/// Debug and the run warns once with the total.
/// </summary>
public sealed class ConversionLoggingTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_successful_conversion_logs_one_start_phase_lines_and_one_completion()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-logging-success");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        using var logs = new LogCapture();

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait);

        LogEvent start = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "ConversionEvent") == "attempt-start");
        Assert.Equal("fresh", Text(start, "Mode"));
        Assert.Equal(ReadyWorkflow.ConversionId, Text(start, "ConversionId"));
        Assert.Equal(10, Number(start, "TotalChunks"));
        Assert.Equal(2, Number(start, "TotalParts"));
        Assert.Equal(0, Number(start, "CommittedChunks"));
        Assert.Equal(ConversionSnapshot.ModelRevision, Text(start, "AnalysisModel"));
        string providers = Text(start, "Providers")!;
        Assert.Contains(ScriptedProviderDescriptions.Edge.ProviderId, providers, StringComparison.Ordinal);
        Assert.Contains("package", providers, StringComparison.Ordinal);
        Assert.Contains("runtime", providers, StringComparison.Ordinal);
        Assert.Contains("device", providers, StringComparison.Ordinal);
        Assert.DoesNotContain(ConversionSnapshot.ModelRevision, providers, StringComparison.Ordinal);
        Assert.NotEmpty(Text(start, "OutputPolicy")!);
        Assert.NotEmpty(Text(start, "WorkRoot")!);
        Assert.NotEmpty(Text(start, "OutputFolder")!);

        foreach (string phase in new[] { "Synthesizing", "Exporting", "Finalizing", "Finalized", "Cleaning" })
        {
            Assert.Contains(
                logs.AtLevel(LogEventLevel.Information),
                logEvent => Text(logEvent, "ConversionEvent") == "phase-enter" && Text(logEvent, "Phase") == phase);
            Assert.Contains(
                logs.AtLevel(LogEventLevel.Information),
                logEvent => Text(logEvent, "ConversionEvent") == "phase-exit" && Text(logEvent, "Phase") == phase);
        }

        LogEvent completion = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "ConversionEvent") == "attempt-complete");
        Assert.Equal(10, Number(completion, "CompletedChunks"));
        Assert.Equal(10, Number(completion, "TotalChunks"));
        Assert.Equal(2, Number(completion, "CompletedParts"));
        Assert.Equal(2, Number(completion, "TotalParts"));
        Assert.True(long.TryParse(Text(completion, "ElapsedMs"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long elapsedMs));
        Assert.True(elapsedMs >= 0);
        Assert.Equal(ConversionTestSupport.BookFolder(ready), Text(completion, "OutputFolder"));

        Assert.DoesNotContain(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => logEvent.RenderMessage().Contains("chunk-0", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_conversion_the_workflow_did_not_type_logs_one_error_and_no_completion()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-logging-failure");
        const string message = "The synthesis identity reader stopped.";
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            provider,
            identitySource: _ => throw new InvalidOperationException(message));
        using var logs = new LogCapture();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        LogEvent error = Assert.Single(logs.AtLevel(LogEventLevel.Error));
        Assert.IsType<InvalidOperationException>(error.Exception);
        Assert.Equal(message, error.Exception!.Message);
        Assert.DoesNotContain(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "ConversionEvent") == "attempt-complete");
    }

    [Fact]
    public async Task A_cancelled_conversion_logs_one_cancellation_line_with_its_committed_counts()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-logging-cancel");
        using var logs = new LogCapture();

        await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);

        LogEvent cancelled = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "ConversionEvent") == "attempt-cancelled");
        Assert.Equal(2, Number(cancelled, "CompletedChunks"));
        Assert.Contains("cancelled", cancelled.RenderMessage(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "ConversionEvent") == "attempt-complete");
    }

    [Fact]
    public async Task A_kept_pop_chunk_is_one_debug_line_and_one_warning_summary()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-logging-pop");
        ScriptedProvider provider = PopProvider(call => call switch
        {
            1 => PopWav(marker: 1000),
            2 => PopWav(marker: 1500),
            3 => PopWav(marker: 2000),
            _ => SpeechWav(),
        });
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            provider,
            requestedConcurrency: 1,
            voiceProvider: ScriptedProviderDescriptions.WavProviderId,
            sampleDecoder: new WavPcmSampleDecoder());
        using var logs = new LogCapture();

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait);

        string kept = Assert.Single(ready.Workflow.ReadSnapshot().Conversion.PopKeptChunks);
        LogEvent chunk = Assert.Single(
            logs.AtLevel(LogEventLevel.Debug),
            logEvent => Text(logEvent, "ChunkId") == kept);
        Assert.Contains(kept, chunk.RenderMessage(), StringComparison.Ordinal);

        LogEvent summary = Assert.Single(logs.AtLevel(LogEventLevel.Warning));
        Assert.Equal(1, Number(summary, "PopKeptChunks"));
    }

    [Fact]
    public async Task A_cleanup_failure_logs_cleanup_pending_and_the_retry_exits_it_before_cleaning()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-logging-cleanup-pending");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        string workRoot = ready.Tree.Root;
        using WorkTreeCapture retained = await FinalizedConversion.RetainAsync(ready);
        string lockedPath = ConversionWorkTree.Open(workRoot).NativeAudio("chunk-000000", "mp3");
        BookWorkflow workflow = ReadyWorkflow.Open(ready.DataRoot, Scripted());
        using var logs = new LogCapture();

        using (new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await Assert.ThrowsAsync<ConversionFailedException>(
                () => workflow.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait));
        }

        Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "ConversionEvent") == "phase-enter"
                && Text(logEvent, "Phase") == "CleanupPending");

        await workflow.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait);

        List<LogEvent> ordered = [.. logs.Events];
        Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "ConversionEvent") == "phase-exit"
                && Text(logEvent, "Phase") == "CleanupPending");
        int exitIndex = ordered.FindIndex(logEvent =>
            Text(logEvent, "ConversionEvent") == "phase-exit" && Text(logEvent, "Phase") == "CleanupPending");
        int cleaningIndex = ordered.FindLastIndex(logEvent =>
            Text(logEvent, "ConversionEvent") == "phase-enter" && Text(logEvent, "Phase") == "Cleaning");
        Assert.True(cleaningIndex > exitIndex,
            "The cleanup retry must exit CleanupPending before it enters Cleaning.");
    }

    [Fact]
    public async Task A_fallback_voiced_chunk_is_one_debug_line_and_the_attempt_warns_once_with_the_count()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-logging-fallback");
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) =>
            {
                if (request.Voice.VoiceId == ReadyBook.NarratorVoice)
                {
                    throw new TtsFailedException(
                        "The Edge service is unreachable.",
                        TtsFailureKind.WorkerReported,
                        TtsFailureCategory.ProviderUnavailable);
                }
                return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            provider,
            requestedConcurrency: 1,
            extraProviders: [FallbackProvider()]);
        using var logs = new LogCapture();

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.True(status.FallbackChunks > 0, "The scripted run never reached its fallback voice.");

        LogEvent summary = Assert.Single(
            logs.AtLevel(LogEventLevel.Warning),
            logEvent => Text(logEvent, "FallbackChunks") is not null);
        Assert.Equal(status.FallbackChunks, Number(summary, "FallbackChunks"));

        LogEvent[] substituted = [.. logs.AtLevel(LogEventLevel.Debug)
            .Where(logEvent => Text(logEvent, "FallbackVoiceId") is not null)];
        Assert.Equal(status.FallbackChunks, substituted.Length);
        foreach (LogEvent line in substituted)
        {
            Assert.StartsWith("chunk-", Text(line, "ChunkId"), StringComparison.Ordinal);
            Assert.Equal(SynthesisChunkPlanner.NarratorRole, Text(line, "Role"));
            Assert.Contains(
                Text(line, "FallbackVoiceId"),
                new[] { ScriptedProviderDescriptions.FemaleFallbackVoice, ScriptedProviderDescriptions.MaleFallbackVoice });
            Assert.Equal(ScriptedProviderDescriptions.WavProviderId, Text(line, "FallbackProvider"));
        }
    }

    [Fact]
    public async Task A_refused_start_logs_one_warning_with_its_exception_and_no_error()
    {
        string dataRoot = Path.Combine(WorkPaths.NewCaseDirectory("conversion-logging-refusal"), "data");
        Directory.CreateDirectory(dataRoot);
        BookWorkflow workflow = BookWorkflowFixture.Open(dataRoot);
        using var logs = new LogCapture();

        InvalidOperationException refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => workflow.StartConversionAsync(CancellationToken.None));

        LogEvent warning = Assert.Single(logs.AtLevel(LogEventLevel.Warning));
        Assert.Same(refusal, warning.Exception);
        Assert.Empty(logs.AtLevel(LogEventLevel.Error));
    }

    private static ScriptedProvider FallbackProvider() => new(
        ScriptedProviderDescriptions.OfflineVoices(
            (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
            (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
        ScriptedProvider.WavWriting(ConversionTestSupport.WavFrames(2400), declaredSamples: 2400),
        ScriptedProviderDescriptions.Wav);

    private const int PopFrames = 24000;

    private const int WavHeaderBytes = 44;

    private const int PopSample = PopFrames / 2;

    private static byte[] PopWav(short marker = 0)
    {
        byte[] audio = SpeechWav(marker);
        WriteSample(audio, PopSample, 30000);
        return audio;
    }

    private static byte[] SpeechWav(short marker = 0)
    {
        byte[] audio = ConversionTestSupport.WavFrames(PopFrames);
        for (int index = 0; index < PopFrames; index++)
        {
            short value = (short)Math.Round(1000.0 * Math.Sin(2.0 * Math.PI * 1000.0 * index / PopFrames));
            WriteSample(audio, index, value);
        }
        if (marker != 0)
            WriteSample(audio, 0, marker);
        return audio;
    }

    private static void WriteSample(byte[] audio, int index, short value) =>
        BitConverter.GetBytes(value).CopyTo(audio, WavHeaderBytes + (index * sizeof(short)));

    private static ScriptedProvider PopProvider(Func<int, byte[]> audioForCall)
    {
        var calls = 0;
        return new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ReadyBook.NarratorVoice, VoiceGender.Female),
                (ReadyBook.UnknownVoice, VoiceGender.Female),
                (ReadyBook.TomVoice, VoiceGender.Male),
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            (request, _, _) =>
            {
                byte[] audio = audioForCall(Interlocked.Increment(ref calls));
                Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
                File.WriteAllBytes(request.DestinationPath, audio);
                return ScriptedProvider.WavResult(request, PopFrames);
            },
            ScriptedProviderDescriptions.Wav);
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
