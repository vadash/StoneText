<#
.SYNOPSIS
    Records the assembled portable bundle and re-verifies it from the release's own files.

.DESCRIPTION
    The worker manifest pins what the bundle pipeline PRODUCED; this manifest records what the
    published folder actually CONTAINS once staging and the runtime proofs have run: the app
    binaries, the .NET host files that prove the runtime patch, both Python interpreters with
    their native DLLs, every vendored distribution's RECORD, the owned patch targets, the model
    checkpoints, tokenizer snapshots, the spaCy pipeline, the FFmpeg pair, every staged Phonon
    component with its own tools, model and voice catalog, and the tree totals.

    Every number here is computed by hashing the release's own files, never re-copied from the
    worker manifest: a staging step that landed the wrong bytes must be visible in this record,
    not laundered through a pin. Assert-BundleManifest then verifies from one disk enumeration
    plus the mtime sidecar, hashing only new, size-changed, or mtime-changed files, and names
    the concrete path that disagreed.

    The layout section is the spec's 15.2 bundle table recorded as its own evidence: every
    required element with the kind it must have, the forbidden-element scan (machine state,
    ffplay, development-virtualenv markers, undeclared .pth files), the config.json data_root
    contract, and each interpreter's canonical ._pth lines. Assert-BundleManifest derives the
    same table from the one disk index, so a release that is missing an element - or carries one
    of the wrong kind - fails by name instead of only as a byte-count drift in some other section.

    The one thing a manifest cannot record is itself, so the manifest file is excluded from the
    bundle totals on both the write and the verify side.

    Invoke-BundleManifestSelfTest proves the acceptance and one named rejection per defect class
    the verifier owns, against a synthetic release, so the checks cannot rot into prose. It also
    proves the fast path: one enumeration and zero hashes on a no-change verify, named refusals
    for size-changed, mtime-changed, and new files, and a silent pass for a same-length swap with
    a preserved mtime.

    The parts live in build/bundle/manifest and are listed below in load order. This file is the unit
    callers dot-source; nothing outside it needs to know the parts exist.
#>

# The part-list validator lives with the harness, which every caller loads first. A bare
# dot-source of this file (a load check) has not, so load it here too: it defines functions only,
# and loading it twice changes nothing.
if (-not (Get-Command Get-BuildPartPath -ErrorAction SilentlyContinue)) {
    . (Join-Path $PSScriptRoot '../core/BuildParts.ps1')
}

# The one RECORD rule is shared with the staged worker bundle, and a bare load check has not
# loaded that module.
if (-not (Get-Command Test-PackageRecordTree -ErrorAction SilentlyContinue)) {
    . (Join-Path $PSScriptRoot 'PackageRecord.ps1')
}

# The staging bytecode scan is proven by the self-test below, and a bare load check has not
# loaded the module that defines it.
if (-not (Get-Command Assert-WorkerBundleBytecodeFree -ErrorAction SilentlyContinue)) {
    . (Join-Path $PSScriptRoot 'WorkerBundle.ps1')
}

# The SDK range rule is shared with the checks gate, and a bare load check has not loaded it.
if (-not (Get-Command Test-BuildSdkVersion -ErrorAction SilentlyContinue)) {
    . (Join-Path $PSScriptRoot '../core/SdkPolicy.ps1')
}

foreach ($part in (Get-BuildPartPath -Directory (Join-Path $PSScriptRoot 'manifest') -Name @(
            'Index.ps1',
            'Sections.ps1',
            'Models.ps1',
            'Release.ps1',
            'Layout.ps1',
            'Write.ps1',
            'Comparisons.ps1',
            'VerifyHelpers.ps1',
            'VerifySections.ps1',
            'Assertions.ps1',
            'SelfTest.ps1'
        ))) { . $part }

# Index.ps1        the schema constants and the path, hash, file-index and set helpers every
#                  other part calls
# Sections.ps1     the host, app, SDK, runtime-pin, interpreter, package and patch records
# Models.ps1       the BookNLP checkpoints, the Hugging Face snapshots, the spaCy pipeline, and
#                  Get-BundleModelsSection
# Release.ps1      the FFmpeg pair, the Phonon components and the tree totals
# Layout.ps1       the spec 15.2 required table, the canonical ._pth contract, the one release
#                  walk behind every forbidden-element rule, and the config.json record
# Write.ps1        New-BundleManifest and Write-BundleManifest
# Comparisons.ps1  retired verify-only comparisons, kept as a load stub; the fast verifier owns
#                  every check
# VerifyHelpers.ps1 the fast verifier record map, the mtime rule and the index helpers
# VerifySections.ps1 Assert-BundleVerifyLayout and Assert-BundleVerifyModels, the layout and
#                  model section checks Assert-BundleManifest calls
# Assertions.ps1   Assert-BundleManifest, the one-pass size-plus-mtime verifier entry
# SelfTest.ps1     Invoke-BundleManifestSelfTest, its fixture RECORD lines, and the fast-path proofs
