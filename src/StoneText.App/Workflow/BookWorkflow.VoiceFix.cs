using Serilog;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.VoiceFix;

namespace StoneText.App.Workflow;

/// <summary>
/// The fix-up stage between Review and Carry-over: run the pass over the merged analysis, keep its
/// draft across a cancel, record the explicit uncorrected choice, and publish the one stage that
/// casting and a conversion start gate on. The corrections live only in the live analysis and in
/// one provenance rewrite of the analysis result file; nothing else about the book moves.
/// </summary>
public sealed partial class BookWorkflow
{
    /// <summary>How many LLM entries the env file loaded; zero is the silent offline default.</summary>
    public int VoiceFixEntryCount => _voiceFixEntries.Count;

    /// <summary>
    /// Runs the fix-up pass over the merged analysis and settles the stage when every block
    /// validated. The refusal order is the one the screen enables the action by: a locked book, a
    /// running analysis, a missing import or analysis, and a missing entry or client. The pass
    /// tries the loaded entries in env line order and returns false without throwing on cancel and
    /// on any entry failure, keeping the draft in both cases, so a later run resumes at the first
    /// unvalidated block and an abort never relabels the voices as corrected.
    /// </summary>
    internal async Task<bool> RunVoiceFixAsync(
        IProgress<VoiceFixProgress>? progress, CancellationToken cancellation)
    {
        _state.RequireUnlocked("Running the voice fix-up");
        BookSnapshot book = ReadSnapshot();
        if (book.AnalysisInFlight)
            throw new InvalidOperationException("An analysis is running; wait for it before running the voice fix-up.");
        if (book.Import is not { } import || book.Analysis is not { } analysis)
            throw new InvalidOperationException("Nothing to fix: analyze the included chapters first.");
        if (_voiceFixEntries.Count == 0 || _voiceFixClient is not { } client)
            throw new InvalidOperationException("No LLM entry is loaded; the voice fix-up cannot run.");

        BookState.RunScope scope = _state.BeginVoiceFixRun();
        using var runCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation, scope.Token);
        VoiceFixDraft? draft = null;
        VoiceFixPass? pass = null;
        string entryName = _voiceFixEntries[0].Name;
        try
        {
            // The prefix, the roster, and the blocks all come from the merged analysis in one
            // read: a rename, merge, or preference edit is refused while the pass holds its scope,
            // so this is the roster every reply is validated against for the whole run. The book
            // title is the imported stem, the only title the app holds.
            (string prefix, IReadOnlySet<string> roster, VoiceFixDraft planned) = _state.Update(facts =>
            {
                AnalysisResult live = facts.Analysis!;
                facts.VoiceFixDraft ??= new VoiceFixDraft(VoiceFixPlanner.Plan(
                    import.BookStem, import.IncludedChapters, live, Log.Information));
                return (
                    VoiceFixPrompt.BuildSystemPrefix(live.Characters),
                    live.Characters.Select(row => row.CharacterId).ToHashSet(StringComparer.Ordinal),
                    facts.VoiceFixDraft);
            });
            draft = planned;
            PublishRunningStage(draft.Progress(VoiceFixPassPhase.Running, entryName));

            pass = new VoiceFixPass(_voiceFixEntries, client, prefix, roster, Log.Information);
            draft = await pass.RunAsync(draft, StageProgress(progress), runCancellation.Token)
                .ConfigureAwait(false);
            entryName = pass.EntryName;

            // The apply and the provenance rewrite are the pass's only writes: the corrected rows
            // and the one result-file rewrite land together with the settled stage, so a reader
            // never sees a corrected analysis still labelled running.
            AnalysisResult corrected = draft.Apply(analysis);
            VoiceFixProvenance.RewriteResultFile(import.Tree, corrected);
            VoiceFixProgress correctedProgress = draft.Progress(VoiceFixPassPhase.Corrected, entryName);
            _state.Update(facts =>
            {
                facts.Analysis = corrected;
                facts.VoiceFixDraft = null;
                facts.VoiceFix = VoiceFixStage.Corrected(correctedProgress);
            });
            progress?.Report(correctedProgress);
            return true;
        }
        catch (OperationCanceledException) when (runCancellation.IsCancellationRequested)
        {
            // Cancel writes nothing and settles nothing: the validated blocks stay in the draft,
            // and the stage returns to idle so the next run in this session resumes after them.
            _state.Update(facts => facts.VoiceFix = VoiceFixStage.NotRun(settled: false));
            return false;
        }
        catch (Exception exception)
        {
            // An aborted pass shows its named error and keeps its draft; the stage stays unsettled,
            // so nothing downstream falls back to the uncorrected rows. Recovery is another run or
            // Skip, never a relabelled result.
            VoiceFixProgress failure = draft?.Progress(VoiceFixPassPhase.Failed, entryName, exception.Message)
                ?? new VoiceFixProgress(VoiceFixPassPhase.Failed, 0, 0, 0, entryName, exception.Message);
            _state.Update(facts => facts.VoiceFix = VoiceFixStage.Failed(failure));
            progress?.Report(failure);
            Log.Error(exception, "The voice fix-up pass stopped on entry {Entry}.", entryName);
            return false;
        }
        finally
        {
            scope.Dispose();
        }
    }

    /// <summary>Graceful-first cancellation of the active fix-up pass; a no-op when idle.</summary>
    internal void CancelVoiceFix() => _state.CancelVoiceFix();

    /// <summary>
    /// Records the explicit uncorrected choice and settles the stage, so casting and a conversion
    /// start may proceed and the snapshot later carries the skipped record. A settled stage — a
    /// full pass or the zero-entry auto-pass — is never relabelled and the current book comes back
    /// unchanged. A running pass is refused: cancel it first, which settles nothing.
    /// </summary>
    internal BookSnapshot SkipVoiceFix()
    {
        _state.RequireUnlocked("Skipping the voice fix-up");
        _state.RequireVoiceFixIdle("Skipping the voice fix-up");
        BookSnapshot book = ReadSnapshot();
        if (book.Analysis is null)
            throw new InvalidOperationException("Nothing to skip: analyze the included chapters first.");
        if (book.VoiceFix.Settled)
            return book;
        _state.Update(facts =>
        {
            facts.VoiceFix = VoiceFixStage.Skipped();
            facts.VoiceFixDraft = null;
        });
        return ReadSnapshot();
    }

    /// <summary>
    /// Returns the stage to idle whenever the roster or the analysis is replaced: a draft addresses
    /// the old rows, so it is dropped and the stage restarts at the zero-entry default. Called with
    /// the book gate held.
    /// </summary>
    private void ResetVoiceFixCore(BookFacts facts)
    {
        facts.VoiceFix = VoiceFixStage.NotRun(settled: _voiceFixEntries.Count == 0);
        facts.VoiceFixDraft = null;
    }

    private void PublishRunningStage(VoiceFixProgress progress) =>
        _state.Update(facts => facts.VoiceFix = VoiceFixStage.Running(progress));

    /// <summary>
    /// The progress feed every block report goes through: the stage facts name the block being
    /// worked on and the corrections accepted so far, and the caller's own progress receives the
    /// same report. The book gate is taken per report, so a snapshot read mid-pass is coherent.
    /// </summary>
    private StageRelay StageProgress(IProgress<VoiceFixProgress>? progress) =>
        new(this, progress);

    private sealed class StageRelay(BookWorkflow owner, IProgress<VoiceFixProgress>? inner)
        : IProgress<VoiceFixProgress>
    {
        public void Report(VoiceFixProgress value)
        {
            owner._state.Update(facts => facts.VoiceFix = VoiceFixStage.Running(value));
            inner?.Report(value);
        }
    }
}
