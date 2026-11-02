# One pinned formatter and linter per language, run offline from the work root

C# is formatted by `dotnet format` with the SDK's built-in analyzers at `AnalysisMode = Minimum`; PowerShell by PSScriptAnalyzer 1.25.0's `Invoke-Formatter` and `Invoke-ScriptAnalyzer`, fetched once from the PowerShell Gallery into `.work/cache/vendor/pssa` against a pinned SHA-256. Both run from `build/Invoke-Checks.ps1 -Mode Verify` and from a `core.hooksPath` pre-commit gate.

CSharpier cannot apply analyzer fixes and would be a second layout authority that disagrees with `dotnet format` on the files both touch; StyleCop.Analyzers and Roslynator add rules the SDK already ships, so every hit becomes a decision about which analyzer to obey; EditorConfig alone cannot express the PowerShell layout rules that matter here. PSScriptAnalyzer is the only maintained PowerShell option, so the real choice there was the settings file, not the tool.

`Minimum`, not `Recommended`: `Recommended` is 594 `CA1707` hits in this solution, all the underscored test-name convention, and switching that rule off per file would hide the same signal in product code. The hook reads staged index blobs through `git checkout-index`, never the working tree, so a partially staged file commits only what the formatter was given and a developer's unstaged half is never rewritten.
