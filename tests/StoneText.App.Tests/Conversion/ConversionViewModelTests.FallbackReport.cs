using StoneText.App.Activity;
using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// What the Start-converting screen says about a run that reached its reserved fallback voices: the
/// stage line names how many chunks they voiced and which roles, so the substitution is never
/// silent, and a run that needed none says nothing about fallback at all.
/// </summary>
public sealed partial class ConversionViewModelTests
{
    [Fact]
    public async Task The_stage_line_names_the_fallback_chunks_and_their_roles_when_a_book_completes()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-vm-fallback");
        (BookWorkflow workflow, MainWindowViewModel model, ScriptedProvider edge) = ReadyModel(
            caseDirectory,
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
            requestedConcurrency: 1,
            description: ScriptedProviderDescriptions.EdgeWithConcurrency(1),
            extraProviders: [FallbackProvider()]);
        var failures = new List<string>();
        model.ConversionFailed += failures.Add;
        model.Activity.ProblemsOnly = false;

        await model.StartConversionAsync();

        ConversionStatus status = workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        // Both attempts on the narrator voice fail, so every narrator chunk after the first is
        // voiced by the role's reserved fallback: the report covers more than the retried chunk.
        Assert.True(status.FallbackChunks > 1, $"The run reported {status.FallbackChunks} fallback chunks.");
        Assert.Equal([SynthesisChunkPlanner.NarratorRole], status.FallbackRoles);
        Assert.Contains(
            "chunks were voiced by their roles' fallback voices",
            status.StageText,
            StringComparison.Ordinal);
        Assert.Contains($"({SynthesisChunkPlanner.NarratorRole}).", status.StageText, StringComparison.Ordinal);
        Assert.StartsWith("Book complete:", status.StageText, StringComparison.Ordinal);
        // Three retries on the narrator voice, then the fallback voices every later chunk of the
        // role: the screen reports the switch the run actually made.
        Assert.Equal(
            4, edge.Requests.Count(request => request.Voice.VoiceId == ReadyBook.NarratorVoice));
        Assert.Empty(failures);

        var rows = model.Activity.Groups.SelectMany(group => group.Rows).ToArray();
        ActivityRowViewModel fallback = Assert.Single(
            rows,
            row => row.Kind == ActivityKind.Warning
                && row.Message.Contains("Fallback voices covered", StringComparison.Ordinal));
        Assert.StartsWith("Warning: ", fallback.Message, StringComparison.Ordinal);
        ActivityRowViewModel switched = Assert.Single(
            rows,
            row => row.Kind == ActivityKind.Warning
                && row.Message.Contains(SynthesisChunkPlanner.NarratorRole, StringComparison.Ordinal)
                && row.Message.Contains(
                    ScriptedProviderDescriptions.FemaleFallbackVoice,
                    StringComparison.Ordinal));
        Assert.StartsWith("Warning: ", switched.Message, StringComparison.Ordinal);
        Assert.Contains(
            rows,
            row => row.Kind == ActivityKind.Note
                && row.Message.StartsWith("Book complete:", StringComparison.Ordinal)
                && row.Message.Contains("fallback voice", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, row => row.Kind == ActivityKind.Error);
    }

    [Fact]
    public async Task The_dock_notes_a_role_recovery_after_the_cooldown_probe_succeeds()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-vm-fallback-recovery");
        DateTimeOffset now = DateTimeOffset.UnixEpoch;
        bool failNarrator = true;
        int narratorFallbacks = 0;
        (BookWorkflow workflow, MainWindowViewModel model, ScriptedProvider edge) = ReadyModel(
            caseDirectory,
            (request, settings, cancellation) =>
            {
                if (request.Voice.VoiceId == ReadyBook.NarratorVoice && Volatile.Read(ref failNarrator))
                {
                    throw new TtsFailedException(
                        "The Edge service is unreachable.",
                        TtsFailureKind.WorkerReported,
                        TtsFailureCategory.ProviderUnavailable);
                }
                return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(
                    request, settings, cancellation);
            },
            requestedConcurrency: 1,
            description: ScriptedProviderDescriptions.EdgeWithConcurrency(1),
            extraProviders: [RecoveringFallbackProvider(
                () =>
                {
                    if (Interlocked.Increment(ref narratorFallbacks) == 1)
                    {
                        Volatile.Write(ref failNarrator, false);
                        now = now.AddMinutes(5);
                    }
                })],
            clock: () => now);
        model.Activity.ProblemsOnly = false;

        await model.StartConversionAsync();

