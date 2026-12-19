# Audiobook Quality Improvement Roadmap

Self-contained execution plan for improving StoneText's audiobook output quality end-to-end. Each wave and batch is written so a fresh agent with wiped context can execute it directly without re-investigating the whole codebase.

## Orientation for a Fresh Agent

Read these repo owners before starting any batch:
- `AGENTS.md` — docs map
- `GLOSSARY.md` — product terms (use these exact names in code, tests, commits, and ADRs)
- `docs/agents/working-rules.md` — containment (`.work/` only), deadlines, focus rules
- `docs/agents/tests.md` — `build/Invoke-Test.ps1`, `-Filter`, `-Slow`, `BookWorkflow` seam rule, **LF-only git hook**
- `docs/code-style.md` — C# style and DI conventions
- `docs/adr/README.md` — active ADR families; update an existing family record in place when a batch reopens its trade-off (do not create new per-decision stubs)

### Cross-cutting invariants to preserve across all waves
1. **Conversion resume & frozen snapshots:** `ConversionSnapshot` (`src/StoneText.App/Conversion/ConversionSnapshot.cs`, currently `SchemaVersion = 8`) and `OutputPolicy` (`src/StoneText.App/Conversion/OutputPolicy.cs`) are frozen on disk for unfinished conversions. Keep new snapshot/policy fields additive with safe defaults so pre-existing checkpoints still load and resume cleanly, or explicitly bump the relevant identity/policy string so changed audio settings re-encode rather than reusing stale parts.
2. **LF line endings:** The repo's pre-commit hook rejects CRLF on staged files. Always write LF (`\n`).
3. **Test through seams:** Follow `docs/agents/tests.md`. Prefer `BookWorkflow` seam tests and pure unit tests for pure functions (`SpeechText`, `SynthesisChunkPlanner`, `NativePopDetector`, `AudioChainFilter`). Run `pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Test.ps1 -Filter '<pattern>'` after edits; run `-Slow` when changing FFmpeg invocations, worker scripts, or real EPUB import.
4. **Golden eval discipline:** Any change touching online attribution (`Analysis/Online/*`) MUST keep `tools/golden-eval/golden/` untouched and validate against `tools/golden-eval/score.py` (baseline in `tools/golden-eval/README.md`: 83.92% exact, 88.17% speaker, 55.65% N, 100% coverage).

---

## Wave Overview

| Wave | Theme | Primary Audible Gain | Depends On | ADRs Touched |
|---|---|---|---|---|
| **Wave 1** | Dialogue Boundaries, Headings, Chunking & Text Shaping | Characters stop speaking narrator tags; words stop gluing across `\n`; cleaner pronunciation | None | `0092`, `0096` |
| **Wave 2** | OmniVoice Consistency, Caching & Worker Hygiene | Same character keeps one voice, pace, and volume across the whole book + faster GPU synth | None | `0097` |
| **Wave 3** | Audio Mastering, Per-Voice Leveling & Natural Pacing | No volume whiplash across Edge/Phonon/OmniVoice; no `loudnorm` pumping; consistent seams | Wave 1B (for new seam classes) | `0096` |
| **Wave 4** | Synthesis Quality Gates, Retry Resilience & Whisper Audit | No silent hallucinations, cutoffs, or permanent narrator replacement from 3 s Edge blips | Wave 2A (clip rotation on retry), Wave 3A (shared PCM scan) | `0095`, `0096` |
| **Wave 5** | EPUB Structure, Attribution, Casting & Voice Helper | Preserved italics/scene breaks, fewer scare-quote bugs, age/scene-aware cast, cleaner custom refs | Wave 1A (for online eval), Wave 1B (for scene breaks) | `0092`, `0093`, `0097`, `0102` |
| **Wave 6** | Player-Grade Packaging (Tags, Cover Art, Optional M4B) | Real chapter titles, author, cover art, and single-file `.m4b` chapter navigation | Wave 5A (OPF metadata & cover extraction) | `0096` |

Waves 1 and 2 are fully independent and can be executed in either order.

---

## Wave 1 — Dialogue Boundaries, Headings, Chunking, & Text Shaping

### Batch 1A: Stop online attribution from leaking narrator speech tags into character voices

**Why**
- `SentenceSplitter.FindSentenceEnd` (`src/StoneText.App/Analysis/Online/SentenceSplitter.cs:234`) intentionally keeps attached dialogue tags in the same sentence (`"Almost," Grant replied, checking the green indicator.`).
- `ChapterBlockPlanner.Plan` (`src/StoneText.App/Analysis/Online/ChapterBlockPlanner.cs:71-105`) computes exact `UtteranceSpans` (quotes, brackets, thought italics) to decide which sentences are keyed, then discards `UtteranceSpans` and stores the whole sentence's `SourceSpan` on `KeyedSentence`.
- `StageOneProjection.Build` (`src/StoneText.App/Analysis/Online/StageOneProjection.cs:143`) projects those full sentence spans directly onto `CharacterReview.Spans`, which `SynthesisChunkPlanner.OrderedSegments` (`src/StoneText.App/Conversion/SynthesisChunk.cs:164-170`) hands to the character's voice.
- Result: unlike BookNLP (which emits quote-only spans from `book.quotes`), online mode makes the character's voice read third-person narrator tags and action beats aloud (`Grant replied, checking the green indicator.`).

**How**
1. In `src/StoneText.App/Analysis/Online/ChapterBlockPlanner.cs`:
   - Keep the outer (non-nested) utterance `TextSpan`s that overlap each keyed sentence. Add an `IReadOnlyList<SourceSpan> UtteranceSpans` property (defaulting to `[Span]` when empty/unquoted) on `KeyedSentence` (`ChapterBlockPlanner.cs:8`), clamped to the sentence's `[CharStart, CharEnd)`.
   - Merge adjacent/overlapping outer utterance spans cleanly; never emit nested inner spans separately (a quote inside a quote belongs to the outer speaker).
   - Edge case: if a sentence was split by `SplitLongSentence` (`SentenceSplitter.cs:114-120`) inside a long quote, the clipped intersection `[max(sent.Start, utt.Start), min(sent.End, utt.End))` still yields the exact spoken slice.
2. In `src/StoneText.App/Analysis/Online/StageOneProjection.cs`:
   - When building `StageOneOccurrence.Spans` (`:143`) and `unknownSpans` (`:97, 110, 160`), emit the sentence's `UtteranceSpans` (filtered by `SynthesisChunkPlanner.IsSpeakable` or non-empty) instead of the whole sentence `Span`.
   - Keep `PassageCount` counting logical utterances/sentences (or merged adjacent spans from one sentence — e.g. `"Almost," Grant replied, "let's go."` should still count as 1 passage for Grant, even though it emits 2 `SourceSpan`s so `Grant replied,` falls back to `NarratorRole`). Check `SpeakerClusters.cs:221` (`SentenceIndices.Count` already drives `PassageCount`, which stays accurate!).
   - Keep `Samples` (`StageOneOccurrence.Texts`) readable (either the utterance text or the full sentence for Review context — verify Review UI expectations).
3. Update `tools/golden-eval/` compatibility:
   - Inspect `tools/golden-eval/score.py` and `tools/golden-eval/capture/CaptureCommand.cs`: golden labels match on keyed sentence `[charStart, charEnd)`. Because the new utterance sub-spans are strictly contained inside the sentence span, verify `score.py`'s overlap resolver (`candidate_for`) still scores every golden label against the projected spans without shrinking coverage.
