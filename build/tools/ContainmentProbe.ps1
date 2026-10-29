<#
.SYNOPSIS
    Bounded, read-only capture of the global machine state a contained build must not touch, and
    the comparator that names every difference between two captures.

.DESCRIPTION
    Ticket 27 (spec 15.5 and 16). The containment claim is not "the build only tried to write
    under .work" but "here is the machine state before, here it is after, and nothing moved".
    Get-ContainmentState takes that snapshot and Compare-ContainmentState names every
    difference, so the proof is an argument about observed state rather than about intent.

    Every probe here is READ-ONLY and cheap. Registry keys are opened with the read-only
    OpenSubKey overload, values are read with DoNotExpandEnvironmentNames so a REG_EXPAND_SZ
    value hashes the stored bytes instead of a string that depends on the calling process's
    environment, and nothing outside .work/ is ever written. The two things a snapshot cannot
    do read-only are recorded as such: uninstall inventory (names only, no error-suppression
    games) and directory timestamps (read, never used as the sole evidence of a write).

    The areas captured, each a fixed and bounded sample:
      path             the USER and MACHINE Path registry values and the child-visible
                       $env:PATH, each as value plus SHA-256
      environment      the machine-wide tool variables a build could set (PYTHONPATH,
                       PYTHONHOME, HF_HOME, HF_HUB_CACHE, TRANSFORMERS_CACHE, UV_CACHE_DIR,
                       PIP_CACHE_DIR, NUGET_PACKAGES, DOTNET_CLI_HOME) in the user registry
                       environment, the machine registry environment, and this process
      registry         the value records above with each key's last-write stamp, plus the
                       user and machine Uninstall subkey name sets (a new global install shows
                       up as a new subkey)
      tools            where this machine resolves python, python3, py, ffmpeg, ffprobe,
                       dotnet and pip, via Get-Command rather than a where.exe child
      globalRoots      the fixed package-manager and toolchain roots (pip, Programs\Python,
                       APPDATA\Python, .nuget\packages, .dotnet, .cache, .python,
                       LOCALAPPDATA\Microsoft\dotnet, Program Files\dotnet, ProgramData\
                       chocolatey) with exists/entryCount/lastWriteUtc
      appData          the sorted immediate child DIRECTORY names of %LOCALAPPDATA% and
                       %APPDATA%, the visible trace of a tool that wrote outside the workspace
      tempExecutables  top-level *.exe/*.dll names per deduplicated temp root

    HONEST LIMITS. This is a bounded sample of the global locations a build tool would
    plausibly write, compared before and after. It is NOT a syscall audit, NOT a filesystem
    filter driver, and NOT a Process Monitor trace: a write to an arbitrary unprobed path,
    to a registry key outside the two environment keys and the two Uninstall inventories, or
    to a subkey of an uninstall entry, would not appear here. The temp scan is top level only
    because a recursive walk of a real user temp directory is unbounded, and it covers the temp
    roots THIS probe process sees: build/tools/Invoke-ContainmentProbe.ps1 Initializes the harness
    before the first capture, so [System.IO.Path]::GetTempPath() and $env:TEMP both resolve into
    .work/scratch/tmp/containment and this area proves the contained temp stayed clean. It
    therefore does NOT observe the real per-user temp folder: a leak straight into the user's own
    %TEMP% is outside this sample, deliberately, because the process-wide redirection is what
    keeps the probe from comparing a directory other applications rewrite while the build runs
    and calling their churn a containment failure. Directory and key last-write stamps are
    recorded as context, never as the sole evidence of a change: a read can bump nothing but a
    directory's own timestamp is not a write by this build. The uninstall inventories are read
    through this process's registry view, so a 32-bit install that lands only in the WOW6432Node
    view is outside the sample.

    AllowedRoots is accepted and recorded by the comparator but NEVER suppresses a
    difference. The contract being proved is that nothing outside .work/ changes; a
    suppression list would let the probe excuse exactly the state change it exists to catch,
    so the list is evidence of intent only.

    Invoke-ContainmentProbeSelfTest proves the comparator against synthetic records, so the
    comparison rules cannot rot into prose.

    The parts live in build/containment and are listed below in load order. This file is the
    unit callers dot-source; nothing outside it needs to know the parts exist.
#>

# The part-list validator lives with the harness, which every caller loads first. A bare
# dot-source of this file (a load check) has not, so load it here too: it defines functions only,
# and loading it twice changes nothing.
if (-not (Get-Command Get-BuildPartPath -ErrorAction SilentlyContinue)) {
    . (Join-Path $PSScriptRoot '../core/BuildParts.ps1')
}

foreach ($part in (Get-BuildPartPath -Directory (Join-Path $PSScriptRoot '../containment') -Name @(
            'Config.ps1',
            'Capture.ps1',
            'Compare.ps1',
            'CompareAreas.ps1',
            'SelfTest.ps1'
        ))) { . $part }

# Config.ps1       the schema version, the environment keys, the uninstall inventories, the tool
#                  variables and commands, the area list, the record hash, and the read-only
#                  registry helpers (including the lazily compiled last-write P/Invoke)
# Capture.ps1      the seven capture sections and Get-ContainmentState
# Compare.ps1      record-shape helpers and the path, environment and registry areas
# CompareAreas.ps1 the tools, globalRoots, appData and temp areas, and Compare-ContainmentState
# SelfTest.ps1     the synthetic capture, the rejection assertion, and Invoke-ContainmentProbeSelfTest
