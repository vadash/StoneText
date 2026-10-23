
## Critical: build containment

- Put all agent-created build, test, research, and prototype artifacts under `C:/projects/_hobby/StoneText/.work/`. This Git-ignored folder is the single build/probe location, including work from research branches or worktrees.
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

## AppContainer network-block (issue #17 smoke): known state, do not re-debug

The opt-in smoke scenario `build/smoke/Invoke-DesktopSmoke.ps1 -Scenario ContainerProbe` proves
kernel-enforced network denial for the whole app+worker tree via a no-capability AppContainer.
Status on this machine (Windows 11 build 26100, non-admin): the interop is correct and works up
to the launch, but the launch is blocked by filesystem ACLs, not by code. Facts verified by
runtime inspection on 2026-10-22, so nobody has to rediscover them:

- The AppContainer profile APIs (`CreateAppContainerProfile`,
  `DeriveAppContainerSidFromAppContainerName`, `DeleteAppContainerProfile`) are exported by
  **userenv.dll** on this build. `user32.dll` and `advapi32.dll` do not export them (GetProcAddress
  returns NULL), despite Microsoft docs listing User32.dll. The smoke's P/Invoke uses userenv.
- `ntdll!NtCreateLowboxToken` is **not exported** on this build; the lowbox-token approach is
  dead. The smoke uses the documented path: `CreateProcessW` +
  `PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES` (0x00020009) with zero capabilities.
- An AppContainer token's user/group SIDs are deny-only, so the container can only traverse
  directories that grant its package SID (or `ALL APPLICATION PACKAGES`). Launching any exe
  under `C:\projects\...` without grants fails with **CreateProcessW error 2** (file-not-found —
  that is how a denied image open reports). Granting `(OI)(CI)RX` on the whole ancestor chain
  fixes it, but the chain starts at `C:\`, and **icacls on `C:\` needs elevation** — a plain
  console gets "Access is denied" there. That is the current blocker; it is environmental.
- To finish the proof later, run ONE elevated console (every command under a finite hard wall-clock
  timeout per "hard execution timeouts" above: each `icacls` grant ~60s, the smoke 900s; expiry is a
  named failure, never a partial success):
  `icacls C:\ /grant "*<container-SID>:(OI)(CI)RX"` (plus the same on `C:\projects`,
  `C:\projects\_hobby`, `C:\projects\_hobby\StoneText`, `...\StoneText\.work`, `...\work\smoke`;
  leaf dirs are already granted by the scenario), then
  `powershell -File build/smoke/Invoke-DesktopSmoke.ps1 -Scenario ContainerProbe`. The SID is
  printed by the scenario; the leaf grants and the profile are created/deleted per run. BookNLP
  analysis scenarios meanwhile run the production offline path (HF_HUB_OFFLINE et al.) and record
  `network.exercised = $false` honestly in the smoke report; the strict-loading proof is the
  bundle-local pins, not the network state.
- Probe scripts from the 2026-10-22 diagnosis: `.work/smoke/tmp/ac-lib.ps1`, `ac-probe3.ps1`
  (disposable evidence; `.work` is git-ignored).

## UIA tree and the Casting section (resolved 2026-10-23, do not re-debug)

The 2026-10-23 report "automation cannot reach the Casting section" was a stale build
artifact, not a WPF/UIA defect. `.work/release/StoneText-win-x64` had been published at
14:41, before the casting picker commit landed (slice 2, 15:57), so its StoneText.dll
contained no casting elements at all: the UIA walk stopped after ReviewRows because
nothing existed after it. Proof: a per-node timed TreeWalker walk of the stale binary
(23 elements, tail after ReviewRows missing) versus a fresh build of the same sources
(28 elements, CastingHeader, CastingRefreshButton, CastingStaleNotice and CastingRow:*
reachable through FindAll/FindFirst in every state, empty or populated). The
`.work/tmp/uia-repro` harness "never surfaced" only because its App.xaml lacked
StartupUri; with it, the minimal window walks completely, including an empty
ItemsControl. No product code changed; republishing fixed it. The EdgePreview smoke
covers the section end to end without a BookNLP analysis, because casting refresh and
previews require only a live import.

## Agent skills

### Issue tracker

Track issues and specs in GitHub Issues. Before ticket operations, read `docs/agents/issue-tracker.md`.

### Triage labels

Use the five default triage labels. Before triage, read `docs/agents/triage-labels.md`.

### Domain docs

Use single-context domain docs. Before codebase exploration, read `docs/agents/domain.md`.