<#
.SYNOPSIS
    One spec-driven assembly rail for the worker runtimes.

.DESCRIPTION
    The rail owns every assembly step, in one place, for every worker runtime. Runtime
    differences live as data in build/WorkerRuntimes.ps1; this file contains no runtime name
    and never branches on one.

    Get-WorkerRuntimePlan is pure: it expands spec templates from the bundle context and the
    pin table, and returns the ordered step records without touching the file system or
    starting a child. Invoke-WorkerRuntimeAssembly executes that plan.

    Placeholders in spec strings: {{Name}} reads a context key, {{Pin:file.whl}} reads the
    pinned SHA-256 of that download. The rail adds {{Vendor}} itself, resolved from the spec's
    VendorDir template, so every later step names the same tree.

    Invoke-WorkerRuntimeRailSelfTest plans every shipped spec and requires exactly one
    bytecode-free compile step, refuses a compile script that leaks __pycache__ or half of the
    suppression contract, and proves the resolve guard re-resolves an incomplete vendor tree.

    The bodies live in build/rail/ and load in dependency order; each part is dot-sourced here
    so its functions land in this session, and no part emits anything at load.
#>
. (Join-Path $PSScriptRoot 'WorkerRuntimes.ps1')

# The parts are listed through the one build loader. It is loaded on demand because this
# file may be dot-sourced ahead of build/BuildParts.ps1.
if (-not (Get-Command Get-BuildPartPath -ErrorAction SilentlyContinue)) {
    . (Join-Path $PSScriptRoot 'BuildParts.ps1')
}

foreach ($part in (Get-BuildPartPath -Directory (Join-Path $PSScriptRoot 'rail') -Name @(
            'Templates.ps1',
            'Constraints.ps1',
            'Plan.ps1',
            'Assembly.ps1',
            'ManifestPins.ps1',
            'CompilePurity.ps1',
            'SelfTest.ps1'
        ))) { . $part }

# Templates.ps1     Expand-WorkerRuntimeTemplate, Expand-WorkerRuntimeList
# Constraints.ps1   Test-WorkerRuntimeConstraintsSatisfied
# Plan.ps1          Get-WorkerRuntimePlan
# Assembly.ps1      Invoke-WorkerRuntimeAssembly
# ManifestPins.ps1  Add-WorkerManifestPin, Add-WorkerRuntimeManifestPins
# CompilePurity.ps1 Assert-WorkerRuntimeCompilePurity
# SelfTest.ps1      Invoke-WorkerRuntimeRailSelfTest
