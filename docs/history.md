# Resolved investigations

**Shape of an entry: a symptom line, the guard, and at most three lines of the fact a test cannot state. One entry is one screen at most.** Debugging narrative — what was tried, what each run showed, commit-by-commit accounting — belongs in the commit that fixed it, not here. This file grows by one row in the table and one short section; if your edit needs a paragraph to explain a run, it is the wrong file. When a guard replaces the story, cut the story.

Each record is one failure that is now guarded, and the guard that holds it. The guard is the truth; this file is the index so the next explorer knows the failure is known and does not re-debug it. Nothing here is an instruction to change code.

Read a record only when its guard is what you are about to touch.

## Index

| Failure | Guard |
| --- | --- |
| preshed 3.0.14 broke every spaCy model load | `build/pip-booknlp-constraints.txt` + the publish's staged-pipeline load proof |
| A review-rows wait returned one row as a hashtable | `return ,@($rows)` in `build/smoke/WorkerDesktop.ps1` |
| `WindowPattern.Close()` no-ops on a ghost desktop | `Request-AppClose` / `Close-AppWindow` (raw `WM_CLOSE`) |
| Picker selection desynced when the workflow refused a voice | `CastingViewModel.RestoreSelection` + the `CastingManual` smoke's `attemptedStillUnchecked` / `attemptedUnchecked` / `ownerChecked` fields |
| `__pycache__` shipped in the release | `-B` first at every spawn site + `sys.dont_write_bytecode` and a throwaway `cfile` in the compile step + `Assert-WorkerBundleBytecodeFree` |
| `dotnet format` reported a phantom `WHITESPACE` error | the one-line rule in [code-style.md](code-style.md) + `.gitattributes` LF pin |
| One `Invoke-Formatter` pass left text the same formatter would change | `Get-FormattedText` reformats to a fixpoint |
| A captured `git cat-file` stream came back CRLF, so the formatter refused it | `Get-IndexBlobBytes` via `git checkout-index --prefix` |
| The pre-commit gate rewrote a partially staged file's unstaged half | `$worktreeClean` is read before the index moves |
| A cleanup marker could not be found without a snapshot | `recovery.json` is the marker, deleted last, resolved through the conversion's own identity |
| A screen paired two facts from two states of the book | `BookWorkflow.ReadSnapshot()` + `BookSnapshot` — one read of the whole book under one gate; `tests/StoneText.App.Tests/Casting/CastSnapshotRaceTests.cs` |
| The `ConversionRecovery` smoke asserted the pre-#26 world | the scenario's `cleanup-blocked` step + its verdict criteria |
| A chunk was measured and committed as the one MP3 profile, whatever its provider wrote | `TtsProviderDescription.NativeFormat` → `NativeAudio.Measure(path, format)` dispatch on the declared container + `tests/StoneText.App.Tests/Conversion/NativeContainerConversionTests.cs` |
| "UIA cannot reach the Casting section" | none — the release was stale. Publish before citing a smoke. |
| `PROCESS_MODE_BACKGROUND_BEGIN` failed with 87 on every child | `ChildPriority.Apply` sets the CPU class and the IO priority separately, each read back before resume; `tests/StoneText.App.Tests/Audio/ToolProcessPriorityTests.cs` observes the running child from outside |
| A fast provider ate a slow provider's chunks in a multi-provider book | one `SynthesisLane` per participating provider, each width its own usable concurrency, and one position per lane over the shared plan that steps over a foreign index instead of consuming it; `tests/StoneText.App.Tests/Conversion/SynthesisLaneTests.cs` |
| The concat demuxer joined eight mixed MP3/WAV part members to 6.05 s with exit code 0 and `Header missing` on stderr instead of 16.0065 s | one FFmpeg filter graph per part — one normalizing link per member, one `concat`, one encode — and the summed-duration proof in `tests/StoneText.App.Tests/Audio/OpusPartEncoderTests.cs` + `tests/StoneText.App.Tests/Conversion/ExportRealAudioWorkflowTests.cs` |
| `worker-manifest.json` could record a `spacyModel.sha256` the pin table disagreed with, and Verify passed | `Assert-WorkerManifestSpacyPin` in `build/bundle/manifest/Models.ps1` + `Invoke-WorkerManifestSpacyPinSelfTest` |
| The committed `worker-manifest.json` could only be reproduced on the machine that wrote it | `Remove-VendoredConsoleScripts` + `Test-VendoredConsoleScriptsAbsent` as a resolve guard, and no `generatedAt` field |
| Chapter inclusion was the one book mutation outside the book gate | `BookWorkflow.SetChapterIncluded` + `tests/StoneText.App.Tests/Conversion/ConversionLockTests.cs` |

## The mixed-container part that measured half its members

