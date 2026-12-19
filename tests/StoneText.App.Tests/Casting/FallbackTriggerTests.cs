using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// A preview is one attempt against the picked voice. The run's retry and its switch to the role's
/// reserved fallback voice never reach a preview, because a preview answers the question "what does
/// this voice sound like" and a substituted voice would answer a different one.
/// </summary>
public sealed class FallbackTriggerTests
{
    private static void MarshalInline(Action action) => action();

    private static CastingRowViewModel Row(CastingViewModel casting, string voiceId) =>
        casting.Rows.Single(row => row.VoiceId == voiceId);

    /// <summary>
    /// The one-chapter book a casting test needs: an import and a catalog, with no analysis, so the
    /// picker shows every catalog voice and the narrator row is the one under test.
    /// </summary>
    private static BookWorkflow ImportedWorkflow(string caseDirectory, ITtsProvider provider, ITtsProvider offline)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Open(
            dataRoot,
            () => "55555555-5555-5555-5555-555555555555",
            (_, _, _, _) => throw new InvalidOperationException("the casting slice never runs the analysis"),
            new TtsProviderRegistry(provider, offline));
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello there.\"")
            .Build(caseDirectory, "fallback-trigger.epub");
        workflow.Import(epub);
        return workflow;
    }

    [Fact]
    public async Task A_failing_preview_never_retries_and_never_switches_the_role()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-fallback-preview");
        var edge = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (_, _, _) => throw new TtsFailedException(
                "The Edge service is unreachable.",
                TtsFailureKind.WorkerReported,
                TtsFailureCategory.ProviderUnavailable),
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ScriptedProvider phonon = FallbackProvider();
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, edge, phonon);
        var casting = TestViewModels.Casting(
            workflow, new TtsProviderRegistry(edge, phonon), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        var failures = new List<string>();
        casting.PreviewFailed += failures.Add;

        // The catalog read goes through the workflow so the screen starts from it without a
        // background warm-up pass: this test is about the user's own preview recording.
        workflow.RefreshCatalog(CancellationToken.None);
        casting.RefreshRoles();
        await casting.PreviewAsync(Row(casting, ReadyBook.NarratorVoice));

        // One attempt against the picked voice: no retry, and the offline provider is never asked.
        Assert.Single(edge.Requests);
        Assert.Equal(ReadyBook.NarratorVoice, edge.Requests[0].Voice.VoiceId);
        Assert.Empty(phonon.Requests);
        Assert.Equal(
            "Voice preview failed: The Edge service is unreachable.",
            Assert.Single(failures));
        // A failed synthesis leaves no entry: only a completed temporary is renamed into the cache.
        string previewFolder = Path.Combine(workflow.DataRoot, "previews", "edge");
        Assert.Empty(
            Directory.Exists(previewFolder) ? Directory.GetFiles(previewFolder) : []);
    }

    /// <summary>
    /// The offline provider the preview test binds: it publishes the two fallback voices, so a
    /// regression that switched the preview would find an available voice to switch to.
    /// </summary>
    private static ScriptedProvider FallbackProvider() => new(
        ScriptedProviderDescriptions.OfflineVoices(
            (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
            (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
        ScriptedProvider.WavWriting(ConversionTestSupport.WavFrames(2400), declaredSamples: 2400),
        ScriptedProviderDescriptions.Wav);
}
