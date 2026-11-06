# Code style

Four rules are enforced by tooling, not taste; three come from a failure that cost real debugging time ([history.md](history.md)).

- **No `//` comment inside a multi-line expression-bodied member, argument list, or collection/tuple literal.** `dotnet format --verify-no-changes` reports a phantom `error WHITESPACE` for it ([dotnet/format#1566](https://github.com/dotnet/format/issues/1566)) that no re-indent can fix; put the rationale above the statement or in the XML doc comment.
- **LF line endings everywhere, on every platform.** `.gitattributes` pins `text=auto eol=lf`, `.editorconfig` sets `end_of_line = lf`, and the repo config sets `core.autocrlf=false` / `core.eol=lf`. Never convert a file to CRLF to make a check pass: CRLF masks the phantom error above, so a green format gate on a CRLF checkout proves nothing.
- **PowerShell is laid out by `Invoke-Formatter`, not by hand.** The settings in `build/checks/PSScriptAnalyzerSettings.psd1` put the open brace on the same line, indent four spaces, align `=` inside a hashtable so a record literal reads as a table, and check syntax against 7.4, the oldest host the tree runs on; `build/checks/Format-PowerShell.ps1` writes it and `-Mode Verify` reports it.
- **A PowerShell file carries no byte-order mark.** Plain UTF-8, so the formatter, the pre-commit hook, and the git index compare the same bytes; an editor that adds a mark is a formatting change the gate strips.

Everything else follows the surrounding code: read the neighbours before adding a convention.

## C# analyzer settings

`Directory.Build.props` sets `AnalysisLevel = latest`, `AnalysisMode = Minimum`, and `TreatWarningsAsErrors = true`. Minimum is a deliberate stop: `Recommended` adds 594 `CA1707` hits in this solution, every one the underscored test-name convention, and switching the rule off per file would hide the same signal from the product code. The warnings Recommended adds beyond Minimum are triaged in the props file, not silenced by rule.

## Size, not style

`build/checks/SourceSize.ps1` warns past 750 lines and fails past the language's error threshold, counting `.cs` and PowerShell files; the warning is printed, never enforced, because a long file is a review prompt, not a defect.

| Extension | Warn | Error |
| --- | --- | --- |
| `.ps1` | 750 | 1500 |
| `.cs` | 750 | 1500 |

750 is the target for both: a PowerShell file has no excuse, and a C# file is split at 750 unless the split would invent a seam. 1500 is the C# backstop because splitting a large C# type is a design decision — a `partial` part, an extracted type whose constructor must thread state, or a helper that must stay private — and a file that reaches 1500 is evidence the seam has not been found.

The 750 threshold applies to the file, not the original unit, so moving lines into `Thing.Part.cs` is only a split if the part fits. No numeric ceiling beyond the error threshold: parts are named for what they do, and a part that needs a second part is a wrong cut, not a bigger budget.

## Where each gate runs

| Gate | `-Mode Verify` | pre-commit | pre-push |
| --- | --- | --- | --- |
| `dotnet format --verify-no-changes` | yes | no | no |
| `Invoke-Formatter` check | yes | writes and re-stages | no |
| `Invoke-ScriptAnalyzer` | yes | yes, on the staged files | no |
| source size | yes | yes, on the staged files | no |
| build, then the `Tier!=Slow` tier with `--no-build` | yes | no | yes |

A clone without `build/tools/Set-GitHooks.ps1` has no hook; Verify still enforces every rule. The pre-push hook is the fast lane only, so it never formats, lints, checks source size, or publishes.