Eight mixed MP3/WAV members summed to 16.0065 s, yet the concat-demuxer part measured 6.05 s while FFmpeg exited 0 — only `Header missing` on stderr hinted at it, and nothing compared the part with its inputs.

The one-graph encoder normalizes every member and concatenates them in the same graph, and `CommittedAudio.VerifyPart` (called from `ConversionExportRun.ExportPart`) fails the part when its duration disagrees with the summed inputs; the guards are `tests/StoneText.App.Tests/Audio/OpusPartEncoderTests.cs` and `tests/StoneText.App.Tests/Conversion/ExportRealAudioWorkflowTests.cs`.

## The spaCy wheel hash no check read

`worker-manifest.json` could record any `spacyModel.sha256` while the staged pipeline stayed correctly pinned, so a record that disagreed with the pin table shipped silently.

The per-file hashes in `pins` cannot see it: each is computed from the staged file's bytes at write time, so the wrong value lives only in the record's own top-level field.

`Assert-WorkerManifestSpacyPin` compares that field with `Get-WorkerPins` and names both hashes when they disagree; `Invoke-WorkerManifestSpacyPinSelfTest` proves the refusal in Verify.

## The worker manifest only one machine could reproduce

The committed `build/worker-manifest.json` differed by 36 hashes on the second development machine, and every rebuild changed it again: two of its inputs were machine-dependent.

pip's `--target` console-script launchers embed the absolute path of the interpreter that installed them, so every dist-info RECORD that lists one hashes differently per machine, and `generatedAt` was a clock read.

`Remove-VendoredConsoleScripts` drops the launchers and their RECORD rows before the vendor tree is swapped into the cache, `Test-VendoredConsoleScriptsAbsent` makes a pre-strip cache tree re-resolve instead of being reused, and the manifest carries no timestamp — so it is a function of the pins alone and a second machine reproduces it byte for byte.

## Chapter inclusion moved a frozen book

The included set is what `Analyze` sends and what a conversion plans its chunks from, so a checkbox toggle is a book mutation like import or review, not a view-only flag. The checkpoint's freeze covers it.

`BookSnapshot` publishes each chapter as a value: the import's conversion identity, spine position, source href, and whether the book includes it. The conversion identity with the spine position names the chapter, and the href is display text, so a value names one chapter of one import and a stale row can neither read nor move a chapter of a replaced book. `ChapterRowViewModel` holds that value for its position and label only and reads inclusion from the live snapshot, so it never keeps a live chapter object the book could drop. `BookWorkflow.SetChapterIncluded` applies the toggle through the book gate and returns the snapshot it published; a frozen book or a value that names no chapter of the live import takes nothing and returns the unchanged truth. The row re-reads the live snapshot after every write and has no catch, so a row read after the book cleared shows the cleared state instead of a stale value.

## Constraints a test cannot state

Keep these; they are the residue that costs a day to rediscover.

