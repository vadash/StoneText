<#
.SYNOPSIS
    Verdict for the published-bundle relocation smoke scenario.

.DESCRIPTION
    Pure function of one evidence document: no file reads, no processes, no UI Automation.
    Every criterion is listed even when its step is missing, so a truncated or failed run
    names exactly what it failed to prove.

    The claim under test is that a published bundle copied to a spaced, non-ASCII path,
    launched from a foreign working directory against a separate data root, does a real
    whole-book analysis using only files under the relocated application folder and leaves
    that folder byte-identical.

    On `site_imported`: the probe records the BOOT state of `site` before any project import.
    That is the honest isolation claim — the interpreter's ._pth has no "import site" line and
    -I sets sys.flags.no_site, so ambient site resolution never ran. The document also carries
    `site_imported_after_imports` (true in this bundle: spaCy's `weasel` does a plain
    `import site` late) with `site_user_site_enabled` (false under -I) and `site_path_unchanged`
    (true): a late import that enables nothing and adds no path entry cannot reach machine
    state, and `path_outside_app` proves the resolution set is still bundle-only.
#>

# Reads the pinned-file hash map from an app-tree step and renders it as sorted
# 'name=hash' strings, so the before/after sets compare without object ordering.
function Get-BundlePinnedHashSet {
    param($PinnedHashes)
    if ($null -eq $PinnedHashes) { return ,@() }
    $entries = @()
    $properties = if ($PinnedHashes -is [System.Collections.IDictionary]) {
        @($PinnedHashes.Keys | ForEach-Object { [pscustomobject]@{ Name = [string]$_; Value = $PinnedHashes[$_] } })
    } else {
        @($PinnedHashes.PSObject.Properties | ForEach-Object { [pscustomobject]@{ Name = [string]$_.Name; Value = [string]$_.Value } })
    }
    foreach ($entry in $properties) { $entries += ('{0}={1}' -f $entry.Name, [string]$entry.Value) }
    return ,@($entries | Sort-Object)
}

