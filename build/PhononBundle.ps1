<#
.SYNOPSIS
    Stages the pinned Phonon runtime: the ptts executable, the quantized model directory, and the
    25-voice English catalog with its tensors.

.DESCRIPTION
    The portable bundle carries its own speech provider runtime: no PATH lookup, no user install,
    no first-launch download. This module owns the one pin (build/phonon-manifest.json), the
    cached archives under .work/cache/downloads, the verified vendor tree under
    .work/cache/vendor/phonon, and the exact-path staging into <release>/runtime/phonon.

    The staged shape is the contract the bundle manifest records:

      runtime/phonon/ptts.exe
      runtime/phonon/model/<pinned model files>
      runtime/phonon/voices.jsonl
      runtime/phonon/voices/<voice_id>.safetensors

    The upstream catalog lists every voice the provider publishes; the shipped catalog keeps only
    the pinned voices, in source order, so its byte count and hash are pin values too. A catalog
    line keeps the upstream 'voices/<voice_id>.safetensors' filename, which consumers resolve
    against the catalog's own directory.

    Every pin is verified twice: when the asset lands in the cache, and again at the exact
    production path once staged. The staged tool is executed once to prove the reported version.
    Nothing here downloads at product run time; Assert-PhononStage re-verifies from disk alone.

    The parts live in build/phonon and are listed below in load order. This file is the unit
    callers dot-source; nothing outside it needs to know the parts exist.
#>

# The part-list validator lives with the harness, which every caller loads first. A bare
# dot-source of this file (a load check) has not, so load it here too: it defines functions only,
# and loading it twice changes nothing.
if (-not (Get-Command Get-BuildPartPath -ErrorAction SilentlyContinue)) {
    . (Join-Path $PSScriptRoot 'BuildParts.ps1')
}

foreach ($part in (Get-BuildPartPath -Directory (Join-Path $PSScriptRoot 'phonon') -Name @(
            'Pin.ps1',
            'Install.ps1',
            'Verify.ps1',
            'SelfTest.ps1'
        ))) { . $part }

# Pin.ps1       Get-PhononPin and the field, hash, byte-count and repository validators it calls
# Install.ps1   the asset URL rule, the verified download, the catalog derivation, and
#               Install-PhononBundle over the vendor tree
# Verify.ps1    Assert-PhononCatalog, the version-line and tool-run proofs, the no-network
#               Assert-PhononStage, and Publish-PhononStage
# SelfTest.ps1  the fixture release and manifest, with one named refusal per defect class
