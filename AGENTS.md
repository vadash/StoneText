
## Critical: build containment

- Put all agent-created build, test, research, and prototype artifacts under `C:/projects/_hobby/StoneText/.work/`. This Git-ignored folder is the single build/probe location, including work from research branches or worktrees.
- Keep virtual environments, downloaded executables, dependency/model caches, temporary scripts/files, compiler output, and release staging inside `.work/`. Set tool output/cache paths and child-process `TEMP`/`TMP` before execution; do not rely on system-temp defaults.
- Use existing installed tools or repo-local tools in `.work/`. Do not install global tools, change global toolchain defaults, or build/run generated tools from external worktrees or system folders. If a tool cannot stay contained, stop that execution and report the prerequisite.
- Keep source, tests, and requested docs in their normal tracked locations; `.work/` is disposable, not source or permanent user data. Never disable antivirus, add exclusions, or dismiss an alert as a false positive on the user's behalf.

## Critical: tests never steal focus

- Run all tests from a CLI started in the background; never steal focus from the user's active window. Use `build/Invoke-Checks.ps1` or a hidden/background console for every test run.
- WPF or UI-adjacent tests and smoke runs must isolate their windows on a separate Windows desktop (or as a never-activating background process); dialogs are created and dismissed on the isolated desktop, never by hand on the active desktop. Only a smoke step that genuinely needs the interactive desktop's WPF render pipeline or OS file picker may show a window there, launched background and never activated, with the run failing if any smoke process ends up owning the user's foreground window.

## Agent skills

### Issue tracker

Track issues and specs in GitHub Issues. Before ticket operations, read `docs/agents/issue-tracker.md`.

### Triage labels

Use the five default triage labels. Before triage, read `docs/agents/triage-labels.md`.

### Domain docs

Use single-context domain docs. Before codebase exploration, read `docs/agents/domain.md`.