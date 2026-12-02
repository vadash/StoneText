<#
.SYNOPSIS
    OnlineAnalysis parent phase: the local stub lifecycle plus the shared run lifecycle and
    this scenario's online observations.

.PARAMETER smoke
    The scenario parent context.

.PARAMETER fixture
    The hashtable Invoke-OnlineAnalysisPrepare returned.
#>
function Invoke-OnlineAnalysisParentFlow {
    param($smoke, $fixture)
    $mechanism = 'a local loopback HTTP stub serves the probe, Stage 1, and Stage 2 calls; no live LLM service is reached'
    $stubScript = Join-Path $smoke.Repo 'build/smoke/fixtures/OnlineStub.ps1'

    # The stub must answer while the worker drives the app, so it runs as a background job
    # around the shared run lifecycle and is always reaped here.
    $stubJob = Start-Job -FilePath $stubScript -ArgumentList @([int]$fixture.StubPort, [string]$fixture.StubLogPath)
    try {
        $run = Invoke-SmokeReport -Smoke $smoke -Fixture $fixture -Name 'OnlineAnalysis'
    } finally {
        if ($null -ne $stubJob) {
            Stop-Job -Job $stubJob -ErrorAction SilentlyContinue | Out-Null
            Remove-Job -Job $stubJob -Force -ErrorAction SilentlyContinue
        }
    }

    $logLines = @()
    if (Test-Path -LiteralPath $fixture.StubLogPath) {
        $logLines = @(Get-Content -LiteralPath $fixture.StubLogPath -Encoding UTF8 |
            Where-Object { $_.Trim().Length -gt 0 })
    }
    $requests = @($logLines | ForEach-Object {
            try { $_ | ConvertFrom-Json } catch { $null }
        } | Where-Object { $null -ne $_ })
    $probeHits = @($requests | Where-Object { [string]$_.type -eq 'probe' }).Count
    $stage1Good = @($requests | Where-Object { [string]$_.type -eq 'stage1' }).Count
    # The stub answers the second distinct Stage 1 block with malformed JSON on both of the
    # runner's attempts; the failed block is what the Activity warning names.
    $stage1Bad = @($requests | Where-Object { [string]$_.type -eq 'stage1-malformed' }).Count
    $stage2Hits = @($requests | Where-Object { [string]$_.type -eq 'stage2' }).Count

    Add-EvidenceStep -Steps $run.Steps -Step @{ step = 'orphan-workers'; pids = @($run.OrphanPids) }
    Add-EvidenceStep -Steps $run.Steps -Step ([ordered]@{
            step             = 'stub'
            port             = [int]$fixture.StubPort
            probeHits        = $probeHits
            stage1Total      = ($stage1Good + $stage1Bad)
            stage1Malformed  = $stage1Bad
            stage2Hits       = $stage2Hits
            requestCount     = $requests.Count
            logLines         = @($logLines)
            liveExercised    = $false
            mechanism        = $mechanism
        })

    $reportData = $run.Report
    $reportData['online'] = [ordered]@{
        mechanism         = $mechanism
        entryFile         = '.env beside the staged executable, one openai entry at 127.0.0.1'
        liveServiceExercised = $false
    }

    return @{ Steps = $run.Steps; Report = $reportData }
}
