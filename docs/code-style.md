# Code style

Four rules are enforced by tooling, not by taste. Three come from a failure that cost real debugging time; the reasoning is in [history.md](history.md).

- **No `//` comment inside a multi-line expression-bodied member, argument list, or collection/tuple literal.** `dotnet format --verify-no-changes` reports a phantom `error WHITESPACE` for it ([dotnet/format#1566](https://github.com/dotnet/format/issues/1566)) that no re-indent can fix. Put the rationale above the statement, or fold it into the XML doc comment.
- **LF line endings everywhere, on every platform.** `.gitattributes` pins `text=auto eol=lf`, `.editorconfig` sets `end_of_line = lf`, and the repo config sets `core.autocrlf=false` / `core.eol=lf`. Never convert a file to CRLF to make a check pass: CRLF masks the phantom error above, so a green format gate on a CRLF checkout proves nothing.
- **PowerShell is laid out by `Invoke-Formatter`, not by hand.** The settings live in `build/PSScriptAnalyzerSettings.psd1`: open brace on the same line, four-space indent, `=` aligned inside a hashtable so a record literal reads as a table, and syntax checked against 5.1 because the scripts must keep running under Windows PowerShell until the move to 7. `build/Format-PowerShell.ps1` writes it; `-Mode Verify` reports it.
- **A PowerShell file starts with a UTF-8 byte-order mark.** Windows PowerShell 5.1 decodes a BOM-less file with the ANSI code page, so a non-ASCII character inside a string literal breaks the parse. `.editorconfig` sets `charset = utf-8-bom` for `*.ps1`, `*.psm1`, and `*.psd1`, and the formatter writes the mark, so a missing one is an ordinary formatting change.

Everything else follows the surrounding code. Read the neighbours before adding a convention.

## C# analyzer settings

`Directory.Build.props` sets `AnalysisLevel = latest`, `AnalysisMode = Minimum`, and `TreatWarningsAsErrors = true`. Minimum is a deliberate stop: `Recommended` adds 594 `CA1707` hits in this solution, every one of them the underscored test-name convention, and switching the rule off per file would hide the same signal from the product code. The warnings Recommended adds beyond Minimum are triaged in the props file instead of being silenced by rule.

## Size, not style

`build/SourceSize.ps1` warns past 500 lines and fails past 2000, counting `.cs` and PowerShell files. The warning is printed, never enforced: a long file is a review prompt, not a defect. 2000 is enforced because past it a file stops being one readable unit.

## Where each gate runs

| Gate | `-Mode Verify` | pre-commit |
| --- | --- | --- |
| `dotnet format --verify-no-changes` | yes | no |
| `Invoke-Formatter` check | yes | writes and re-stages |
| `Invoke-ScriptAnalyzer` | yes | yes, on the staged files |
| source size | yes | yes, on the staged files |

A clone that never runs `build/Set-GitHooks.ps1` has no hook; Verify enforces the same rules, so a missing hook costs a round trip, not a bad commit.
