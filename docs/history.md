# Resolved investigations

One entry per failure, and one per fact no test states: the question names the symptom, the answer names the guard. Narrative belongs in the commit that fixed it; the guard is the truth, and nothing here is an instruction to change code. Read an entry only when its guard is what you are about to touch.

**Q.** Why did Casting open with empty provider columns until Refresh voices?
**A.** An import cleared the in-memory voice catalog and nothing saved it across launches: `BookWorkflow.Import`, reset, and recovery restore keep it, `CatalogCache` publishes the last completed read on the first frame, and `CatalogCacheTests` plus the `CastingManual` smoke guard both boundaries ([ADR-0029](adr/0029-catalog-survives-import-and-publishes-from-cache.md)).

**Q.** Why did Voice transcription reject an `.m4a` chapter with "file does not start with RIFF id"?
**A.** The STT worker's duration pre-check used Python's `wave` module, which opens RIFF/WAV only, even though `faster-whisper` decodes every container through PyAV. `workers/stt/worker.py` now reads duration through `av.open`, so WAV, MP3, and M4A/AAC pass the pre-check, and the worker self-check asserts the new `workers/stt/fixture.m4a` beside the WAV fixture; `build/bundle/WorkerRuntimes.ps1` stages both as worker data.

**Q.** Why did every custom-voice save fail with "The golden clip loudness scan returned no usable measurement"?
**A.** `loudnorm` writes its JSON summary at INFO and the scan ran at `-v error`, so stderr was empty and the writer parsed nothing. The scan now runs at INFO, locates the object by its `input_i` key, clamps golden targets into `loudnorm`'s ranges (I -70..-5, TP -9..0, LRA 1..50), and falls back to encoding without `loudnorm` while logging the scan failure at Error. `tests/StoneText.App.Tests/Voice/VoicePackageWriterRealAudioTests.cs` proves the real FFmpeg path; `VoicePackageWriterTests` holds the extraction, clamp, and fallback rules.

**Q.** Why did Voice review clips begin mid-sentence?
**A.** An overlong span without a sentence end cleared the pending span and restarted at the very next word, which could sit inside a sentence, so the review row opened mid-sentence. `ClipSlicer` now skips to the next sentence end after a drop, cuts only on terminal punctuation (closing quotes and brackets allowed), and no longer treats `;` or `:` as a cut point; `tests/StoneText.App.Tests/Voice/ClipSlicerTests.cs` holds it.

**Q.** Why did every spaCy model load break?
**A.** preshed 3.0.14 broke it: `build/pip-booknlp-constraints.txt` pins it out, and that pin is the guard; the publish proof that once caught it was deleted with the old build (historical).

**Q.** Why did a review-rows wait return one row as a hashtable?
**A.** A one-element array unrolls without the comma, so `.Count` reads the hashtable's keys: `return ,@($rows)` in `build/smoke/WorkerDesktop.ps1`.

**Q.** Why does `WindowPattern.Close()` no-op on a ghost desktop?
**A.** It returns success without closing; close through `Request-AppClose` / `Close-AppWindow`, a raw `WM_CLOSE`.

**Q.** Why did the picker selection desync when the workflow refused a voice?
**A.** `CastingViewModel.RestoreSelection` restores it; the `CastingManual` smoke proves it with its `attemptedStillUnchecked`, `attemptedUnchecked`, and `ownerChecked` fields.

**Q.** Why did `__pycache__` ship in the bundle?
**A.** Bytecode was written into the staged tree: `-B` leads every spawn site and `sys.dont_write_bytecode` covers the compile step. The bytecode scan that once refused a bundle carrying one was deleted with the old build (historical).

**Q.** Why did `dotnet format` report a phantom `WHITESPACE` error?
**A.** The one-line rule in [code-style.md](code-style.md) avoids it; the `.gitattributes` LF pin keeps CRLF from masking it. Never convert a file to CRLF to make a local format run pass.

**Q.** Why did one `Invoke-Formatter` pass leave text the same formatter would change? (Historical: the PowerShell formatter was deleted with the old build.)
**A.** The whitespace rules rewrite a one-line block and the brace rules re-space it; `{param($x) return $x}` is rewritten by the whitespace rules and re-spaced by the brace rules, so `Get-FormattedText` reformats to a fixpoint.

**Q.** Why did a captured `git cat-file blob` stream come back CRLF?
**A.** PowerShell's text round-trip does that; `Get-IndexBlobBytes` reads the bytes through `git checkout-index --prefix`, the only capture that survives the formatter's mixed-ending refusal. A child's stdout is the same fact: `ToolProcess.Run` reads the pipe as bytes and decodes UTF-8 afterwards, so `RunBinary` hands audio through untouched.

**Q.** Why did the pre-commit gate rewrite a partially staged file's unstaged half? (Historical: the pre-commit gate was deleted.)
**A.** `git diff --quiet` compares the working copy with the index, so the dirty check must be read before `update-index` moves it: `$worktreeClean` is read first.

