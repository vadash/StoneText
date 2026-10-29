---
status: accepted
date: 2026-10-27
---

# Build tooling is dot-sourced parts grouped by role, not modules

A build unit that grows past the 500-line PowerShell limit becomes a parent script that lists its parts and a directory of part files: `build/bundle/manifest/`, `build/containment/`, `build/core/uia/`, `build/bundle/rail/`, `build/core/harness/`, `build/smoke/desktop/`, `build/smoke/fixtures/`, and one directory per split scenario under `build/smoke/flows/`. The loader scripts themselves sit in `build/core/`, `build/bundle/`, `build/checks/`, and `build/tools/`, so `build/` root holds only the entry points: `BuildHarness.ps1`, `Invoke-Build.ps1`, `Invoke-Checks.ps1`, and `Clear-Work.ps1`. `build/core/BuildParts.ps1` is the only loader: `Get-BuildPartPath` validates that every listed part exists and that the directory holds nothing the list omits, then returns the paths for the parent to dot-source. The list is the authority, never a glob.

Modules were the better design in isolation and lost on cost. `.psm1` plus `Export-ModuleMember` would give real encapsulation, but it changes every call site, every self-test, the pre-commit hook's staged-blob staging, and the PSSA gate in one move, and it would have been bundled into the port that had nothing to do with encapsulation. The flat convention is what all 45 files already followed, so a split stays a readability change.

Two rules follow from the choice and are easy to get wrong. Every part is dot-sourced into the caller's session, so a part defines functions and `$script:` state only and must emit nothing at load. And `$PSScriptRoot` inside a part is the part's directory, not the old file's, so a part that needs the old location says `Split-Path -Parent $PSScriptRoot` (or two levels for a file that was already nested).

A scenario record is the one place where the loader alone is not enough. `build/smoke/ScenarioRegistry.ps1` invokes each record with `& $path`, so the scope a record is created in is gone before its `-Prepare`/`-ParentFlow`/`-WorkerFlow` scriptblocks run — a scriptblock does not close over the scope that defined its sibling functions. Each phase therefore dot-sources the one part that holds its body before calling it, and the record still validates the whole part list at load so a missing or unlisted part fails the registry rather than a smoke run. The parts of a scenario live in `build/smoke/flows/<Scenario>/` because the scenarios directory must hold exactly one listed file per record.
