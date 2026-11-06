# One formatter per language, chosen for analyzer fixes

Superseded in part by [ADR-0060](0060-build-is-three-scripts-that-trust-the-cache.md): the PowerShell formatter, its linter, and the pre-commit gate are deleted. C# is still formatted by `dotnet format`, now a developer command rather than a build gate.

C# is formatted by `dotnet format` with the SDK's built-in analyzers at `AnalysisMode = Minimum`. CSharpier cannot apply analyzer fixes and would be a second layout authority that disagrees with `dotnet format` on the files both touch; StyleCop.Analyzers and Roslynator add rules the SDK already ships, so every hit becomes a decision about which analyzer to obey.

`Minimum`, not `Recommended`: `Recommended` is 594 `CA1707` hits in this solution, all the underscored test-name convention, and switching that rule off per file would hide the same signal in product code.