4. Update existing tests that currently assert tag-included spans (e.g. `tests/StoneText.App.Tests/Analysis/Online/OnlineAnalysisRunnerTests.cs:24-44, 115-122`), and add regression tests for:
   - `"Hello," said Alice.` → Alice gets `"Hello,"`, Narrator gets `said Alice.`
   - `"Almost," Grant replied, "let's go."` → Grant gets `"Almost,"` and `"let's go."`, Narrator gets `Grant replied,`
   - Leading tag: `She sighed and whispered, "Run."` → Narrator gets `She sighed and whispered,`, speaker gets `"Run."`
   - System bracket inside narration: `A chime rang: [Level Up!]` → System gets `[Level Up!]`, Narrator gets `A chime rang:`
5. Update `docs/adr/0092-analysis.md` to record that Stage 1 keys by sentence for context, while projection narrows spans to outer utterance spans so narration beats stay with the narrator.

**Verify**
- `pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Test.ps1 -Filter 'FullyQualifiedName~Analysis|FullyQualifiedName~Conversion'`

---

### Batch 1B: Separate chapter headings, fix OmniVoice newline gluing, and upgrade chunk splitting

**Why**
- `CalibreText.Parse` (`src/StoneText.App/BookProcessing/CalibreText.cs:73-74`) leaves the chapter heading inside `Chapter.Text` glued onto paragraph 1.
- `SynthesisChunkPlanner` (`src/StoneText.App/Conversion/SynthesisChunk.cs:66-93`) keeps up to 2,000 chars of narrator text in one chunk with raw `\n\n`.
- Installed `omnivoice==0.2.1` (`omnivoice/models/omnivoice.py:1707`) executes `re.sub(r"[\r\n]+", "", full_text)` — deleting newlines with **zero space**, turning `"Chapter 1: The Arrival\n\nHe opened the door."` into `"Chapter 1: The ArrivalHe opened the door."` and LitRPG stat boxes (`Strength: 14\nAgility: 12`) into `"Strength: 14Agility: 12"`.
- `SynthesisChunkPlanner.LastSeparatorBefore` (`SynthesisChunk.cs:224-235`) searches only `"., "` — ignoring `?`, `!`, `…`, and `\n`, and splitting on abbreviations like `Dr.` or decimals like `3.14`.
- All providers share a 2,000-scalar chunk limit (`BookWorkflow.Conversion.cs:149-150`), which exceeds OmniVoice's 30 s `audio_chunk_threshold` (`omnivoice.py:182`), causing OmniVoice to silently re-chunk internally without StoneText's seam control and making pop retries re-synthesize ~2 minutes of audio.

**How**
1. **Heading chunk isolation** in `src/StoneText.App/Conversion/SynthesisChunk.cs`:
   - Detect the leading chapter heading line using the same logic as `ChapterBlockPlanner.HeadingEnd` (`ChapterBlockPlanner.cs:189-215`) — extract that helper into a shared `BookProcessing/ChapterHeading.cs` so online analysis and chunk planning never drift.
   - Emit the heading as its own narrator `SynthesisChunk` with a new `SeamClass.Heading` (wire `HeadingGapMs`, default ~1200 ms, into `OutputPolicy.cs` with additive JSON default `0` for old snapshots).
2. **Scene-break detection** in `src/StoneText.App/Conversion/SynthesisChunk.cs`:
   - Detect standalone ornament/divider paragraphs (lines matching `^\s*(?:[*•·—–\-=~_#]{3,}|(?:\*\s+){2,}\*)\s*$`) inside narrator segments.
   - Do NOT synthesize ornament lines; instead terminate the preceding chunk with `SeamClass.SceneBreak` (wire `SceneBreakGapMs`, default ~2000 ms, into `OutputPolicy.cs`, additive default `0` for old snapshots).
3. **Sentence- and paragraph-aware chunk splitter** in `src/StoneText.App/Conversion/SynthesisChunk.cs`:
   - Replace `LastSeparatorBefore` (`"., "`) with a splitter that prioritizes:
     1. Paragraph break (`\n\n`)
     2. Sentence boundary (`.`, `!`, `?`, `…` + closing quotes/brackets, skipping abbreviations like `Mr.`, `Mrs.`, `Dr.`, `St.`, `vs.`, decimals `3.14`, initials `J.R.`)
     3. Clause boundary (`;`, `:`, `—`, `,`)
     4. Whitespace (never mid-word unless a single token exceeds the limit)
   - Also split long multi-paragraph narrator runs at paragraph boundaries once a chunk exceeds a soft paragraph budget (e.g. ~500–600 chars) so `SeamClass.Paragraph` produces consistent pauses across all providers instead of relying on provider newline handling.
   - Lower `OmniVoiceProvider.ChunkLimitCharacters` (`src/StoneText.App/OmniVoice/OmniVoiceProvider.cs:25`) from `2000` to ~`600` (well below OmniVoice's 30 s internal re-chunk threshold) — or introduce a per-role/per-provider soft target in `SynthesisChunkPlanner` so Edge/Phonon still batch efficiently while OmniVoice stays under its internal re-chunk threshold. (Prefer per-provider limit per role if mixed casts shouldn't shrink Edge chunks, or document the tradeoff if keeping the single min-provider limit per `0089-provider-runtime.md`.)
4. **Safety net against newline deletion** in `src/StoneText.App/Text/SpeechText.cs` (and `workers/omnivoice/worker.py`):
   - Replace remaining interior line breaks (`\r?\n+`) with a pause-appropriate separator: if the preceding non-whitespace char lacks terminal punctuation (e.g. stat block line `Strength: 14\nAgility: 12`), join with `. ` (or `, `); otherwise join with a single space `" "`.
   - Never pass raw `\n` to OmniVoice.

**Verify**
- Unit tests in `tests/StoneText.App.Tests/Conversion/` for heading isolation, `***` scene-break omission + `SeamClass.SceneBreak`, abbreviation-safe splitting (`Dr. Smith`, `3.14`, `What?! Next.`), and newline joining.
- `pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Test.ps1 -Filter 'FullyQualifiedName~Conversion|FullyQualifiedName~SpeechText'`

---

### Batch 1C: Symmetric `SpeechText` cleaning, pre-TTS text normalization, & pronunciation lexicon

**Why**
- `SpeechText.ForProvider` (`src/StoneText.App/Text/SpeechText.cs:17-29`) strips trailing punctuation blindly from the right only, producing unbalanced delimiters (`"“What?"`, `"Trailing (bracket"`, `"[Alert: Level Up!"`), corrupting trailing abbreviations (`"Dr."` → `"Dr"`), and stripping declarative `.` even for providers (Edge, OmniVoice) that use `.` for natural downward pitch cadence.
- No pre-TTS normalization exists for Roman numerals (`Chapter IV`, `Henry VIII`), abbreviations (`Mr.`, `Mrs.`, `Dr.`, `St.`, `vs.`, `etc.`), soft hyphens (`U+00AD`), repeated punctuation (`?!?!`, `----`), or fantasy/LitRPG terminology (e.g. `HP`, `MP`, `Lv. 14`, `+15%`, custom character/place names).
- Note: OmniVoice's installed package (`omnivoice/utils/text.py:225`) already supports inline CMU Arpabet pronunciation tags `[B EY1 S]` and preserves `[laughter]`/`[sigh]` tags.

**How**
1. **Fix `SpeechText.ForProvider`** (`src/StoneText.App/Text/SpeechText.cs`):
   - Remove invisible/zero-width artifacts (`\u00AD` soft hyphen, `\u200B`/`\uFEFF`).
   - Strip matching **enclosing** quotation/bracket/italic pairs symmetrically (`"..."`, `“...”`, `‘...’`, `*...*`, `[...]`) rather than chopping only the closing character.
   - Normalize interior typographic runs: collapse `——`/`---` into `, ` or `— `, normalize `...` → `…`, normalize curly quotes/apostrophes cleanly.
   - Stop stripping declarative `.` unconditionally for all providers; keep `.`, `!`, `?` at chunk ends (trailing `,`, `;`, `:`, `—`, `…` can still be trimmed or converted to `.` where local engines misread them — keep a provider-aware or safe rule and verify with Phonon/OmniVoice).
   - Update `tests/StoneText.App.Tests/Text/SpeechTextTests.cs` to pin the new symmetric rules (never leave unbalanced `"“What?"` or `"(bracket"`).
