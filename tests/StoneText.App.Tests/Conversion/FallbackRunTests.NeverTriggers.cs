using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The failures the retry and the switch must leave alone: a refusal the provider would repeat, an
/// offline provider's own failure, and a role whose reserved voice fails too. Each keeps today's
/// behaviour — one attempt, the recorded failure, a run that stops — and none leaves a temporary
/// file behind, however far the failed attempt got.
/// </summary>
public sealed partial class FallbackRunTests
{
    [Theory]
    [InlineData(TtsFailureCategory.InvalidRequest)]
    [InlineData(TtsFailureCategory.VoiceUnusable)]
    [InlineData(TtsFailureCategory.LocalOutput)]
    public async Task A_refused_online_chunk_is_not_retried_and_does_not_fall_back(TtsFailureCategory category)
    {
        var edge = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) => throw new TtsFailedException(
                "The Edge service refused the request.", TtsFailureKind.WorkerReported, category),
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ScriptedProvider phonon = FallbackProvider();
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory($"fallback-refused-{category}"),
            edge,
            requestedConcurrency: 1,
            extraProviders: [phonon]);
        var observer = new RunObserver(ready);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None, observer.Progress));

        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Equal("chunk-000000", failure.ChunkId);
        Assert.Equal(observer.Roles[0], failure.Role);
        Assert.Equal(category, failure.Category);
        Assert.Single(edge.Requests);
        Assert.Empty(phonon.Requests);
        Assert.Empty(NativeFiles(ready));
    }

    [Theory]
    [InlineData(TtsFailureCategory.InvalidRequest)]
    [InlineData(TtsFailureCategory.VoiceUnusable)]
    [InlineData(TtsFailureCategory.LocalOutput)]
    public async Task A_refused_chunk_that_wrote_partial_audio_leaves_no_temporary_file(TtsFailureCategory category)
    {
        var edge = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
                File.WriteAllBytes(request.DestinationPath, ConversionTestSupport.NativeFrames(1));
                throw new TtsFailedException(
                    "The Edge service refused the request.", TtsFailureKind.WorkerReported, category);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ScriptedProvider phonon = FallbackProvider();
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory($"fallback-partial-{category}"),
            edge,
            requestedConcurrency: 1,
            extraProviders: [phonon]);
        var observer = new RunObserver(ready);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None, observer.Progress));

        Assert.Equal(category, failure.Category);
        Assert.Single(edge.Requests);
        Assert.Empty(phonon.Requests);
        Assert.Empty(Directory.GetFiles(ready.Tree.Native, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_chunk_whose_edge_attempts_all_write_then_fail_leaves_no_temporary_file_after_the_fallback()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("fallback-partial-switch");
        Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> writeMp3 =
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2);
        var edge = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) =>
            {
                if (request.Voice.VoiceId != ReadyBook.NarratorVoice)
                    return writeMp3(request, settings, cancellation);
                Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
                File.WriteAllBytes(request.DestinationPath, ConversionTestSupport.PartialFrames(2));
                throw new TtsFailedException(
                    "The Edge service dropped the response.",
                    TtsFailureKind.WorkerReported,
                    TtsFailureCategory.ProviderUnavailable);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ScriptedProvider phonon = FallbackProvider();
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory, edge, requestedConcurrency: 1, extraProviders: [phonon]);
        using var retained = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "retained-work"));
        var observer = new RunObserver(ready);

        await ready.Workflow.StartConversionAsync(
            CancellationToken.None, new TeeProgress(observer.Progress, retained.AtFinalized));

        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        // Four attempts on the narrator voice, then the fallback voices every chunk of its role.
        Assert.Equal(4, edge.Requests.Count(request => request.Voice.VoiceId == ReadyBook.NarratorVoice));
        Assert.NotEmpty(phonon.Requests);
        // A completed conversion removes its work tree, so the copy taken at "finalized" carries
        // the files the run had on disk.
        Assert.Empty(Directory.GetFiles(retained.PathOf("native"), "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task An_offline_chunk_is_not_retried_and_never_reaches_edge()
    {
        var phonon = new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ReadyBook.NarratorVoice, VoiceGender.Female),
                (ReadyBook.UnknownVoice, VoiceGender.Male),
                (ReadyBook.TomVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            (request, settings, cancellation) => throw new TtsFailedException(
                "The offline voice module exited.",
                TtsFailureKind.WorkerReported,
                TtsFailureCategory.ProviderUnavailable),
            ScriptedProviderDescriptions.Wav);
        var edge = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2),
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("fallback-offline"),
            phonon,
            requestedConcurrency: 1,
            extraProviders: [edge],
            voiceProvider: WavProviderId);
        var observer = new RunObserver(ready);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None, observer.Progress));

        Assert.Equal("chunk-000000", failure.ChunkId);
        Assert.Equal(observer.Roles[0], failure.Role);
        Assert.Single(phonon.Requests);
        Assert.Empty(edge.Requests);
        Assert.Empty(NativeFiles(ready));
    }
}
