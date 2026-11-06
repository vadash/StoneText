# Build tooling is dot-sourced parts grouped by role, not modules

A build unit that grows past the 500-line PowerShell limit becomes a parent script that lists its parts plus a directory of part files; `build/` root holds only the entry points and the pinned records. The build's own modules are explicit dot-sourced loaders (`WorkerInstall.ps1`, `PhononBundle.ps1`, `FfmpegBundle.ps1`) that list their parts; the smoke lane's fixture and UI Automation parts load through `build/core/BuildParts.ps1`, whose `Get-BuildPartPath` validates that every listed part exists and nothing else does. The list is the authority, not a glob.

Modules were better in isolation and lost on cost. `.psm1` plus `Export-ModuleMember` would give real encapsulation, but it changes every call site in one move; the parts already follow the flat convention, so a split stays a readability change.

Two rules are easy to miss: a part is dot-sourced into the caller's session, so it defines functions and `$script:` state only and must emit nothing at load; and `$PSScriptRoot` inside a part is the part's directory, not the old file's, so a part needing the old location says `Split-Path -Parent $PSScriptRoot`.

A scenario record is the one place where the loader alone is not enough: the registry invokes each record with `& $path`, so the scope a record is created in is gone before its phase scriptblocks run, because a scriptblock does not close over the scope that defined its siblings. Each record that keeps its phases in flow parts therefore declares its name, one load-time `Assert-SmokeFlowParts` call, and its phase calls, so a missing part fails the registry rather than a smoke run.
