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
    return (New-SmokeStage -Smoke $smoke -Tag 'omnivoice-synthesis' -Book 'casting-automatic.epub' -Bundle $bundle)
}
