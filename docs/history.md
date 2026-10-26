# History: resolved investigations

Closed investigations moved out of `AGENTS.md` so the guide holds rules only. These are records, not instructions — do not re-debug per their conclusions.

## preshed 3.0.14 breaks every spaCy model load (resolved 2026-10-25, do not re-debug)

On 2026-10-25 the publish-time self-containment proof failed with
`OverflowError: Python int too large to convert to C ssize_t` at `spacy/tokenizer.pyx:239`
(`Tokenizer._flush_specials`, `del self._specials[k]`), so BookNLP analysis could not start.
Facts verified so nobody has to rediscover them: the bundled interpreter's `PreshMap`
cannot delete any key above `2**63-1` (`PreshMap()[2**63] = 1; del m[2**63]` fails), and
671 of `en_core_web_sm`'s 1347 tokenizer special-case hashes are that large, so
`Tokenizer.rules = {}` fails while loading the pipeline. The trigger was the dependency
release, not our code: preshed 3.0.14 shipped on 2026-10-24 and breaks `spacy.load` for
everyone (explosion/spaCy#14058, #14047); the resolve step had only free ranges below it.

The fix is a lock, not a patch: `build/pip-booknlp-constraints.txt` pins every resolved
package (`preshed==3.0.13`), the resolve step passes it as pip constraints, and the skip
guard now checks that every pinned package is present at that exact version instead of
testing one guard folder — the old guard let a vendor tree missing preshed be reused. The
publish self-containment proof now also loads the staged spaCy pipeline and reports its
components and probe tokens, so a hash-verified-but-unloadable model fails at build time.
Residual: the vendor dedupe still keeps the lexicographically last dist-info, which is not
the newest version; check it whenever a pinned package version moves.

## Review-row wait unrolled a single row (resolved 2026-10-25, do not re-debug)

`CastingManual` reached the cast screen with a real analysis but failed at
"picker title wait needs a nonempty role display name", reporting `rowsAfter = 6` after a
merge that left one row. Cause: `Wait-ReviewRows` returned the probe value without a comma,
so a one-row result unrolled from an array into a hashtable; `.Count` then read the
hashtable's six keys and `[0]` read nothing. The same shape would hit any caller that ends
with one row. Fixed in `build/smoke/WorkerDesktop.ps1` with `return ,@($rows)`; keep the
comma when touching that helper.

## UIA WindowPattern.Close() is lossy on a ghost win32 desktop (resolved 2026-10-24, do not re-debug)

The `CastingAutomatic` smoke scenario runs the app and its UIA driver on the scenario's per-run
ghost desktop (`CreateDesktopW` + `CreateProcessW` `lpDesktop`; same-session, no
`SwitchDesktop` — the user's desktop never changes). In that setup `WindowPattern.Close()` on
the correctly identified main window returned success while the window stayed open and the
process stayed alive indefinitely: exit code stayed `STILL_ACTIVE` through the shell's 30 s
wait, with the app's stderr empty and no dialog present. Facts verified 2026-10-24 so nobody
has to rediscover them: a contained probe closed the identical published app on an identical
ghost desktop through the same pattern call and the app exited 0 in seconds — so the app is
not the cause; the raw `WM_CLOSE` (`PostMessageW` to the window's hwnd) closes it reliably
there; and the same pattern call keeps working on the session's main desktop (at the time,
`ImportInteraction`, `EdgePreview`, and `CastingManual` ran there; since 2026-10-25 every
scenario runs on its per-run ghost desktop and closes via `Request-AppClose`/`Close-AppWindow`).
The `CastingAutomatic` scenario therefore closes via `PostMessageW` and
verifies window-gone plus process-exit in its step evidence; keep that close path if the
scenario stays on the ghost desktop. The analysis scenarios moved to the ghost desktop in
#43 and use the same raw close path (`Request-AppClose`/`Close-AppWindow`).

## Picker selection desync on refused container-level selection (resolved 2026-10-24, do not re-debug)

The casting picker's select checkbox is bound TwoWay to `ListBoxItem.IsSelected`, and the
ListBox's `SelectedItem` is TwoWay-bound to `CastingViewModel.SelectedRow`. When a selection
enters through the container (mouse on the row body, or a UIA `SelectionItemPattern.Select()`)
and the workflow refuses the voice, the data path reverts on its own, but the selector skips the
container sync for that re-entrant revert: the refused row keeps a checked box and the owner's
box reads unchecked, while `SelectedItem`/assignment/readiness are already correct. Facts
verified by a contained WPF repro on 2026-10-24, so nobody has to rediscover them: a raise
carrying an equal value is a binding no-op (cannot re-sync), a synchronous raise is swallowed
inside the in-flight update, and only two deferred transfers whose values each differ from the
target's current value (null, then the restored choice) make the selector re-run both container
syncs. `CastingViewModel.RestoreSelection` implements exactly that; the `CastingManual` smoke's
`reservation.visualSelectionAfterForcedSelect` field proves it on the real app (reserved row
unchecked, owner row checked after a forced select). A later real selection change also heals
the container layer, which is why the desync was invisible in earlier states.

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
  timeout per the `AGENTS.md` "hard execution timeouts" rule: each `icacls` grant ~60s, the smoke 900s; expiry is a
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

## Cleanup deletes only through the conversion's own identity (resolved 2026-10-25, do not re-debug)

An interrupted cleanup can leave a work tree with no `snapshot.json` at all — the delete order
removes the snapshot before the recovery record — so "discovery = snapshot plus recovery pair"
cannot be the only thing that offers a finalized conversion. The resolution is that the retained
`recovery.json` is itself the cleanup marker: it is valid once its conversion id is the work-root
leaf, its phase is `finalize`, and its committed finalization names the canonical
`books/<stem>--<id>/<stem>--<id>.json` plus `books/<stem>--<id>.json` for that same id, without a
snapshot to compare against. Such a marker-only offer carries no book name and no chunk counts,
because only the snapshot held them; naming it by a guessed stem from the folder is wrong (the
folder is the bare conversion id). The marker is deleted last, so every crash point still leaves
either a full pair or a valid marker, and both are cleaned up by the same single deletion site.

## `__pycache__` in the shipped bundle (resolved 2026-10-26, do not re-debug)

The published release carried bytecode when it should carry none: the stale build held **265
`__pycache__` directories and 1,665 `.pyc` files**, and the staged worker tree itself held
`.work/scratch/worker-bundle/workers/edge/__pycache__/{protocol,worker}.cpython-312.pyc`. Facts
verified on 2026-10-26 so nobody has to rediscover them: there were **two independent causes**,
and either alone was enough.

- Every worker launch ran `-I` and never `-B`. `-I` implies `-E`, so
  `PYTHONDONTWRITEBYTECODE` never reached the child interpreter — an environment variable is
  exactly the lever `-I` removes. The flag is the only remaining lever, and `-B` must come
  first.
- The runtime-assembly compile step called `py_compile.compile(f, doraise=True)` with no
  `cfile` in the build interpreter, so it wrote `__pycache__` into the staged tree by design.

`PIP_NO_COMPILE=1` in the build harness covers neither path: one is import-time bytecode from a
child interpreter, the other an explicit `py_compile` call. Both fixes are in the same commit:
`-B` now leads every spawn site (`WorkerClientLaunch.Arguments` renders `-B -I -X utf8 …`, and
the bundle self-check, the staging self-containment proof, the isolation probe, the edge
catalog probe and both recorded `launchArguments` in the manifest carry it), and the compile
step sets `sys.dont_write_bytecode = True` and compiles to one throwaway `cfile` under the
run's temp.

Two guards name a regression rather than letting it land quietly: `Assert-WorkerRuntimeCompilePurity`
(rail self-test, 3 accepted plans plus 2 rejection proofs) checks the plan carries both
`dont_write_bytecode` and `cfile=`, and `Assert-WorkerBundleBytecodeFree` runs before the copy
and after it and rejects planted bytecode by path. `WorkerLaunchArgumentsTests` (3 tests, one
`Tier=Slow`) proves an isolated runtime writes bytecode only when `-B` is absent. Residual: the
purity guards run at build time, so a release folder edited afterwards is caught by the layout
section's machine-state counts on re-verify, not by anything the app checks at launch.

## `dotnet format` reports phantom WHITESPACE inside a multi-line expression (resolved 2026-10-26, do not re-debug)

`dotnet format --verify-no-changes` in `build/Invoke-Checks.ps1 -Mode Verify` failed with a
phantom `error WHITESPACE` on code that was correctly indented, and no amount of re-indenting
fixed it: the diagnostic moved to the new column and stayed. Two files hit:
`WorkerLaunchOptions.Arguments` and `AutomaticCasting`'s ranking tuple. Facts verified on
2026-10-26 so nobody has to rediscover them: this is
[dotnet/format#1566](https://github.com/dotnet/format/issues/1566), a `//` comment inside a
multi-line expression-bodied member, argument list, or collection/tuple literal. The diagnostic
is spurious — the code is fine — and it is reachable only on an LF working tree: a CRLF
checkout masks it and passes by accident. That is why it looked machine-local: the repo had no
EOL policy and each machine's `core.autocrlf` decided. Never "fix" it by converting a file to
CRLF.

The resolution is a rule and a pin rather than a workaround, landed together: `docs/code-style.md`
states the rule in one line — never put a `//` comment inside a multi-line expression; put the
rationale above the statement or fold it into the XML doc comment — and `.gitattributes` pins
`* text=auto eol=lf` for the whole tree with binary assets listed so no EOL rewrite can touch
them. Both hits were rewritten that way: `AutomaticCasting`'s per-step comments became one
comment above the ranking tuple with the tie-break order spelled out in order, and
`WorkerLaunchOptions.Arguments`' inline `-I` comment became XML doc paragraphs on the member
(the same edit that prepended `-B`, in the bytecode commit). `AGENTS.md` points at the style doc
before any C# edit. Residual: the rule is enforced by review and by the format gate, not by an
analyzer, because the diagnostic itself is the false positive.
