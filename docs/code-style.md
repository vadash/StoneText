# Code style

LF endings are a gate, enforced by the git hooks at commit and push time (see [tests](agents/tests.md#the-git-hooks)); the rest are conventions, not gates: no build script formats or lints a file for them. They come from failures that cost real debugging time (a phantom `WHITESPACE` error and CRLF masking it, proven by the rules below).

- **No `//` comment inside a multi-line expression-bodied member, argument list, or collection/tuple literal.** `dotnet format --verify-no-changes` reports a phantom `error WHITESPACE` for it ([dotnet/format#1566](https://github.com/dotnet/format/issues/1566)) that no re-indent can fix; put the rationale above the statement or in the XML doc comment.
- **LF line endings everywhere, on every platform.** `.gitattributes` pins `text=auto eol=lf`, `.editorconfig` sets `end_of_line = lf`, and the repo config sets `core.autocrlf=false` / `core.eol=lf`. Never convert a file to CRLF to make a check pass: CRLF masks the phantom error above, so a green local format run on a CRLF checkout proves nothing.
- **PowerShell is laid out by hand in one convention.** Open brace on the same line, four-space indent, `=` aligned inside a hashtable so a record literal reads as a table, and syntax limited to 7.4, the oldest host the tree runs on. There is no formatter to rewrite a file; match the neighbours.
- **A PowerShell file carries no byte-order mark.** Plain UTF-8, so the git index and any editor compare the same bytes.
- **A whole-file rewrite is verified with `git diff -w` before anything runs on it.** Reproducing a file by hand invites transcription errors — a dropped argument, a mangled test body — that the compiler catches late and review reads past; the whitespace-blind diff must show only the intended lines, and anything else is a transcription error to fix first.

Everything else follows the surrounding code: read the neighbours before adding a convention.

## C# analyzer settings

`Directory.Build.props` sets `AnalysisLevel = latest`, `AnalysisMode = Minimum`, and `TreatWarningsAsErrors = true`. Minimum is a deliberate stop: `Recommended` adds 594 `CA1707` hits in this solution, every one the underscored test-name convention, and switching the rule off per file would hide the same signal from the product code. The warnings Recommended adds beyond Minimum are triaged in the props file, not silenced by rule.

## Dependency injection

Accept collaborators in constructors at real seams (`ApplicationFolder`, `IPreviewPlayer`, `ITtsProvider`); keep pure modules (`SafeStem`, `NamingPlan`, `OutputPolicy`) dependency-free. Never read ambient state (`AppContext.BaseDirectory`, `Dispatcher.CurrentDispatcher`) inside a module, and never add a DI container: compose once at the root (`AppBootstrap` / `App.OnStartup`) with an explicit dependency record.

## Size, not style

750 lines is the target for both `.cs` and PowerShell files. The warning is a review prompt, never enforced, because a long file is a call to look for the seam, not a defect by itself.

| Extension | Target | Backstop |
| --- | --- | --- |
| `.ps1` | 750 | 1500 |
| `.cs` | 750 | 1500 |

A C# file is split at 750 unless the split would invent a seam. 1500 is the C# backstop because splitting a large C# type is a design decision — a `partial` part, an extracted type whose constructor must thread state, or a helper that must stay private — and a file that reaches 1500 is evidence the seam has not been found.

The 750 threshold applies to the file, not the original unit, so moving lines into `Thing.Part.cs` is only a split if the part fits. No numeric ceiling beyond the backstop: parts are named for what they do, and a part that needs a second part is a wrong cut, not a bigger budget.

## What runs where

| Step | Build | Test entry | pre-push |
| --- | --- | --- | --- |
| `build/Invoke-Fetch.ps1` | on demand | needs a fetched cache | no |
| `build/Invoke-Assemble.ps1` + `Invoke-Publish.ps1` | on demand | no | no |
| `dotnet build` Debug | no | yes, once | only when an assemble marker exists |
| `dotnet test --filter Tier!=Slow` | no | yes, with `--no-build` | yes, through `build/Invoke-Test.ps1` |
| format, lint, source size, line count | no | no | no |

A clone without `build/tools/Set-GitHooks.ps1` has no hooks. The hooks are a convenience; run `build/Invoke-Test.ps1` directly when you want the proof.
