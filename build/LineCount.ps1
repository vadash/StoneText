<#
.SYNOPSIS
    Counts the repository's lines per proof layer and prints the verification-to-product ratio.

.DESCRIPTION
    The verification contract (docs/adr/0002-prove-each-rule-once.md) budgets verification
    lines at or below the product's line count, and says that budget is held by the deletion
    test rather than by a gate. This module is the report half of that contract: it prints the
    four counts and the ratio on every `-Mode Verify` run and NEVER fails on the ratio's value,
    because a gate on a ratio buys tests written to pass a gate.

    The four layers are counted from the working tree, so a deleted proof shows up in the next
    run's number instead of in a document nobody re-measures:

      product           src/ *.cs and *.xaml, workers/ *.py — what the user runs
      seam tests        tests/ *.cs — the workflow-seam and scripted-transport proofs
      smoke + verdicts  build/smoke and build/verdicts *.ps1 and *.json — desktop scenarios,
                        their committed samples, and the pure verdicts over them
      other tooling     build/ *.ps1 and *.py outside the two directories above — harness,
                        process runner, bundlers, publish

    Verification lines are the three proof layers; build tooling is machinery, so it is
    printed as context and stays out of the ratio. A zero product count makes the ratio
    meaningless, so that — and a baseline record missing a layer — is a named failure; the
    ratio's own value is never one.

    `build/line-count-baseline.json` carries the counts the trims started from and the commit
    they were measured at, so every run prints what the ratio replaced and how far it moved.
#>

# A layer is a set of roots, the extensions that belong to it, and (for tooling) the
# subtree already counted by another layer.
$script:LineCountLayers = [ordered]@{
    product          = @{ Roots = @('src', 'workers'); Extensions = @('.cs', '.xaml', '.py'); ExcludeRoots = @(); Label = 'Product (src *.cs/*.xaml, workers *.py)' }
    seam             = @{ Roots = @('tests'); Extensions = @('.cs'); ExcludeRoots = @(); Label = 'Seam tests (tests *.cs)' }
    smokeAndVerdicts = @{ Roots = @('build/smoke', 'build/verdicts'); Extensions = @('.ps1', '.json'); ExcludeRoots = @(); Label = 'Smoke + verdicts (build/smoke, build/verdicts)' }
    tooling          = @{ Roots = @('build'); Extensions = @('.ps1', '.py'); ExcludeRoots = @('build/smoke', 'build/verdicts'); Label = 'Other build tooling (build *.ps1/*.py)' }
}

<#
.SYNOPSIS
    Line count for one UTF-8 text file: newline count plus a final unterminated line.

.OUTPUT
    [int], 0 for an empty file.
#>
function Get-LineCountOfFile {
    param([Parameter(Mandatory)] [string]$Path)
    $text = [System.IO.File]::ReadAllText($Path)
    if ($text.Length -eq 0) { return 0 }
    $count = [regex]::Matches($text, "`n").Count
    if (-not $text.EndsWith("`n")) { $count++ }
    return $count
}

<#
.SYNOPSIS
    Files belonging to one layer, relative to the repository root.

.PARAMETER Repo
    Repository root.

.PARAMETER Layer
    Layer name from the module's layer table.

.OUTPUT
    string[] of absolute paths, sorted so a run's numbers are reproducible.
#>
function Get-LineCountLayerFiles {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] [ValidateSet('product', 'seam', 'smokeAndVerdicts', 'tooling')] [string]$Layer
    )

    $spec = $script:LineCountLayers[$Layer]
    $excluded = @($spec.ExcludeRoots | ForEach-Object { (Join-Path $Repo $_).TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar })
    $found = New-Object System.Collections.Generic.List[string]
    foreach ($root in $spec.Roots) {
        $rootPath = Join-Path $Repo $root
        if (-not (Test-Path -LiteralPath $rootPath -PathType Container)) { continue }
        foreach ($file in Get-ChildItem -LiteralPath $rootPath -Recurse -File) {
            if ($spec.Extensions -notcontains $file.Extension.ToLowerInvariant()) { continue }
            if (@($excluded | Where-Object { $file.FullName.StartsWith($_, [System.StringComparison]::OrdinalIgnoreCase) }).Count -gt 0) { continue }
            $found.Add($file.FullName)
        }
    }
    return [string[]]@($found | Sort-Object)
}

