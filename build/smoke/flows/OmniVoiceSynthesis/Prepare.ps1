<#
.SYNOPSIS
    OmniVoiceSynthesis fixture: the scenario's own app copy with the staged CUDA-only runtime,
    worker, pinned catalog and model snapshot, a fresh data root, and the tiny two-chapter book.
#>

<#
.SYNOPSIS
    Builds the fixture hashtable the OmniVoiceSynthesis parent flow reads.

.PARAMETER smoke
    The scenario parent context.

.OUTPUT
    Ordered map with AppDir, DataRoot, BookStem, LaunchDir, and Book.
#>
function Invoke-OmniVoiceSynthesisPrepare {
    param($smoke)
    # The provider is CUDA-only, so preparation fails by name when any staged piece is absent:
    # a run that continued would only prove the provider's unavailable branch. The model
    # snapshot path names the commit the worker bundle pins.
    #
    # No fixture edge worker is staged: no role holds an Edge voice, so the bundle's own worker
    # only answers the catalog refresh and never synthesizes.
    $bundle = @(
        'runtime/omnivoice/python.exe'
        'workers/omnivoice/worker.py'
        'workers/omnivoice/catalog.jsonl'
        'models/huggingface/hub/models--k2-fsa--OmniVoice/snapshots/c5fdb5ccb189668d56333f77ba2629f4cd7535f4/model.safetensors'
        'runtime/booknlp/python.exe'
        'runtime/ffmpeg/ffprobe.exe'
    )
    $stage = New-SmokeStage -Smoke $smoke -Tag 'omnivoice-synthesis' -Book 'casting-automatic.epub' -Bundle $bundle
    # The GPU synthesis is under test, not the analysis: the canned two-character fixture
    # answers the handshake in under a second, so no BookNLP model runs here. BookAnalysis
    # stays the one live offline-analysis proof.
    Install-FixtureAnalysisWorker -AppDir $stage.AppDir -FixtureWorker 'casting_automatic_analysis_worker.py'
    $stage['AnalysisSubstitution'] = 'fixture analysis worker tests/fixtures/workers/casting_automatic_analysis_worker.py (canned Marcus/Ella result for casting-automatic.epub); the real BookNLP model was NOT exercised'
    return $stage
}