        ConversionStatus status = workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(1, status.FallbackChunks);
        Assert.Equal([SynthesisChunkPlanner.NarratorRole], status.FallbackRecoveries);
        var rows = model.Activity.Groups.SelectMany(group => group.Rows).ToArray();
        Assert.Contains(
            rows,
            row => row.Kind == ActivityKind.Warning
                && row.Message.Contains(SynthesisChunkPlanner.NarratorRole, StringComparison.Ordinal)
                && row.Message.Contains(
                    ScriptedProviderDescriptions.FemaleFallbackVoice,
                    StringComparison.Ordinal));
        ActivityRowViewModel recovered = Assert.Single(
            rows,
            row => row.Kind == ActivityKind.Note
                && row.Message.Contains("recovered", StringComparison.Ordinal));
        Assert.Contains(SynthesisChunkPlanner.NarratorRole, recovered.Message, StringComparison.Ordinal);
        Assert.True(edge.Requests.Count > 0);
    }

    [Fact]
    public async Task The_dock_warns_when_a_chunk_keeps_its_best_playable_defective_take()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-vm-pop-kept");
        int calls = 0;
        (BookWorkflow workflow, MainWindowViewModel model, ScriptedProvider provider) = ReadyModel(
            caseDirectory,
            (request, settings, cancellation) =>
            {
                byte[] audio = PopKeptWav(Interlocked.Increment(ref calls) <= 3);
                Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
                File.WriteAllBytes(request.DestinationPath, audio);
                return ScriptedProvider.WavResult(request, 24000);
            },
            requestedConcurrency: 1,
            catalog: ScriptedProviderDescriptions.OfflineVoices(
                (ReadyBook.NarratorVoice, VoiceGender.Female),
                (ReadyBook.UnknownVoice, VoiceGender.Female),
                (ReadyBook.TomVoice, VoiceGender.Male),
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            description: ScriptedProviderDescriptions.Wav,
            voiceProvider: ScriptedProviderDescriptions.WavProviderId,
            sampleDecoder: new WavPcmSampleDecoder());
        model.Activity.ProblemsOnly = false;

        await model.StartConversionAsync();

        ConversionStatus status = workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        string kept = Assert.Single(status.PopKeptChunks);
        Assert.Equal(12, provider.Requests.Count);
        Assert.Equal(
            [0, 1, 2],
            provider.Requests.Take(3).Select(request => request.AttemptIndex).ToArray());

        var rows = model.Activity.Groups.SelectMany(group => group.Rows).ToArray();
        Assert.Contains(
            rows,
            row => row.Kind == ActivityKind.Warning
                && row.Message.Contains(kept, StringComparison.Ordinal)
                && row.Message.Contains("best playable", StringComparison.Ordinal));
        Assert.Contains(
            rows,
            row => row.Kind == ActivityKind.Note
                && row.Message.StartsWith("Book complete:", StringComparison.Ordinal)
                && row.Message.Contains("kept its best playable attempt", StringComparison.Ordinal));
    }

    private static byte[] PopKeptWav(bool withPop)
    {
        const int frames = 24000;
        const int headerBytes = 44;
        byte[] audio = ConversionTestSupport.WavFrames(frames);
        for (int index = 0; index < frames; index++)
        {
            short value = (short)Math.Round(1000 * Math.Sin(2.0 * Math.PI * 1000.0 * index / frames));
            BitConverter.GetBytes(value).CopyTo(audio, headerBytes + (index * sizeof(short)));
        }
        if (withPop)
            BitConverter.GetBytes((short)30000).CopyTo(audio, headerBytes + ((frames / 2) * sizeof(short)));
        return audio;
    }

    private static ScriptedProvider RecoveringFallbackProvider(Action onFirstFallback) => new(
        ScriptedProviderDescriptions.OfflineVoices(
            (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
            (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
        (request, settings, cancellation) =>
        {
            if (request.Voice.VoiceId == ScriptedProviderDescriptions.FemaleFallbackVoice)
                onFirstFallback();
            return ScriptedProvider.WavWriting(ConversionTestSupport.WavFrames(2400), declaredSamples: 2400)(
                request, settings, cancellation);
        },
        ScriptedProviderDescriptions.Wav);

    /// <summary>
    /// The offline provider the stage-line test binds: it publishes the two fallback voices and
    /// writes real WAV, so a substituted voice commits audio like the production Phonon provider.
    /// </summary>
    private static ScriptedProvider FallbackProvider() => new(
        ScriptedProviderDescriptions.OfflineVoices(
            (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
            (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
        ScriptedProvider.WavWriting(ConversionTestSupport.WavFrames(2400), declaredSamples: 2400),
        ScriptedProviderDescriptions.Wav);
}