function Invoke-BundleRelocationVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps

    $relocation = Get-VerdictStep -Steps $steps -Name 'relocation'
    $exit = Get-VerdictStep -Steps $steps -Name 'app-exit'
    $worker = Get-VerdictStep -Steps $steps -Name 'worker'
    $workerSteps = if ($null -ne $worker) { $worker.steps } else { $null }
    $tree = Get-VerdictStep -Steps $steps -Name 'app-tree'
    $probe = Get-VerdictStep -Steps $steps -Name 'runtime-probe'
    $ffmpeg = Get-VerdictStep -Steps $steps -Name 'ffmpeg-probe'
    $tempScan = Get-VerdictStep -Steps $steps -Name 'temp-scan'
    $orphans = Get-VerdictStep -Steps $steps -Name 'orphan-workers'
    $configAfter = Get-VerdictStep -Steps $steps -Name 'config-after'

    # ---- Where it ran: spaced + non-ASCII application path, foreign cwd, separate data root. ----
    Add-VerdictFailure -Failed $Failed -Name 'relocation.appPathHasSpace' `
        -Condition ($null -ne $relocation -and [bool]$relocation.appPathHasSpace)
    Add-VerdictFailure -Failed $Failed -Name 'relocation.appPathHasNonAscii' `
        -Condition ($null -ne $relocation -and [bool]$relocation.appPathHasNonAscii)
    Add-VerdictFailure -Failed $Failed -Name 'relocation.cwdOutsideApp' `
        -Condition ($null -ne $relocation -and [bool]$relocation.cwdOutsideApp)
    Add-VerdictFailure -Failed $Failed -Name 'relocation.dataRootOutsideApp' `
        -Condition ($null -ne $relocation -and [bool]$relocation.dataRootOutsideApp)
    Add-VerdictFailure -Failed $Failed -Name 'relocation.dataRootIsAbsolute' `
        -Condition ($null -ne $relocation -and [bool]$relocation.dataRootIsAbsolute)
    Add-VerdictFailure -Failed $Failed -Name 'relocation.configDataRootEqualsDataRoot' `
        -Condition ($null -ne $relocation -and [bool]$relocation.configDataRootEqualsDataRoot)

    # ---- The application ran, the worker succeeded, the review rows are the real result. ----
    Add-VerdictFailure -Failed $Failed -Name 'app-exit.exitCode' `
        -Condition ($null -ne $exit -and $null -ne $exit.exitCode -and [int]$exit.exitCode -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'worker.ok' `
        -Condition ($null -ne $worker -and [bool]$worker.ok)

    $rowStep = Get-VerdictStep -Steps $workerSteps -Name 'review-rows'
    $rowCount = if ($null -ne $rowStep -and $null -ne $rowStep.count) { [int]$rowStep.count } else { 0 }
    Add-VerdictFailure -Failed $Failed -Name 'review-rows.count' -Condition ($rowCount -ge 1)

    # A repair / missing-asset prompt at any point is the failure this scenario excludes.
    $dialogStep = Get-VerdictStep -Steps $workerSteps -Name 'no-failure-dialog'
    Add-VerdictFailure -Failed $Failed -Name 'no-failure-dialog.present' `
        -Condition ($null -ne $dialogStep -and -not [bool]$dialogStep.present)

    $goneStep = Get-VerdictStep -Steps $workerSteps -Name 'worker-exited'
    Add-VerdictFailure -Failed $Failed -Name 'worker-exited.workerGone' `
        -Condition ($null -ne $goneStep -and [bool]$goneStep.workerGone)

    # ---- The application folder did not change (size AND pinned-content proof). ----
    Add-VerdictFailure -Failed $Failed -Name 'app-tree.addedFileCount' `
        -Condition ($null -ne $tree -and $null -ne $tree.addedFileCount -and [int]$tree.addedFileCount -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'app-tree.removedFileCount' `
        -Condition ($null -ne $tree -and $null -ne $tree.removedFileCount -and [int]$tree.removedFileCount -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'app-tree.changedFileCount' `
        -Condition ($null -ne $tree -and $null -ne $tree.changedFileCount -and [int]$tree.changedFileCount -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'app-tree.fileCountBefore' `
        -Condition ($null -ne $tree -and $null -ne $tree.fileCountBefore -and $null -ne $tree.fileCountAfter -and
            [int]$tree.fileCountBefore -eq [int]$tree.fileCountAfter)
    $beforeHashes = if ($null -ne $tree -and $null -ne $tree.pinnedHashes) { Get-BundlePinnedHashSet $tree.pinnedHashes.before } else { ,@() }
    $afterHashes = if ($null -ne $tree -and $null -ne $tree.pinnedHashes) { Get-BundlePinnedHashSet $tree.pinnedHashes.after } else { ,@() }
    Add-VerdictFailure -Failed $Failed -Name 'app-tree.pinnedHashes' `
        -Condition ($null -ne $tree -and $null -ne $tree.pinnedHashes -and
            @($beforeHashes).Count -gt 0 -and ((@($beforeHashes) -join '|') -eq (@($afterHashes) -join '|')))

    # ---- The relocated runtime stack loads app-locally and never touches the network. ----
    Add-VerdictFailure -Failed $Failed -Name 'runtime-probe.exitCode' `
        -Condition ($null -ne $probe -and $null -ne $probe.exitCode -and [int]$probe.exitCode -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'runtime-probe.site_imported' `
        -Condition ($null -ne $probe -and $null -ne $probe.site_imported -and -not [bool]$probe.site_imported)
    Add-VerdictFailure -Failed $Failed -Name 'runtime-probe.isolated' `
        -Condition ($null -ne $probe -and [bool]$probe.isolated)
    Add-VerdictFailure -Failed $Failed -Name 'runtime-probe.path_outside_app' `
        -Condition ($null -ne $probe -and $null -ne $probe.path_outside_app -and @($probe.path_outside_app).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'runtime-probe.network_events' `
        -Condition ($null -ne $probe -and $null -ne $probe.network_events -and @($probe.network_events).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'runtime-probe.model_components' `
        -Condition ($null -ne $probe -and $null -ne $probe.model_components -and @($probe.model_components).Count -gt 0)
    $appPath = if ($null -ne $relocation) { [string]$relocation.appPath } else { '' }
    $exePath = if ($null -ne $probe) { [string]$probe.sys_executable } else { '' }
    $exeUnderApp = ($appPath.Length -gt 0 -and $exePath.Length -gt 0 -and
        $exePath.StartsWith($appPath.TrimEnd('\', '/') + '\', [System.StringComparison]::OrdinalIgnoreCase))
    Add-VerdictFailure -Failed $Failed -Name 'runtime-probe.sys_executable' -Condition $exeUnderApp

    # ---- The bundled FFmpeg answered with an empty PATH: no installed dependency satisfied it. ----
    Add-VerdictFailure -Failed $Failed -Name 'ffmpeg-probe.exitCode' `
        -Condition ($null -ne $ffmpeg -and $null -ne $ffmpeg.exitCode -and [int]$ffmpeg.exitCode -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'ffmpeg-probe.hasLibopus' `
        -Condition ($null -ne $ffmpeg -and [bool]$ffmpeg.hasLibopus)

    # ---- Nothing was installed or extracted anywhere else, and no worker was left behind. ----
    Add-VerdictFailure -Failed $Failed -Name 'temp-scan.newExecutables' `
        -Condition ($null -ne $tempScan -and $null -ne $tempScan.newExecutables -and @($tempScan.newExecutables).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'orphan-workers.pids' `
        -Condition ($null -ne $orphans -and $null -ne $orphans.pids -and @($orphans.pids).Count -eq 0)

    # ---- The executable-adjacent config the app read is the config it left behind. ----
    Add-VerdictFailure -Failed $Failed -Name 'config-after.unchanged' `
        -Condition ($null -ne $configAfter -and [bool]$configAfter.unchanged)
}
