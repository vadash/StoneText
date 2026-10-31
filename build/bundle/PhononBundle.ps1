<#
.SYNOPSIS
    Stages the pinned Phonon runtime components: each component's executables, quantized model
    directory, and voice catalog with its tensors.

.DESCRIPTION
    The portable bundle carries its own speech provider runtime: no PATH lookup, no user install,
    no first-launch download. This module owns the one pin (build/phonon-manifest.json), the
    cached archives under .work/cache/downloads, the verified vendor tree under
    .work/cache/vendor/<component id>, and the exact-path staging into each component's path under
    <release>/runtime.

    The pin is a list of components; each component is a whole staged folder owning its tools,
    libraries, model set and voice catalog. The staged shape of one component is the contract the
    bundle manifest records:

      <staged_path>/<tool name>
      <staged_path>/<library name>
      <staged_path>/model/<pinned model files>
      <staged_path>/<catalog name>
      <staged_path>/voices/<voice_id>.safetensors

    Each component's staged_path is whole and independent: the CPU runtime stages at
    runtime/phonon and the CUDA runtime at runtime/phonon-cuda, as siblings. The stage verifier
    alone tolerates a strictly nested staged path, by skipping the files under it, so nesting is
    a verifier tolerance and never a pinned layout.

    The upstream catalog lists every voice the provider publishes; the shipped catalog keeps only
    the pinned voices, in source order, so its byte count and hash are pin values too. A catalog
    line keeps the upstream 'voices/<voice_id>.safetensors' filename, which consumers resolve
    against the catalog's own directory.

    Every pin is verified twice: when the asset lands in the cache, and again at the exact
    production path once staged. Every staged tool is executed once to prove the reported version.
    Nothing here downloads at product run time; Assert-PhononStage re-verifies from disk alone.

    The parts live in build/bundle/phonon and are listed below in load order. This file is the unit
    callers dot-source; nothing outside it needs to know the parts exist.
#>

# The part-list validator lives with the harness, which every caller loads first. A bare
# dot-source of this file (a load check) has not, so load it here too: it defines functions only,
# and loading it twice changes nothing.
if (-not (Get-Command Get-BuildPartPath -ErrorAction SilentlyContinue)) {
    . (Join-Path $PSScriptRoot '../core/BuildParts.ps1')
}

foreach ($part in (Get-BuildPartPath -Directory (Join-Path $PSScriptRoot 'phonon') -Name @(
            'Pin.ps1',
            'Install.ps1',
            'Verify.ps1',
            'SelfTest.ps1'
        ))) { . $part }

# Pin.ps1       Get-PhononPin and the field, hash, byte-count and repository validators it calls
#               for every component
# Install.ps1   the asset URL rule, the verified download, the catalog derivation, and
#               Install-PhononBundle over one vendor root per component
# Verify.ps1    Assert-PhononCatalog, the version-line and tool-run proofs, the no-network
#               Assert-PhononStage over every component, and Publish-PhononStage
# SelfTest.ps1  the two-component synthetic proof of install, publish, library record, the
#               unpinned-file and missing-library refusals, the tool/library name collision, and
#               nested staging
