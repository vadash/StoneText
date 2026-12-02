<#
.SYNOPSIS
    Verdict for the live Edge preview desktop-smoke scenario.

.DESCRIPTION
    Every function is a pure verdict: it reads the evidence document it is given, appends
    every failed criterion name to $Failed, and never throws on a missing step.

    The parent records only observations: the nested worker document, the application exit
    code, the leftover worker pids, and the staged fixture-catalog presence booleans, and this
    seam decides the smoke's PASS/FAIL and its process exit code from them. The MP3 profile
    (container, sample rate, channel mode, bitrate) is the product contract that
    EdgeNativeAudioContractTests owns, so no criterion here restates it.
#>

# EdgePreview: the one live-service scenario on the v4 shell. It observes what no seam can: the
# live catalog the startup read and the post-import refresh rendered (rows, voice ids, revision),
# the render device, the warm-up pass's line, a real drop, a live preview that shows Preparing
# then plays, its stop, the cached replay that plays without Preparing, the worker lifetimes,
# and the live MP3's bytes. The live service and a render device are failing prerequisites when
# absent, never a silent pass. The MP3 profile is EdgeNativeAudioContractTests'; the hit/miss/stop
# rules PreviewAuditionTests'; the caching and warm-up rules PreviewCacheTests' and
# PreviewWarmupTests'; the Replace and import gates MainWindowViewModelTests'; the preference,
# spoken-names, keyboard, and Replace-bar choreography belong to their seam tests and are not
# restated here.
function Invoke-EdgePreviewVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $worker = Get-VerdictStep -Steps $steps -Name 'worker'
    $workerSteps = if ($null -ne $worker) { $worker.steps } else { $null }
    $top = @{}
    foreach ($name in @('app-exit', 'orphan-workers', 'live-catalog')) { $top[$name] = Get-VerdictStep -Steps $steps -Name $name }
    $inner = @{}
    foreach ($name in @('media-device', 'warmup', 'rail', 'drop-import', 'drop-mechanism', 'worker-exited-before-casting', 'preview-miss', 'preview-stop', 'preview-hit', 'workers-gone', 'format-probe')) {
        $inner[$name] = Get-VerdictStep -Steps $workerSteps -Name $name
    }

    # The derived reads: the miss label order and the rail entries.
    $missLabels = if ($null -ne $inner['preview-miss']) { @($inner['preview-miss'].labels) } else { @() }
    $preparingIndex = -1; $stopIndex = -1
    for ($index = 0; $index -lt $missLabels.Count; $index++) {
        if ([string]$missLabels[$index] -eq 'Preparing' -and $preparingIndex -lt 0) { $preparingIndex = $index }
        if ([string]$missLabels[$index] -eq 'Stop' -and $stopIndex -lt 0) { $stopIndex = $index }
    }
    $railEntries = if ($null -ne $inner['rail']) { @($inner['rail'].entries) } else { @() }

    # Every criterion, one per line; all of them are collected, none short-circuits.
    $checks = [ordered]@{
        'worker.ok'                               = ($null -ne $worker -and [bool]$worker.ok)
        'app-exit.exitCode'                       = ($null -ne $top['app-exit'] -and $null -ne $top['app-exit'].exitCode -and [int]$top['app-exit'].exitCode -eq 0)
        'orphan-workers.pids'                     = ($null -ne $top['orphan-workers'] -and $null -ne $top['orphan-workers'].pids -and @($top['orphan-workers'].pids).Count -eq 0)
        'live-catalog.uiRowCount'                 = ($null -ne $top['live-catalog'] -and [int]$top['live-catalog'].uiRowCount -gt 0)
        'live-catalog.uiVoiceIds'                 = ($null -ne $top['live-catalog'] -and @($top['live-catalog'].uiVoiceIds).Count -gt 0)
        'live-catalog.sourceRevision'             = ($null -ne $top['live-catalog'] -and -not [string]::IsNullOrWhiteSpace([string]$top['live-catalog'].sourceRevision))
        'live-catalog.renderDevicePresent'        = ($null -ne $top['live-catalog'] -and [bool]$top['live-catalog'].renderDevicePresent)
        'live-catalog.fixtureWorkerAbsent'        = ($null -ne $top['live-catalog'] -and -not [bool]$top['live-catalog'].fixtureWorkerPresent)
        'live-catalog.mechanism'                  = ($null -ne $top['live-catalog'] -and [string]$top['live-catalog'].mechanism -match 'live Edge')
        'live-catalog.noCatalogProblem'           = ($null -ne $top['live-catalog'] -and [string]::IsNullOrWhiteSpace([string]$top['live-catalog'].catalogProblem))
        'media-device.renderDevicePresent'        = ($null -ne $inner['media-device'] -and [bool]$inner['media-device'].renderDevicePresent)
        'warmup.settled'                          = ($null -ne $inner['warmup'] -and -not [string]::IsNullOrWhiteSpace([string]$inner['warmup'].readinessText) -and [string]$inner['warmup'].readinessText -notmatch 'Preparing previews:' -and [string]::IsNullOrWhiteSpace([string]$inner['warmup'].catalogProblem) -and [string]::IsNullOrEmpty([string]$inner['warmup'].failureText))
        'warmup.accentScope'                      = ($null -ne $inner['warmup'] -and [string]$inner['warmup'].accentScope -eq 'US+UK')
        'rail.entries'                            = ($railEntries.Count -eq 4)
        'rail.singleScreen'                       = ($railEntries.Count -eq 4 -and @($railEntries | Where-Object { @($_.otherScreenMarkers).Count -ne 0 }).Count -eq 0)
        'rail.castingMarker'                      = ($railEntries.Count -eq 4 -and [string]$railEntries[3].marker -eq 'CastingHeader')
        'rail.statusLines'                        = ($null -ne $inner['rail'] -and -not [string]::IsNullOrWhiteSpace([string]$inner['rail'].state.bookStatus) -and -not [string]::IsNullOrWhiteSpace([string]$inner['rail'].state.reviewStatus) -and @('Ready', 'Not ready') -contains [string]$inner['rail'].state.castingStatus -and -not [string]::IsNullOrWhiteSpace([string]$inner['rail'].state.conversionStatus))
        'rail.noGhostLock'                        = ($null -ne $inner['rail'] -and -not [bool]$inner['rail'].state.bookLocked -and -not [bool]$inner['rail'].state.castingLocked)
        'drop-import.mechanism'                   = ($null -ne $inner['drop-import'] -and [string]$inner['drop-import'].mechanism -match '^WM_DROPFILES')
        'drop-import.bookStatus'                  = ($null -ne $inner['drop-import'] -and [string]$inner['drop-import'].bookStatus -match '^\d+ of \d+ chapters included$')
        'drop-import.analyzeEnabled'              = ($null -ne $inner['drop-import'] -and [bool]$inner['drop-import'].analyzeEnabled)
        'drop-import.noFailureLine'               = ($null -ne $inner['drop-import'] -and [string]::IsNullOrEmpty([string]$inner['drop-import'].failureText))
        'drop-mechanism.mechanism'                = ($null -ne $inner['drop-mechanism'] -and [string]$inner['drop-mechanism'].mechanism -match 'WM_DROPFILES')
        'drop-mechanism.rejected'                 = ($null -ne $inner['drop-mechanism'] -and -not [string]::IsNullOrWhiteSpace([string]$inner['drop-mechanism'].rejected))
        'preview-miss.preparingThenPlay'          = ($null -ne $inner['preview-miss'] -and [bool]$inner['preview-miss'].preparingObserved -and [bool]$inner['preview-miss'].playingObserved -and $preparingIndex -ge 0 -and $stopIndex -gt $preparingIndex)
        'preview-miss.voiceId'                    = ($null -ne $inner['preview-miss'] -and -not [string]::IsNullOrWhiteSpace([string]$inner['preview-miss'].voiceId) -and @($inner['preview-miss'].attempts).Count -ge 1)
        'preview-stop.stopped'                    = ($null -ne $inner['preview-stop'] -and [string]$inner['preview-stop'].playingBefore -eq 'Stop' -and [bool]$inner['preview-stop'].stopped)
        'preview-hit.noPreparing'                 = ($null -ne $inner['preview-hit'] -and [bool]$inner['preview-hit'].playingObserved -and -not [bool]$inner['preview-hit'].preparingObserved)
        'workers-gone.workerGone'                 = ($null -ne $inner['workers-gone'] -and [bool]$inner['workers-gone'].workerGone)
        'format-probe.bytes'                      = ($null -ne $inner['format-probe'] -and [long]$inner['format-probe'].bytes -gt 0)
    }
    foreach ($criterion in $checks.Keys) { Add-VerdictFailure -Failed $Failed -Name $criterion -Condition ([bool]$checks[$criterion]) }
}