**Q.** Why could a cleanup marker not be found without a snapshot?
**A.** `recovery.json` is the marker, deleted last and resolved through the conversion's own identity.

**Q.** Why could a screen pair two facts from two states of the book?
**A.** A conversion settles on a background thread and clears the book, so two readers can each be right and still describe a book that never existed. Take one `BookSnapshot` per screen update — `BookWorkflow.ReadSnapshot()` publishes the whole book under one gate, and `tests/StoneText.App.Tests/Casting/CastSnapshotRaceTests.cs` proves it.

**Q.** Why did the `ConversionRecovery` smoke assert the pre-#26 world?
**A.** Its scenario lacked the `cleanup-blocked` step and the verdict criteria that read it.

**Q.** Why was a chunk measured and committed as the one MP3 profile, whatever its provider wrote?
**A.** The conversion branched on nothing and measured one container: `TtsProviderDescription.NativeFormat` now feeds `NativeAudio.Measure(path, format)`, dispatched on the declared container, with `tests/StoneText.App.Tests/Conversion/NativeContainerConversionTests.cs` holding it.

**Q.** Why did "UIA cannot reach the Casting section" prove nothing?
**A.** The bundle was stale. Run `build/Invoke-Assemble.ps1` (which calls `build/Invoke-Publish.ps1`) before citing a smoke; that failure has no guard.

**Q.** Why did `PROCESS_MODE_BACKGROUND_BEGIN` fail with `ERROR_INVALID_PARAMETER` (87) on every child?
**A.** The mode is refused for a child this app creates, and the memory-priority variant returns `0xC000000D`; a class value carrying the background flag merely drops the flag. `ChildPriority.Apply` therefore sets `SetPriorityClass` and `NtSetInformationProcess(ProcessIoPriority)` as two calls, each read back before the resume, and the process-level IO hint covers threads the child creates later. A child inherits its parent's class, so read the values back through a separate process handle; `tests/StoneText.App.Tests/Audio/ToolProcessPriorityTests.cs` observes the running child from outside.

**Q.** Why did a fast provider eat a slow provider's chunks in a multi-provider book?
**A.** One shared position lets whichever lane reaches an index first take it, and a book-wide minimum capacity makes the slowest provider throttle every other one. Each provider's chunks now drain as one batch inside that provider's synthesis group, ordered by its lowest chunk index and at its own request width; groups run concurrently, one provider at a time inside a group, and the outgoing provider's resident workers are released at the batch boundary. `tests/StoneText.App.Tests/Conversion/SynthesisGroupTests.cs` proves it.

**Q.** Why did the concat demuxer join eight mixed MP3/WAV part members to 6.05 s with exit code 0?
**A.** `Header missing` on stderr was the only hint, and nothing compared the part with its inputs. One FFmpeg filter graph per part now normalizes each member, concatenates with one `concat` filter, and encodes once; `CommittedAudio.VerifyPart`, called from `ConversionExportRun.ExportPart`, fails the part when its duration disagrees with the summed 16.0065 s inputs, and `tests/StoneText.App.Tests/Audio/OpusPartEncoderTests.cs` plus `tests/StoneText.App.Tests/Conversion/ExportRealAudioWorkflowTests.cs` hold the proof.

**Q.** Why could the generated worker manifest record a `spacyModel.sha256` the pin table disagreed with, and no check caught it? (Historical: the manifest and its verifier were deleted with the old build.)
**A.** The per-file `pins` hashes were computed from the staged file's bytes at write time, so the wrong value lived only in the record's own field. `Assert-WorkerManifestSpacyPin` in the deleted `build/bundle/manifest/Models.ps1` compared it with `Get-WorkerPins` and named both hashes on disagreement; `Invoke-WorkerManifestSpacyPinSelfTest` proved the refusal in the old check run.

**Q.** Why could the committed `worker-manifest.json` only be reproduced on the machine that wrote it?
**A.** pip's `--target` console-script launchers embed the installing interpreter's absolute path, so every dist-info RECORD listing one hashed per machine, and `generatedAt` was a clock read. `Remove-VendoredConsoleScripts` drops the launchers and their RECORD rows, and the generated manifest carries no timestamp; the old pre-strip re-resolve check was deleted with the old build (historical).

**Q.** Why did chapter inclusion move a frozen book?
**A.** The included set is what `Analyze` sends and what a conversion plans its chunks from, so a toggle is a book mutation like import or review. `BookSnapshot` publishes each chapter as a value — conversion identity, spine position, source href, inclusion — where only identity plus spine position names a chapter, so a stale row cannot read or move a chapter of a replaced book; `ChapterRowViewModel` holds the value for its position and label only and reads inclusion from the live snapshot. `BookWorkflow.SetChapterIncluded` applies the toggle through the book gate and returns the published snapshot; a frozen book or a value naming no live chapter takes nothing and returns the unchanged truth. `tests/StoneText.App.Tests/Conversion/ConversionLockTests.cs` holds it.

The answers below cost a day to rediscover and no test states them.

