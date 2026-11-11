namespace StoneText.App.VoiceFix;

/// <summary>
/// The fix-up stage as the rail and pane read it: its phase with the block progress behind it, and
/// whether the stage has settled. Only a settled stage lets casting and conversion start; a pass
/// that was cancelled or aborted keeps the stage unsettled so no reader can fall back to the
/// uncorrected rows mid-pass.
/// </summary>
internal sealed record VoiceFixStage(VoiceFixProgress Progress, bool Settled)
{
    public VoiceFixPassPhase Phase => Progress.Phase;

    public bool IsRunning => Progress.Phase is VoiceFixPassPhase.Running or VoiceFixPassPhase.Waiting;

    public string RailText => Progress.RailText;

    public string PaneText => Progress.PaneText;

    /// <summary>
    /// The idle stage. A book with no loaded entry settles at once, because the offline default is
    /// a finished answer and never blocks conversion; a book with entries stays unsettled until a
    /// full pass or Skip records one.
    /// </summary>
    internal static VoiceFixStage NotRun(bool settled) =>
        new(new VoiceFixProgress(VoiceFixPassPhase.NotRun, 0, 0, 0), settled);

    internal static VoiceFixStage Running(VoiceFixProgress progress) => new(progress, Settled: false);

    internal static VoiceFixStage Corrected(VoiceFixProgress progress) => new(progress, Settled: true);

    internal static VoiceFixStage Skipped() =>
        new(new VoiceFixProgress(VoiceFixPassPhase.Skipped, 0, 0, 0), Settled: true);

    internal static VoiceFixStage Failed(VoiceFixProgress progress) => new(progress, Settled: false);
}
