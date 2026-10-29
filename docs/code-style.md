# Code style

Four rules are enforced by tooling, not by taste. Three come from a failure that cost real debugging time; the reasoning is in [history.md](history.md).

- **No `//` comment inside a multi-line expression-bodied member, argument list, or collection/tuple literal.** `dotnet format --verify-no-changes` reports a phantom `error WHITESPACE` for it ([dotnet/format#1566](https://github.com/dotnet/format/issues/1566)) that no re-indent can fix. Put the rationale above the statement, or fold it into the XML doc comment.
- **LF line endings everywhere, on every platform.** `.gitattributes` pins `text=auto eol=lf`, `.editorconfig` sets `end_of_line = lf`, and the repo config sets `core.autocrlf=false` / `core.eol=lf`. Never convert a file to CRLF to make a check pass: CRLF masks the phantom error above, so a green format gate on a CRLF checkout proves nothing.
- **PowerShell is laid out by `Invoke-Formatter`, not by hand.** The settings live in `build/checks/PSScriptAnalyzerSettings.psd1`: open brace on the same line, four-space indent, `=` aligned inside a hashtable so a record literal reads as a table, and syntax checked against 7.4, the oldest host the tree runs on. `build/checks/Format-PowerShell.ps1` writes it; `-Mode Verify` reports it.
- **A PowerShell file carries no byte-order mark.** Plain UTF-8, so the formatter, the pre-commit hook, and the git index compare the same bytes without special-casing a file. An editor that adds a mark is a formatting change the gate strips, not a silent difference.

Everything else follows the surrounding code. Read the neighbours before adding a convention.

## C# analyzer settings

`Directory.Build.props` sets `AnalysisLevel = latest`, `AnalysisMode = Minimum`, and `TreatWarningsAsErrors = true`. Minimum is a deliberate stop: `Recommended` adds 594 `CA1707` hits in this solution, every one of them the underscored test-name convention, and switching the rule off per file would hide the same signal from the product code. The warnings Recommended adds beyond Minimum are triaged in the props file instead of being silenced by rule.

## Size, not style

`build/checks/SourceSize.ps1` warns past 500 lines and fails past the language's error threshold, counting `.cs` and PowerShell files. The warning is printed, never enforced: a long file is a review prompt, not a defect.

| Extension | Warn | Error |
| --- | --- | --- |
| `.ps1` | 500 | 500 |
| `.cs` | 500 | 1000 |

500 is the target for both, not a suggestion: a PowerShell file has no excuse, and a C# file is split at 500 unless the split would invent a seam. 1000 is the C# backstop because the split of a large C# type is a design decision — a `partial` part, an extracted type whose constructor must now thread state, or a helper that must stay private — and a file that reaches 1000 is evidence the seam has not been found.

**A part that crosses 500 splits again.** The threshold applies to the file, not to the original unit, so moving lines into `Thing.Part.cs` is only a split if the part fits. No numeric ceiling beyond the error threshold: the parts are named for what they do, and a part that needs a second part is the sign of a wrong cut, not a bigger budget.

## Where each gate runs

| Gate | `-Mode Verify` | pre-commit |
| --- | --- | --- |
| `dotnet format --verify-no-changes` | yes | no |
| `Invoke-Formatter` check | yes | writes and re-stages |
| `Invoke-ScriptAnalyzer` | yes | yes, on the staged files |
| source size | yes | yes, on the staged files |

A clone that never runs `build/tools/Set-GitHooks.ps1` has no hook; Verify enforces the same rules, so a missing hook costs a round trip, not a bad commit.