**Q.** Why can `PYTHONDONTWRITEBYTECODE` never reach a worker child?
**A.** `-I` implies `-E`. `-B` is the only lever, and it must lead the argument list.

**Q.** Why does `py_compile.compile` need a `cfile`?
**A.** Without one it writes bytecode into the tree it compiles, and reaching a staged tree means writing into it.

**Q.** Which dist-info does the vendor dedupe keep?
**A.** The lexicographically last, not the newest version. Check it whenever a pinned package version moves.

**Q.** How is an isolated interpreter judged when it still performs a late `import site`?
**A.** spaCy's `weasel` does exactly that, so judge by `site_user_site_enabled`, `site_path_unchanged`, and the path set, not by the late flag alone.

**Q.** What does a hard link mean for a staged tree?
**A.** A name, not a copy: replacing the vendor tree leaves every earlier bundle name reading the old bytes, so the whole-tree swap must drop the staged runtime in the same step; deleting the scratch bundle never touches the cache bytes.

**Q.** When is a ready cast not a convertible cast?
**A.** `CastingReadiness` accepts empty reserved fallback rows when no participating provider declares `RequiresFallbackVoices`, but the conversion freeze still refuses while either fallback row has no voice. Only the `ConversionFailure` element names that reason; the status line names the stage alone.

**Q.** What is the conversion smoke's cleanup-pending state for?
**A.** The scenario holds `analysis/cleanup-lock.bin` open without sharing, so the run's single deletion site cannot remove the area while synthesis, export, and finalization complete: a cleanup that succeeds is invisible, because the success path ends at `Completed` with the work tree gone, and the blocked run settles at `Cleanup pending`. The resume in `build/smoke/scenarios/ConversionRecovery.ps1` does this, and regenerating `build/smoke/samples/ConversionRecovery.json` is what makes the sample the #26 proof. Do not "fix" a pending result by removing the lock: a run that reaches `Book complete` there proved nothing about cleanup failure.

**Q.** Why is the AppContainer network block still unmet?
**A.** Kernel-enforced network denial for the whole app+worker tree is provable with a no-capability AppContainer, but the scenario and its socket-probe interop were deleted with [#50](https://github.com/vadash/StoneText/issues/50) because the proof could not run here. On this machine (Windows 11 build 26100, non-admin, 2026-10-22) the interop was correct and the launch was blocked by filesystem ACLs, not by code.

**Q.** What does re-adding it need?
**A.** The AppContainer profile APIs (`CreateAppContainerProfile`, `DeriveAppContainerSidFromAppContainerName`, `DeleteAppContainerProfile`) are exported by `userenv.dll`; `user32.dll` and `advapi32.dll` do not export them. `ntdll!NtCreateLowboxToken` is not exported, so the lowbox-token approach is dead: the path is `CreateProcessW` with `PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES` (0x00020009) and zero capabilities. A container token's user and group SIDs are deny-only, so the container only traverses directories granting its package SID or `ALL APPLICATION PACKAGES`: launching under `C:\projects\…` without grants fails with `CreateProcessW` error 2, because a denied image open reports as file-not-found. Granting `(OI)(CI)RX` on the ancestor chain fixes it, and that chain starts at `C:\`, where `icacls` needs elevation. Run one elevated console under a finite deadline (about 60 s per grant, 900 s for a probe), grant `*<container-SID>:(OI)(CI)RX` on `C:\`, `C:\projects`, `C:\projects\_hobby`, `C:\projects\_hobby\StoneText`, `.work`, and `.work/scratch/smoke`, then launch the probe. A re-added scenario prints the SID and creates and deletes the profile and leaf grants per run.

Meanwhile the analysis scenarios use the production offline path and record `network.exercised = $false` honestly; the strict-loading proof is the bundle-local pins, not the network state.

**Q.** Why did the pre-push gate fail with `exec: pwsh: not found` from Git Extensions?
**A.** The client inherited a stale PATH missing the PowerShell 7 install dir, and the hook shim resolved `pwsh` from PATH alone: every shim in `build/tools/Set-GitHooks.ps1` now resolves it from PATH then the standard install location, and skips the gate loudly (exit 0 with a reason) instead of failing the push when no PowerShell 7 exists. Restarting the git client so it inherits the current PATH fixes the stale half.

**Q.** Why did a fresh `.work` fail on `Pinned get-pip.py hash mismatch` days after the pin was recorded?
**A.** `https://bootstrap.pypa.io/pip/get-pip.py` is a mutable URL: the host rewrites it whenever pip releases, so a hash pinned against it rots. It now carries no hash in `build/bundle/worker-install/Pins.ps1`, and `get_pip_sha256` is gone from the worker runtime spec and the generated `.work/cache/worker/worker-manifest.json`. Its bytes never ship: it only bootstraps pip, and `Stage.ps1` installs the pinned `pip-26.2.2` wheel with `--no-index --find-links`, so reproducibility still comes from that wheel's pin. Never re-pin this URL; the versioned `/pip/<version>/get-pip.py` path answers 404 for the pinned pip, so no immutable URL exists to pin.
