using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.VoiceFix;
using StoneText.App.Workflow;

namespace StoneText.App.Tests.Fixtures;

/// <summary>
/// The one place a test builds a <see cref="BookWorkflow"/>. The production composition now
/// travels as one explicit dependency record, and the fixture supplies the test defaults that a
/// bare constructor used to: no providers, the v1 output policy, two-way synthesis and four-way
/// export, a fresh GUID per conversion, and an analysis run and an encoder factory that throw
/// when a test reaches one it never wired. A caller that supplies an analysis delegate or an
/// encoder gets a working one; everything else is a visible failure by name.
/// </summary>
internal static class BookWorkflowFixture
{
    /// <summary>
    /// Opens a workflow over an existing DATA root. The optional parameter names mirror the old
    /// constructor so a call site migrates by renaming the call only.
    /// </summary>
    public static BookWorkflow Open(
        string dataRoot,
        Func<string>? newConversionId = null,
        AnalyzeRun? analyzeRun = null,
        TtsProviderRegistry? providers = null,
        OutputPolicy? outputPolicy = null,
        int requestedConcurrency = 2,
        Func<IReadOnlyCollection<string>, SynthesisIdentity>? identitySource = null,
        int exportConcurrency = 4,
        Func<IOpusPartEncoder>? exportEncoderFactory = null,
        Func<IReadOnlySet<VoiceReference>>? excludedVoices = null,
        Func<IReadOnlyList<RememberedVoice>>? rememberedVoices = null,
        ISampleDecoder? sampleDecoder = null,
        IReadOnlyList<VoiceFixEntry>? voiceFixEntries = null,
        VoiceFixClient? voiceFixClient = null) =>
        new BookWorkflow(new BookWorkflowDependencies
        {
            DataRoot = dataRoot,
            NewConversionId = newConversionId ?? (() => Guid.NewGuid().ToString("D")),
            Analyze = analyzeRun ?? MissingAnalyze,
            Providers = providers ?? TtsProviderRegistry.Empty,
            OutputPolicy = outputPolicy ?? OutputPolicy.Create(48000, 7, 200, 600),
            RequestedConcurrency = requestedConcurrency,
            ExportConcurrency = exportConcurrency,
            CreateExportEncoder = exportEncoderFactory ?? MissingEncoder,
            CreateSampleDecoder = () => sampleDecoder ?? SilentSampleDecoder.Instance,
            IdentitySource = identitySource,
            ExcludedVoices = excludedVoices,
            RememberedVoices = rememberedVoices,
            VoiceFixEntries = voiceFixEntries ?? [],
            VoiceFixClient = voiceFixClient,
        });

    /// <summary>Opens a workflow and imports one EPUB into it; the import result is discarded.</summary>
    public static BookWorkflow Imported(
        string epub,
        string dataRoot,
        Func<string>? newConversionId = null,
        AnalyzeRun? analyzeRun = null,
        TtsProviderRegistry? providers = null,
        OutputPolicy? outputPolicy = null,
        int requestedConcurrency = 2,
        Func<IReadOnlyCollection<string>, SynthesisIdentity>? identitySource = null,
        int exportConcurrency = 4,
        Func<IOpusPartEncoder>? exportEncoderFactory = null,
        Func<IReadOnlySet<VoiceReference>>? excludedVoices = null,
        Func<IReadOnlyList<RememberedVoice>>? rememberedVoices = null,
        IReadOnlyList<VoiceFixEntry>? voiceFixEntries = null,
        VoiceFixClient? voiceFixClient = null)
    {
        BookWorkflow workflow = Open(
            dataRoot,
            newConversionId,
            analyzeRun,
            providers,
            outputPolicy,
            requestedConcurrency,
            identitySource,
            exportConcurrency,
            exportEncoderFactory,
            excludedVoices,
            rememberedVoices,
            voiceFixEntries: voiceFixEntries,
            voiceFixClient: voiceFixClient);
        workflow.Import(epub);
        return workflow;
    }

    /// <summary>Opens a workflow, imports one EPUB, and runs the supplied scripted analysis.</summary>
    public static BookWorkflow Analyzed(
        string epub,
        AnalyzeRun analyze,
        string dataRoot,
        Func<string>? newConversionId = null,
        TtsProviderRegistry? providers = null,
        OutputPolicy? outputPolicy = null,
        int requestedConcurrency = 2,
        Func<IReadOnlyCollection<string>, SynthesisIdentity>? identitySource = null,
        int exportConcurrency = 4,
        Func<IOpusPartEncoder>? exportEncoderFactory = null,
        Func<IReadOnlySet<VoiceReference>>? excludedVoices = null,
        Func<IReadOnlyList<RememberedVoice>>? rememberedVoices = null,
        IReadOnlyList<VoiceFixEntry>? voiceFixEntries = null,
        VoiceFixClient? voiceFixClient = null)
    {
        BookWorkflow workflow = Imported(
            epub,
            dataRoot,
            newConversionId,
            analyze,
            providers,
            outputPolicy,
            requestedConcurrency,
            identitySource,
            exportConcurrency,
            exportEncoderFactory,
            excludedVoices,
            rememberedVoices,
            voiceFixEntries,
            voiceFixClient);
        workflow.Analyze();
        return workflow;
    }

    private static AnalysisResult MissingAnalyze(
        AnalysisJob job,
        CancellationToken cancellation,
        IProgress<WorkerProtocol.AnalysisProgress>? progress) =>
        throw new InvalidOperationException("analysis is not wired");

    private static IOpusPartEncoder MissingEncoder() =>
        throw new InvalidOperationException("the export encoder is not wired");
}