2. **Deterministic English TTS normalizer** (`src/StoneText.App/Text/SpeechNormalizer.cs`):
   - Pure, deterministic, zero-dependency rules applied inside `SpeechText.ForProvider` (never mutating `SynthesisChunk.Text` or `TextSha256`, which remain exact source text):
     - Context-aware Roman numerals after `Chapter`, `Part`, `Book`, `Act`, `Volume`, `King`, `Queen`, `Pope`, `Emperor`, `Henry`, `Louis`, etc. (`Chapter IV` → `Chapter 4`).
     - Common titles & abbreviations (`Mr.` → `Mister`, `Mrs.` → `Missus`, `Ms.` → `Mizz`, `Dr.` → `Doctor`, `Prof.` → `Professor`, `Sgt.` → `Sergeant`, `Capt.` → `Captain`, `Lt.` → `Lieutenant`, `Col.` → `Colonel`, `Gen.` → `General`, `vs.` → `versus`, `etc.` → `et cetera`, `e.g.` → `for example`, `i.e.` → `that is`).
     - URLs (`https://...` → domain only or omitted).
     - Stat/symbol shorthands (`+15%` → `plus 15 percent`, `12/20` in stat context, `&` → `and` when surrounded by spaces).
     - All-caps words ≥ 4 letters that are normal dictionary/non-acronym shouting (`"STOP RIGHT THERE!"`) — optional title/lowercase normalization for providers that spell out ALL-CAPS words (test against Phonon/OmniVoice first; keep known acronyms like `FBI`, `NASA`, `RPG`, `AI`, `HP`, `MP` intact).
3. **Pronunciation lexicon** (`src/StoneText.App/Persistence/PronunciationLexicon.cs` + `<DATA>/pronunciations.json` + optional per-book override):
   - Simple ordered list of entries: `{ "pattern": "Tian Zihao", "replacement": "Tee-ahn Zih-how", "regex": false, "case_sensitive": true, "provider": null }`.
   - Whole-word boundary matching by default for literal entries; optional `provider` filter so OmniVoice can use CMU Arpabet (`[T IY1 AA1 N]`) while Edge/Phonon use phonetic respelling.
   - Include lexicon content hash in `ConversionSnapshot` synthesis identity so resume detects lexicon edits cleanly.
   - Surface a minimal editor or JSON import/export in Settings/Book screen (or start with file-backed loading + reload button in Settings, keeping UI scope lean).

**Verify**
- Comprehensive unit tests in `tests/StoneText.App.Tests/Text/` covering symmetric delimiter stripping, Roman numerals, abbreviations, soft hyphens, and lexicon replacement order/word-boundaries.
- `pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Test.ps1 -Filter 'FullyQualifiedName~Text|FullyQualifiedName~Conversion'`

---

## Wave 2 — OmniVoice Consistency, Prompt Caching, & Worker Hygiene

### Batch 2A: Pin voice identity for designed voices & constrain custom reference clip rotation

**Why**
- **Designed voices (`stone-elowen`..`stone-silas`):** `workers/omnivoice/worker.py:248` sends `model.generate(text=text, instruct=instruct)` with no seed and no reference audio. OmniVoice resamples speaker identity on every call (its own `_generate_chunked` in `omnivoice/models/omnivoice.py:933-953` explicitly pins chunk 0 as `ref_audio` for chunks 1..N for this exact reason). Consequently, StoneText's 8 built-in OmniVoice voices shift actor identity every single chunk.
- **Custom voices:** `OmniVoiceProvider.TryDrawReferenceClip` (`src/StoneText.App/OmniVoice/OmniVoiceProvider.cs:205-232`) draws a uniform-random clip from the pool on every chunk, excluding only the immediately previous clip. Inside OmniVoice (`omnivoice/utils/duration.py:224-228`), target speaking rate is derived directly from `ref_weight / ref_duration` of that drawn clip. Drawing different clips per chunk causes the same character's speaking pace, vocal energy, and room tone to jump back and forth mid-conversation.

**How**
1. **Pin custom-voice reference clips by default, rotate on retry/pop:**
   - Persist which clip is the `golden_clip` filename in `voice.json` (`VoicePackageMetadata`, additive nullable field; fallback to first sorted usable clip when absent for older packages).
   - Add an optional `clipSelection` / `retryAttempt` (or `excludeRefAudio`) parameter on synthesis attempts, or manage a per-voice pinned clip inside `OmniVoiceProvider`:
     - Normal attempt (attempt 0): use the voice's pinned clip (the golden clip, or a deterministic small pool of 1–3 pace-matched clips if configured).
     - Pop regeneration or retry attempt: explicitly pass the previous clip to exclude so the retry draws a different reference clip from the pool.
   - Document the change in `docs/adr/0097-voice-helper.md` and `docs/adr/0101-custom-voice-folders.md` (currently `0097` says golden is not saved with the custom voice — reopen explicitly with the evidence that `RuleDurationEstimator` + `ref_rms` make random rotation degrade consistency).
2. **Pin designed voices via an anchor clip / prompt per conversion:**
   - In `workers/omnivoice/worker.py`, when a request arrives with `instruct` + `voice_id`:
     - On first request for a `(voice_id, instruct)` in a worker session (or persisted into the conversion's work tree under `anchors/<voice_id>.pt` / `.wav` + `.txt` so resume & multiple workers share the exact same voice!), generate a short neutral anchor sentence once via `instruct` (or capture the first chunk's prompt via `create_voice_clone_prompt`), save the `VoiceClonePrompt` (`VoiceClonePrompt.save` already exists in `omnivoice.py:130`), and use `voice_clone_prompt` for all subsequent chunks of that designed voice.
     - Persisting the anchor in the conversion work tree (`data/work/<conversion-id>/anchors/`) guarantees identity survives worker restarts, multi-worker pools, and conversion resumes.
3. **Optional deterministic seeding:**
   - Support an optional `seed` field on OmniVoice protocol requests (`torch.manual_seed(seed)` + `torch.cuda.manual_seed_all(seed)` before `model.generate`, derived deterministically from `(chunk.TextSha256, attemptIndex)`). Attempt 0 is reproducible; attempt 1 (pop retry) increments `attemptIndex` so it genuinely explores a new sample.

**Verify**
- Update/add tests in `tests/StoneText.App.Tests/OmniVoice/` and `tests/StoneText.App.Tests/Voice/` verifying:
  - Normal chunks for a custom voice reuse the pinned clip; retry/pop rotates away from it.
  - Designed-voice anchor persists across requests and resumes.
- `pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Test.ps1 -Filter 'FullyQualifiedName~OmniVoice|FullyQualifiedName~Voice'`

---

### Batch 2B: Cache `VoiceClonePrompt`, pass `language="en"`, fix `ref_rms` dilution, & stop hard-clipping

