<#
.SYNOPSIS
    Stages the pinned Phonon runtime components: each component's executables, quantized model
    directory, and voice catalog with its tensors.

.DESCRIPTION
    The portable bundle carries its own speech provider runtime: no PATH lookup, no user install,
    no first-launch download. This module owns the one pin (build/phonon-manifest.json), the
    cached archives under .work/cache/downloads, the vendor tree under .work/cache/vendor/<id>,
    and the exact-path staging into each component's path under <bundle>/runtime.

    The pin is a list of components; each component is a whole staged folder owning its tools,
    libraries, model set and voice catalog. The staged shape of one component is the contract the
    bundle carries:

      <staged_path>/<tool name>
      <staged_path>/<library name>
      <staged_path>/model/<pinned model files>
      <staged_path>/<catalog name>
      <staged_path>/voices/<voice_id>.safetensors

    Each component's staged_path is whole and independent: the CPU runtime stages at
    runtime/phonon and the CUDA runtime at runtime/phonon-cuda, as siblings.

    The upstream catalog lists every voice the provider publishes; the shipped catalog keeps only
    the pinned voices, in source order. A catalog line keeps the upstream
    'voices/<voice_id>.safetensors' filename, which consumers resolve against the catalog's own
    directory.

    Install-PhononUnit fills the vendor tree; Copy-PhononTree hard-links it at the pinned staged
    path in the assembled bundle. Both read the same pin, so a component added there is installed
    and staged rather than silently skipped. Nothing here downloads at product run time.

    The parts live in build/bundle/phonon and are listed below in load order. This file is the unit
    callers dot-source; nothing outside it needs to know the parts exist.
#>

foreach ($part in @('Pin.ps1', 'Install.ps1')) {
    . (Join-Path (Join-Path $PSScriptRoot 'phonon') $part)
}

# Pin.ps1       Get-PhononPin, the raw pin loader
# Install.ps1   the asset URL rule, the GitHub release resolution, the downloads through
#               Get-BuildDownload, the catalog derivation, Install-PhononUnit over one vendor
#               root per component, and Copy-PhononTree to the pinned staged path
