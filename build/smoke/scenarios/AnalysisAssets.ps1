<#
.SYNOPSIS
    AnalysisAssets: a missing structural asset and a missing pinned production asset each fail
    visibly and keep analysis gated.
#>

New-SmokeScenario -Name 'AnalysisAssets' -TimeoutSeconds 600 `
    -WorkerFields @('EvidenceTag', 'AppDir', 'AssetsMode') `
    -Description 'A missing model checkpoint and a missing pinned runtime asset each fail with a visible error dialog and analysis stays gated.' `
    -Prepare {
    param($smoke)
    # One file per folder: the picker view is virtualized, so the fixture must be the
    # visible item where the dialog opens (the app's working directory).
    $fixtureDir = Join-Path $smoke.SmokeRoot 'fixture-import'
    New-Item -ItemType Directory -Force -Path $fixtureDir | Out-Null
    $null = Install-FixtureBook -Name 'fixture.epub' -DestinationDir $fixtureDir

    $variants = @(
        @{ tag = 'missing'; dir = 'App Missing Models'; corrupt = $false },
        @{ tag = 'corrupt'; dir = 'App Corrupt Model'; corrupt = $true })
    $staged = @()
    foreach ($variant in $variants) {
        $appDir = Join-Path (Join-Path $smoke.SmokeRoot 'asset-apps') $variant.dir
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $appDir) | Out-Null
        Invoke-Robocopy -Name "asset-app staging $($variant.tag)" `
            -Source $smoke.PublishDir -Destination $appDir `
            -ArgumentList @('/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 600
        $checkpoint = Join-Path $appDir 'models/booknlp/big/entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model'
        if ($variant.corrupt) {
            # A pinned production asset the structural check does not name: the manifest pin at its
            # exact path is what fails now that content is not hashed.
            $manifest = Get-Content -LiteralPath (Join-Path $appDir 'worker-manifest.json') -Raw | ConvertFrom-Json
            $pinned = @($manifest.pins | Where-Object {
                    [string]$_.path -match '^runtime/.+/RECORD$' -and
                    (Test-Path -LiteralPath (Join-Path $appDir ([string]$_.path).Replace('/', '\')))
                })
            if ($pinned.Count -eq 0) {
                throw "the staged manifest pins no runtime RECORD file to remove for the '$($variant.tag)' variant."
            }
            Remove-Item -LiteralPath (Join-Path $appDir ([string]$pinned[0].path).Replace('/', '\')) -Force
        } else {
            Remove-Item $checkpoint -Force
        }
        $dataRoot = Join-Path $smoke.SmokeRoot ("analysis-data-assets-" + $variant.tag)
        if (Test-Path $dataRoot) { Remove-Item $dataRoot -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
        $staged += @{ tag = $variant.tag; appDir = $appDir; dataRoot = $dataRoot }
    }
    return @{ Variants = $staged }
} `
    -ParentFlow {
    param($smoke, $fixture)
    $results = [ordered]@{}
    $evidenceSteps = New-EvidenceStepList
    try {
        foreach ($variant in $fixture.Variants) {
            $app = $smoke.StartApp(@{
                    AppDir = $variant.appDir; DataRoot = $variant.dataRoot; Tag = "asset-$($variant.tag)"
                    WorkingDirectory = (Join-Path $smoke.SmokeRoot 'fixture-import')
                })
            try {
                $job = $smoke.InvokeWorker(@{
                        Scenario = 'AnalysisAssets'; ProcessId = $app.Pid; TimeoutSeconds = 600
                        EvidenceTag = "asset-$($variant.tag)"; AppDir = $variant.appDir
                        AssetsMode = $variant.tag
                    })
                $exitCode = $smoke.WaitExit($app, 30)
                $dialogStep = Get-VerdictStep -Steps $job.steps -Name 'failure-dialog'
                $gateStep = Get-VerdictStep -Steps $job.steps -Name 'analyze-gated-after-failure'
                $failureText = if ($null -ne $dialogStep) { [string]$dialogStep.text } else { '' }
                $analyzeGated = $null -ne $gateStep -and [bool]$gateStep.gated
                $results[$variant.tag] = [ordered]@{
                    worker       = $job
                    exitCode     = $exitCode
                    failureText  = $failureText
                    analyzeGated = $analyzeGated
                }
                Add-EvidenceStep -Steps $evidenceSteps -Step @{
                    step         = $variant.tag
                    worker       = @{ ok = [bool]$job.ok; error = $job.error; steps = $job.steps }
                    exitCode     = $exitCode
                    failureText  = $failureText
                    analyzeGated = $analyzeGated
                }
            } finally {
                $smoke.StopApp($app)
            }
        }
        return @{ Steps = $evidenceSteps; Report = $results }
    } finally {
        # The variant copies are proof scaffolding; the evidence is in $results and the
        # screenshots. Free the disk immediately, even when a variant throws.
        Remove-Item (Join-Path $smoke.SmokeRoot 'asset-apps') -Recurse -Force -ErrorAction SilentlyContinue
    }
} `
    -WorkerFlow {
    param($worker)
    $window = Get-MainWindow
    Import-EpubThroughPicker $window 'fixture'
    Invoke-AppButton $window 'AnalyzeButton'
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'analyze-clicked' })

    # Both variants fail at the application's pre-spawn asset validation: the structural check
    # names missing assets, and a missing manifest pin at its exact production path is named
    # separately. Both fail in seconds; no model loads.
    $requiredText = if ($worker.Job.AssetsMode -eq 'missing') { 'Missing worker bundle assets' } else { 'Missing pinned worker asset' }
    # Find, read, and dismiss in one fast pass: the dialog is the expected proof
    # artifact and must not sit around unread.
    $dialogState = @{ hwnd = [IntPtr]::Zero; lines = @() }
    $match = Wait-UiaCondition -Driver $worker.Driver -TimeoutSeconds 240 -Optional `
        -Description "the failure dialog containing '$requiredText'" `
        -Probe {
        $handle = [StoneTextSmoke.DialogNative]::MessageBoxOfPid([uint32]$worker.Job.ProcessId, 'StoneText')
        if ($handle -ne [IntPtr]::Zero) {
            $dialogState.lines = Read-MessageBoxText $handle
            if (($dialogState.lines -join ' | ') -match [System.Text.RegularExpressions.Regex]::Escape($requiredText)) {
                $dialogState.hwnd = $handle
                return $handle
            }
            if (-not [StoneTextSmoke.DialogNative]::IsWindow($handle)) { $handle = [IntPtr]::Zero }
        }
        $dialogState.hwnd = [IntPtr]::Zero
        return $null
    } -StateOf {
        param($value)
        if ($null -eq $value) { "dialog text '$(($dialogState.lines -join ' | '))'" } else { 'matching failure dialog found' }
    }
    if ($null -eq $match) {
        $lines = @($dialogState.lines)
        throw ("failure dialog not satisfied '$requiredText'; found='({0})' lastHwnd=0x{1:X} isWindow={2} pidWindows:`n{3}" -f
            (($lines -join ' | ').Substring(0, [Math]::Min(200, ($lines -join ' | ').Length))),
            $dialogState.hwnd.ToInt64(),
            ([StoneTextSmoke.DialogNative]::IsWindow($dialogState.hwnd)),
            [StoneTextSmoke.DialogNative]::DumpProcessWindows([uint32]$worker.Job.ProcessId))
    }
    $dialogHwnd = [IntPtr]$match
    $dialog = [System.Windows.Automation.AutomationElement]::FromHandle($dialogHwnd)
    Save-UiaScreenshot -Driver $worker.Driver -Element $dialog -Name "$($worker.Job.EvidenceTag)-dialog"
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'failure-dialog'; text = ($dialogState.lines -join ' | ') })
    Invoke-OkButton $dialog
    # Confirmed dismissal: while the modal lives, the app's UI thread is inside it
    # and any post-failure state read sees the pre-settle world.
    $dismissed = Wait-UiaWindowClosed -Driver $worker.Driver -WindowHandle $dialogHwnd -TimeoutSeconds 10 -Optional `
        -Description 'the failure dialog to dismiss after OK' `
        -EachPoll { Invoke-OkButton $dialog | Out-Null }
    if ($null -eq $dismissed) { throw ('Dialog did not dismiss after OK; pidWindows:`n' + [StoneTextSmoke.DialogNative]::DumpProcessWindows([uint32]$worker.Job.ProcessId)) }

    # The failed attempt consumed this conversion's one analysis: the Analyze
    # command stays gated until a fresh import, exactly like success and
    # cancellation (no partial state, and no second attempt on a spent conversion).
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'analyze-gated-after-failure'; gated = (Wait-ButtonDisabled $window 'AnalyzeButton') })
    Close-AppWindow $window
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'window-closed' })
} `
    -Verdict 'Invoke-AnalysisAssetsVerdict'
