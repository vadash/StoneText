# StoneText v1 specification — acceptance record and implementation status

Status: **requirements settled; this document is the acceptance record and implementation status**. StoneText is a personal-use, self-contained portable Windows 11 application that turns English EPUB books into character-voiced audiobooks, one book at a time. The v1 requirements live in the v1 epic and its eight linked resolution comments; the approved planning handoff snapshot is pinned at blob `f919422` ([docs/v1-spec.md at f919422][handoff-spec]), linked from the handoff resolution comment. This document holds exactly two kinds of truth: the acceptance record and the implementation status (the 2026-10-23 architecture pass, and the manual cast of issue #20). Nothing in the acceptance record has been executed against an implementation, and this document makes no runtime claims for anything not yet exercised (see [Evidence limits](#evidence-limits-observed-vs-unexercised)).

Authoritative sources, in precedence order:

1. The v1 epic [Implement StoneText v1: EPUB-to-audiobook workflow and portable Windows application][epic] — user stories and implementation decisions; decision detail lives in the eight resolution comments it links.
2. The approved handoff: [Agree the implementation-ready v1 spec and documentation handoff][handoff] and the requirements snapshot it approved, pinned at [docs/v1-spec.md at f919422][handoff-spec].
3. The architecture-pass epic [Architecture pass: one worker-client module, fast test tier, conversion workspace, lean view models, single-source docs][arch-pass] — the pass's decisions; the landed state is recorded in this document only.
4. Supporting repository docs: glossary [`CONTEXT.md`](../CONTEXT.md), [ADR-0001: WPF with isolated Python workers](adr/0001-wpf-with-isolated-python-workers.md), [Windows runtime research](research/windows-runtime.md), and the resolved-investigation records in [`docs/history.md`](history.md).
5. The planning map [StoneText v1 specification and extensible TTS architecture][map] remains the index of decisions; it does not restate detail.

Where older project notes conflict with the linked resolutions, the resolutions win (e.g., Edge requested concurrency is **2**, not 5; `edge-tts` receives one **narrow pinned patch**, it is not used fully unchanged).

Personal-use scope: the repository is not intended for sharing or distribution. No licensing review, redistribution-compliance, or sharing-facing work is in scope ([Set v1 dependency and model distribution requirements][distribution]).

---

## Contents

- [Implementation status: the architecture pass (#28)](#implementation-status-the-architecture-pass-28)
- [Implementation status: the manual cast (#20)](#implementation-status-the-manual-cast-20)
- [Acceptance record](#acceptance-record)
- [Evidence limits: observed vs unexercised](#evidence-limits-observed-vs-unexercised)

---

## Implementation status: the architecture pass (#28)

The architecture pass landed on `main` on 2026-10-23 via #29–#35. Product behavior is unchanged, and [ADR-0001](adr/0001-wpf-with-isolated-python-workers.md) stands. What landed, and where it lives:

### Worker-client module

The deep module `src/StoneText.App/WorkerClient/` — core type `WorkerClientMachine`, constructed with an `IWorkerTransport` — owns the whole JSON-lines protocol state machine: handshake, run event loop, cancel grace loop, EOF/exit checks, stderr drain, and the single-flight line reader. Its interface stays run-options-in / outcome-out. Options and outcome records are unified on shared bases, and timeout defaults are single-homed in `WorkerClientRun.Default*` (Edge budgets in `EdgeProviderOptions`). Two thin adapters sit on the same machine: `BookNlpWorkerClient` (`src/StoneText.App/Analysis/BookNlpWorkerClient.cs`) — request building, progress forwarding, failure translation — and `EdgeWorkerClient` (`src/StoneText.App/Edge/EdgeWorkerClient.cs`), which keeps Edge category mapping and provider-qualified voice identities; Edge hardening is covered by one scripted theory. On the Python side there is one protocol source, `workers/shared/protocol.py` (stream framing, request parsing, stdout redirection), vendored into both `workers/booknlp/` and `workers/edge/` by `build/Invoke-WorkerBundle.ps1` and publish staging.

### Transport seam

The transport seam sits inside the module: `internal interface IWorkerTransport` — a line source plus a child handle. The production adapter `ProcessWorkerTransport` associates children with the Job Object via `JobObject`; the test adapter `ScriptedWorkerTransport` lives under `tests/StoneText.App.Tests/Infrastructure/`. The malformed-response / version-mismatch / EOF / correlation / cancel-failure matrix runs in-process scripted — no interpreter spawns.

### Conversion workspace

`internal sealed class ConversionWorkspace` (`src/StoneText.App/Workspace/ConversionWorkspace.cs`) owns the book project's work tree and its conversion gates: the `WorkAreas` layout (areas: analysis, native, tmp, preview), `ExtractionDirectory`, `AnalysisPaths` (returns `AnalysisLocations{InputFile, OutputDirectory, ResultFile}`), `PreviewFilePath`, the one-attempt analysis gate (`EnsureAttemptAllowed` / `MarkAttempted`), fresh-import invalidation via `CreateConversionTree`, and the single-flight analysis run scope (`BeginAnalysisRun` → `AnalysisRunScope`, exactly-once settle) with `IsAnalysisInFlight` and `CancelAnalysis`. Callers ask the workspace instead of recomputing paths or restating rules.

### Two-tier testing policy

Fast is the default: `build/Invoke-Checks.ps1` runs `Tier!=Slow` only — the workflow seam, the scripted-transport matrix, and pure units, with no real processes. The slow tier is opt-in: `-Slow` adds `Tier=Slow`; slow tests carry `[Trait("Tier","Slow")]` and prove the real-process surfaces — worker bootstrap, job ownership/kill/EOF, and the production Edge offline probe. Fixture builds are cached across runs (StagedCopy skip-if-identical staging; incremental child host). The MediaPlayer preview proof lives in the desktop smoke scenario `build/smoke/Invoke-DesktopSmoke.ps1`. Review/merge/casting-preference tests exercise the pure CharacterReview module from canned analysis output, with no analyze pipeline. View models are the UI shell: gates read workflow truth (`IsAnalyzing` projects `BookWorkflow.IsAnalysisInFlight`), with no 1:1 forwards, and selection uses native WPF controls (ListBox Extended/Single + CollectionViewSource gender grouping); the deep preview core is intact. Run rules — when to run the slow tier — live in `AGENTS.md`; this record does not duplicate them.

Also in the pass: the `EdgeWorkerClient` migration onto the shared machine, CharacterReview pure-module tests from canned analysis output, and view models reduced to the UI shell.

---

## Implementation status: the manual cast (#20)

Issue #20 landed on `main` in three slices on 2026-10-23/24: the workflow cast seam, the role-centric casting screen, and this slice's desktop smoke plus documentation. [ADR-0001](adr/0001-wpf-with-isolated-python-workers.md) stands.

### Workflow cast seam

`src/StoneText.App/Workflow/CastState.cs` holds the cast vocabulary: `CastRole` (narrator and one unknown speaker always present, then ranked characters), `CastAssignment` (provider-qualified voice plus manual provenance), `CastReadiness`, and the catalog-refresh outcomes (fresh / kept stale / failed). `BookWorkflow` owns the state: `RefreshCatalog` keeps the last success stale-marked through an outage, `CastRoles`, `AssignVoice` (a voice reserved by another role is refused without state change), `IsVoiceReserved`, `SetCastingPreference` (whole-row override; raw evidence and suggestions are never rewritten), and the `Readiness` gate — complete only when every role holds an assignment that is available in the current **non-stale** catalog and pairwise distinct, with problems naming exactly the deficient roles. Assignments are keyed by role key, so renames and merges never orphan them. Casting state is in-memory per conversion: a fresh import resets it, and nothing persists across an app restart (persistence is #9).

### Manual casting screen

`src/StoneText.App/ViewModels/CastingViewModel.cs`, `CastRoleRowViewModel.cs`, `CastingRowViewModel.cs`, and the casting section of `MainWindow.xaml`: one active role row drives the picker below it. Role rows carry the assignment text, the readiness problem, and — for characters only — the casting-preference editor. Picker rows are the normalized catalog grouped by metadata gender and narrowed by the accent filter (US + UK on by default, other accents off until broadened); the filter governs offered rows only, so the active role's own choice and every reserved voice stay visible, and a voice the catalog dropped stays as a retained row with its reason. A reserved voice reads crossed out and its select control is disabled; the workflow's refusal is the enforced rule. Readiness is a status TextBlock ("The cast is ready." or the deficient roles by name), never a button. Preview stays strictly one at a time through the real Synthesize operation. Every row carries a stable automation id (`CastingRoleRow:{role}`, `CastingRow:{voiceId}`, `CastingReadiness`, `CastingStaleNotice`, `CastingFilter{Us,Uk,Other}Accents`, `CastingRolePreference`).

### Deterministic desktop smoke and evidence

`build/smoke/Invoke-DesktopSmoke.ps1 -Scenario CastingManual` (opt-in by name; its real BookNLP analysis makes it minutes-scale) drives the fresh-published app end to end on an isolated desktop with the foreground guard: import, real offline big-model analysis, a review merge down to one character, catalog refresh, narrator/unknown-speaker/character assignments, the reserved-voice refusal, filter narrowing with out-of-filter retention, the preference editor, and the outage path — stale notice, blocked readiness, retained choices — followed by recovery to "The cast is ready.". The app has no provider override seam, so the scenario stages the deterministic fixture worker (`tests/fixtures/workers/edge_fixture_worker.py`) over the bundle's `workers/edge/worker.py` in its own app copy and flips `catalog-ok` / `catalog-outage` through a per-spawn control file; the catalog is the fixture, never the live Edge service, and the evidence says so. Every assertion lands in `casting.*` fields of `.work/smoke/smoke-report.json` plus per-state screenshots under `.work/smoke/evidence/`, and the scenario fails on any assertion failure or a stolen foreground.

Deferred by design: automatic casting (#21) — the preference is recorded evidence, never an automatic assignment; the conversion gate and conversion itself (#22+) — readiness is a status the later gate reads; cast persistence (#9).

---

## Acceptance record

Future acceptance — nothing below has been executed against an implementation. Each row: scenario → concrete expected outcome. Sources linked.

### v1 acceptance

| # | Scenario | Expected outcome | Source |
| --- | --- | --- | --- |
| A1 | Fresh Windows 11 without global Python/FFmpeg/.NET/VC-redist assumptions: extract, then relocate APP to a path with spaces/non-ASCII and launch from a different working directory | With the separate DATA root configured, app starts; workers load native packages/DLLs from APP; representative whole-book big-model analysis with strict checkpoint loading completes with network blocked; saved native audio exports through bundled FFmpeg/Opus without network; reconnect only for new Edge catalog/preview/synthesis; zero hidden downloads, global state/PATH changes, symlink/build-machine paths, or system-temp generated executables | [Choose the Windows application stack and source/data folder layout][stack], [Set v1 dependency and model distribution requirements][distribution] |
| A2 | Measurements on the target class | Recorded: peak big-model RAM; analysis time with the 4-thread profile; extracted bundle size; peak per-conversion working disk; bundle manifest with exact interpreter/package/model/SDK/runtime/binary versions + hashes | [Choose the Windows application stack and source/data folder layout][stack] |
| A3 | Native 96 kbps through the pinned Python patch (node probe does not cover this) | Synthesized Edge audio is MP3, 24 kHz, mono, 96 kbps; no re-encode/transcode path exists; refusal/no audio surfaces as synthesis failure | [Define the TTS provider interface from Edge and Phonon constraints][provider], [Define the TTS provider interface from Edge and Phonon constraints — 96 kbps probe comment][provider-probe] |
| A4 | All four split priorities (period/comma/space/hard limit) | Splitting is lossless: concatenating chunks reproduces the span byte-for-byte, no empty chunks, no cross-boundary splits | [Define the TTS provider interface from Edge and Phonon constraints][provider] |
| A5 | Unsupported provider option requested | Rejected with a typed invalid/unsupported-request failure — not ignored, not translated | [Define the TTS provider interface from Edge and Phonon constraints][provider] |
| A6 | Stale/missing catalog voice | Stale catalog shown marked stale during outage; saved choice retained; missing voice blocks new use with visible reason; never erased | [Define the TTS provider interface from Edge and Phonon constraints][provider] |
| A7 | Empty/partial provider audio | Treated as synthesis failure; nothing committed; partial output discarded | [Define the TTS provider interface from Edge and Phonon constraints][provider] |
| A8 | Cancellation mid-synthesis | No fallback attempt; running requests released via the worker's real cancellation path; late results neither committed nor played; committed chunks retained | [Define the TTS provider interface from Edge and Phonon constraints][provider] |
| A9 | Casting boundary cases | A-B-C dialogue discourages A/C sharing; unknown turns affect distance; chapter boundaries create no edges; skipping the most frequent character works (no top-N); exhausted female US/UK pool reuses only eligible auto voices or blocks visibly; manual takeover relocates auto users, never the user's choice; narrower filter never rewrites a saved cast; identical recast inputs → identical output; reopening never recasts | [Define character ranking, voice reservations, and automatic casting][casting] |
| A10 | Chapter edge view | First 5 + last 5 rows with dedup (≤10-row books show all rows once); unchecked chapters skipped by analysis and generation | [Define v1 analysis review and EPUB import behavior][import], [Agree the implementation-ready v1 spec and documentation handoff][handoff] |
| A11 | Fixed-sentence preview | Every voice previews exactly `The quick brown fox jumps over the lazy dog.`; one at a time; new selection stops the previous; player closed before temp-file deletion; failures visible without substitution | [Define character ranking, voice reservations, and automatic casting][casting], [Choose the Windows application stack and source/data folder layout][stack], [Agree the implementation-ready v1 spec and documentation handoff][handoff] |
| A12 | Native preview compatibility on clean Windows 11 | Edge MP3 opens, plays audible audio, stops on new selection/cancel, closes before deletion, reports failure without fallback; WPF `MediaPlayer` also plays a 24 kHz mono 16-bit PCM WAV fixture without shipping Phonon; missing media support exposed, codecs never silently downloaded | [Choose the Windows application stack and source/data folder layout][stack] |
| A13 | Interruption before checkpoint | Import/NLP/review/casting restart; no claimed partial NLP resume | [Define saved projects and resumable generation][recovery] |
| A14 | Interruption during TTS with out-of-order chunk completions | Resume reuses only valid committed chunks in original text order; no recasting, no original EPUB needed; corrupt chunk regenerates; no skipped/false-completed speech | [Define saved projects and resumable generation][recovery] |
| A15 | Out-of-order bounded parallelism | 2 concurrent Edge requests + 4 FFmpeg jobs stay bounded; deterministic text/output order independent of completion order | [Define saved projects and resumable generation][recovery], [Define chapter Opus outputs and balanced long-chapter splitting][export] |
| A16 | Offline export-only resume | Finish TTS, then disable Edge/network: export/finalize complete from valid saved audio | [Define saved projects and resumable generation][recovery] |
| A17 | Interrupted Opus export / one corrupt chunk | Completed chunks/parts retained; only missing/invalid work redone; no intact chunk resynthesized; partial part files never committed | [Define saved projects and resumable generation][recovery], [Define chapter Opus outputs and balanced long-chapter splitting][export] |
| A18 | Split threshold and planning | 54,000 chars / 30 chunks → one part; 54,001 / 31 → two groups of 16+15; contiguous groups differ by ≤1; single oversized chunk stays one intact part; >2-estimated-hour chapters handled; empty-speech chapters produce no part; no lost/duplicated/reordered chunks | [Define chapter Opus outputs and balanced long-chapter splitting][export] |
| A19 | Numeric names, >100 parts, player tags | Ordinary chapters use `000100.opus`, `000200.opus`; parts increment by one; after any overflow, next chapter starts at the next multiple of 100 greater than the preceding final number; names stay unique/ordered with whole-book widened padding beyond six digits; player-facing track titles stay numeric, with no inherited chapter-name/spoiler tags; book title/author/track numbers allowed | [Define chapter Opus outputs and balanced long-chapter splitting][export] |
| A20 | Frozen export policy | Snapshot bitrate/complexity govern the whole conversion; mid-conversion config edits apply only to the next conversion or after explicit discard/restart; invalid quality settings rejected, never defaulted | [Define chapter Opus outputs and balanced long-chapter splitting][export], [Choose the Windows application stack and source/data folder layout][stack] |
| A21 | Metadata copies and cleanup | Both copies written with identical bytes before finalization; either write failing blocks cleanup and resumes finalization; parent copy survives deleting the audio folder; later books never overwrite it; interrupted cleanup resumes cleanup only; completed conversion leaves only final Opus + metadata | [Define saved projects and resumable generation][recovery], [Agree the implementation-ready v1 spec and documentation handoff][handoff] |
| A22 | Bootstrap/config | Invalid/missing config and absent/unwritable DATA fail clearly naming file/field/path, no fallback; restart reads edits; invalid quality/concurrency values rejected; moved DATA works after updating `data_root` with relative records | [Choose the Windows application stack and source/data folder layout][stack] |
| A23 | Name collisions | Same-name books and Windows-invalid/reserved/over-80-char source names get distinct safe folders/metadata names without overwrite; fresh UUID per conversion; no rename while resuming | [Choose the Windows application stack and source/data folder layout][stack] |
| A24 | Singleton/locks | Two app copies in one login session → exactly one starts (different app/DATA paths included); same DATA from another Windows session excluded; crash releases locks; a leftover lock file alone never blocks or triggers deletion | [Choose the Windows application stack and source/data folder layout][stack] |
| A25 | Process lifetime | UI termination leaves no worker/FFmpeg orphans and no late committed output (Job Object kill-on-close); workers emit protocol on stdout only; failure/EOF/malformed responses can never be mistaken for completion | [Choose the Windows application stack and source/data folder layout][stack] |
| A26 | Reserved-voice and unknown-speaker invariants | Narrator ≠ unknown speaker ≠ character voices; user-selected voices never shared or auto-reused; one unknown-speaker voice, no gender classifier | [Define v1 analysis review and EPUB import behavior][import], [Define character ranking, voice reservations, and automatic casting][casting] |
| A27 | Difficult EPUB and full workflow | File-based spine order remains authoritative despite differing TOC/headings; excluded cover/notes are absent from NLP and audio; ranked counts use quotation records, combine after manual merge and retain original identities/aliases; rename works without attribution editing; mistaken BookNLP clusters remain an explicit best-effort limitation; import/analysis failure never becomes a complete result; Auto cast cannot start conversion, and incomplete/conflicting casts cannot pass Start converting | [Define v1 analysis review and EPUB import behavior][import], [Define character ranking, voice reservations, and automatic casting][casting] |
| A28 | Failed checkpoint, discard and protected data | Failed snapshot write starts no TTS; during unfinished conversion casting/previews and another book are unavailable; explicit Discard removes only owned work/partial outputs and keeps source EPUB, committed final outputs/metadata, other books, custom voices, and app models; cleanup failure stays pending and blocks another book until explicit recovery/discard | [Define saved projects and resumable generation][recovery], [Choose the Windows application stack and source/data folder layout][stack] |
| A29 | Changed synthesis profile/runtime inputs during recovery | Known synthesis-affecting input mismatch stops visibly; restore frozen inputs or explicitly discard/restart, never mix old and new chunks; missing voice blocks only new synthesis, retaining valid completed audio and allowing export-only recovery; remote Edge backend reproducibility is not promised | [Define saved projects and resumable generation][recovery], [Define the TTS provider interface from Edge and Phonon constraints][provider] |

### Future-only acceptance (contract correctness, shipped with Phonon/v2)

| # | Scenario | Expected outcome | Source |
| --- | --- | --- | --- |
| F1 | Fallback identity/reuse (future build) | After Edge synthesis failure only, the assigned available Phonon fallback runs once for the same chunk; recovery records the actual Phonon voice; chunks stay reusable when Edge recovers; no fallback on cancel/preview/invalid config/missing voice/local failure; regeneration via Edge is explicit | [Define the TTS provider interface from Edge and Phonon constraints][provider] |
| F3 | Custom package lifecycle (future build) | Add/Edit/Replace preserve/rotate UUID and hash per the future-only custom-package contract; rename + reopen keeps identity and book references; deleting the download leaves the managed copy; same-filename tensors are distinct packages; external tensor change invalidates verification and stale audio; missing gender/locale stay visibly unknown; malformed/failed voices cannot convert and get no fallback audio | [Define future custom-voice assets and metadata ownership][custom-voice] |
| F4 | Chunk limit with fallback (future build) | Roles with fallback use min(primary, fallback) limits before either provider generates | [Define the TTS provider interface from Edge and Phonon constraints][provider] |
| F5 | Cross-book reuse (v2+) | Artifacts retain all deliberate assignments and effective automatic assignments with distinct provenance, preferences, and algorithm revision, allowing later best-effort preservation without turning automatic choices into manual pins; no v1 code path performs matching | [Define character ranking, voice reservations, and automatic casting][casting], [Define saved projects and resumable generation][recovery] |

## Evidence limits: observed vs unexercised

Observed during planning (host: AMD Ryzen 5 1600, 6 physical/12 logical cores, 17,098,334,208 bytes RAM):

- Native Edge 96 kbps proven **only** via the unmodified ready-made `node-edge-tts@1.2.11` requesting `audio-24khz-96kbitrate-mono-mp3` (`en-US-AriaNeural`; FFprobe: MP3, 24,000 Hz, mono, 96,000 bit/s, 4.152 s) — not through the planned Python patch, not a service SLA, not every voice ([Define the TTS provider interface from Edge and Phonon constraints — 96 kbps probe comment][provider-probe]).
- FFmpeg 8.1.1 mono/VBR/compression-7 encode+decode exercised on **synthetic** inputs at 24/32/48 kbps targets; `-minrate`/`-maxrate` confirmed unread by the libopus wrapper. Not a real-speech bitrate envelope ([Define chapter Opus outputs and balanced long-chapter splitting — encoder-option comment][export-encoder]).
- Partition planning smoke-checked in memory (54,000/30 → 30; 54,001/31 → 16+15; 72,000/40 → 20+20; 112,500/63 → 21+21+21; oversized single chunk → one part). Deterministic math only, no speech durations.
- EPUB spine inspection of the user's example (58 XHTML entries). BookNLP exercised **small-model, CPU only**. Host hardware inspected. Phonon research exercised Windows CPU synthesis with an inspected catalog tensor ([Phonon runtime, custom voice assets, and future adapter constraints][phonon-research]); this does not verify the user's Studio download or ship Phonon in v1.

Observed during implementation of the manual cast (issue #20, deterministic fixture-worker seam tests plus the `CastingManual` smoke run of 2026-10-24, fresh publish, real offline BookNLP analysis, UIA-driven published app):

- Catalog normalization against the six-voice fixture (en-US/en-GB accents, en-AU and de-DE non-filtered accents, a missing Gender, a Deprecated status, a "Characters" group name): gender and accent from metadata fields only; deprecated voices listed but unavailable with their service status as the reason.
- Refresh outcomes at the workflow seam and through the screen: fresh, kept-stale (stale notice shown, previous catalog retained), and failed-with-no-prior-success (visible dialog on a first-fetch outage).
- Reservations: a voice another role chose reads crossed out, its select control is disabled, a toggle attempt is refused, and a forced container-level selection of the reserved row is refused twice over — the assignment and readiness stay untouched and the checked box returns to the role's current choice; the saved voice stays the owner's choice after a role-switch round-trip.
- Accent filter: narrowing hides only unowned off-filter rows (the unowned deprecated UK voice disappears, both reserved voices stay visible and unselectable, readiness unchanged); the active role's own choice stays selected, retained, and counted out-of-filter; broadening restores the hidden rows.
- Casting preference: the character-row editor commits through the workflow and survives refreshes (readback Female ↔ Female).
- Readiness: "Not ready: …" naming the deficient roles before the catalog and before assignments; "The cast is ready." once every role holds a distinct available voice against a fresh catalog; blocked again with retained choices while stale; ready again after recovery.
- Run hygiene: the analysis worker exits before casting starts, no orphan workers, foreground preserved, exit code 0; the whole scenario finished in ~2.5 minutes against a 10-minute wall-clock cap.
- Known evidence quirk: the per-state screenshots render the window frame with a blank WPF client area (PrintWindow cannot capture the hardware-rendered surface), so state evidence is the report JSON and UIA reads; the images prove window presence only.

Explicitly **not exercised** — implementation acceptance, never publishable as proven: the pinned Python patch at runtime; the portable bundle and its relocation/DLL completeness; big-model RAM/time on Windows; clean-Windows WPF playback of native files; strict-checkpoint big-model loading; every acceptance-record scenario. For the manual cast specifically not exercised: the live Edge catalog or synthesis through the casting screen (the smoke's catalog is the deterministic fixture; the live service is covered separately by the opt-in `EdgePreview` scenario for preview paths), automatic casting (#21), the conversion gate and conversion start (#22+), and persistence of the cast across a restart (#9). Full verification-limit inventory: [Windows runtime research §1](research/windows-runtime.md). Exact dependency/SDK pins, hashes, and benchmarks are required implementation engineering under the settled ownership policy ([Choose the Windows application stack and source/data folder layout][stack]) — not missing user decisions.

<!-- Issue link definitions. Visible link text is the issue's full title; the definitions point at the authoritative resolution/evidence comments. [handoff] is the handoff ticket itself; [provider-probe] and [export-encoder] are evidence comments on their issues; [handoff-spec] is the pinned pre-implementation spec snapshot; [epic] and [arch-pass] are the requirements and architecture epics. -->

[map]: https://github.com/vadash/StoneText/issues/1
[phonon-research]: https://github.com/vadash/StoneText/issues/4
[import]: https://github.com/vadash/StoneText/issues/6#issuecomment-6317888519
[casting]: https://github.com/vadash/StoneText/issues/7#issuecomment-6319309205
[provider]: https://github.com/vadash/StoneText/issues/8#issuecomment-6323332987
[provider-probe]: https://github.com/vadash/StoneText/issues/8#issuecomment-6322599840
[recovery]: https://github.com/vadash/StoneText/issues/9#issuecomment-6323867066
[export]: https://github.com/vadash/StoneText/issues/10#issuecomment-6324592654
[export-encoder]: https://github.com/vadash/StoneText/issues/10#issuecomment-6324460619
[stack]: https://github.com/vadash/StoneText/issues/11#issuecomment-6325957778
[handoff]: https://github.com/vadash/StoneText/issues/12
[distribution]: https://github.com/vadash/StoneText/issues/13#issuecomment-6320343065
[custom-voice]: https://github.com/vadash/StoneText/issues/14#issuecomment-6321272119
[epic]: https://github.com/vadash/StoneText/issues/15
[arch-pass]: https://github.com/vadash/StoneText/issues/28
[handoff-spec]: https://github.com/vadash/StoneText/blob/f91942234aff3ea47eabf69ef178f13bceec3404/docs/v1-spec.md