**Why**
- **No prompt caching:** Every OmniVoice custom-voice chunk (`workers/omnivoice/worker.py:249-250`) passes `ref_audio` + `ref_text` fresh, forcing `omnivoice.py:772-818` to re-read the WAV from disk, run CPU `pydub` silence removal (`remove_silence`), and re-encode audio tokens through `HiggsAudioV2TokenizerModel` on GPU on every single chunk.
- **`ref_rms` silence dilution:** `VoicePackageWriter` (`src/StoneText.App/Voice/VoicePackageWriter.cs:295`) and `ClipEdgeSilence` (`src/StoneText.App/Voice/ClipEdgeSilence.cs:19`) bake 300 ms of digital zero at both edges and between pieces. Inside `create_voice_clone_prompt` (`omnivoice.py:772`), OmniVoice computes `ref_rms = sqrt(mean(ref_wav**2))` **before** stripping silence, then in `_post_process_audio` (`omnivoice.py:861-862`) scales generated audio down by `ref_rms / 0.1`. Clips with more 300 ms digital-zero joins have lower `ref_rms`, causing quieter output even when their speech LUFS matched the golden clip!
- **Missing `language`:** `worker.py:248-250` never passes `language="en"`, though `omnivoice.py:582-585` explicitly recommends specifying language for better quality.
- **Hard clipping:** `worker.py:252` does `np.clip(samples, -1.0, 1.0)` then `* 32767.0`, turning any neural waveform overshoot into harsh digital clipping distortion.

**How**
1. In `workers/omnivoice/worker.py`:
   - Add an in-memory LRU cache (e.g. max 64 entries) keyed by `(ref_audio_path, mtime_ns, ref_text_hash)` holding pre-computed `VoiceClonePrompt` objects.
   - When building a `VoiceClonePrompt` from a custom-voice WAV:
     - Call `model.create_voice_clone_prompt(ref_audio=ref_audio, ref_text=ref_text, preprocess_prompt=True)`.
     - Fix `ref_rms` dilution: normalize `prompt.ref_rms = 0.1` (or compute active-speech RMS excluding digital-zero frames `|s| < 1e-4` before capping to `0.1`), so every reference clip outputs consistent healthy headroom regardless of how many 300 ms joins it contains.
   - Pass `language="en"` (or the voice/book language from request metadata, defaulting to `"en"`) into `model.generate(...)`.
   - Replace hard clipping in `render()` (`worker.py:252`):
     ```python
     peak = float(state.numpy.max(state.numpy.abs(samples))) if samples.size else 0.0
     if peak > 0.98:
         samples = samples * (0.98 / peak)
     return (samples * 32767.0).astype(state.numpy.int16).tobytes()
     ```
   - Also check `postprocess_output`: because Wave 3B handles edge silence trimming and micro-fades cleanly in FFmpeg, decide whether to keep OmniVoice's default `pad_duration=0.1, fade_duration=0.1` or lower `pad_duration=0.02, fade_duration=0.015` (cutting 100 ms fade-in plosive attenuation at source).

**Verify**
- Update `tests/StoneText.App.Tests/OmniVoice/OmniVoiceWorkerScriptTests.cs` for prompt caching, `language` argument, `ref_rms` normalization, and peak scaling without hard clipping.
- Run fast tests + `-Slow` for real OmniVoice `--synth-check` if GPU is available.

---

## Wave 3 — Audio Mastering, Per-Voice Level Matching, & Natural Pacing

### Batch 3A: Measure per-chunk speech loudness at commit & level-match pre-concat in FFmpeg

**Why**
- `AudioChainFilter` (`src/StoneText.App/Conversion/AudioChainFilter.cs:15-42`) runs once on the concatenated ~54k-char (~1 hour) chapter part with zero per-voice or per-chunk gain staging.
- Edge Narrator, Phonon fallback/cast voices, and OmniVoice custom/designed voices sit at different native speech loudness levels (often 4–8 dB apart).
- A fixed compressor threshold (`-18 dBFS`, `AudioChainFilter.cs:27`) compresses loud voices while leaving quiet voices untouched, and single-pass `loudnorm` rides gain over a ~3 s window — meaning quiet characters stay quiet next to a loud narrator.

**How**
1. **Measure active speech loudness at commit time** (`src/StoneText.App/Conversion/CommittedAudio.cs` + new `src/StoneText.App/Conversion/ChunkLoudness.cs`):
   - `CommittedAudio.Verify` already decodes every fresh chunk to mono 16-bit PCM for `NativePopDetector` (`CommittedAudio.cs:258-278`). Reuse those exact decoded samples (zero extra FFmpeg spawns!).
   - Compute gated active-speech RMS in dBFS (K-weighting optional, or simple ITU/RMS gate: split into 50 ms frames, discard frames below −45 dBFS, then discard frames more than 10 dB below the mean of remaining frames, compute RMS of active frames → `ActiveRmsDbfs`, plus `PeakDbfs`).
   - Store `ActiveRmsDbfs` and `PeakDbfs` (nullable `double?` for backward compatibility with existing recovery records) on `RecoveryChunk` (`ConversionRun.Commit.cs:88`) and `CommittedChunk` (`ConversionRun.cs:11`).
