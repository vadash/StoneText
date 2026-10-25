
## Critical: build containment

- Put all agent-created build, test, research, and prototype artifacts under `C:/projects/_hobby/StoneText/.work/`. This Git-ignored folder is the single build/probe location, including work from research branches or worktrees.
- The work root has two roots. `.work/cache` survives clearing: downloads, pip, hf, nuget, nuget-http, dotnet-home, python (the build interpreter), vendor, vendor-edge. `.work/scratch` is disposable: checks, release, worker-bundle, smoke, test-run, probe, obj, bin, agent, and one temp directory per entry point.
- Delete the scratch root with `build/Clear-WorkScratch.ps1` (or `build/Clear-WorkRoot.ps1`, which does the same). Both delete every entry with one robocopy /MIR pass — seconds for several GB, where Explorer or `Remove-Item` can take minutes — and keep the cache root.
- Delete the cache root with `build/Clear-WorkCache.ps1 -Force` (or `build/Clear-WorkRoot.ps1 -IncludeCache -Force`): the same fast pass, cache only. It first prints the re-download cost: the pinned interpreter zip, get-pip, the spaCy wheel, three BookNLP checkpoints, six pinned Hugging Face snapshot files, thirteen pinned Edge wheels, and every pip, NuGet, and Hugging Face package, plus the resolved vendor trees. A rebuild then needs network access and several minutes. It refuses without `-Force`.
- Every entry point loads `build/BuildHarness.ps1`, which redirects the tool cache, home, and temp environment variables into the two roots before any child runs and gives each entry point its own temp directory.
- Keep virtual environments, downloaded executables, dependency/model caches, temporary scripts/files, compiler output, and release staging inside `.work/`. Set tool output/cache paths and child-process `TEMP`/`TMP` before execution; do not rely on system-temp defaults.
- Use existing installed tools or repo-local tools in `.work/`. Do not install global tools, change global toolchain defaults, or build/run generated tools from external worktrees or system folders. If a tool cannot stay contained, stop that execution and report the prerequisite.
- Keep source, tests, and requested docs in their normal tracked locations; `.work/` is disposable, not source or permanent user data. Never disable antivirus, add exclusions, or dismiss an alert as a false positive on the user's behalf.

## Critical: hard execution timeouts

- Every agent-started run — command, build, test, probe, download, smoke, model run — and every subprocess it spawns starts with a finite positive hard wall-clock deadline. Enforce it with the tool's timeout parameter plus runner-owned terminate/reap of the whole process tree on expiry, so no child survives the deadline.
- Never launch with `timeout=0`, an unbounded wait, or a runner that cannot enforce the deadline; when enforcement is not possible, stop before launch and report the prerequisite.
- Deadline expiry is a named failure, never completion or partial success; a rerun with a longer deadline is a deliberate, stated choice.
- Background execution and no-focus remain mandatory: tests and smoke runs still go through the background CLI under "tests never steal focus".

## Critical: tests never steal focus

- Run all tests from a CLI started in the background; never steal focus from the user's active window. Use `build/Invoke-Checks.ps1` or a hidden/background console for every test run.
- WPF or UI-adjacent tests and smoke runs must isolate their windows on a separate Windows desktop (or as a never-activating background process); dialogs are created and dismissed on the isolated desktop, never by hand on the active desktop. Only a smoke step that genuinely needs the interactive desktop's WPF render pipeline or OS file picker may show a window there, launched background and never activated, with the run failing if any smoke process ends up owning the user's foreground window.

## Hard test-run time cap

Every agent-run test, smoke, or probe must finish within 10 minutes wall clock; the ideal
run is about 5. Do not put multi-minute model or live-service acceptance into routine
loops: keep the most important end-to-end proofs only, everything else stays at
unit-test speed. Live-service scenarios (Edge catalog, BookNLP analysis) are
once-and-done: the Edge voice list refreshes about monthly and old voices keep working
for years, so a scenario that already proved the live path is not re-run unless the code
it exercises changed.

Tests run in two tiers: default checks run the fast tier only (`Tier!=Slow`). Run the
slow tier (`build/Invoke-Checks.ps1 -Slow`) when changing process lifetime, bootstrap,
or worker-runtime code.

## Critical: code style that the formatter enforces

- Read `docs/code-style.md` before editing C#. Never put a `//` comment inside a multi-line expression body, argument list, or literal: `dotnet format --verify-no-changes` reports a phantom `error WHITESPACE` for it and no re-indent fixes it. Line endings are LF everywhere, pinned by `.gitattributes` (`text=auto eol=lf`) and repo config; never convert a file to CRLF to make a check pass.

## Resolved investigations

- AppContainer network-block in the issue #17 smoke: known state, do not re-debug — see `docs/history.md`.
- UIA tree and the Casting section: resolved 2026-10-23, do not re-debug — see `docs/history.md`.

## Agent skills

### Issue tracker

Track issues and specs in GitHub Issues. Before ticket operations, read `docs/agents/issue-tracker.md`.

### Triage labels

Use the five default triage labels. Before triage, read `docs/agents/triage-labels.md`.

### Domain docs

Use single-context domain docs. Before codebase exploration, read `docs/agents/domain.md`.