<#
.SYNOPSIS
    Counts every layer in the working tree.

.PARAMETER Repo
    Repository root.

.OUTPUT
    [ordered] map layer -> [pscustomobject] with Layer, Label, Lines, Files.
#>
function Get-LineCountLayers {
    param([Parameter(Mandatory)] [string]$Repo)

    $counts = [ordered]@{}
    foreach ($layer in $script:LineCountLayers.Keys) {
        $files = Get-LineCountLayerFiles -Repo $Repo -Layer $layer
        $lines = 0
        foreach ($file in $files) { $lines += Get-LineCountOfFile -Path $file }
        $counts[$layer] = [pscustomobject]@{
            Layer = $layer
            Label = $script:LineCountLayers[$layer].Label
            Lines = $lines
            Files = $files.Count
        }
    }
    return $counts
}

<#
.SYNOPSIS
    Reads and validates the baseline counts the trims started from.

.PARAMETER Path
    Path to the baseline record.

.NOTES
    A record that lost a layer cannot state what the ratio replaced, so it is a named failure
    rather than a silently partial comparison.
#>
function Get-LineCountBaseline {
    param([Parameter(Mandatory)] [string]$Path)

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Line-count baseline not found: $Path" }
    $record = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($layer in $script:LineCountLayers.Keys) {
        $value = $record.layers.$layer
        if ($null -eq $value) { throw "Line-count baseline $Path has no '$layer' layer." }
    }
    if ([string]::IsNullOrWhiteSpace([string]$record.measured_at)) { throw "Line-count baseline $Path names no commit in 'measured_at'." }
    return $record
}

<#
.SYNOPSIS
    Current counts, the ratio, and the baseline they replaced.

.PARAMETER Repo
    Repository root.

.PARAMETER BaselinePath
    Path to the baseline record.

.OUTPUT
    [pscustomobject] with Layers, VerificationLines, Ratio, Baseline (record plus its
    verification, ratio and the delta to the current run).
#>
function Get-LineCountSummary {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] [string]$BaselinePath
    )

    $layers = Get-LineCountLayers -Repo $Repo
    if ($layers.product.Lines -le 0) {
        throw "Line count: '$($layers.product.Label)' matched no files under $Repo, so the ratio has no meaning."
    }
    $baseline = Get-LineCountBaseline -Path $BaselinePath

    $verification = $layers.seam.Lines + $layers.smokeAndVerdicts.Lines
    $baselineVerification = [int]$baseline.layers.seam + [int]$baseline.layers.smokeAndVerdicts
    $baselineProduct = [int]$baseline.layers.product
    return [pscustomobject]@{
        Layers                = $layers
        ProductLines          = $layers.product.Lines
        VerificationLines     = $verification
        Ratio                 = $verification / $layers.product.Lines
        SeamLines             = $layers.seam.Lines
        SeamRatio             = $layers.seam.Lines / $layers.product.Lines
        BaselineCommit        = [string]$baseline.measured_at
        BaselineMeasuredOn    = [string]$baseline.measured_on
        BaselineProduct       = $baselineProduct
        BaselineVerification  = $baselineVerification
        BaselineRatio         = $baselineVerification / $baselineProduct
        BaselineSeamLines     = [int]$baseline.layers.seam
        BaselineSeamRatio     = [int]$baseline.layers.seam / $baselineProduct
        ReductionLines        = $baselineVerification - $verification
        SeamReductionLines    = [int]$baseline.layers.seam - $layers.seam.Lines
    }
}

<#
.SYNOPSIS
    Prints the four counts, the ratio, and the baseline it replaced. Never fails on the ratio.

.PARAMETER Repo
    Repository root.

.PARAMETER BaselinePath
    Path to the baseline record.