2. **Apply per-input linear gain before `concat`** in `src/StoneText.App/Audio/OpusPartEncoder.cs`:
   - Add an optional `IReadOnlyList<double>? InputGainDb` aligned with `SourceAudioPaths` on `PartEncodingRequest` (`OpusPartEncoder.cs:10`).
   - In `ConversionExportRun.Run.cs`, compute per-chunk gain to bring every chunk's `ActiveRmsDbfs` to a common pre-bus target (e.g. `-20.0 dBFS` active speech RMS), clamped safely to `[-12.0 dB, +12.0 dB]` and peak-guarded so `PeakDbfs + gainDb <= -1.5 dBFS` (preventing pre-bus clipping).
   - In `OpusPartEncoder.WriteFilterGraph` (`OpusPartEncoder.cs:139-151`), insert `,volume=<gainDb>dB` on each `[index:a]` branch **before** `apad` and `concat`.
   - Still a **single FFmpeg pass** and a single lossy Opus encode (preserves `0096-audio-export.md`'s single-encode invariant).
3. Update `OpusExportPolicy.Identity` so parts encoded with per-chunk leveling have a distinct policy identity and do not silently mix with un-leveled parts.

**Verify**
- Pure unit tests for `ChunkLoudness` (quiet speech, loud speech, speech with long leading/trailing silence, pure silence) and `OpusPartEncoder.WriteFilterGraph` (verifying `volume=...dB` placement before `apad`/`concat`).
- End-to-end `-Slow` export test concatenating a −30 dBFS chunk and a −12 dBFS chunk and verifying the exported audio has matched segment levels within ~1.5 dB.

---

### Batch 3B: Per-chunk edge silence trimming, micro-fades, & explicit seam classes

**Why**
- `AudioChainFilter.cs:30-35` sets `stop_periods=0`, making `stop_silence` and `stop_threshold` dead parameters; `silenceremove` only trims the start of the whole chapter part (keeping 0.75 s), leaving every provider's unmeasured leading/trailing silence intact inside the chapter.
- OmniVoice adds ~200 ms per side (`100 ms` silence + `100 ms` pad in `omnivoice/utils/audio.py:227-255`), Edge and Phonon add different margins. Stacking `apad` (`200 ms` / `600 ms`) on top produces erratic ~600–1000 ms pauses on OmniVoice and different timings on Edge/Phonon.
- `SynthesisChunk.ClassifySeam` (`src/StoneText.App/Conversion/SynthesisChunk.cs:110-120`) has no `RoleSwitch`, `Heading`, or `SceneBreak` class — mid-paragraph dialogue↔narration transitions get `SeamClass.None` (0 ms pad).
- `OpusPartEncoder` applies no fade-out or chunk-edge fade, only a 100 ms `afade=t=in` at the start of each part (`AudioChainFilter.cs:40`), risking clicks at concat seams and softening plosive attacks at part starts.
- `SeamClass.Chapter` bakes 5 s of dead silence at the tail of the last file of each chapter (`ConversionExportRun.Run.cs:160`), stacking with player inter-track pauses.

**How**
1. **Per-input edge cleanup in `OpusPartEncoder.WriteFilterGraph`** (`src/StoneText.App/Audio/OpusPartEncoder.cs:139-151`):
   - On each `[index:a]` link (when silence cleanup is enabled), trim excess provider lead/trail silence consistently while keeping a tiny natural breath tail (e.g. `silenceremove=start_periods=1:start_duration=0:start_threshold=-42dB:detection=peak,areverse,silenceremove=start_periods=1:start_duration=0:start_threshold=-42dB:detection=peak,areverse`), then apply a tiny 10 ms fade-in + 10 ms fade-out (or pad 20 ms + micro-fade) so every concat seam hits digital zero smoothly with zero click and zero plosive clipping.
   - Note: check FFmpeg graph memory/speed for `areverse` on ~5–15 s chunks (at 24 kHz mono float, a 15 s chunk is only ~1.4 MB — trivial in RAM; verify on a 54k-char part in a `-Slow` test).
   - Remove the dead `stop_periods=0:stop_silence=...:stop_threshold=...` stage from `AudioChainFilter.cs:30-35` (or replace it with a clean 150 ms head pad at part start).
2. **Add explicit seam classes** in `src/StoneText.App/Conversion/SynthesisChunk.cs` and `src/StoneText.App/Conversion/OutputPolicy.cs`:
   - `SeamClass`: `None`, `RoleSwitch`, `Sentence`, `Paragraph`, `Heading`, `SceneBreak`, `Chapter`.
   - Pass `previousRole` and `nextRole` into `ClassifySeam`: when `previousRole != nextRole` and neither `Paragraph`/`SceneBreak`/`Heading`/`Sentence` applies (e.g., mid-sentence dialogue tag `"Hello," he said`), emit `SeamClass.RoleSwitch` (default `180 ms`, configurable).
   - Defaults for new conversions (`OutputPolicy.Create` + `config.json`):
     - `RoleSwitchGapMs = 180`
     - `SentenceGapMs = 280` (since provider silence is now trimmed consistently instead of stacking ~400 ms!)
     - `ParagraphGapMs = 650`
     - `HeadingGapMs = 1200`
     - `SceneBreakGapMs = 2000`
     - `ChapterGapMs = 1500` (down from 5000 ms dead file tail; still user-configurable up to 10000 ms).
   - Keep `OutputPolicy` record defaults backward-compatible for old checkpoints.
3. **Update `VerifyPart` duration bounds** (`src/StoneText.App/Conversion/CommittedAudio.cs:225-245`, `ConversionExportRun.Run.cs:186-195`):
   - Because per-chunk trimming removes provider padding, track the trimmed speech duration (or measure active audio span `[firstActive, lastActive]` during the Wave 3A PCM scan) so `CommittedPartExpectation` validates against real speech duration + seam gaps instead of the current loophole (`memberDuration - 0.05 - inputs[0].DurationSeconds`, which allows an entire first chunk to vanish undetected).

**Verify**
- Unit tests for `ClassifySeam` (`RoleSwitch`, `Heading`, `SceneBreak`, `Paragraph`, `Sentence`, `Chapter`) and `VerifyPart` bounds.
- `-Slow` FFmpeg encode test verifying zero clicks at chunk boundaries and accurate output duration on multi-chunk parts.

---

### Batch 3C: Replace single-pass dynamic `loudnorm` & fix EQ/bitrate hygiene

**Why**
- `loudnorm=I=-20:LRA=7:TP=-1.0:` (`src/StoneText.App/Conversion/AudioChainFilter.cs:38`) runs in FFmpeg's single-pass dynamic mode (no `measured_*`, no `linear=true`). It breathes/pumps after pauses and outputs at `-20 LUFS` (quiet vs `-16` to `-18 LUFS` audiobook/podcast norms).
- `lowpass=f=11000` (`AudioChainFilter.cs:22`) runs at 24 kHz (1 kHz below Nyquist), introducing unnecessary phase/rolloff coloration; `acompressor` has `makeup=1.0` (0 dB).
- `OutputPolicy.MinimumBitrateBps = 500` (`OutputPolicy.cs:45`) allows misconfiguration to produce unintelligible audio.

**How**
1. In `src/StoneText.App/Conversion/AudioChainFilter.cs`:
   - Remove `lowpass=f=11000` (every provider is natively 24 kHz; there is no ultrasonic content above 12 kHz). Keep `highpass=f=80` and gentle presence/sibilance shaping (`equalizer=f=6000:t=q:w=2.5:g=-1.5`, `deesser`).
   - With Wave 3A's per-chunk leveling already placing every voice at `-20 dBFS` active speech RMS before `concat`:
     - Use gentle bus leveling (`acompressor=threshold=-18dB:ratio=2.2:attack=10:release=180:makeup=2dB`) followed by a clean true-peak limiter (`alimiter=limit=-1.0dB:attack=5:release=50`) — **OR** run a fast two-pass linear `loudnorm` (pass 1 `-f null` to measure `input_i/tp/lra/thresh`, pass 2 `loudnorm=I=-17:LRA=7:TP=-1.0:measured_... :linear=true`) targeting `-17 LUFS` (configurable target LUFS in `OutputPolicy`, default `-17`).
     - Two-pass linear `loudnorm` guarantees exact target LUFS across every chapter with zero dynamic pumping and still only one lossy Opus encode (pass 1 outputs to `null`, not an intermediate lossy file).
   - Remove the 100 ms `afade=t=in` on the whole part once Wave 3B adds 10 ms per-chunk fades (or reduce part fade-in to `0.015 s`).
2. In `src/StoneText.App/Conversion/OutputPolicy.cs`:
   - Raise `MinimumBitrateBps` from `500` to `12000` (12 kbps floor for speech Opus).
3. Update `docs/adr/0096-audio-export.md` to record per-chunk loudness staging, per-chunk silence trim + micro-fades, explicit seam kinds, and linear loudness normalization.

**Verify**
- Update `AudioChainFilter` and `OutputPolicy` unit tests + `-Slow` FFmpeg part-encode test asserting measured integrated loudness lands within `±1.0 LU` of target and true peak `<= -1.0 dBTP`.

---

## Wave 4 — Synthesis Quality Gates, Resilience, & Targeted Whisper Verification

### Batch 4A: Edge backoff before fallback, visible fallback reporting, & Phonon transient retry

**Why**
- `ConversionRun.Fallback.cs:38-88` retries a failed Edge chunk once with **0 ms delay**. A 3-second transient Microsoft WebSocket hiccup fails both attempts instantaneously and calls `_fallbacks.SwitchTo(chunk.Role)`, **permanently switching the Narrator (or main character) to the offline fallback voice for the entire rest of the book**.
- That switch is logged only at `Log.Debug` (`ConversionRun.Fallback.cs:114`), invisible under the default `config.json` `log.level: "error"`.
- `PhononProvider.cs:78-79` sets `FailureMayBeRetried: false`, so any single transient `ptts.exe` crash aborts the whole conversion instead of retrying once.

**How**
1. In `src/StoneText.App/Conversion/ConversionRun.Fallback.cs`:
   - Add bounded exponential backoff with deterministic jitter for retryable online provider failures before falling back (e.g. 3 retries: `2 s`, `5 s`, `12 s` — injectable delay delegate so fast unit tests use `TimeSpan.Zero`).
   - Do not permanently abandon the primary online voice for the rest of a 15-hour book on a single transient outage: add a cooldown probe (e.g. after 5 minutes or 20 chunks, retry the primary voice once before continuing on fallback; or make permanent-vs-transient fallback explicit and surface a prominent Activity warning + completion summary count, just like `_popKept`).
   - Promote fallback switches from `Log.Debug` to `Log.Warning` and emit an Activity entry naming the role and fallback voice.
2. In `src/StoneText.App/Phonon/PhononProvider.cs`:
   - Allow `FailureMayBeRetried: true` for `TtsFailureCategory.Synthesis` (while keeping `VoiceUnusable` / `InvalidRequest` / `LocalOutput` non-retryable per `ProviderPolicy.cs:21-27`), so a transient child crash retries once before failing the run (and never triggers fallback since Phonon requires no fallback voices).
3. Update `docs/adr/0095-conversion.md` if fallback semantics change.

**Verify**
- Unit tests in `tests/StoneText.App.Tests/Conversion/FallbackRunTests.cs` for backoff retry recovery, Activity notification on fallback, and Phonon single retry.

---

### Batch 4B: Zero-cost PCM commit gates, Edge stream integrity, & hardened pop recovery

**Why**
- `CommittedAudio.Verify` (`src/StoneText.App/Conversion/CommittedAudio.cs:79-175`) checks only container headers, file hash, declared duration (±0.05 s), and `NativePopDetector`. It accepts:
  - Neural hallucinations that turn 1,000 chars into 1.5 s of silence or 90 s of looping babble.
  - Pure silence / ultra-low-energy audio.
  - Sustained digital clipping (`>= 32760` runs) or DC offset.
  - Abrupt mid-word cutoffs (high RMS in the final 20 ms with no decay).
  - Truncated Edge MP3 streams (`workers/edge/worker.py:95-135` stops walking at the first discontinuity and reports the truncated duration as valid!).
  - Corrupt files whose decode throws (`CommittedAudio.cs:258-278` catches `SampleDecodingException` and returns `null` = accepted!).
- `ConversionRun.Pop.cs:44-95` retries a popped chunk only once and commits the popped take 1 if take 2 also pops.

**How**
1. **Fix Edge MP3 truncation acceptance** (`workers/edge/worker.py:95-135`):
   - In `measure_mp3`, verify that after walking all valid Layer-III frames, `offset == total` (allowing only a valid trailing ID3v1/junk check if applicable; reject unexpected mid-stream discontinuities or truncated trailing frames as `OperationFailure("synthesis", "truncated MP3 stream")`).
2. **Expand PCM quality analyzer** (new `src/StoneText.App/Conversion/ChunkAudioQuality.cs`, called from `CommittedAudio.Verify` using the same decoded PCM buffer as `NativePopDetector` and Wave 3A `ChunkLoudness`):
   - **Silence / near-empty check:** reject if active speech RMS < `-52 dBFS` or active frames < `10%` of duration (for chunks with ≥ 3 letters).
   - **Speaking-rate sanity gate:** compute `speakableChars / activeSpeechSeconds` (only for chunks with `>= 30` speakable chars so short interjections like `"Oh."` never false-positive). Flag/repair if rate `< 5.0 chars/s` (babble/stutter/huge dead air) or `> 30.0 chars/s` (dropped sentences / truncation).
   - **Sustained clipping check:** detect runs of `>= 6` consecutive samples at `|s| >= 32760` (ignoring isolated single-sample peaks).
   - **DC offset check:** flag if `|mean(pcm)| > 1500` (~−26 dBFS DC bias).
   - **Decode-failure handling:** on fresh commits (`!claim.Recorded`), a `SampleDecodingException` should return `Repair` (corrupt audio), not silently accept.
3. **Upgrade pop/quality retry loop** (`src/StoneText.App/Conversion/ConversionRun.Pop.cs`):
   - Allow up to **3 attempts** (initial + 2 regenerations; for OmniVoice custom voices, rotating reference clip on retries per Wave 2A; changing seed per attempt).
   - Score each attempt by `(defectCount, maxSeverity)` and if all 3 still have a minor pop, commit the **lowest-severity** attempt instead of blindly committing take 1, while still warning in Activity.

**Verify**
- Pure unit tests in `tests/StoneText.App.Tests/Conversion/` for every new PCM defect class (silence, too-fast truncation, too-slow hallucination, sustained clipping, DC offset, decode failure, best-of-3 pop retry) + Edge worker test for truncated MP3.
- `pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Test.ps1 -Filter 'FullyQualifiedName~Conversion|FullyQualifiedName~Edge'`

---

### Batch 4C: Targeted Whisper transcription audit for suspicious neural chunks

**Why**
- Even with speaking-rate bounds, local neural models (OmniVoice / Phonon) occasionally skip a clause, repeat a phrase, or garble a rare proper noun while landing inside a normal speaking-rate window.
- StoneText **already bundles `faster-whisper large-v3-turbo`** in `workers/stt/worker.py`! It currently sits unused during conversion.

**How**
1. Add a lightweight `transcribe_only` op to `workers/stt/worker.py` (skipping pyannote diarization completely — `faster-whisper` alone runs ~20–50× real-time on CUDA and uses minimal VRAM).
2. Add a configurable conversion setting (`verify_synthesis: "off" | "flagged" | "local"`, default `"flagged"`):
   - `"flagged"`: runs Whisper verification only on chunks near the edges of the Wave 4B speaking-rate band (e.g. `< 8` or `> 22` chars/s) or after a pop retry.
   - `"local"`: runs Whisper verification on all local neural chunks in a batched post-synthesis / pre-export pass (keeping GPU group mutual exclusion from `0095-conversion.md`: release OmniVoice workers → run Whisper batch → regenerate only failed chunks).
3. Compare normalized Whisper transcript vs normalized `SpeechText.ForProvider(chunk.Text)` via word-error-rate / LCS token coverage (ignoring punctuation, case, and numbers-vs-words differences; forgiving proper-noun phonetic near-matches via edit distance ≤ 2).
   - Threshold: reject & regenerate chunk if WER > 0.25 or missing > 20% of content words (for chunks with ≥ 8 words).
   - Cap retries at 2; if still failing, keep the lowest-WER take and log a user-visible warning with chapter/chunk ID.

**Verify**
- Unit tests for WER/token-coverage matcher (proper nouns, contractions, numbers, skipped sentence, repeated sentence) + scripted STT worker integration test in `tests/StoneText.App.Tests/Conversion/`.

---

## Wave 5 — EPUB Structure, Attribution Accuracy, Casting Intelligence, & Voice Helper Hygiene

### Batch 5A: Rich EPUB import (OPF metadata, cover, EPUB3 nav, italics, scene breaks, front/back matter)

**Why**
- `CalibreTools.cs:69-71` invokes `ebook-convert --txt-output-formatting=plain`, stripping `<em>`/`<i>` (which breaks `ChapterBlockPlanner.cs:270-292`'s italic-thought scanner on every standard EPUB!), `<hr>` scene breaks, footnotes, and tables.
- `EpubNavigation.cs:17-38` reads EPUB2 NCX only (ignores EPUB3 `properties="nav"`, OPF `dc:title`/`dc:creator`/`dc:language`, cover image, and `linear="no"`).
- `CalibreText.cs:72` aborts the entire import if any chapter is empty/illustration-only.
- `Chapter.cs:24` defaults `Included = true` for title pages, copyright, TOC, dedication, and back matter, causing them to be read aloud by default.

**How**
1. **Expand `EpubNavigation.cs` → `EpubPackageReader.cs`** (still using built-in `System.IO.Compression.ZipFile` + `XDocument`, zero new dependencies):
   - Read OPF `<metadata>`: `dc:title`, `dc:creator`, `dc:language`, `dc:publisher`, and cover image entry (via `properties="cover-image"` or `<meta name="cover">`). Store on `ImportResult` and `ConversionSnapshot.Book` (additive nullable fields).
   - Read EPUB3 navigation document (`item[@properties~="nav"]`, `<nav epub:type="toc">`) in addition to EPUB2 NCX, plus `landmarks` (`toc`, `frontmatter`, `bodymatter`, `backmatter`, `titlepage`, `copyright-page`).
   - Respect `spine/itemref[@linear="no"]` to mark non-linear items excluded by default.
2. **Preserve `<em>` and `<hr>` into chapter text** (choose the cleaner of two options):
   - *Option A (minimal change):* Switch Calibre to `--txt-output-formatting=markdown` (or inspect what Calibre emits for `<em>` → `*...*`, `<hr>` → `* * *`, headings) and normalize markdown artifacts cleanly before chapter splitting, OR
   - *Option B (cleaner, faster, deterministic):* Extract text directly from EPUB XHTML spine documents in C# (`XDocument` / HTML parser), preserving `<em>`/`<i>` → `*...*` (only for whole-clause/sentence italics, not single emphasized words if desired, or let Stage 1 handle `N` vs thought), `<hr>` → `\n\n***\n\n`, skipping `<aside epub:type="footnote">` / superscript footnote markers, and keeping Calibre only as fallback for malformed EPUBs.
3. **Resilient chapter handling & auto-exclusion:**
   - In `CalibreText.Parse` (`CalibreText.cs:72`), skip whitespace-only / illustration-only chapters instead of throwing `CalibreTextException`.
   - Set `Chapter.Included = false` by default for chapters matching front/back-matter heuristics (preamble without narrative prose, or titles matching `Title Page`, `Copyright`, `Table of Contents`, `Contents`, `Dedication`, `Also by`, `About the Author`, `Acknowledgments`, `Glossary`, `Index`, or EPUB3 landmarks `toc`/`frontmatter`/`backmatter`). Users can still toggle any chapter back on in the Book screen.

**Verify**
- Expand `Fixtures/EpubBuilder.cs` tests with EPUB3 nav, OPF metadata + cover, `<em>` thoughts, `<hr>` scene breaks, illustration-only chapter, and copyright/TOC chapters.
- Run fast tests + `-Slow` real import tests.

---

### Batch 5B: Online attribution & carry-over precision fixes

**Why**
- `tools/golden-eval/README.md:38-44` shows online **`N` (scare quote / sign / emphasis) accuracy is only 55.65%** (vs 88.17% speaker accuracy), meaning ~44% of non-speech quoted/marked spans leak into character voices.
- `ChapterBlockPlanner.cs:516-535` keys `*...*` italics only when containing `I/me/my` or a short thought-verb list, dropping third-person thoughts (`*Soon they would pay.*`).
- `SpeakerClusters.cs:50-63` locks cluster `ConsensusGender` to the **first known** occurrence in reading order (contradicting `StageOneCast.cs:130-180`, which uses passage-majority), so one early mis-tag blocks Stage 2 linking and poisons final casting.
- `AnalysisResult.cs:166-220` returns `CastingPreference.Unrestricted` when a merged row has both pronoun evidence and a gender tag even when both agree.
- `CarryOverMatching.cs:202-215` does not strip `(ch. N)` / `(ch. A-B)` / `(#2)` suffixes added by `SpeakerClusters.cs:358-430`, breaking Exact carry-over on online-analyzed books; `CarryOverSemanticRunner.cs:92-100` omits `source_samples` from the LLM judge payload.

**How**
1. **Improve `N` discrimination** in `src/StoneText.App/Analysis/Online/StageOnePrompt.cs`:
   - Inspect the `N` confusion pairs in `tools/golden-eval/` (using `score.py` on existing captures) — especially single-quoted scare terms (`‘home’`), signs/labels, titles, and emphasized words inside narration.
   - Refine `StageOnePrompt` rules and add 1–2 targeted few-shot examples covering the top `N` failure modes.
   - Validate strictly via 3 fresh captures against `tools/golden-eval/golden/` before accepting (must improve `N` without regressing speaker accuracy).
2. **Widen italic-thought keying** in `src/StoneText.App/Analysis/Online/ChapterBlockPlanner.cs:516-535`:
   - Key standalone full-sentence or full-paragraph `*...*` spans (when the italic span covers ≥ 70% of the sentence or ends with `.!?…`) regardless of `I/me/my`, letting Stage 1 classify narrative emphasis → `N` vs direct thought → speaker. Re-verify on `golden-eval`.
3. **Passage-majority `ConsensusGender`** in `src/StoneText.App/Analysis/Online/SpeakerClusters.cs:50-63`:
   - Tally `male` vs `female` weighted by `occurrence.SentenceIndices.Count` (majority wins; strict tie → `"unknown"`), matching `StageOneCast`.
4. **Fix `AnalysisResult` merged evidence** (`src/StoneText.App/Analysis/AnalysisResult.cs:166-220`):
   - When both pronoun evidence and gender tag evidence are `Consistent` and agree on the same `CastingPreference` family, return `Consistent` + that family instead of `Conflicting` / `Unrestricted`.
5. **Fix Carry-over** (`src/StoneText.App/Workflow/CarryOverMatching.cs`, `CarryOverReview.cs`, `CarryOverSemanticRunner.cs`):
   - Strip trailing `\s*\(ch\.\s*\d+(?:-\d+)?\)(?:\s*\(#\d+\))?$` and `\s*\(#\d+\)$` inside `CarryOverMatching.NormalizeName` (only for matching keys, never mutating display names).
   - Remove dead `CarryOverBand.Partial` or wire token/substring matching cleanly if desired.
   - Include `source_samples` (up to 3 samples stored on `ExportedCharacter` / `CarryOverSource` when available) in `CarryOverSemanticRunner.MatchAsync` (`CarryOverSemanticRunner.cs:92-100`).
   - Update `docs/adr/0102-carry-over-review.md` if matching rules change.

**Verify**
- Unit tests in `tests/StoneText.App.Tests/Analysis/` and `tests/StoneText.App.Tests/CarryOver/` for every fix above.
- 3-run `tools/golden-eval` comparison for prompt/keying changes.

---

### Batch 5C: Age-aware & co-occurrence-aware casting + prosody controls + `System` voice slot

**Why**
- Casting (`src/StoneText.App/Workflow/AutomaticCasting.cs`, `CastingEligibility.cs`) reads only `Gender` + `Accent` and ranks by FNV-1a hash. Users have to manually ban child voices (`local-voices/stonetext-config.json:112-122`) so adults don't get child voices.
- `AnalysisResult.DialoguePassages()` (`AnalysisResult.cs:405`) is never consulted by `AutomaticCasting.Plan`: in Phase B reuse (or across close scenes), two characters conversing directly can be assigned the exact same voice.
- `System` (LitRPG notifications) is hardcoded `"female"` (`SpeakerClusters.cs:217`) and cast like an ordinary female character instead of a distinct announcer/interface voice.
- All three providers declare `SupportedControls: []`, leaving Edge `rate`/`pitch` and OmniVoice `speed` (`omnivoice.py:604`) unused.

**How**
1. **Co-occurrence-aware casting** (`src/StoneText.App/Workflow/AutomaticCasting.cs`):
   - Build a character adjacency/co-occurrence weight matrix from `analysis.DialoguePassages()` (count turns within a sliding window of ±5 dialogue passages in the same chapter).
   - In Phase B (when distinct voices are exhausted and reuse begins), filter/penalize voices already assigned to any character with co-occurrence > 0 against the current role (minimize `sum(cooccurrence[role, holder])` before falling back to `LeastUsed`). Two characters who actually speak in the same scene will never share a voice if any non-co-occurring voice exists in the pool.
2. **Coarse age bucket** (`child | young | adult | elderly | unknown`):
   - Add optional `age` field to Stage 1 speaker schema (`StageOneResponse.cs`, `StageOnePrompt.cs`), custom voice `voice.json` (`VoicePackageMetadata`), and built-in catalog metadata (tag known child Edge voices like `AnaNeural`/`MaisieNeural` as `child`).
   - In `CastingEligibility`, never auto-cast a `child` voice to a non-child character (and prefer matching age bucket when available, gracefully widening `young↔adult` before failing).
   - Update `docs/adr/0093-casting.md`.
3. **Dedicated optional `System` static/special handling & per-role speed:**
   - Stop hardcoding `System` gender to `"female"` in `SpeakerClusters.cs:217` (make it `"unknown"` or a dedicated `System` remembered voice in `config.json`, like `Narrator` / `UnknownSpeaker`).
   - Wire optional per-role `Speed` (e.g. `0.85`–`1.25`, default `1.0`) through `TtsSynthesisSettings` for OmniVoice (`speed=` kwarg in `workers/omnivoice/worker.py`) and Edge (`rate="+10%"` in `workers/edge/worker.py`), keeping `1.0` identical to current defaults.

**Verify**
- Unit tests in `tests/StoneText.App.Tests/Casting/` proving co-occurring characters avoid voice collisions in Phase B, child voices are excluded from adult roles, and deterministic round replay still holds.

---

### Batch 5D: Voice Helper reference-clip hygiene

**Why**
- `workers/stt/worker.py:660-700` assigns every Whisper word to the overlapping pyannote turn or unconditionally to the **nearest turn** — even across long gaps or speaker-overlap regions where two actors speak simultaneously. Overlapped speech inside a zero-shot reference clip degrades OmniVoice cloning badly.
- `VoiceClipPacker.NormalizeTranscript` (`src/StoneText.App/Voice/VoiceClipPacker.cs:178-198`) lowercases everything and replaces dashes with spaces, flattening prosody cues in `ref_text`.
- `VoicePackageWriter.MeasureClip` (`src/StoneText.App/Voice/VoicePackageWriter.cs:344-365`) logs golden loudness failures only at `Warning` (invisible at default `log.level: "error"`) and silently saves unnormalized clips.

**How**
1. In `workers/stt/worker.py`:
   - Detect overlapping speaker turns from pyannote (any time interval covered by ≥ 2 distinct speakers) and mark words intersecting overlap regions as `overlap: true` (or exclude them from speaker pieces).
   - Cap `_nearest_turn` gap (e.g. `<= 0.5 s`); words further than 0.5 s from any diarization turn get `speaker = ""` instead of contaminating a distant speaker.
2. In `src/StoneText.App/Voice/VoiceClipPacker.cs`:
   - Drop words flagged as `overlap` or unassigned (`speaker == ""`), flushing the current piece cleanly so overlapped speech never enters a reference clip.
   - Preserve original word casing in `NormalizeTranscript` (stop calling `.ToLowerInvariant()`) and keep natural punctuation (`—` → `, ` or keep `—` consistently).
   - Compute each clip's speaking rate (`chars / speechSeconds`) and expose it (or deprioritize extreme outlier-pace clips during ranking/golden auto-selection) so OmniVoice's `RuleDurationEstimator` gets stable references.
3. In `src/StoneText.App/Voice/VoicePackageWriter.cs`:
   - If `MeasureGolden` returns `null`, surface a clear non-silent warning on `VoicePackageSaveResult` so the Voice screen displays it inline (instead of hiding it behind `log.level: "error"`).

**Verify**
- Unit tests in `tests/StoneText.App.Tests/Stt/SttMergeTests.cs` (overlap rejection, nearest-turn gap cap) and `tests/StoneText.App.Tests/Voice/VoiceClipPackerTests.cs`.

---

## Wave 6 — Player-Grade Audiobook Packaging

### Batch 6A: Embed real book title, author, chapter title, & cover art into `.opus` parts

**Why**
- `OpusPartEncoder.EncodeArguments` (`src/StoneText.App/Audio/OpusPartEncoder.cs:185-194`) runs `-map_metadata -1` and writes only `title=000100` (numeric stem) and `track=N`, while `AssertDeclaredTags` (`:313-333`) actively rejects any other tag.
- In real audiobook players (Audiobookshelf, Smart Audiobook Player, VLC, car head units), every track shows up as `"000100"` with no book title, author, chapter name, or cover art.

**How**
1. Carry OPF metadata (`BookTitle`, `Author`, optional `CoverImagePath` copied into the conversion work tree) from Wave 5A into `ConversionSnapshot.Book` (additive nullable fields; fall back to `BookStem` when absent).
2. In `src/StoneText.App/Audio/OpusPartEncoder.cs`:
   - Extend `PartEncodingRequest` with `Album` (book title), `Artist` (author), `ChapterTitle` (human-readable chapter title + ` (Part X/Y)` when split; keep `FileStem` for the filename so filesystem sorting stays numeric `000100.opus`).
   - Write standard VorbisComment tags: `title`, `album`, `artist`, `track`, `tracktotal`.
   - Embed cover art as a `METADATA_BLOCK_PICTURE` VorbisComment (or attach via FFmpeg if supported cleanly for Ogg Opus; test with bundled FFmpeg/FFprobe in `-Slow`) and also copy `cover.jpg`/`cover.png` into the `BookOutput` folder (`books/<stem>--<id>/cover.jpg`, which Audiobookshelf and Smart Audiobook Player auto-discover).
   - Update `AssertDeclaredTags` (`OpusPartEncoder.cs:313-333`) to allow and assert the new tags.
3. Update `docs/adr/0096-audio-export.md`.

**Verify**
- Fast unit tests on `OpusPartEncoder.EncodeArguments` + `AssertDeclaredTags`, plus `-Slow` FFmpeg/FFprobe verification that exported `.opus` files carry readable `title`, `album`, `artist`, `track`.

---

### Batch 6B: Optional single-file `.m4b` audiobook export with chapter markers & cover art

**Why**
- `.opus` Ogg files are unsupported by Apple Books / iTunes and many car/hardware players, and split files rely on player-dependent inter-file gapless playback.
- StoneText already bundles FFmpeg (`aac` encoder + `mp4`/`ipod` muxer + `ffmetadata` chapters), so `.m4b` requires zero new runtime dependencies.

**How**
1. Add an export container option in `OutputPolicy` (`ogg_opus` default, or `m4b_aac` opt-in on Settings screen):
   - In `m4b_aac` mode, encode each chapter part using the exact same Wave 3 single-pass filtergraph into AAC-LC (`-c:a aac -b:a 64k -ac 1 -movflags +faststart`, `.m4a` temp part), keeping full chapter-part resume & recovery intact.
   - At finalization (`ConversionFinalization.cs`), generate an `ffmetadata` file containing `title`, `artist`, `album`, and `[CHAPTER]` entries computed from the exact probed durations of every chapter's parts, then run one lossless remux pass (`ffmpeg -f concat -safe 0 -i parts.txt -i chapters.ffmeta [-i cover.jpg] -map 0:a -map_metadata 1 -map_chapters 1 [-map 2:v -c:v copy -disposition:v attached_pic] -c:a copy <BookStem>.m4b`).
   - Verify final `.m4b` with `ffprobe` (duration within tolerance, chapter count == included non-empty chapter count, AAC mono stream).
2. Update `docs/adr/0096-audio-export.md`.

**Verify**
- Fast unit tests for `ffmetadata` chapter timestamp generation (including multi-part chapters) and `OutputPolicy` validation.
- `-Slow` end-to-end FFmpeg test building a multi-chapter `.m4b` with cover art and asserting `ffprobe -show_chapters` returns exact titles and monotonic start/end timestamps.
