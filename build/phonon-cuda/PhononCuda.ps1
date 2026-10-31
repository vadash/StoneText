<#
.SYNOPSIS
    Composes and records the CUDA Phonon component this repository builds.

.DESCRIPTION
    build/bundle/phonon stages whatever components build/phonon-manifest.json lists, but the
    upstream project publishes no CUDA build, so this repository builds one itself:
    .github/workflows/phonon-cuda.yml compiles it against a pinned toolkit, publishes one
    immutable archive under a -rN tag, and then runs this module's entry point to record it.
    Nothing here builds or downloads; the workflow owns that, and the pin records what it proved.

    A cuda component is staged beside the cpu component at runtime/phonon-cuda. Its archive is
    flat: ptts.exe and the CUDA runtime DLLs the executable loads. The DLLs are copied beside the
    tools, hashed and verified like them, and never executed, because only tools[] answers
    --version. The model section is cloned from the cpu component with the safetensors weights in
    place of the quantized gguf, and the catalog is copied verbatim.

    The parts live in build/phonon-cuda and are listed below in load order. This file is the unit
    callers dot-source; nothing outside it needs to know the parts exist.
#>

# The part-list validator lives with the harness, which every caller loads first. A bare
# dot-source of this file (a load check) has not, so load it here too: it defines functions only,
# and loading it twice changes nothing.
if (-not (Get-Command Get-BuildPartPath -ErrorAction SilentlyContinue)) {
    . (Join-Path $PSScriptRoot '../core/BuildParts.ps1')
}

# The append re-validates through Get-PhononPin, the one pin validator, and the composer's
# caller reads the cpu component through it, so the module is a dependency rather than a
# convenience: a bare load check has not loaded the Phonon bundle.
if (-not (Get-Command Get-PhononPin -ErrorAction SilentlyContinue)) {
    . (Join-Path $PSScriptRoot '../bundle/PhononBundle.ps1')
}

# This directory also holds the loader itself and the workflow's entry point, so the list names
# them: a file the list omits is a load-order mistake, never an exemption. Neither is dot-sourced
# here, because the loader is the caller's file and the entry point runs only when invoked.
foreach ($part in (Get-BuildPartPath -Directory $PSScriptRoot -Name @(
            'Pin.ps1',
            'SelfTest.ps1',
            'New-PhononCudaPin.ps1',
            'PhononCuda.ps1'
        ))) {
    if ([System.IO.Path]::GetFileName($part) -in @('New-PhononCudaPin.ps1', 'PhononCuda.ps1')) { continue }
    . $part
}

# Pin.ps1               New-PhononCudaComponent, Get-PhononArchiveRecords, and
#                       Add-PhononCudaComponent, with their record and refusal rules
# SelfTest.ps1          Invoke-PhononCudaPinSelfTest, the synthetic proof that a composed
#                       component validates and every refusal names its defect
# New-PhononCudaPin.ps1 the workflow's entry point: expands the built zip, hashes it, composes
#                       the component, writes it into the pin, and prints the component JSON
