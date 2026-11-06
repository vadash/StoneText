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
    flat: ptts.exe and the CUDA runtime DLLs the executable loads. The DLLs are listed beside the
    tools and never executed, because only tools[] answers --version. The model section is cloned
    from the cpu component with the safetensors weights in place of the quantized gguf, and the
    catalog is copied verbatim. The pin carries names only: no hash and no byte count.

    The parts live in build/phonon-cuda and are listed below in load order. This file is the unit
    callers dot-source; nothing outside it needs to know the parts exist.
#>

# The append reads the cpu component through Get-PhononPin, the one pin loader, so the bundle
# module is a dependency rather than a convenience: a bare load check has not loaded it.
if (-not (Get-Command Get-PhononPin -ErrorAction SilentlyContinue)) {
    . (Join-Path $PSScriptRoot '../bundle/PhononBundle.ps1')
}

foreach ($part in @('Pin.ps1', 'SelfTest.ps1')) {
    . (Join-Path $PSScriptRoot $part)
}

# Pin.ps1       New-PhononCudaComponent, Get-PhononArchiveRecords, and
#               Add-PhononCudaComponent, with their record and refusal rules
# SelfTest.ps1  Invoke-PhononCudaPinSelfTest, the synthetic proof that a composed component
#               loads and every refusal names its defect
