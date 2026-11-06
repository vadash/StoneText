<#
.SYNOPSIS
    Retired verify-only comparisons, kept as a load stub.

.DESCRIPTION
    Loaded by build/bundle/BundleManifest.ps1 after Write.ps1 and ahead of Assertions.ps1. The
    per-section record-versus-disk comparisons used to live here; the fast verifier in
    Assertions.ps1 now derives every set from the one disk index and hashes only new,
    size-changed, or mtime-changed files. This file keeps no verify-path code: it exists only so
    the part list keeps loading.
#>