#>
function Write-LineCountReport {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] [string]$BaselinePath
    )

    $summary = Get-LineCountSummary -Repo $Repo -BaselinePath $BaselinePath
    $invariant = [System.Globalization.CultureInfo]::InvariantCulture
    foreach ($layer in $summary.Layers.Values) {
        Write-Host ('  {0,-62} {1,8} lines  {2,4} files' -f $layer.Label, $layer.Lines.ToString('N0', $invariant), $layer.Files)
    }
    Write-Host ('  Verification {0} / product {1} = {2}x   baseline {3} ({4}): {5} = {6}x, {7} lines, {8} ratio' -f `
            $summary.VerificationLines.ToString('N0', $invariant), $summary.ProductLines.ToString('N0', $invariant),
            $summary.Ratio.ToString('F2', $invariant),
            $summary.BaselineCommit, $summary.BaselineMeasuredOn,
            $summary.BaselineVerification.ToString('N0', $invariant),
            $summary.BaselineRatio.ToString('F2', $invariant),
            (-$summary.ReductionLines).ToString('+#,0;-#,0;0', $invariant),
            (-($summary.BaselineRatio - $summary.Ratio)).ToString('+0.00;-0.00;0.00', $invariant))
    Write-Host ('  Seam tests alone {0} / {1} = {2}x   baseline {3}x ({4} lines), {5} lines' -f `
            $summary.SeamLines.ToString('N0', $invariant), $summary.ProductLines.ToString('N0', $invariant),
            $summary.SeamRatio.ToString('F2', $invariant),
            $summary.BaselineSeamRatio.ToString('F2', $invariant),
            $summary.BaselineSeamLines.ToString('N0', $invariant),
            (-$summary.SeamReductionLines).ToString('+#,0;-#,0;0', $invariant))
    Write-Host '  Reported, never gated: a ratio is not a check, so no value here fails the run.'
}

<#
.SYNOPSIS
    Proves the report refuses a ratio it cannot state and a baseline that lost a layer.

.PARAMETER TempDir
    Scratch directory for the probe tree; created when missing.
#>
function Invoke-LineCountSelfTest {
    param([string]$TempDir)
    if ([string]::IsNullOrWhiteSpace($TempDir)) { throw 'Line count self-test: -TempDir is required.' }
    New-Item -ItemType Directory -Force -Path $TempDir | Out-Null
    $baseline = Join-Path $TempDir 'baseline.json'
    $empty = Join-Path $TempDir 'empty'
    New-Item -ItemType Directory -Force -Path $empty | Out-Null
    Set-Content -LiteralPath $baseline -Value '{"measured_at":"probe","measured_on":"probe","layers":{"product":1,"seam":1,"smokeAndVerdicts":1,"tooling":1}}' -Encoding UTF8

    # A layer that matches nothing makes the ratio a division by an empty product: refuse it.
    $emptyFailure = ''
    try { Get-LineCountSummary -Repo $empty -BaselinePath $baseline | Out-Null } catch { $emptyFailure = [string]$_.Exception.Message }
    if ($emptyFailure -notlike '*no files*') { throw "Line count self-test: an empty product layer did not fail by name: '$emptyFailure'" }

    # A baseline missing a layer cannot state what the ratio replaced.
    $partial = Join-Path $TempDir 'partial.json'
    Set-Content -LiteralPath $partial -Value '{"measured_at":"probe","measured_on":"probe","layers":{"product":1}}' -Encoding UTF8
    $partialFailure = ''
    try { Get-LineCountBaseline -Path $partial } catch { $partialFailure = [string]$_.Exception.Message }
    if ($partialFailure -notlike '*no ''seam'' layer*') { throw "Line count self-test: a baseline without a layer did not fail by name: '$partialFailure'" }

    # A ratio far above any budget is reported and the run still succeeds: the number is never a gate.
    $overBudget = Join-Path $TempDir 'over-budget'
    New-Item -ItemType Directory -Force -Path (Join-Path $overBudget 'src') | Out-Null
    New-Item -ItemType Directory -Force -Path (Join-Path $overBudget 'tests') | Out-Null
    Set-Content -LiteralPath (Join-Path $overBudget 'src/Product.cs') -Value ('x' + [Environment]::NewLine) -Encoding UTF8
    Set-Content -LiteralPath (Join-Path $overBudget 'tests/Proof.cs') -Value ((1..10 | ForEach-Object { 'x' }) -join [Environment]::NewLine) -Encoding UTF8
    $overBudgetSummary = Get-LineCountSummary -Repo $overBudget -BaselinePath $baseline
    if ($overBudgetSummary.Ratio -lt 2) { throw "Line count self-test: the probe tree did not produce a ratio above 2x: $($overBudgetSummary.Ratio)" }
    Write-LineCountReport -Repo $overBudget -BaselinePath $baseline

    Write-Host 'Line count self-test passed: an empty product layer and a baseline that lost a layer are refused by name, and a ratio far above any budget is reported without failing the run.'
}
