---
status: accepted
date: 2026-10-27
---

# One pinned formatter and linter per language, run offline from the work root

C# is formatted by `dotnet format` with the SDK's built-in analyzers at `AnalysisMode = Minimum`, and PowerShell by PSScriptAnalyzer 1.25.0's `Invoke-Formatter` and `Invoke-ScriptAnalyzer`, fetched once from the PowerShell Gallery into `.work/cache/vendor/pssa` against a pinned SHA-256. Both run from `build/Invoke-Checks.ps1 -Mode Verify` and from a `core.hooksPath` pre-commit gate.

The alternatives each cost more than they buy. CSharpier formats C# well but cannot apply analyzer fixes and is a second layout authority that disagrees with `dotnet format` on the files both touch. StyleCop.Analyzers and Roslynator add rules Microsoft's SDK already ships, so a hit becomes a decision about which analyzer to obey. For PowerShell, PSScriptAnalyzer is the only maintained option — Microsoft ships it, VS Code's extension is a wrapper around it — so the real choice was the settings file, not the tool. EditorConfig alone cannot express the PowerShell layout rules that matter here.

Two consequences worth keeping. `Minimum`, not `Recommended`: `Recommended` is 594 `CA1707` hits in this solution, all the underscored test-name convention, and switching that rule off per file would hide the same signal in product code. And the hook reads staged *index blobs* through `git checkout-index`, never the working tree, so a partially staged file commits only what the formatter was given and a developer's unstaged half is never rewritten.
