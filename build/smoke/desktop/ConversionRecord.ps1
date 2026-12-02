<#
.SYNOPSIS
    Shared conversion-record reader for the conversion-watching smoke flows.

.DESCRIPTION
    One copy of the tree's two-record merge every conversion poll repeats: the snapshot
    names the frozen plan, the recovery record names the committed chunks and parts. A file
    caught mid-write is skipped: the next poll reads it again, and a chunk, part, or
    provider section is only ever added.
#>

function Read-SmokeConversionRecord {
    param([string]$TreePath, [hashtable]$State, [switch]$CaptureProviders, [switch]$CaptureRuntimeRevision)
    $snapshotPath = Join-Path $TreePath 'snapshot.json'
    $recoveryPath = Join-Path $TreePath 'recovery.json'
    if (Test-Path -LiteralPath $snapshotPath) {
        try {
            $snapshot = Get-Content -LiteralPath $snapshotPath -Raw | ConvertFrom-Json
            $State.conversionId = [string]$snapshot.conversion_id
            $State.bookStem = [string]$snapshot.book.book_stem
            $State.snapshotChunkCount = @($snapshot.chunks).Count
            if ($CaptureProviders) {
                # The frozen synthesis plan names the runtime variant the audio is made with,
                # which is the record the verdict compares.
                $synthesisProviders = @(foreach ($provider in @($snapshot.synthesis.providers)) {
                        $entry = [ordered]@{
                            providerId = [string]$provider.provider_id
                            device     = [string]$provider.device
                        }
                        if ($CaptureRuntimeRevision) {
                            $entry.runtimeRevision = [string]$provider.runtime_revision
                        }
                        $entry
                    })
                if ($synthesisProviders.Count -gt 0) { $State.providers = $synthesisProviders }
            }
        } catch {
            return
        }
    }
    if (-not (Test-Path -LiteralPath $recoveryPath)) { return }
    try {
        $recovery = Get-Content -LiteralPath $recoveryPath -Raw | ConvertFrom-Json
    } catch {
        return
    }
    foreach ($chunk in @($recovery.chunks)) {
        $chunkId = [string]$chunk.chunk_id
        if ([string]::IsNullOrEmpty($chunkId)) { continue }
        $State.chunks[$chunkId] = [ordered]@{
            chunkId         = $chunkId
            index           = [int]$chunk.chunk_index
            provider        = [string]$chunk.provider
            container       = [string]$chunk.format.container
            sampleRate      = [int]$chunk.format.sample_rate_hz
            channels        = [int]$chunk.format.channels
            durationSeconds = [double]$chunk.duration_seconds
        }
    }
    foreach ($part in @($recovery.parts)) {
        $fileName = [string]$part.file_name
        if ([string]::IsNullOrEmpty($fileName)) { continue }
        $State.parts[$fileName] = [ordered]@{
            fileName        = $fileName
            relativePath    = [string]$part.relative_path
            chapterOrdinal  = [int]$part.chapter_ordinal
            partIndex       = [int]$part.part_index
            trackNumber     = [int]$part.track_number
            durationSeconds = [double]$part.duration_seconds
            memberChunkIds  = @($part.inputs | ForEach-Object { [string]$_.chunk_id })
        }
    }
}
