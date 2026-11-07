# Resolved investigations

One entry per failure, and one per fact no test states: the question names the symptom, the answer names the guard. Narrative belongs in the commit that fixed it; the guard is the truth, and nothing here is an instruction to change code. Read an entry only when its guard is what you are about to touch.

**Q.** Why did a resume-export fail with "Could not start worker process ...ffmpeg.exe"?
**A.** Chapter 217 of conversion 03e06bd2 is 174 chunks and 13,993 characters, so the 54,000-character rule planned it as one part, and 174 input paths plus 150 seam gaps built a command line past CreateProcessW's 32,767-character limit. `ChapterPartPlanner.Plan` now measures the exact `BundledOpusPartEncoder.EncodeArguments` vector of every planned part against a 30,000-character budget and halves an over-budget chunk run until every part fits, inside the chapter's own file-number block; `ChapterPartSpawnBudgetTests.Every_planned_part_fits_one_Windows_command_line` holds the literal vector and `ChapterPartPlannerTests` holds the split, the untouched chapters, and the group sizing.

**Q.** Why did a conversion fail with "nothing to synthesize: the text is empty" at one chunk?
**A.** BookNLP can emit a quotation record whose span is only the quotation marks, and the planner accepted it as dialogue, so ptts normalized that chunk to empty and exited. `SynthesisChunkPlanner.IsSpeakable` now keeps every segment and split piece with no letter or digit out of the frozen stream, and `ConversionRecovery.TryLoad` drops such chunks from a checkpoint written before that rule so the unfinished conversion resumes; `ChunkPlannerTests` and `ConversionResumeTests.UnspeakableChunk` hold both.

**Q.** Why did Casting open with empty provider columns until Refresh voices?
**A.** An import cleared the in-memory voice catalog and nothing saved it across launches: `BookWorkflow.Import`, reset, and recovery restore keep it, `CatalogCache` publishes the last completed read on the first frame, and `CatalogCacheTests` plus the `CastingManual` smoke guard both boundaries ([ADR-0029](adr/0029-catalog-survives-import-and-publishes-from-cache.md)).

**Q.** Why did Voice transcription reject an `.m4a` chapter with "file does not start with RIFF id"?
**A.** The STT worker's duration pre-check used Python's `wave` module, which opens RIFF/WAV only, even though `faster-whisper` decodes every container through PyAV. `workers/stt/worker.py` now reads duration through `av.open`, so WAV, MP3, and M4A/AAC pass the pre-check; `build/bundle/WorkerRuntimes.ps1` stages `workers/stt/fixture.m4a` beside the WAV fixture.

**Q.** Why did every custom-voice save fail with "The golden clip loudness scan returned no usable measurement"?
**A.** `loudnorm` writes its JSON summary at INFO and the scan ran at `-v error`, so stderr was empty and the writer parsed nothing. The scan now runs at INFO, locates the object by its `input_i` key, clamps golden targets into `loudnorm`'s ranges (I -70..-5, TP -9..0, LRA 1..50), and falls back to encoding without `loudnorm` while logging the scan failure at Error. `tests/StoneText.App.Tests/Voice/VoicePackageWriterRealAudioTests.cs` proves the real FFmpeg path; `VoicePackageWriterTests` holds the extraction, clamp, and fallback rules.

**Q.** Why did Voice review clips begin mid-sentence?
**A.** An overlong span without a sentence end cleared the pending span and restarted at the very next word, which could sit inside a sentence, so the review row opened mid-sentence. `ClipSlicer` now skips to the next sentence end after a drop, cuts only on terminal punctuation (closing quotes and brackets allowed), and no longer treats `;` or `:` as a cut point; `tests/StoneText.App.Tests/Voice/ClipSlicerTests.cs` holds it.

**Q.** Why did every spaCy model load break?
**A.** preshed 3.0.14 broke it: `build/pip-booknlp-constraints.txt` pins it out, and that pin is the guard.

**Q.** Why did a review-rows wait return one row as a hashtable?
**A.** A one-element array unrolls without the comma, so `.Count` reads the hashtable's keys: `return ,@($rows)` in `build/smoke/WorkerDesktop.ps1`.

**Q.** Why does `WindowPattern.Close()` no-op on a ghost desktop?
**A.** It returns success without closing; close through `Request-AppClose` / `Close-AppWindow`, a raw `WM_CLOSE`.

**Q.** Why did the picker selection desync when the workflow refused a voice?
**A.** `CastingViewModel.RestoreSelection` restores it; the `CastingManual` smoke proves it with its `attemptedStillUnchecked`, `attemptedUnchecked`, and `ownerChecked` fields.

**Q.** Why did `__pycache__` ship in the bundle?
**A.** Bytecode was written into the staged tree. `-B` leads every worker spawn site, in `WorkerLaunchOptions.cs` and in each runtime spec's launch arguments, so a fetched runtime tree stays free of `__pycache__`.

**Q.** Why did `dotnet format` report a phantom `WHITESPACE` error?
**A.** The one-line rule in [code-style.md](code-style.md) avoids it; the `.gitattributes` LF pin keeps CRLF from masking it. Never convert a file to CRLF to make a local format run pass.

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

