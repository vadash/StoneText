# StoneText v1 specification — implementation handoff

Status: **approved planning handoff; not implementation**. The user approved this spec and its acceptance scenarios on 2026-10-22. This is the implementation-ready v1 specification for StoneText: a personal-use, self-contained portable Windows 11 application that turns English EPUB books into character-voiced audiobooks. It consolidates every resolved decision so an implementer can build v1 without reopening product questions. It specifies contracts and observable behavior; it does not prescribe code structure beyond the accepted module layout, and it makes no runtime claims for anything not yet exercised (see [Evidence limits](#20-evidence-limits-observed-vs-unexercised)).

Authoritative sources, in precedence order:

1. The eight user-confirmed decision resolutions on GitHub (linked per section below). Decision detail lives there; this spec restates it operationally and links each section's source.
2. This document's three user-approved handoff additions, recorded in [Agree the implementation-ready v1 spec and documentation handoff][handoff-additions]: (a) one spec file at `docs/v1-spec.md` reusing existing docs instead of new ADR/research/glossary files; (b) the chapter edge view shows the **first 5 and last 5 rows, deduplicating overlaps**; (c) the fixed preview sentence is exactly `The quick brown fox jumps over the lazy dog.`
3. Supporting repository docs: glossary [`CONTEXT.md`](../CONTEXT.md), [ADR-0001: WPF with isolated Python workers](adr/0001-wpf-with-isolated-python-workers.md), [Windows runtime research](research/windows-runtime.md).
4. The planning map [StoneText v1 specification and extensible TTS architecture][map] remains the index of decisions; it does not restate detail.

Where older project notes conflict with the linked resolutions, the resolutions win (e.g., Edge requested concurrency is **2**, not 5; `edge-tts` receives one **narrow pinned patch**, it is not used fully unchanged).

Personal-use scope: the repository is not intended for sharing or distribution. No licensing review, redistribution-compliance, or sharing-facing work is in scope ([Set v1 dependency and model distribution requirements][distribution]).

---

## Contents

**Product and workflow:** [1. Product definition](#1-product-definition) · [2. End-to-end workflow](#2-end-to-end-workflow) · [3. Minimal UI](#3-minimal-ui) · [4. Import: file-based chapters and edge exclusions](#4-import-file-based-chapters-and-edge-exclusions)

**Review and casting:** [5. Analysis review: ranking, rename/merge, limitations](#5-analysis-review-ranking-renamemerge-limitations) · [6. Casting](#6-casting)

**Synthesis and export:** [7. TTS provider seam](#7-tts-provider-seam) · [8. Text chunks: exact lossless split rule](#8-text-chunks-exact-lossless-split-rule) · [9. Conversion records and lifecycle](#9-conversion-records-and-lifecycle) · [10. Audio export (Opus)](#10-audio-export-opus) · [11. Preview playback](#11-preview-playback)

**Platform:** [12. Application architecture: WPF/.NET 10 with isolated Python workers](#12-application-architecture-wpfnet-10-with-isolated-python-workers) · [13. Configuration](#13-configuration) · [14. Hardware and resource profile](#14-hardware-and-resource-profile) · [15. Paths, sanitation, collisions, containment](#15-paths-sanitation-collisions-containment) · [16. Portable distribution constraints](#16-portable-distribution-constraints)

**Contracts beyond v1:** [17. Future-only contracts (specified now, not shipped in v1)](#17-future-only-contracts-specified-now-not-shipped-in-v1) · [18. v1 exclusions](#18-v1-exclusions)

**Acceptance and evidence:** [19. Implementation acceptance matrix](#19-implementation-acceptance-matrix) · [20. Evidence limits: observed vs unexercised](#20-evidence-limits-observed-vs-unexercised)

---

## 1. Product definition

One book at a time, sequentially. Import an English EPUB, run BookNLP analysis on a CPU big model, review characters, assign voices (manual + deterministic automatic casting), convert the included chapters to spoiler-free Ogg Opus audio with per-character voices, and keep the audiobook plus a cast metadata record. v1 synthesis is **Edge-only and requires internet**; the portable bundle itself installs nothing and works offline only for analysis and export-only resume. Local BookNLP analysis must work with the network unavailable ([Set v1 dependency and model distribution requirements][distribution]).

## 2. End-to-end workflow

Lifecycle ([Define saved projects and resumable generation][recovery]; singleton and paths from [Choose the Windows application stack and source/data folder layout][stack]):

1. **Launch / bootstrap.** Acquire the session mutex (§15.4), then load and validate `<APP>/config.json` (§13). Acquire the configured DATA-root lock before reading or mutating book work. Invalid config, missing/unwritable DATA root, or an already-running instance/locked DATA root fails visibly and exits. If a valid unfinished conversion exists under `<DATA>/work/`, offer **Resume** or **Discard** before another book (§9).
2. **Import.** User picks an EPUB; a conversion UUID is allocated; extraction reads the spine as chapters (§4).
3. **Chapter inclusion.** Edge view with inclusion checkboxes (§4). Unchecked chapters are skipped by analysis and generation.
4. **Analyze.** One BookNLP big-model CPU process (§12, §14). No persisted progress; interruption here restarts import/analysis.
5. **Review.** Ranked rename/merge review (§5). No per-line correction.
6. **Cast.** Narrator and unknown speaker first, then characters (§6). Mandatory previews (§11). `Auto cast` fills skipped characters; it never starts conversion.
7. **Checkpoint.** When the cast passes the validity gate, save the conversion snapshot before the first TTS request. If saving fails, TTS does not start (§9.2).
8. **Synthesize.** Bounded parallel Edge chunks; commit completed chunks (§9.3).
9. **Export.** Ordered Opus parts per chapter as their chunks complete (§10).
10. **Finalize.** All outputs plus both metadata copies committed (§9.6).
11. **Cleanup.** Remove the conversion's owned temporary tree; keep final Opus files and metadata (§9.6).

Branches: TTS/export/finalize interruption → explicit Resume reuses committed work only (§9.3–§9.5). Pre-checkpoint interruption → restart import/analysis/casting. Discard removes only app-owned working data and partial outputs for that conversion — never the original EPUB, custom voice packages, unrelated files, or committed final outputs/metadata.

## 3. Minimal UI

Exactly these surfaces; anything not listed is out of v1 ([Define v1 analysis review and EPUB import behavior][import], [Define character ranking, voice reservations, and automatic casting][casting], [Choose the Windows application stack and source/data folder layout][stack]):

- Import control and chapter edge view with inclusion checkboxes.
- Review list: characters ranked by dialogue-passage count, with aliases and representative dialogue samples; per-character **rename** and **manual merge** actions.
- Casting screen: narrator and unknown speaker first, visually separated; characters ranked by descending dialogue-passage count; voice picker grouped male / female / metadata-unknown; user-selected voices crossed out and unavailable; accent filter (default US + UK); per-character editable casting preference; a preview play button beside every voice; `Auto cast` (shows how many characters will be filled; result or specific blocked rows visible/editable); `Recast automatic characters` (applies the current filter/pool, preserving manual choices); `Start converting` (enabled only by the §6.6 validity gate).
- Conversion progress and failures: visible per-stage failures naming the failing chunk/reason; resume/discard prompt after interruption; cleanup-pending indicator.
- Errors for bootstrap problems naming the file/field/path.

No settings dialog, no chapter merge/split editor, no attribution/per-line editor, no accuracy score or exhaustive-review gate, no preview editor, no synthesis-control editor, no codec picker, no finished-audiobook player, no cross-book cast library.

## 4. Import: file-based chapters and edge exclusions

([Define v1 analysis review and EPUB import behavior][import]; count approved in [Agree the implementation-ready v1 spec and documentation handoff][handoff])

- One spine XHTML document is one chapter. Preserve EPUB spine order; never infer chapter boundaries from the table of contents, headings, or filenames. Books with several chapters per XHTML, or a chapter spanning several XHTML files, keep the file-based interpretation. No chapter merge/split editor.
- After import, show the **first 5 and last 5** chapter rows (by spine position) with inclusion checkboxes, **deduplicating overlaps**: a book with 10 or fewer rows shows every row once. The edge view is a presentation setting, not a chapter interpretation rule.
- Users uncheck unwanted entries (e.g., cover/information pages); unchecked chapters are skipped by analysis and generation. Do not silently identify/remove front matter or notes, or relocate footnotes.
- Exercised example (not a general-corpus claim): `New Life As A Max Level Archmage_154_to_209.epub` — 58 spine entries, all XHTML; unchecking `Text/Cover.xhtml` and `Text/0000_Information.xhtml` leaves 56 chapter documents.

## 5. Analysis review: ranking, rename/merge, limitations

([Define v1 analysis review and EPUB import behavior][import])

- Present characters ranked by dialogue-passage count with aliases and representative dialogue samples. Retain **rename** and **explicit manual merge**; no additional automatic merges by similar names. BookNLP's clusters are the initial analysis, not guaranteed identities.
- Out of v1: per-line speaker correction, splitting an incorrectly combined BookNLP character, full-book annotation workflow, exhaustive-review approval gate, accuracy score. A mistaken merge can remain uncorrected. Merge UI must not grow into an attribution editor.
- Unknown dialogue gets **one** user-chosen unknown-speaker voice — unresolved dialogue has no gender evidence, and no classifier or gender heuristic may be added. This voice is separate from the narrator and excluded from both manual character voices and the automatic remainder pool.
- Import/analysis failures are visible failures, never a presented-as-complete result. Best-effort attribution, no correctness guarantee.

## 6. Casting

([Define character ranking, voice reservations, and automatic casting][casting]; provider-qualified identity from [Define the TTS provider interface from Edge and Phonon constraints][provider])

### 6.1 Ranking and manual casting

- Narrator and the one unknown speaker appear first and **require** explicit user-selected voices; they must differ from each other and from all character voices. No top-N control or main-cast cutoff; users may skip any character.
- **One BookNLP quotation record = one dialogue passage**, regardless of word count, wrapping, or rendered lines. Count only included chapters, combined after manual merges. Equal counts tie-break by stable character identity. BookNLP mention counts are not dialogue counts. Analysis identities stay whole-book; passages map to source chapter spans.
- Every user-selected voice is a **reserved voice**: crossed out in the picker, unavailable to any other role, and removed from every automatic eligible pool. No user-selected voice is ever shared by two roles or reused automatically.

### 6.2 Suitability filters

- Accent filter defaults to **US + UK** (Edge `en-US`/`en-GB` map to these tags; US = American English, UK = British English). Users can enable more English accent tags. The filter governs the visible choices and automatic casting; do not mix unselected accents silently.
- Changing the filter never silently changes or clears saved choices: current choices stay visible and selected even outside the new filter. An explicit **Recast automatic characters** action applies the current pool; manual choices stay fixed.
- Each character has an editable **casting preference**: male, female, or unrestricted (voice suitability, not gender identity). BookNLP referential evidence: he/him/his → suggests male; she/her → suggests female; absent/other/tied/conflicting evidence → unrestricted. Merged characters with disagreeing suggestions are conflicting unless the user overrides. Numeric scores are not calibrated confidence; no threshold.
- Manual choices may use any gender group. Preference filters automatic casting only. Metadata-unknown-gender voices are a separate picker group, unlabeled, and eligible only for unrestricted automatic casting.
- If the eligible pool for a character is empty, ask the user to broaden accents, relax that preference, or change a manual reservation. Never silently reuse a manual voice, override a preference, broaden accents, or substitute another provider.

### 6.3 Proximity graph

Built from ordered dialogue passages within each included chapter, after manual merges:

- Pair of passages **1 dialogue turn apart → weight 3; 2 turns → 2; 3 turns → 1**. Sum over all qualifying passage pairs for each unordered pair of distinct characters. No self-edges; no edges across chapter boundaries.
- Unknown-speaker passages occupy turns but are **not** nodes. Narration does not occupy a dialogue turn and does not reset proximity. This is turn proximity, not scene detection.

### 6.4 Deterministic weighted greedy coloring

- Process automatic characters by **descending total proximity weight → descending dialogue-passage count → stable character identity** (the identity ordering must be fixed and stable; its concrete form is implementation engineering).
- For each character, among eligible voices (accent filter ∩ gender preference ∩ not user-reserved) prefer, in order: (1) **lowest added weighted collision cost** against already-assigned neighbors; (2) an **unused** voice; (3) the character's **existing eligible automatic choice**; (4) the **least-used** eligible voice; (5) **stable provider-qualified voice identity**. No random seed; identical inputs produce identical output; no reshuffle on repeat.
- Pool exhaustion may force collisions: minimization goal, not guaranteed coloring or global optimum. Automatic assignments do **not** reserve against later manual choices: a manual takeover relocates affected automatic characters to eligible alternatives (or marks them visibly unassigned with a reason if none exist) and preserves unaffected assignments.
- Ordinary reopening/rendering never reruns casting. Changes to manual reservations repair only affected automatic assignments; broader optimization is explicit Recast, which prioritizes eligibility/reservations and fewer nearby collisions, then preserves previous assignments among equally good choices.

### 6.5 Provenance and persistence boundary

Preserve effective **manual and automatic** assignments with distinct `manual`/`auto` provenance (§9.2). Automatic choices never become user-settled by being saved. Future tuning/reuse intends to preserve all deliberate choices and as many automatic assignments as feasible (fixed manual choices + preferences for previous automatic choices); cross-book matching/reuse is v2+ and must not be implemented or forced (§17.3).

### 6.6 Validity gate and transition

Two separate actions: `Auto cast`, then `Start converting`. No extra confirmation dialog. `Start converting` is enabled only when narrator, unknown speaker, and **all** speaking characters have valid available assignments with no reservation conflicts and no unresolved casting failures. Manually filling every role enables conversion without an automatic pass. `Auto cast` never starts synthesis; it displays its result or specific blocked rows.

## 7. TTS provider seam

([Define the TTS provider interface from Edge and Phonon constraints][provider])

### 7.1 Operations

Three operations plus ordinary initialization/shutdown — semantics, not signatures:

1. **Describe**: stable provider ID; online/local requirement; application chunk-limit constant (§8); usable concurrency; supported provider-specific controls; initialization/availability status with reason.
2. **Catalog**: normalized voice records (§7.2) plus source/version/freshness information, or a visible catalog failure. Refresh is an explicit request to the same operation — no second registry or plugin framework.
3. **Synthesize**: given one provider-qualified voice, one text chunk, supported settings, a caller-owned temporary output destination, and a cancellation signal, produce a completed native audio file or a typed failure/cancellation. The completed result declares actual provider/voice, native codec/container, sample rate, channels, measured duration, effective synthesis profile/settings, and applicable asset/runtime/model identity. No word/sentence timestamp data.

Adapters hide package request construction, transport splitting, loading, native errors, and cancellation. The shared generation module owns ordered chunks, scheduling, completion persistence, and future fallback; the shared audio module owns decoding and Opus export. No provider learns BookNLP characters, casting rules, book-project schemas, or output naming. Initialization (bundled runtime/model paths, networking/timeouts) belongs to adapter setup, not saved voice identity. Shutdown releases network/runtime resources and cancels unfinished work.

### 7.2 Voice identity and normalized catalog records

- A voice reference is **`(provider, voice_id)`**. Canonical provider IDs: `edge`, `phonon`. Display names, accent tags, filenames, absolute paths, and character aliases are never identity. Applies to narrator, unknown speaker, manual/automatic assignments, reservations, previews, and future fallback choices.
- Edge built-ins use the service `ShortName`; Phonon built-ins use the exact upstream `voice_id`; retain built-in vs custom origin.
- Normalized record: reference, built-in/custom origin, display name, optional description, gender (`male`/`female`/`unknown`), English locale/accent when known, metadata provenance/source revision, availability/problem reason. No age field. Normalize `en-US`→US, `en-GB`→UK; preserve unknown metadata as unknown; a catalog group name (e.g., `characters`) is not an accent; never mine descriptions or infer gender/accent from names.
- Edge maps its live catalog into this record. Keep the last successful catalog during an outage, **marked stale**; stale cache does not establish online availability. Never erase a saved choice because refresh failed or a voice disappeared; a known missing/unusable voice blocks new use with a visible reason; an online catalog voice stays network-required (an earlier preview never certifies permanent availability).

### 7.3 Edge adapter and the pinned output patch

- Native Edge output: **24 kHz, 96 kbps mono MP3** (`audio-24khz-96kbitrate-mono-mp3`). Keep the ready-made Python `edge-tts` package and apply **one narrow, pinned patch** that selects this format, updating the hardcoded output-format string, the related bitrate constant, and dependent calculations/comments — otherwise retain upstream protocol, synthesis, and maintenance behavior. No custom protocol client, runtime monkey-patching, or Node runtime. This patch is the only authorized package change and explicitly overrides the earlier use-unchanged rule for audio output only ([Define the TTS provider interface from Edge and Phonon constraints][provider], exercising evidence in [Define the TTS provider interface from Edge and Phonon constraints — 96 kbps probe comment][provider-probe]).
- 96 kbps is the selected quality target, not a promised service maximum or universal guarantee. Refusal or no audio is a synthesis failure; never silently downgrade to 48 kbps or transcode 48→96.
- Provider defaults for synthesis controls; unsupported options are **rejected**, not ignored or translated into invented equivalents. No speed/pitch/volume editor in v1.

### 7.4 Typed failures and cancellation

- Failure categories: provider unavailable/network-service failure; missing/unusable voice; invalid or unsupported request/settings; synthesis/no-valid-audio failure; local output/storage failure. Preserve provider ID and useful native reason; package exceptions are never the caller contract. Cancellation is its own outcome. Never suppress a failure into apparent success or erase the user's assignment.
- Successful synthesis means the native file is fully finalized, decodable, with positive measured duration for nonempty speech (§9.3).
- Cancellation stops scheduling new work, signals running operations, and stops playback where applicable, as promptly as the provider permits (no instant-preemption promise). The adapter must close/release its active request/generator/runtime stream — avoid the Edge synchronous wrapper that leaves an uncancellable worker. Results arriving after cancellation are neither newly committed nor played.
- **No application retry loop**; the ready-made package's own internal recovery is retained. v1 stops failed work visibly and allows later explicit Resume. No fallback, no silent downgrade.

## 8. Text chunks: exact lossless split rule

([Define the TTS provider interface from Edge and Phonon constraints][provider])

- BookNLP attribution spans supply dialogue roles; intervening source text is narration. Build ordered source-role spans for included chapters; subdivide only oversized spans. Never cross narrator/dialogue, speaker, or chapter boundaries.
- The provider chunk-limit constant is **2,000 Unicode characters**, tunable per provider, application policy (not a service byte limit or token guarantee). v1 uses the primary provider limit; when future fallback is enabled for a role, use the **minimum** of primary and fallback limits before generating either provider (§17.1).
- For text exceeding the limit, split at the **last `.` at or before the limit; otherwise the last `,`; otherwise the last space; otherwise at the limit without cutting a Unicode character**. Split **after** the separator, retaining it. Repeat for the remainder. Preserve text order and content exactly: no skipped or duplicated punctuation, no empty emitted chunks. No sentence parser, no abbreviation rules.
- The provider package may still split further for its own protocol needs; StoneText does not replace the Edge splitter and does not promise the 2,000-character policy prevents every provider error. Never merge audio by arbitrary MP3 byte cuts.

## 9. Conversion records and lifecycle

([Define saved projects and resumable generation][recovery]; paths in §15.3)

One-and-done conversion: UTF-8 JSON, `schema_version: 1`, three record kinds. Record semantics below; exact filenames fixed in §15.3.

### 9.1 Checkpoint

Immediately before the first TTS request — after the cast passes the validity gate — save the complete snapshot. If saving fails, do not start TTS. Import, inclusion, NLP, review, and casting have **no persisted progress**; interruption before the checkpoint restarts them. After interruption, the app offers Resume or Discard before another book; resume is explicit, never automatic.

### 9.2 Conversion snapshot (saved once)

Contains everything TTS and export need, without the original EPUB or another NLP run; frozen for the conversion:

- `schema_version`, conversion/book UUID, source EPUB filename/title and content hash (source path informational only).
- Extraction/analysis/chunking/casting algorithm and model/profile revisions. No random seed (casting is deterministic).
- Ordered chapter identities, spine positions, titles, inclusion choices; ordered chunks with stable index/ID, chapter ID, role ID, exact speech text, text hash.
- Book-scoped analysis character identities and aliases, edited display names, explicit merge membership, casting preferences, counts. Original identities survive manual merges; same names across books are not the same character.
- Narrator/unknown/character effective assignments as `(provider, voice_id)` with `manual`/`auto` provenance — concrete automatic choices saved without becoming manual pins. Accent selections, preferences, algorithm revision retained for future tuning.
- Effective synthesis profile/settings, provider/model/runtime/content identities where applicable, and the frozen output policy (§10). Future fallback references retain their explicit role mapping without replacing primary assignments (§17.1).

Changing frozen inputs (text, chapters, merges, cast, synthesis profile, output policy) requires explicitly discarding and restarting the conversion. Provider concurrency is scheduling, not audio content.

### 9.3 Recovery record and completion semantics

Atomically updated after committed work; running/pending work is inferred from the snapshot minus valid committed results (no persisted worker/process state):

- Schema version, conversion UUID and snapshot hash, phase (`tts` / `export` / `finalize`), optional actionable last failure.
- Per completed chunk: chunk ID, input fingerprint, **actual** provider/voice/profile (and applicable asset/runtime/model identities), relative native-audio path, content hash, declared format properties, measured duration.
- Per completed chapter part: ordered input-result identities, output-policy identity, relative final path, content hash, format, measured duration.

**Completion invariant**: a chunk is complete only when its native audio is finalized, decodable, has positive duration for nonempty speech, **and** its result record is committed. Write audio and JSON via sibling temporary files and atomic replacement; commit the record only after the file is ready. A crash before commit leaves an uncommitted file that is discarded/regenerated — never assumed complete. Temporary output, file existence, or library return alone is insufficient.

**Reuse invariant**: reuse requires the same snapshot/chunk text, the same primary/effective profile inputs, and an intact matching result file — verify the saved hash and valid audio before trusting completion. Missing/corrupt audio is missing work, never silently skipped. Display-metadata changes or concurrency settings never alter audio identity. Edge's remote backend is not hashable: record known package/output-profile identity without promising deterministic remote audio.

### 9.4 Failure, cancellation, invalidation

- TTS failure: stop new scheduling, report the failing chunk/reason, stop unfinished operations. Committed chunks remain; partial audio and late uncommitted results are discarded. Cancellation has the same retained-completion boundary. No app retry loop, silent downgrade, or skipped speech; explicit Resume attempts missing work.
- Assigned voices that are missing/unusable/unverified stay selected and **block new synthesis with a reason, without substitution**. Valid completed audio stays retained; export-only resume does not require an available TTS voice/provider (works offline).
- Synthesis-affecting asset/runtime/profile inputs changing mid-conversion: stop with a visible mismatch; restore the original inputs or discard/restart. Never mix stale and new chunks.
- Text/output order is preserved independently of concurrent completion order. A chapter is exported only when **every** required chunk is valid — no apparent success with missing dialogue/narration. Chunk intermediates are retained for the whole unfinished book, including already-exported chapters, until finalization succeeds.
- Export failure preserves completed TTS and valid completed parts; Resume regenerates only missing/invalid outputs and never resynthesizes intact chunks. Partial part files are not committed outputs.

### 9.5 Exported book metadata (final record)

- Contents: schema version, conversion/book UUID, source provenance, normalized analyzed character/alias/merge data, display names, casting preferences, all effective manual/automatic provider-qualified choices, casting inputs/revision, and the completed-output inventory (§10: relative numeric filename, source chapter identity/spine position, part index/count, source chunk identities, actual duration, audio properties, effective output policy). Future fallback results identify actual generated voices separately from primary choices (§17.1).
- Excluded: native-audio paths, running jobs, temporary paths, raw NLP files, required absolute source/model paths. Lasting book/cast metadata, not a resumable project. Original chapter titles may remain in JSON provenance; the player-facing audio surface stays numeric (§10.3).
- **Two identical byte copies**: one beside the Opus files inside the audio folder, one directly under `<DATA>/books/` with the same book-specific collision-safe name (§15.3). The parent copy exists to survive deleting the audio folder on a phone. Later books never overwrite it.

### 9.6 Finalization and cleanup

- Finalize only after **every** required Opus output is committed and validated **and** both metadata copies are safely written with identical content. If export or either metadata write fails, retain recovery/intermediates and resume the unfinished work. Never overwrite unrelated existing output/metadata silently.
- Cleanup is idempotent and removes only the current conversion's owned temporary tree: extracted text, raw NLP outputs, native TTS chunks, incomplete audio, preview audio, snapshot, recovery records. Keep the finalization recovery marker until temporary data is removed; interruption during cleanup resumes cleanup only. If deletion fails, show cleanup pending, keep final output/metadata intact, and prevent a new book until Resume-cleanup or explicit Discard.
- Success leaves final Opus files + exported metadata only. A completed export can never resume or re-export; a new conversion is a new book.

## 10. Audio export (Opus)

([Define chapter Opus outputs and balanced long-chapter splitting][export]; encoder evidence in [Define chapter Opus outputs and balanced long-chapter splitting — encoder-option comment][export-encoder])

### 10.1 Exact settings

- FFmpeg **libopus**: `-c:a libopus -b:a 48k -vbr on -ac 1 -compression_level 7 -application audio` → Ogg Opus `.opus`, mono, VBR on, nominal **48 kbps**, compression level 7. Decode native provider audio and encode once — no intervening lossy format, no MP3 byte concatenation, preserve chunk order and existing audio pauses. No silence detection, trimming, or crossfades.
- 24 kHz provider input is supported directly (no upsampling claim); Opus players/FFprobe may report a 48 kHz decode rate.
- Do not pass `-minrate`/`-maxrate` — the libopus wrapper does not read them; nominal VBR is not an enforced 24–48 kbps envelope. `-q:a` is unsupported by this wrapper; `-threads` is not a libopus speedup.
- User overrides of nominal bitrate and compression level via config only. Validate against the bundled encoder (bitrate target 500–256,000 bit/s mono wrapper range; normal speech choices 24/32/48 kbps; complexity 0–10) and **reject invalid values** — no silent fallback/default. Mono/VBR/container is the frozen v1 format contract; no codec picker.
- Effective audio-export settings freeze into the snapshot before TTS (§9.2). Mid-conversion edits require explicit discard/restart. FFmpeg job concurrency is scheduling, not audio identity.

### 10.2 Part planning (exact formula)

Per nonempty included chapter with `C` = Unicode characters of included speech text (including whitespace/punctuation, excluding EPUB markup) and `N` = ordered synthesis chunks:

1. `P = min(N, max(1, ceil(C / 54000)))` parts. Exactly 54,000 characters stays one part. 54,000 is a fixed code constant (150 wpm × 60 min × 6 chars/word planning estimate), not a measured narration rate and not a user setting. No duration measurement, midpoint search, silence threshold, or linguistic timestamp triggers; no separate rule beyond two hours.
2. Partition the ordered chunks into `P` **contiguous** groups: each gets `floor(N / P)` chunks; the first `N mod P` groups get one extra. Every chunk appears exactly once; group counts differ by at most one. Never rebalance by text length or synthesized duration. Worked examples: 72,000 chars / 40 chunks → 20+20; 112,500 / 63 → 21+21+21; 54,001 / 31 → 16+15.
3. Part boundaries fall only between complete chunks. An oversized single chunk stays one intact part even if far longer than an hour — never resplit or resynthesize for export. (A chunk boundary may still interrupt a continuing sentence; the §8 splitter does not guarantee utterance boundaries.)
4. A chapter with no included speech produces no audio part and no manufactured empty audio; it keeps its source identity in book metadata without an audio inventory entry.

### 10.3 Spoiler-free numeric naming and tags

- Number **nonempty included audio chapters in export order** (not spine position; chapters without audio take no number). At least six digits, zero-padded; within a chapter, base = chapter number × 100, part file = base + zero-based part index: `000100.opus`, `000200.opus`; chapter one split three ways → `000100.opus`, `000101.opus`, `000102.opus`, chapter two still starts at `000200.opus`.
- **>100 parts**: keep incrementing the part index; the next chapter starts at the next multiple of 100 greater than the preceding chapter's final number, preserving uniqueness and order without capping part count or changing ordinary names. Beyond six digits, widen the zero padding for the whole book so lexical order stays numeric.
- Strip inherited chapter/EPUB titles from audio metadata. Player-visible track title = numeric stem; album/book title and known author may remain; consecutive track numbers order parts. No source chapter titles, spoiler comments, chapter-name tables, or intermediate-chunk filenames in the player-facing surface. Cast/aliases stay out of audio tags.

### 10.4 Scheduling and recovery

- Configurable FFmpeg **job concurrency, default 4**, independent of TTS concurrency. One job = one output part = one FFmpeg process; bounded queue, never one process per chapter launched eagerly. Validate positive integers. No auto-scaling to CPU cores.
- Start a chapter's export only after all its chunks are committed and valid; TTS continues for other chapters while ready parts export. Preserve source/output order independently of completion order.
- Part grouping and numeric allocation are deterministic from the frozen snapshot + output policy; recovery restores those identities rather than renumbering valid outputs. Actual duration is measured for validation/inventory, never a signal to re-split. Export-only resume needs no Edge connection.

## 11. Preview playback

([Choose the Windows application stack and source/data folder layout][stack], [Define the TTS provider interface from Edge and Phonon constraints][provider]; sentence approved in [Agree the implementation-ready v1 spec and documentation handoff][handoff])

- Mandatory: one play button beside every voice, including the selected voice. Sample text is exactly `The quick brown fox jumps over the lazy dog.` — never book text; no preview editor.
- Preview uses the same Synthesize operation with the selected voice/provider; Edge previews require internet. **One preview at a time**: a new selection stops/cancels the previous one; late responses are ignored; the player is closed to release the file before temporary audio is deleted; playback errors are visible. No fallback, no voice substitution, no permanent preview cache.
- Play the finalized **native file directly** with WPF `System.Windows.Media.MediaPlayer` (Edge MP3; future Phonon PCM WAV) — no mandatory FFmpeg-to-WAV step, no lossy intermediate.
- Previews are disposable and unavailable during conversion. No Opus playback is inferred from MP3/WAV previews, and no finished-audiobook player ships in v1.

## 12. Application architecture: WPF/.NET 10 with isolated Python workers

([Choose the Windows application stack and source/data folder layout][stack]; rationale in [ADR-0001](adr/0001-wpf-with-isolated-python-workers.md); packaging facts in [Windows runtime research](research/windows-runtime.md))

- **C# WPF on .NET 10 LTS**, `net10.0-windows`, `win-x64`, **self-contained folder publish** with the WindowsDesktop runtime. No installed-.NET requirement, no single-file extraction, no .NET Framework, no preview runtime, no browser/Node UI, no installer, no PATH/registry changes. Pin a supported SDK and runtime patch in build manifests (10.0.13 is the current *runtime patch* as of 2026-10-21, supported to 2028-11-14 — not an SDK version); carry runtime fixes in rebuilt bundles.
- **One C# project, internal modules** (no pass-through assembly layers): UI/view-models (no blocking NLP/network/audio work on the dispatcher); **book processing** (EPUB extraction/reading order, source-character mapping, analysis normalization, review, casting; its BookNLP adapter hides Python/model details); **conversion** (frozen snapshot, bounded scheduling, commits, recovery/discard, finalization, cleanup); **persistence** (JSON/file operations, relative identities); **TTS providers** (Describe/Catalog/Synthesize adapters); **audio** (validation/duration, ordered decode + Opus export, native preview playback; launches bundled FFmpeg/FFprobe directly); **Windows process control** (explicit binary paths, child environments, process lifetime, singleton, data-root exclusion).
- **Python workers**: BookNLP and Edge run in separate processes with isolated, separately pinned package trees — CPython 3.12-baseline **Windows x64 embeddable distribution with vendored packages** (never copied dev venvs). Python 3.12 is the compatibility baseline; exact tested interpreter/package/model versions + hashes are frozen in build manifests (implementation engineering, §19).
- **IPC**: versioned UTF-8 JSON, one object per line over redirected stdin/stdout, correlation IDs for concurrent requests. Bulk book text/results and audio travel as caller-owned **files** (no base64 audio, no whole-book messages). stdout carries protocol only; diagnostics go to stderr; both pipes drained asynchronously. Protocol-version mismatch, premature EOF, worker exit, and malformed responses are **visible failures, never success**. No local HTTP server, no runtime package-manager calls.
- **Process lifetime**: start the one NLP worker for analysis and exit it before casting/conversion — the big model is never resident during TTS/export. Use an **async Edge worker** with its real cancellation/shutdown path (not the uncancellable synchronous wrapper). Own all workers and FFmpeg children in a Windows **Job Object** with `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`, handle retained in the main process only, children associated before their work runs, no breakaway. Graceful cancel/shutdown first; killing unfinished processes must not turn partial files into committed results. A UI crash closes the job; recovery follows the snapshot/result rules — no orphaned synthesis.

## 13. Configuration

([Choose the Windows application stack and source/data folder layout][stack])

- `<APP>/config.json`, user-edited; **no settings dialog**, no AppData fallback, no hidden defaults, no runtime downloads. Loaded and validated at launch; edits take effect after restart (no watcher).
- Initial shape: `schema_version: 1`, `data_root` (user-entered absolute path; the shipped example leaves it unset), `edge.concurrency: 2`, `export.concurrency: 4`, `export.bitrate_bps: 48000`, `export.compression_level: 7`. Chunk-limit and chapter-split constants are code policy, not config. Future Phonon gets its own section when integrated.
- Missing/malformed JSON, invalid settings, or absent/unwritable root: clear error naming the file/field/path, then exit. Validate export overrides (§10.1) and scheduling values (positive integers).
- Restarting during an unfinished conversion preserves the snapshot and offers recovery. Scheduling values may change on restart, but **audio-content settings come from the frozen snapshot**, never newly edited config; a bitrate/complexity edit applies to the next conversion or an explicit discard/restart.
- Moving the app folder does not change the data root; moving DATA requires updating `data_root` (internal references stay relative). No automatic user-data migration.

## 14. Hardware and resource profile

([Choose the Windows application stack and source/data folder layout][stack]; model inventory in [Windows runtime research §4–§5](research/windows-runtime.md))

- **Support target** (not a measured minimum): Windows 11 x64, 16 GB RAM, ≥ 4 physical CPU cores, SSD, **CPU-only** BookNLP English big model, no GPU requirement.
- Ship the big model — three checkpoints `entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model`, `coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model`, `speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model` — plus pinned complete HF tokenizer/config/torch-weight snapshots for `google/bert_uncased_L-6_H-768_A-12` and `google/bert_uncased_L-12_H-768_A-12` (shared by coref/speaker), the selected spaCy English model, and BookNLP package data. First-party metadata totals ≈ **1.9 GB of model assets** — not the expanded bundle size, not a RAM minimum.
- Exactly **one** BookNLP process; set Torch intra-op and relevant BLAS/OpenMP CPU threads to **4** and inter-op to **1** before model work — a responsiveness policy, not a promise of exactly four OS threads. No core-count autoscaling, no second analysis process.
- Requested concurrency (independently configured, capacity-capped, never unbounded eager tasks): **Edge 2** (5 is explicitly *not* the launch default), **FFmpeg jobs 4**, future Phonon 2 (§17.1). A single non-concurrent runtime must never be advertised as parallel capacity; settings above usable capacity display as capped.
- Stream ordered native-audio decoding/export; never hold whole-book PCM in RAM; no permanent decoded-audio cache. Disk/RAM/I-O failures use the visible-failure and retained-completion rules — no silent chapter skips, no model downgrade.
- **Not measured** (must be measured before publishing support claims, §19): big-model Windows runtime/RAM, complete extracted bundle size, per-book peak temporary disk, clean relocated ML loading. The small-model CPU probe proves neither.

## 15. Paths, sanitation, collisions, containment

([Choose the Windows application stack and source/data folder layout][stack]; [AGENTS.md containment](../AGENTS.md))

### 15.1 Source layout

| Path | Responsibility |
| --- | --- |
| `src/StoneText.App/` | One WPF project; internal UI/view-model, book-processing/casting, conversion, persistence, TTS provider, audio, Windows process-control modules |
| `workers/booknlp/`, `workers/edge/` | Python worker source, project metadata, separate dependency locks |
| `tests/`, `tests/fixtures/` | Behavioral C#/Python tests, small deterministic fixtures; no generated/model caches |
| `docs/`, `docs/adr/`, `docs/research/` | Spec/architecture, durable rationale, cited research |
| `build/` | Packaging scripts/manifests and narrow owned dependency patches, not build output |
| `.work/` | Disposable Git-ignored build/probe/download/install/cache/temp/release-staging root — never source, never permanent user data |

Planned locations, not a generated scaffold.

### 15.2 Bundle layout (portable)

| Path | Contents |
| --- | --- |
| `<APP>/StoneText.exe` + adjacent publish files | Self-contained WPF/.NET 10 output |
| `<APP>/config.json` | User-edited bootstrap/config |
| `<APP>/workers/booknlp/`, `<APP>/workers/edge/` | Shipped worker code |
| `<APP>/runtime/booknlp/`, `<APP>/runtime/edge/` | Separate x64 embeddable CPython, relative `._pth`, vendored packages, required native DLLs |
| `<APP>/runtime/ffmpeg/ffmpeg.exe`, `ffprobe.exe` | Opus-capable FFmpeg tools; no user PATH dependency, no ffplay |
| `<APP>/models/booknlp/big/` | Three complete checkpoints |
| `<APP>/models/huggingface/` | Complete pinned local snapshots/cache; no build-machine symlink targets |
| `<APP>/models/spacy/` | Selected complete English pipeline, loaded via explicit model location |

Runtimes/models are immutable application assets resolved from the executable's directory — never cwd, home defaults, registry Python, or dev venvs. Relative `._pth` includes vendored packages + worker code; no ambient site-packages, no `PYTHONPATH`. Set worker model paths explicitly; normalize BookNLP's known Windows filename handling; HF loading is bundle-local and offline — a missing asset is a visible failure, never a download. Apply strictly checked BookNLP pins with owned narrow compatibility patches — no blanket `strict=False`, no research shim, no hidden model mismatch ([Set v1 dependency and model distribution requirements][distribution]). Include required non-OS VC runtime/native DLLs app-locally with explicit/package-local resolution; Windows 11 system DLLs are the baseline; passing imports on the dev machine do not prove DLL completeness elsewhere.

### 15.3 DATA folder layout

| Path | Contents and lifetime |
| --- | --- |
| `<DATA>/.stonetext.lock` | Lifetime-held exclusive data-root file handle; existence alone is not a lock |
| `<DATA>/work/<conversion-uuid>/snapshot.json` | Frozen conversion inputs, saved before first TTS |
| `<DATA>/work/<conversion-uuid>/recovery.json` | Atomically committed TTS/export/finalization progress |
| `<DATA>/work/<conversion-uuid>/analysis/` | Disposable extraction/text/raw-NLP work |
| `<DATA>/work/<conversion-uuid>/native/` | Committed native chunks, retained for the whole unfinished conversion |
| `<DATA>/work/<conversion-uuid>/tmp/` | Child TEMP/TMP, incomplete outputs, conversion-local temporaries |
| `<DATA>/work/<conversion-uuid>/preview/` | Disposable preview files; no lasting cache |
| `<DATA>/books/<stem>--<conversion-uuid>/` | Final numeric `.opus` files + inner metadata copy |
| `<DATA>/books/<stem>--<conversion-uuid>/<stem>--<conversion-uuid>.json` | Exported book metadata beside audio |
| `<DATA>/books/<stem>--<conversion-uuid>.json` | Identical parent metadata copy surviving audio-folder deletion |
| `<DATA>/voices/phonon/<voice-uuid>/` | Future permanent two-file custom packages (§17.2); never disposable work, never bundled in v1 |

Unfinished conversions are discovered through valid owned snapshot/recovery/finalization records under `work/` — never an absolute original EPUB path or a general project database. Arbitrary directories are never classified as deletable app data.

**Stem and collision rules.** `stem` = source EPUB filename without extension (never a chapter title or untrusted EPUB path; original name/title stays in provenance). Sanitize: replace Windows-invalid/control characters with `_`; remove trailing dots/spaces; use `book` if empty; prefix reserved DOS device names with `book-`; compact to ≤ 80 Unicode characters, then reapply trailing/device rules. Use canonical lowercase UUID text. A generated path collision fails without overwrite; a fresh conversion allocates a fresh UUID; never rename/reallocate while resuming. Same-name books therefore get distinct safe folders and metadata names.

### 15.4 Singleton and shared-data protection

- Session-scoped named mutex **`Local\StoneText.Main`**, held for app lifetime, across all StoneText copies and DATA choices in one Windows login session. If held: report "StoneText is already running" and exit. No window-activation IPC; not machine-wide.
- Additionally open `<DATA>/.stonetext.lock` with exclusive sharing for the app lifetime before reading/mutating book work; refuse an already-owned DATA root even from another Windows session. Crash releases handles; a leftover lock file is harmless and is never treated as a stale PID or permission to delete data. Lock failures are visible; no bypass, no alternate DATA root. Distinct sessions may run distinct DATA roots.
- Keep lifetime handles in the main process; release only after workers stop so a replacement app cannot race surviving work.

### 15.5 Build containment

- All build/test/probe/install/cache/temp/release-staging artifacts under `.work/` (`.work/tools/`, `.work/python/`, `.work/venvs/booknlp/`, `.work/venvs/edge/`, `.work/cache/`, `.work/build/`, `.work/tmp/`, `.work/release/StoneText-win-x64/`). Development uses separately locked uv environments with explicit interpreter paths; never copy dev venvs into releases.
- Before any setup/build/test/probe child: redirect `TEMP`/`TMP`; uv `UV_PYTHON_INSTALL_DIR`, `UV_CACHE_DIR`, per-worker `UV_PROJECT_ENVIRONMENT`, `UV_PYTHON_INSTALL_BIN=false`; HF/model caches; .NET `DOTNET_CLI_HOME`, `NUGET_PACKAGES`, `NUGET_HTTP_CACHE_PATH`, `DOTNET_SKIP_FIRST_TIME_EXPERIENCE`, `DOTNET_CLI_TELEMETRY_OPTOUT`. MSBuild intermediates, packaging output, and bytecode caches go to `.work/` too. Process settings only — no global environment changes; a tool that cannot stay contained is a prerequisite to report, not permission to write elsewhere.
- Released workers use `<DATA>/work/<uuid>/tmp/` for TEMP/TMP and ephemeral caches, model reads from APP; configure the main process's managed temp operations there before spawning workers. No executable code/tools generated in system temp, no AppData/home caches, no runtime dependency/model installs or updates, no antivirus changes.

## 16. Portable distribution constraints

([Set v1 dependency and model distribution requirements][distribution])

- The bundle contains the application, both Python runtimes + packages, all BookNLP/HF/spaCy models/tokenizers, and Opus-capable FFmpeg. **Zero first-run/repair/model/package downloads by the released app**; no installed Python/FFmpeg, PATH edits, global toolchain changes, or runtime package installation. Build-time dependency acquisition happens in the contained dev environment and is not an app-runtime download.
- Undeclared native prerequisites do not satisfy "everything included". Bundling does not make Edge offline: catalog, previews, and synthesis still need the online service. The user accepts undocumented-service availability risk and will update `edge-tts` if the service breaks it; no speculative fallback provider. Preserve saved work when synthesis is unavailable.
- A supported release requires a clean-environment analysis probe and explicit handling of known BookNLP Windows path/UTF-8/model-loading failures (§19).

## 17. Future-only contracts (specified now, not shipped in v1)

Everything in this section is **out of v1**: no Phonon worker/provider/UI, no fallback execution, no custom-voice GUI, no cross-book reuse. v1 data and interfaces must not erase the information these contracts need.

### 17.1 Phonon provider and role-preserving fallback

([Define the TTS provider interface from Edge and Phonon constraints][provider], [Define character ranking, voice reservations, and automatic casting][casting])

- A Phonon adapter satisfies the same Describe/Catalog/Synthesize seam; its observed native output is 24 kHz mono 16-bit PCM WAV. Built-in catalog records come from a bundled, versioned, identity-keyed metadata map derived from the pinned upstream catalog (`voices.jsonl` carries `voice_id`, `locale`, `gender`, descriptions); supplemental mappings need explicit provenance; never invent tensor fields or reconstruct gender/accent from names. A single non-concurrent runtime is never advertised as parallel capacity; requested concurrency 2, capacity-capped.
- **Fallback assignments**: optional, explicitly selected, provider-qualified, per speaking role — preserving narrator/unknown/character separation. No single emergency voice for every role, no inferred choice, no automatic substitution, no overwriting the primary assignment; manual reservation rules apply within fallback choices.
- Trigger: only after Edge reports a **synthesis failure** (network/service/no-audio) — never on user cancellation, preview failure, invalid configuration, missing/unverified voice, or local disk/export failure. Try the assigned, available Phonon fallback **once** for the same preplanned chunk; chunk limit becomes min(primary, fallback) before generating either provider. Cancelled fallback stops; failed fallback stops with saved work intact. No recursive fallback, no retry loop; discard partial Edge output first.
- **Actual-vs-primary identity**: record the actual provider/voice used alongside the primary/fallback assignment and the content-dependent result identity — never mislabel Phonon audio as Edge. Completed fallback chunks stay reusable when Edge recovers; regenerating through Edge is explicit, never an automatic rewrite. No bitwise-reproducibility or invisible-voice-transition guarantee.

### 17.2 Custom voice packages

([Define future custom-voice assets and metadata ownership][custom-voice])

- Manually downloaded assets; no voice-builder connection or download API. Canonical provider spelling `phonon`. Exactly two package files per voice folder (relocatable; relative tensor filename):

  ```text
  <DATA>/voices/phonon/<voice-uuid>/
      voice.json
      voice.safetensors
  ```

- `voice.json` (UTF-8, `schema_version: 1`): `provider: "phonon"`; `voice_id` (persistent UUID — identity is `(provider, voice_id)`, never name/filename/path/alias); `name` (editable); optional `description`; `gender` (`male`/`female`/`unknown` — picker presentation, not character gender); optional `locale` mapped into accent tags (`en-US`→US, `en-GB`→UK; missing stays unknown; no second editable accent field); `asset` (relative tensor filename + SHA-256 content hash); `compatibility` (provider-specific model/runtime metadata + provenance; missing stays unknown; never flattened into false universal guarantees, never an executable instruction); `verification` (initially unverified; success records the asset hash and actual runtime/model identity; failure records a visible reason). No age field. No gender/accent inference from filenames, folder tags, display names, or tensor extension.
- Package loader owns JSON/schema/field/reference checks and reports malformed packages as that voice's problem — never silently reinterpreted as usable. The Phonon adapter owns tensor loading, real compatibility checks, and synthesis; a `.safetensors` extension or user-entered compatibility claim proves nothing.
- **Verification**: unknown compatibility requires a successful load + fixed-sentence preview under the actual runtime/model before conversion; success is specific to that asset hash + runtime/model combination; replacing the tensor or changing runtime/model requires re-verification. Success means "could synthesize the sample", not user approval or future-text guarantee. Re-verify/recompute asset content identity before trusting prior verification or reusing audio — externally altered tensors are changed content.
- **Add/Edit/Replace**: Add creates a new UUID (identical filenames/bytes never implicitly overwrite); Edit changes metadata without changing UUID or hash; Replace keeps the UUID, changes the hash, clears verification. Failed/unverified voices stay saved and visible with their status; they cannot convert; no substitution, no erasure of the user's selection.
- Future GUI flow (specified, ships with Phonon): Add custom voice (select/drop tensor) → small metadata form (no hand-written JSON) → preview through actual Phonon → Save (allowed pre-verification; voice stays unverified/unavailable) → reload on later launches; **Open voices folder** opens the managed location. Save copies the tensor into the managed package, so deleting or moving the original download does not affect it. Custom display metadata is authoritative and cannot be overwritten by a matching built-in display name; character aliases remain separate. Preview audio stays outside the two-file permanent package; v1 review/casting previews use the disposable path in §15.3.

### 17.3 Cross-book cast reuse (v2+)

No v1 cross-book identity, matching, or export/import workflow. v1 preserves what reuse needs: provider-qualified references, `manual`/`auto` provenance, effective automatic choices, preferences, and algorithm revision (§9.2). Same-name characters across books are a future identity question, never v1 proof of the same character.

## 18. v1 exclusions

Chapter merge/split editing; per-line speaker correction; character splitting; annotation workflows; accuracy gates/scores; automatic name-similarity merges; top-N cast controls; preview editors; settings dialogs; synthesis-control editors (speed/pitch/volume); codec pickers; duration controls/splitters; unknown-gender classifiers; book queues or concurrent books; editable finished projects; post-completion resume/re-export; persistent preview/native-chunk/decoded-audio caches; Phonon synthesis/worker/UI; custom-voice preparation/import GUI; cross-book matching; model pickers, small-model fallback, GPU paths; installers, single-file publish, runtime downloads; plugin registries/frameworks; finished-audiobook players; automatic backups; user-data migration; window-activation IPC.

## 19. Implementation acceptance matrix

Future acceptance — nothing below has been executed against an implementation. Each row: scenario → concrete expected outcome. Sources linked.

### 19.1 v1 acceptance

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

### 19.2 Future-only acceptance (contract correctness, shipped with Phonon/v2)

| # | Scenario | Expected outcome | Source |
| --- | --- | --- | --- |
| F1 | Fallback identity/reuse (future build) | After Edge synthesis failure only, the assigned available Phonon fallback runs once for the same chunk; recovery records the actual Phonon voice; chunks stay reusable when Edge recovers; no fallback on cancel/preview/invalid config/missing voice/local failure; regeneration via Edge is explicit | [Define the TTS provider interface from Edge and Phonon constraints][provider] |
| F3 | Custom package lifecycle (future build) | Add/Edit/Replace preserve/rotate UUID and hash per §17.2; rename + reopen keeps identity and book references; deleting the download leaves the managed copy; same-filename tensors are distinct packages; external tensor change invalidates verification and stale audio; missing gender/locale stay visibly unknown; malformed/failed voices cannot convert and get no fallback audio | [Define future custom-voice assets and metadata ownership][custom-voice] |
| F4 | Chunk limit with fallback (future build) | Roles with fallback use min(primary, fallback) limits before either provider generates | [Define the TTS provider interface from Edge and Phonon constraints][provider] |
| F5 | Cross-book reuse (v2+) | Artifacts retain all deliberate assignments and effective automatic assignments with distinct provenance, preferences, and algorithm revision, allowing later best-effort preservation without turning automatic choices into manual pins; no v1 code path performs matching | [Define character ranking, voice reservations, and automatic casting][casting], [Define saved projects and resumable generation][recovery] |

## 20. Evidence limits: observed vs unexercised

Observed during planning (host: AMD Ryzen 5 1600, 6 physical/12 logical cores, 17,098,334,208 bytes RAM):

- Native Edge 96 kbps proven **only** via the unmodified ready-made `node-edge-tts@1.2.11` requesting `audio-24khz-96kbitrate-mono-mp3` (`en-US-AriaNeural`; FFprobe: MP3, 24,000 Hz, mono, 96,000 bit/s, 4.152 s) — not through the planned Python patch, not a service SLA, not every voice ([Define the TTS provider interface from Edge and Phonon constraints — 96 kbps probe comment][provider-probe]).
- FFmpeg 8.1.1 mono/VBR/compression-7 encode+decode exercised on **synthetic** inputs at 24/32/48 kbps targets; `-minrate`/`-maxrate` confirmed unread by the libopus wrapper. Not a real-speech bitrate envelope ([Define chapter Opus outputs and balanced long-chapter splitting — encoder-option comment][export-encoder]).
- Partition planning smoke-checked in memory (54,000/30 → 30; 54,001/31 → 16+15; 72,000/40 → 20+20; 112,500/63 → 21+21+21; oversized single chunk → one part). Deterministic math only, no speech durations.
- EPUB spine inspection of the user's example (58 XHTML entries). BookNLP exercised **small-model, CPU only**. Host hardware inspected. Phonon research exercised Windows CPU synthesis with an inspected catalog tensor ([Phonon runtime, custom voice assets, and future adapter constraints][phonon-research]); this does not verify the user's Studio download or ship Phonon in v1.

Explicitly **not exercised** — implementation acceptance, never publishable as proven: the pinned Python patch at runtime; the portable bundle and its relocation/DLL completeness; big-model RAM/time on Windows; clean-Windows WPF playback of native files; strict-checkpoint big-model loading; every §19 scenario. Full verification-limit inventory: [Windows runtime research §1](research/windows-runtime.md). Exact dependency/SDK pins, hashes, and benchmarks are required implementation engineering under the settled ownership policy ([Choose the Windows application stack and source/data folder layout][stack]) — not missing user decisions.

<!-- Issue link definitions. Visible link text is the issue's full title; the definitions point at the authoritative resolution/evidence comments. [handoff] is the handoff ticket itself; [provider-probe] and [export-encoder] are evidence comments on their issues. -->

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
[handoff-additions]: https://github.com/vadash/StoneText/issues/12#issuecomment-6326371373
[distribution]: https://github.com/vadash/StoneText/issues/13#issuecomment-6320343065
[custom-voice]: https://github.com/vadash/StoneText/issues/14#issuecomment-6321272119