- **`-I` implies `-E`.** `PYTHONDONTWRITEBYTECODE` can never reach a worker child. `-B` is the only lever, and it must lead the argument list.
- **`py_compile.compile` without `cfile` writes bytecode into the tree it compiles.** Reaching a staged tree means writing into it.
- **The vendor dedupe keeps the lexicographically last dist-info, not the newest version.** Check it whenever a pinned package version moves.
- **An isolated interpreter can still perform a late `import site`** (spaCy's `weasel` does). Judge isolation by `site_user_site_enabled`, `site_path_unchanged`, and the path set, not by the late flag alone.
- **A preserved array needs the comma:** `return ,@($rows)`. Without it a one-element result unrolls and `.Count` reads the hashtable's keys.
- **The phantom `WHITESPACE` diagnostic is spurious and CRLF masks it.** Never convert a file to CRLF to make the format gate pass.
- **A fact read one at a time cannot be paired with another.** A conversion settles on a
  background thread and clears the book, so two readers of two members can each be right and
  still describe a book that never existed. Take one `BookSnapshot` per screen update instead.
- **`Invoke-Formatter` is not idempotent on a one-line block.** The whitespace rules rewrite `{param($x) return $x}` and the brace rules then re-space it, so one pass leaves a file the same pass would change again. Any caller that writes the result must loop until the text stops moving.
- **A child's stdout arrives as bytes; the text path decodes them.** `ToolProcess.Run` reads the pipe as bytes and decodes UTF-8 afterwards, so `RunBinary` hands audio through untouched; text that round-trips through PowerShell still lands CRLF, so a `git cat-file blob` capture arrives that way, and `git checkout-index --prefix=<dir>` writes the index bytes to disk exactly and remains the only capture that survives `Invoke-Formatter`'s mixed-ending refusal.
- **A child's scheduling class needs two calls and a read-back.** `PROCESS_MODE_BACKGROUND_BEGIN` is refused for a child this app creates (`ERROR_INVALID_PARAMETER`) and the memory-priority variant returns `0xC000000D`; `SetPriorityClass` plus `NtSetInformationProcess(ProcessIoPriority)` each succeed while the child is suspended, and the process-level IO hint covers threads the child creates later. A child inherits its parent's class, so a host already at below normal proves nothing — read the values back through a separate process handle.
- **A staged file's dirty check has to run before the index is written.** `git diff --quiet` compares the working copy to the index, so asking after `update-index` answers yes for every file.
- **A hard link is a name, not a copy.** Replacing the vendor tree leaves every earlier bundle name reading the old bytes, so the whole-tree swap must drop the staged runtime in the same step; deleting the scratch bundle never touches the cache bytes.
- **Synthesis capacity is per provider, and a lane position may not consume another lane's chunk.** A book-wide minimum capacity makes the slowest provider throttle every other one, so each participating provider holds its own lane width. Sharing one position across lanes is worse: whichever lane reaches an index first takes it, and the fast provider then starves the slow one out of its own plan. Each lane therefore keeps its own position in the shared plan and steps over an index it does not own or a seeded one.
- **A ready cast is not a convertible cast.** `CastingReadiness` accepts empty reserved fallback rows when no participating provider declares `RequiresFallbackVoices`, but the conversion freeze still refuses while either fallback row has no voice. Only the `ConversionFailure` element names that reason; the status line names the stage alone.

## The conversion smoke and the cleanup-pending state

Short version: the scenario models the blocked cleanup on purpose, because a cleanup that succeeds is invisible.

The resume in `build/smoke/scenarios/ConversionRecovery.ps1` holds `analysis/cleanup-lock.bin` open without sharing, so the run's single deletion site cannot remove that area. Nothing else in the resume reads the analysis area, so synthesis, export, and finalization all complete and the run settles at `Cleanup pending`. That is the only way the blocking behaviour is observable on a running app: the success path ends at `Completed` with the work tree simply gone, and the existing workflow tests already cover it.

The scenario then proves the pending state keeps everything it must — the work tree, the offer naming cleanup plus both remedies, an enabled-nowhere import — releases the handle, and discards, which removes only the work tree. Regenerating `build/smoke/samples/ConversionRecovery.json` is what makes it the #26 proof; the [spec evidence](spec/evidence.md) cites that run.

Do not "fix" a pending result in that scenario by removing the lock: a run that reaches `Book complete` there proved nothing about cleanup failure.

## Prerequisite: the AppContainer network block

Not a resolved investigation — an unmet prerequisite for one proof, kept here because no test states it. Kernel-enforced network denial for the whole app+worker tree is provable with a no-capability AppContainer. The scenario and its socket-probe interop were deleted with [#50](https://github.com/vadash/StoneText/issues/50) because the proof could not run here; the facts below are what re-adding it needs. On this machine (Windows 11 build 26100, non-admin) the interop was correct and the launch was blocked by filesystem ACLs, not by code.

Verified on 2026-10-22:

- The AppContainer profile APIs (`CreateAppContainerProfile`, `DeriveAppContainerSidFromAppContainerName`, `DeleteAppContainerProfile`) are exported by **`userenv.dll`** on this build. `user32.dll` and `advapi32.dll` do not export them, despite the documentation listing User32.
- `ntdll!NtCreateLowboxToken` is **not exported**; the lowbox-token approach is dead. The working path is `CreateProcessW` with `PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES` (0x00020009) and zero capabilities.
- An AppContainer token's user and group SIDs are deny-only, so the container can only traverse directories granting its package SID or `ALL APPLICATION PACKAGES`. Launching under `C:\projects\…` without grants fails with **CreateProcessW error 2** — a denied image open reports as file-not-found. Granting `(OI)(CI)RX` on the ancestor chain fixes it, but the chain starts at `C:\`, and `icacls` there needs elevation.

To finish it: run one elevated console under a finite hard deadline per the [hard execution timeouts](../AGENTS.md) rule (each `icacls` grant ~60 s, a probe run 900 s), grant `*<container-SID>:(OI)(CI)RX` on `C:\`, `C:\projects`, `C:\projects\_hobby`, `C:\projects\_hobby\StoneText`, `.work`, and `.work/scratch/smoke`, then launch the probe under `CreateProcessW` with `PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES` and zero capabilities. A re-added scenario must print the SID and create and delete the profile and leaf grants per run.

Meanwhile the analysis scenarios use the production offline path and record `network.exercised = $false` honestly. The strict-loading proof is the bundle-local pins, not the network state.

[final]: https://github.com/vadash/StoneText/issues/25
