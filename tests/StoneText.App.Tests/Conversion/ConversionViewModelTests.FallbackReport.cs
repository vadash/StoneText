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
        // One attempt plus one retry on the narrator voice, then the fallback voices every later
        // chunk of the role: the screen reports the switch the run actually made.
        Assert.Equal(
            2, edge.Requests.Count(request => request.Voice.VoiceId == ReadyBook.NarratorVoice));
        Assert.Empty(failures);

        var rows = model.Activity.Groups.SelectMany(group => group.Rows).ToArray();
        ActivityRowViewModel fallback = Assert.Single(
            rows,
            row => row.Kind == ActivityKind.Warning
                && row.Message.Contains("Fallback voices covered", StringComparison.Ordinal));
        Assert.StartsWith("Warning: ", fallback.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(rows, row => row.Kind == ActivityKind.Error);
    }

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
