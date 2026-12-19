using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>
/// Every collaborator one book workflow needs, composed once at the root from the application
/// folder and the startup configuration. The workflow reads nothing ambient: the analysis run,
/// the provider set, the frozen output policy, the concurrency budgets, the conversion-id
/// source, and the export encoder factory all arrive here.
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
    /// The bounded parallelism for chunk, part, and finalization verification, derived from the
    /// startup processor topology once at the root.
    /// </summary>
    public required int ValidationParallelism { get; init; }

    /// <summary>Creates the Calibre importer only when a fresh import starts.</summary>
    public required Func<ICalibreImporter> CreateImporter { get; init; }

    /// <summary>
    /// Creates the export encoder on demand. Called only when export actually starts, so a
    /// missing FFmpeg pair surfaces as an export failure rather than an open failure.
    /// </summary>
    public required Func<IOpusPartEncoder> CreateExportEncoder { get; init; }

    /// <summary>
    /// Creates the M4B packager only when a frozen M4B conversion finalizes, so a missing FFmpeg
    /// pair surfaces as a packaging failure rather than an open failure. Null leaves M4B
    /// finalization unwired; the production root always binds the bundled packager.
    /// </summary>
    public Func<IM4bPackager>? CreateM4bPackager { get; init; }

    /// <summary>
    /// Creates the decoder the commit gate's native pop check scans freshly committed audio
    /// through. Called once per conversion run, so a missing FFmpeg pair warns and leaves the gate
    /// unbound instead of stopping a synthesis the export would prove anyway. Null means the check
    /// is not bound at all; the production root always binds the bundled FFmpeg, so the check is
    /// always on in the app.
    /// </summary>
    public Func<ISampleDecoder>? CreateSampleDecoder { get; init; }

    /// <summary>
    /// Creates the Whisper transcriber the post-synthesis verification audit runs with, once per
    /// audit phase. Called only after synthesis finished and released its provider workers, and
    /// disposed before any regeneration starts. Null means the audit is not bound at all; the
    /// production root binds the bundled STT worker and returns null with a warning when its
    /// runtime is missing, so a conversion without STT simply skips verification.
    /// </summary>
    public Func<StoneText.App.Conversion.ISynthesisTranscriber?>? CreateSynthesisTranscriber { get; init; }

    /// <summary>
    /// Replaces the catalog-revision capture the workflow uses to identify a synthesis. Null
    /// means the default, which reads the revisions from <see cref="Providers"/>; a test supplies
    /// a fixed identity instead of driving a provider catalog.
    /// </summary>
    public Func<IReadOnlyCollection<string>, SynthesisIdentity>? IdentitySource { get; init; }

    /// <summary>
    /// Loads the pronunciation lexicon for one book stem. Null means the default, which reads the
    /// global file plus the book's override under <see cref="DataRoot"/>; a test supplies a fixed
    /// lexicon instead of writing files.
    /// </summary>
    public Func<string, PronunciationLexicon>? PronunciationLexiconSource { get; init; }

    /// <summary>
    /// The voices automatic casting must never choose: every banned voice, read when analysis
    /// applies a carry-over. Null means none. A casting press and the repair that moves a displaced
    /// automatic holder read the banned set from the caller's <see cref="CastingChoices"/> instead,
    /// because the screen passes the same choices the next press uses.
    /// </summary>
    public Func<IReadOnlySet<VoiceReference>>? ExcludedVoices { get; init; }

    /// <summary>
    /// The remembered manual voice per static role, read when a fresh import pre-fills the static
    /// roles and when a successful analysis applies them. Null means none.
    /// </summary>
    public Func<IReadOnlyList<RememberedVoice>>? RememberedVoices { get; init; }

    /// <summary>
    /// Delays one online synthesis retry by the computed backoff. Null means the production
    /// <see cref="Task.Delay(TimeSpan, CancellationToken)"/>; a fast test supplies a delegate
    /// that completes immediately and can observe the computed delays without wall-clock waits.
    /// </summary>
    public Func<TimeSpan, CancellationToken, Task>? RetryDelay { get; init; }

    /// <summary>
    /// The clock the fallback cooldown probe reads. Null means UTC now; a test supplies a
    /// controllable clock so the five-minute window is proven without waiting.
    /// </summary>
    public Func<DateTimeOffset>? Clock { get; init; }
}
