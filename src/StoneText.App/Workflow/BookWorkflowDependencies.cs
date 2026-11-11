using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.VoiceFix;

namespace StoneText.App.Workflow;

/// <summary>
/// Every collaborator one book workflow needs, composed once at the root from the application
/// folder and the startup configuration. The workflow reads nothing ambient: the analysis run,
/// the provider set, the frozen output policy, the two concurrency budgets, the conversion-id
/// source, the export encoder factory, and the LLM voice-fix entries with their one client all
/// arrive here.
/// The ordering the record preserves: the default identity source captures the catalog revisions
/// <em>after</em> the providers were built, because the revisions come from the providers the
/// registry holds, and the export encoder is created lazily at export, so a missing FFmpeg pair
/// is an export failure and never a startup or constructor failure.
/// The record carries no application folder member: a workflow that resolved staged paths itself
/// would hide the composition the root already did.
/// </summary>
internal sealed record BookWorkflowDependencies
{
    /// <summary>The DATA root: the parent of the conversion work trees and the finished books.</summary>
    public required string DataRoot { get; init; }

    /// <summary>Mints the conversion identity a fresh import owns.</summary>
    public required Func<string> NewConversionId { get; init; }

    /// <summary>The analysis run the workflow drives; the root binds the bundled worker.</summary>
    public required AnalyzeRun Analyze { get; init; }

    /// <summary>The providers assembled once at startup and shared with the screens.</summary>
    public required TtsProviderRegistry Providers { get; init; }

    /// <summary>The export policy frozen into the first conversion checkpoint.</summary>
    public required OutputPolicy OutputPolicy { get; init; }

    /// <summary>The synthesis concurrency the conversion checkpoint records.</summary>
    public required int RequestedConcurrency { get; init; }

    /// <summary>The export concurrency the conversion checkpoint records.</summary>
    public required int ExportConcurrency { get; init; }

    /// <summary>
    /// Creates the export encoder on demand. Called only when export actually starts, so a
    /// missing FFmpeg pair surfaces as an export failure rather than an open failure.
    /// </summary>
    public required Func<IOpusPartEncoder> CreateExportEncoder { get; init; }

    /// <summary>
    /// Creates the decoder the commit gate's native pop check scans freshly committed audio
    /// through. Called once per conversion run, so a missing FFmpeg pair warns and leaves the gate
    /// unbound instead of stopping a synthesis the export would prove anyway. Null means the check
    /// is not bound at all; the production root always binds the bundled FFmpeg, so the check is
    /// always on in the app.
    /// </summary>
    public Func<ISampleDecoder>? CreateSampleDecoder { get; init; }

    /// <summary>
    /// Replaces the catalog-revision capture the workflow uses to identify a synthesis. Null
    /// means the default, which reads the revisions from <see cref="Providers"/>; a test supplies
    /// a fixed identity instead of driving a provider catalog.
    /// </summary>
    public Func<IReadOnlyCollection<string>, SynthesisIdentity>? IdentitySource { get; init; }

    /// <summary>
    /// The voices automatic casting must never choose: every banned voice, read at plan time.
    /// Null means none. The workflow reads it for both a randomize pass and the repair that moves
    /// a displaced automatic holder, so a manual takeover never relocates a holder onto an
    /// excluded voice.
    /// </summary>
    public Func<IReadOnlySet<VoiceReference>>? ExcludedVoices { get; init; }

    /// <summary>
    /// The remembered manual voice per static role, read when a successful analysis applies them.
    /// Null means none.
    /// </summary>
    public Func<IReadOnlyList<RememberedVoice>>? RememberedVoices { get; init; }

    /// <summary>
    /// The LLM entries the env file loaded, in failover order. Empty is the offline default: the
    /// fix-up stage settles at once and never blocks conversion. The workflow reads only the first
    /// entry today; entry failover belongs to #145.
    /// </summary>
    public IReadOnlyList<VoiceFixEntry> VoiceFixEntries { get; init; } = [];

    /// <summary>
    /// The one client every fix-up block request goes through, created once at the root and shared
    /// for the application lifetime. Null means the pass cannot run, which the stage refuses by
    /// name rather than silently falling back to the uncorrected rows.
    /// </summary>
    public VoiceFixClient? VoiceFixClient { get; init; }
}