**Q.** Why must the vendored tree drop console-script launchers?
**A.** pip's `--target` launchers embed the installing interpreter's absolute path in every dist-info RECORD row, so a bundle copied from the build machine would carry that path; `Remove-VendoredConsoleScripts` drops the launchers and their RECORD rows in every runtime unit.

**Q.** Why did chapter inclusion move a frozen book?
**A.** The included set is what `Analyze` sends and what a conversion plans its chunks from, so a toggle is a book mutation like import or review. `BookSnapshot` publishes each chapter as a value — conversion identity, spine position, source href, inclusion — where only identity plus spine position names a chapter, so a stale row cannot read or move a chapter of a replaced book; `ChapterRowViewModel` holds the value for its position and label only and reads inclusion from the live snapshot. `BookWorkflow.SetChapterIncluded` applies the toggle through the book gate and returns the published snapshot; a frozen book or a value naming no live chapter takes nothing and returns the unchanged truth. `tests/StoneText.App.Tests/Conversion/ConversionLockTests.cs` holds it.

The answers below cost a day to rediscover and no test states them.

**Q.** Why can `PYTHONDONTWRITEBYTECODE` never reach a worker child?
**A.** `-I` implies `-E`. `-B` is the only lever, and it must lead the argument list.

**Q.** Which dist-info does the vendor dedupe keep?
**A.** The lexicographically last, not the newest version. Check it whenever a pinned package version moves.

**Q.** What does a hard link mean for a staged tree?
**A.** A name, not a copy: replacing the vendor tree leaves every earlier bundle name reading the old bytes, so the whole-tree swap must drop the staged runtime in the same step; deleting the staged worker tree never touches the cache bytes.

**Q.** When is a ready cast not a convertible cast?
**A.** `CastingReadiness` accepts empty reserved fallback rows when no participating provider declares `RequiresFallbackVoices`, but the conversion freeze still refuses while either fallback row has no voice. Only the `ConversionFailure` element names that reason; the status line names the stage alone.

**Q.** What is the conversion smoke's cleanup-pending state for?
**A.** The scenario holds `analysis/cleanup-lock.bin` open without sharing, so the run's single deletion site cannot remove the area while synthesis, export, and finalization complete: a cleanup that succeeds is invisible, because the success path ends at `Completed` with the work tree gone, and the blocked run settles at `Cleanup pending`. The resume in `build/smoke/scenarios/ConversionRecovery.ps1` does this, and regenerating `build/smoke/samples/ConversionRecovery.json` is what makes the sample the #26 proof. Do not "fix" a pending result by removing the lock: a run that reaches `Book complete` there proved nothing about cleanup failure.

**Q.** Why is the AppContainer network block still unmet?
**A.** Kernel-enforced network denial for the whole app+worker tree is provable with a no-capability AppContainer, but the scenario and its socket-probe interop were deleted with [#50](https://github.com/vadash/StoneText/issues/50) because the proof could not run here. On this machine (Windows 11 build 26100, non-admin, 2026-10-22) the interop was correct and the launch was blocked by filesystem ACLs, not by code.

**Q.** What does re-adding it need?
**A.** The AppContainer profile APIs (`CreateAppContainerProfile`, `DeriveAppContainerSidFromAppContainerName`, `DeleteAppContainerProfile`) are exported by `userenv.dll`; `user32.dll` and `advapi32.dll` do not export them. `ntdll!NtCreateLowboxToken` is not exported, so the lowbox-token approach is dead: the path is `CreateProcessW` with `PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES` (0x00020009) and zero capabilities. A container token's user and group SIDs are deny-only, so the container only traverses directories granting its package SID or `ALL APPLICATION PACKAGES`: launching under `C:\projects\…` without grants fails with `CreateProcessW` error 2, because a denied image open reports as file-not-found. Granting `(OI)(CI)RX` on the ancestor chain fixes it, and that chain starts at `C:\`, where `icacls` needs elevation. Run one elevated console under a finite deadline (about 60 s per grant, 900 s for a probe), grant `*<container-SID>:(OI)(CI)RX` on `C:\`, `C:\projects`, `C:\projects\_hobby`, `C:\projects\_hobby\StoneText`, `.work`, and `.work/scratch/smoke`, then launch the probe. A re-added scenario prints the SID and creates and deletes the profile and leaf grants per run.

Meanwhile the analysis scenarios use the production offline path and record `network.exercised = $false` honestly; the strict-loading proof is the bundle's own model paths and `HF_HOME`, not the network state.

**Q.** Why did the pre-push gate fail with `exec: pwsh: not found` from Git Extensions?
**A.** The client inherited a stale PATH missing the PowerShell 7 install dir, and the hook shim resolved `pwsh` from PATH alone: every shim in `build/tools/Set-GitHooks.ps1` now resolves it from PATH then the standard install location, and skips the gate loudly (exit 0 with a reason) instead of failing the push when no PowerShell 7 exists. Restarting the git client so it inherits the current PATH fixes the stale half.
