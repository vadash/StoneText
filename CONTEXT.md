# StoneText Audiobook Creation

An audiobook pairs a book's narration and dialogue with chosen voices. A book project keeps the user's work on one book.

## Language

**Book project**:
A work item for converting one imported book, with its chosen cast and conversion progress. After completion, its lasting result is the exported audiobook and saved book/cast data.
_Avoid_: Session

**Book snapshot**:
One consistent read of everything a screen shows about the live book: its import, its chapters with their inclusion, its analysis, the voice catalog, its cast with the readiness gate and accent selection, its conversion status, whether a conversion froze the book, and the unfinished conversion on disk. Every reader takes one of these instead of asking the book for facts one at a time, so it can never pair a fact from one state of the book with a fact from another while a completion clears the book on a background thread. Not the conversion snapshot, which is what a started conversion froze for resuming.
_Avoid_: State, model

**Book state**:
The one holder of the live book's mutable state and the one gate over it: the import, the analysis, the catalog, the cast, the conversion status, the unfinished conversion offered on disk, the one analysis attempt, and the two in-flight run scopes. A screen reads one book snapshot under that gate; a writer holds it across a whole clear, restore, or plan application. A written conversion checkpoint, a conversion run, or an offered unfinished conversion freezes the book through that gate's one guard.

**Book lock**:
The state in which an unfinished or a running conversion freezes the live book: actions that would change the book are refused, while every screen stays readable, marked with the lock and its reason, and a cached preview still plays.
_Avoid_: Read-only mode

**Conversion workspace**:
The module that owns the DATA root's book project areas: where imported and finished books live, the work parent each conversion's work tree is created under, and the discovery of unfinished conversions below it. It creates each conversion's work tree; the book state holds the gates over the live book.

**Conversion work tree**:
One conversion's owned folder under the work parent, holding exactly three areas — analysis, native, tmp — for extracted text and raw NLP output, committed native audio, and temporaries — plus its snapshot and recovery record. The module answers every path in it, both as an absolute path and as the durable relative form recorded in the snapshot and recovery record, and it refuses any deletion that would resolve outside its own areas. A conversion work tree outlives no conversion: cleanup or discard removes it whole.
_Avoid_: Work root, when the tree is meant

**Conversion snapshot**:
The fixed book text, chapter order, speaking roles, and voice choices for one conversion, plus one synthesis section per participating provider — that provider's native format, chunk limit, catalog package revision, and worker runtime revision. Resuming uses the same snapshot rather than analyzing or casting the book again, and compares only the sections of the providers that synthesize the book, so a provider assigned no voice neither gets a section nor blocks a resume.

**Conversion recovery**:
Continuing unfinished speech synthesis and audio export while retaining valid completed work. The conversion snapshot restores the book, cast, and voice choices, so the book is not analyzed or cast again, and committed audio and exported parts are reused only after they validate against the snapshot. It does not include resuming analysis or editing a finished audiobook.

**Conversion discard**:
Deleting one unfinished conversion's owned work while keeping the source book, other books, custom voices, and finished audiobooks. It ends that conversion for good, so the book must be imported and analyzed again to try once more.
_Avoid_: Delete book, cancel conversion

**Exported book metadata**:
The saved book and character information, aliases, and voice choices retained with a completed audiobook. It is one content hash written twice, the same bytes beside the audio parts and again outside that audio folder, so the information survives deletion of the audio folder.

**Character**:
A person or other speaking entity in the book. A character may be referred to by several aliases.

**Alias**:
A name or reference that identifies a character in the book.
_Avoid_: Duplicate character

**Narrator**:
The speaking role for non-dialogue text, with a voice chosen separately from character voices.

**Unknown speaker**:
The speaking role for dialogue not attributed to a character. Its voice is chosen separately from the narrator's voice.

**Dialogue passage**:
A span of text identified as spoken dialogue, attributed to a character or left with an unknown speaker.
_Avoid_: Dialogue line

**Review row**:
The ranked line for one analyzed character in the review list, carrying the display name, the dialogue-passage count, the aliases, and samples. Renaming changes the display name only, explicit merges combine selected rows into one row, and a merged row is never split.
_Avoid_: Character editor

**Manual merge**:
The user's explicit combining of two or more analyzed characters into one review row. The combined row unites the aliases, adds the dialogue-passage counts, and keeps every original character identity recorded. A voice assignment, and a carried assignment, moves to the combined row when it holds none, taken from the member with the most dialogue passages and a manual choice before an automatic one. Names alone never merge characters, and a mistaken merge is not split or corrected per line.
_Avoid_: Automatic merge

**Synthesis chunk**:
A contiguous part of an included chapter spoken with one voice. A longer narration or dialogue passage may contain several synthesis chunks.

**Static role**:
One of the four roles every book's cast carries without reference to its analysis: the narrator, the fallback female row, the fallback male row, and the unknown speaker. Its identity is its kind, so a setting can name it before any book is analyzed.
_Avoid_: Fixed role, system role, built-in role

**Voice assignment**:
The voice selected for a character, the narrator, or an unknown speaker, either by the user or through automatic casting.
_Avoid_: Speaker assignment

**Manual voice assignment**:
A voice assignment chosen explicitly by the user.

**Remembered voice**:
A manual voice assignment kept in the configuration for one static role, so a later analyzed book starts with that voice already chosen. Characters are never remembered. Assigning another voice replaces it; automatic casting never writes it.
_Avoid_: Default voice, saved voice, voice preference (which is a ban or note on a catalog voice)

**Automatic voice assignment**:
A speaking role's voice assignment chosen by automatic casting rather than explicitly by the user. The screen marks it auto, against the user's own yours.

**Automatic casting**:
Choosing voices for the characters of a book project that hold no manual voice assignment. The four static roles are never candidates: the narrator, the unknown speaker, and both fallback rows are chosen by hand. A candidate is a catalog voice the accent selection admits and the role's preference admits; a banned voice and a multilingual voice are never candidates, while a manual assignment may still name either. Characters are served by descending dialogue-passage count, each taking a distinct eligible voice while a complete distinct assignment exists; a character left without one takes the least-used eligible voice, and a static role's voice is never reusable. One pass runs under one cast round.
_Avoid_: Shuffle, auto cast, recast

**Randomize**:
The one user action that runs automatic casting under a new cast round. It is unavailable until all four static roles hold a manual voice, and the screen names the missing rows; it fills character roles only, never a static role. It never moves a manual voice assignment, and it is unavailable when a pass would change nothing.
_Avoid_: Auto cast, recast

**Cast round**:
The counter one automatic casting pass runs under. It starts at 0, meaning no pass has run; Randomize opens the next round; a new import or a successful new analysis resets it to 0, and a successful analysis also clears every automatic assignment and applies each remembered static voice as a manual choice; manual choices, preference edits, accent selection changes, bans, notes, and a cast carry-over leave it alone. The same round over the same book, catalog, accent selection, manual choices, and bans gives the same cast; a new round is a real recast. The conversion snapshot records the round.
_Avoid_: Seed

**Accent selection**:
The set of accent buckets the user admits as candidate voices: US, UK, and every other accent. It scopes the offered voices, the automatic casting pass, and the background preview pass, it cannot change while a preview pass runs, and a conversion snapshot keeps the selection its randomize pass ran under.
_Avoid_: Accent filter, accent toggle

**Screen**:
One of the five numbered work areas the window's rail switches between: Book, Review, Carry-over, Casting, Conversion. The Carry-over screen is unavailable until the book carries a previous cast. The rail also holds the unnumbered Settings screen, which edits the configuration the next launch reads instead of the live book. Not a conversion stage, which is a phase of a running conversion.
_Avoid_: Stage, page, tab, wizard step

**Selected role**:
The cast role the casting picker is serving. Exactly one role is selected while the casting screen is open, and the role list draws it as a filled rectangle.
_Avoid_: Current choice, active role

**Current voice**:
The voice assignment of the selected role, drawn in the picker as the one selected voice row and changed by choosing another voice. The picker's title names it, so the user can find it while a filter hides it. It shows an assignment; it is not one.
_Avoid_: Current choice, highlighted voice

**Voice offer**:
The catalog rows the casting picker shows, narrowed by the accent selection and the name filter alone. Every role is served by the same offer, so a role change restates the rows' marks and never reorders, hides, or re-scrolls them. A ban and a multilingual mark never remove a row.
_Avoid_: Voice list, voice table, filtered rows

**Voice mark**:
The one state a picker row shows for the selected role: eligible, held by another role, reserved, refused for that role, or unavailable. It is a mark on a fixed row, never a reason to remove the row.
_Avoid_: Row state, badge, highlight

**Held voice**:
A catalog voice that some role's voice assignment names. Automatic casting may place it on more than one character once distinct voices are exhausted. A manual assignment takes it from a manual holder, which becomes unassigned, and moves an automatic holder to another voice. Its row reads in use and names a holder.
_Avoid_: Taken voice, duplicate voice

**Voice group**:
The voices one provider offers for one gender: one section of the casting picker. The picker shows a provider column per provider, each holding a female voice group above a male one.
_Avoid_: Column, bucket, accent group

**Multilingual voice**:
A catalog voice the provider offers for more than one language under one persona. Automatic casting never chooses it, while a manual assignment may.
_Avoid_: Multi-accent voice, mixed voice

**Banned voice**:
A catalog voice the user excludes from automatic casting. It stays in the voice offer and may still be assigned by hand; a ban moves no existing assignment and starts no recast, so only Randomize applies it.
_Avoid_: Blocked voice, hidden voice, disabled voice

**Voice note**:
Free text the user keeps on a catalog voice for later recall. The picker shows it, and its name filter matches it; casting never reads it.
_Avoid_: Voice tag, comment, annotation

**Settings screen**:
The unnumbered rail screen that edits the values the next launch reads: the Edge socket count, the CPU thread budget, the Phonon GPU request count, the OmniVoice GPU request count, the export concurrency, the sentence gap, the paragraph gap, the chapter gap, and the six audio processing toggles in their own separated section. Each field writes the validated configuration when it commits — lost focus, Enter, or at once for the CPU automatic toggle — so no save action exists and leaving the screen loses no edit. It also exports the whole configuration to one file and imports one: an import overrides each value the file carries, keeps every value it does not, ignores what it cannot read, never imports the data root, and writes the merged document once. Bans, notes, and remembered static-role voices travel in that file but are edited in the casting picker, not here. It names the restart the written values need, because the running app keeps the old values until then, and it never claims a live change. A refused value keeps its text on screen while the file keeps the last value that passed.
_Avoid_: Preferences, options, live settings

**Theme mode**:
The window's colour scheme: dark on first start, light after the user switches with the theme toggle. It never follows the Windows theme.
_Avoid_: Dark mode, light mode, system theme, OS theme

**Theme toggle**:
The rail control that switches the window between dark and light. It names the mode the click switches to, and it stays available while the book is locked.
_Avoid_: Dark-mode button, theme switch

**Casting preference**:
A character's male, female, or unrestricted voice preference for automatic casting. It is not a claim about the character's gender identity. It carries a source, the evidence suggestion or the user's own choice, and the screen shows its source; no source is shown when the evidence suggests no family.

**Evidence suggestion**:
The male, female, or unrestricted preference that a character's BookNLP referential pronoun evidence points to before any explicit user choice. Only he/him/his and she/her count; every other surface (you, I, they, himself, hers) is ignored and never a veto. A tie between the two families or no counting surface suggests unrestricted, and merged characters with disagreeing suggestions conflict to unrestricted. Evidence is a count, never a confidence score.
_Avoid_: Gender classifier

**Reserved voice**:
A voice a fallback row holds. The fallback path depends on it, so no other role may take it, whether by a user's choice or by automatic casting, and its row reads in use and is struck.

**Cast readiness**:
The check that every speaking role of the book project and all four static roles hold a voice assignment that is available in the current voice catalog. Distinctness is never a readiness requirement: automatic casting repeats a voice across characters once the eligible voices are exhausted. Both fallback rows are always required, because every cast must be able to fall back. An incomplete readiness names the deficient roles. A stale catalog still counts as available: a voice that worked keeps working, and only a voice the catalog no longer carries blocks. A role holding a voice from a provider that declared itself unavailable is not ready, and the role's problem carries that provider's own declared reason. Readiness is not convertibility: the conversion freeze still refuses while either fallback row has no voice, and only the `ConversionFailure` element names that reason — the status line names the stage alone.

**Fallback voice assignment**:
A voice one of the two fallback rows holds, chosen by the user, so a failure of a speaking role's provider does not cost that role its voice. The rows are cast roles, not a provider: exactly two exist, one female and one male, neither is available for ordinary assignment, and both are required for readiness. A fallback row may hold only a voice from a provider that declares its voices may serve as a fallback voice; both local providers, Phonon and OmniVoice, declare it, and Edge does not. Automatic casting never fills a fallback row. A chunk that still fails after its one retry is voiced by the fallback matching the role's assigned voice; nothing else triggers fallback. The run's stage line reports how many chunks were voiced by the fallback and which roles they belong to, so the substitution is never silent.

**TTS provider**:
The synthesis system that produces speech with a voice. Edge needs the network and writes MP3; Phonon runs on this machine and writes WAV; OmniVoice runs on this machine through CUDA-only zero-shot synthesis, writes WAV, serves chunks from resident workers, and has a chunk limit of 2,000 characters. A voice's identity includes its provider, not only its name, and a role's provider is whatever voice the user gave it — neither provider is a default.

**Designed voice**:
A catalog voice whose voice id names one design specification: the provider's own instruct string that the catalog row carries. Our metadata supplies the display name, gender, and accent, and synthesis sends the design string unchanged; a display name is never parsed for gender, accent, or a design. Two designed voices with the same design string remain distinct voices.
_Avoid_: Generated voice name

**Synthesis group**:
One of the three resource classes a conversion's participating providers belong to: online, CPU, or GPU. Groups run concurrently, while inside one group one provider's batch runs to completion before the next provider starts, and the outgoing provider's resident workers are released at that boundary.
_Avoid_: Pool, queue

**Synthesis batch**:
One provider's chunks drained as a unit inside its synthesis group, ordered by that provider's lowest chunk index at that provider's request width. When a batch ends, the outgoing provider's resident workers are released before the next batch starts.
_Avoid_: Worker pool

**Request width**:
The number of synthesis requests one provider runs at once: its online socket count, its GPU worker count, or the child count a CPU thread budget yields.
_Avoid_: Concurrency, threads per child

**CPU thread budget**:
The total CPU threads CPU synthesis may use in one conversion. The automatic value is every SMT sibling of every physical core except core zero, which stays free for the UI; an override is capped there and rounded down to whole cores.
_Avoid_: CPU concurrency, worker count

**Resident worker**:
One worker process per provider that serves many chunks over the shared JSON-lines protocol, instead of one process per chunk. It starts on the first request and keeps its loaded model between chunks; a per-request failure leaves it serving, and only a process-level protocol fault replaces it. Each worker holds one protocol conversation at a time, so a provider runs as many workers as its request width.

**Provider availability**:
The provider's own startup declaration that it can synthesize here, with one user-visible reason when it cannot. It is the staged asset check plus, for a CUDA-only provider, one bounded `nvidia-smi --query-gpu=compute_cap` question about this machine's capability; never device enumeration or a benchmark. The Phonon CUDA variant declares a compute capability 8.0 floor, and a card below it is unavailable with the floor and the value found named. The OmniVoice provider asks the same one question but declares no capability floor: any card the probe can name is accepted, because its runtime compiles kernels for that card, so only the absence of a usable CUDA device or an unreadable answer makes it unavailable, with that reason named. The catalog refresh, cast readiness, and the casting screen read this one answer; a provider that cannot run contributes no catalog records.

**Provider policy**:
The retry and fallback facts a provider declares about itself: whether its failures may be retried, whether its voices may serve as a fallback voice, and whether a cast using it requires fallback voices. One module answers the three questions, and cast state and the conversion fallback path read it. Both local providers declare that their voices may serve as a fallback voice; Edge does not. A provider the registry does not describe declares nothing and answers no. Policy is never inferred from network access; the online requirement stays a separate fact about the provider.

**Voice catalog refresh**:
Reads every held provider's catalog on its own. An unavailable provider contributes nothing and reports its reason; a provider whose read fails is reported and keeps only its own previous rows and revision, while every other provider's fresh rows land. The published catalog is the held providers' concatenation, and a completed read saves it with its per-provider revisions for the next launch.

**Voice catalog cache**:
The last completed catalog and its per-provider revisions, saved under `<DATA>/catalog/voices.json`. It is derived and expendable: a missing or unreadable file is no cache, never a startup failure. A launch with no unfinished conversion publishes it before any screen reads the book, so the picker has rows on its first frame; the automatic startup read replaces it. A recovery launch does not publish it, because a resume must still fail visibly when a catalog read fails. An import, a completed conversion, and a recovery restore keep the held catalog; only a book's cast and analysis belong to the book.

**Device mode**:
The one Phonon runtime variant the selected `phonon.device` chooses: a staged folder, executable, weights, quantization, and device that only ship together, so `cuda` never pairs with CPU-quantized weights. The synthesis identity records the variant's device and runtime revision in each participating provider's section, and a conversion frozen on one device is never resumed on another. The `cuda` variant requires a compute capability 8.0 or newer card: the backend loads bf16 weights unconditionally and the kernels compiled into the staged component cover bf16 only from Ampere, so a pre-Ampere card fails at the first synthesis op and is left with the `cpu` variant. That floor is a property of the device mode, and availability enforces it with one bounded `nvidia-smi --query-gpu=compute_cap` question: the reason names the 8.0 floor and the capability found, so a pre-Ampere card is reported unavailable before any child starts.
_Avoid_: GPU mode, accelerator

**Native audio**:
The speech file a provider writes for one synthesis chunk, in that provider's own container and format. Native audio is never transcoded to make providers agree; a chapter part is assembled from whatever native audio its chunks produced.

**Chapter**:
A section of the source book. A chapter may produce more than one output audio file.

**Chapter inclusion**:
Whether the book includes a chapter in its analysis and its audio. The included set is what analysis reads and what a conversion plans its chunks from, so a toggle is a real book mutation and the checkpoint's freeze covers it. A screen binds the value the book snapshot publishes (the import's conversion identity, spine position, source href, included) rather than a live chapter, because a row that outlives a cleared book must show the cleared state. The conversion identity names the chapter together with the spine position, so a row from a replaced book can neither read nor move a chapter of the new one.

**Chapter part**:
A contiguous group of a chapter's synthesis chunks exported as one audio file. A part boundary never cuts inside a synthesis chunk, and its player-visible name and title are numeric rather than the source chapter's.
_Avoid_: Chunk, when referring to an output audio file

**Audio export**:
The conversion phase that turns each ready chapter's committed synthesis chunks into the book's final Ogg Opus chapter parts while other chapters may still be synthesizing. It ends when every planned part is committed and validated.

**Chunk seam**:
The boundary between two adjacent synthesis chunks of one chapter part.
_Avoid_: Chunk boundary, join, merge point

**Sentence seam**:
A chunk seam where the source text ends a sentence.
_Avoid_: Sentence break

**Paragraph seam**:
A chunk seam where the source text ends a paragraph.
_Avoid_: Block seam, line break

**Unclassified seam**:
A chunk seam that ends neither a sentence nor a paragraph.
_Avoid_: Mid-sentence seam

**Chunk gap**:
The silence the export adds at a chunk seam: the sentence gap at a sentence seam, the paragraph gap at a paragraph seam, the chapter gap at a chapter seam, and none at an unclassified seam.
_Avoid_: Delay, pause, padding

**Audio processing chain**:
The fixed-order FFmpeg filter stage the export applies inside the single concat-graph pass over each chapter part: EQ, De-Ess, Compressor, Silence removal, Normalize, Fade-In. All six default on, including for configurations written before the toggles existed, and each effect carries fixed parameters with no per-effect tuning.
Its six toggles are frozen output policy covered by the part identity, so a toggle change re-encodes rather than reusing recorded parts, and chain-off output is byte-identical to the concat encode alone.
_Avoid_: Post-processing, mastering

**Processing preview**:
The uncached playback of the fixed preview sentence through the current audio processing chain with the chunk gap forced to zero.
_Avoid_: Test render, sample export

**Sentence gap**:
The configured silence a sentence seam adds.
_Avoid_: Sentence delay, sentence pause

**Paragraph gap**:
The configured silence a paragraph seam adds.
_Avoid_: Paragraph delay, paragraph pause

**Chapter seam**:
A chunk seam at a chapter's last chunk.
_Avoid_: Chapter break

**Chapter gap**:
The configured silence the chapter seam adds, from 0 to 10000 ms, defaulting to 5000.
_Avoid_: Chapter delay, chapter pause

**Native pop**:
The defect one committed synthesis chunk carries: an isolated full-scale transient inside the provider's own audio, caught by the detector's concentrated loud samples in a quiet window. It trips the commit-time repair and one same-voice regeneration; a double trip keeps the first attempt and warns by chunk.
_Avoid_: Click, glitch, artifact

**Finalization**:
The conversion phase that writes the exported book metadata twice — beside the audio parts and under the books root — and marks the conversion finalize-complete while cleanup is still pending. It runs only after every planned chapter part is committed and validated. Two durable states follow: a *finalized* conversion has both metadata copies committed, while a *finalize-pending* conversion has a recorded finalization attempt still to complete.

**Cleanup**:
The conversion phase that removes exactly one finalized conversion's owned work tree — extracted text, raw NLP outputs, native synthesis chunks, temporaries, the snapshot, and the recovery record — leaving only the final Opus files and both metadata copies. Its scope comes from the conversion's own identity records under the work root, never from path guessing or directory classification, and the finalization record is deleted last, so an interrupted cleanup resumes cleanup only. A cleanup that cannot delete is *cleanup-pending*: the book stays finished and its audio and metadata stay intact, but the conversion keeps blocking a new book until resume-cleanup or discard succeeds. A *completed* conversion can never resume, re-export, or restart.

**Preview player**:
The single player every voice preview goes through: it decodes the provider's file with the bundled FFmpeg into PCM mono 24 kHz 16-bit, independent of the container's extension, and writes that buffer to one Windows wave-output device. It holds no media framework and no player binary. Stopping a preview closes the device and waits for the decode child; the cached recording stays for the next play, and every failure — unreadable file, missing FFmpeg, device error — reaches the screen as that player's open-failure text.

**Preview cache**:
The derived area under the data root that holds one recording of the fixed preview sentence per catalog voice, keyed by provider, voice, catalog package revision, worker runtime revision, device mode, and the sentence. A hit plays without synthesis; a miss synthesizes on demand. An entry is a hit only when its recording is complete; an incomplete or undecodable recording is discarded and regenerated on the next request. A hit plays while the book is locked; a miss is refused while a conversion is unfinished. It is rebuildable speech, not user data and not conversion work, and needs no imported book.

**Preview warm-up**:
The background pass that fills the preview cache for the catalog voices the accent selection admits, plus every catalog voice a cast role holds, after a catalog refresh and when the casting screen opens; it follows the same synthesis groups: one provider at a time inside a group, at that provider's request width, releasing its workers at the batch boundary, and paused while a conversion runs. Only a provider whose latest catalog read succeeded is warmed; a user preview goes ahead of warm-up; a voice whose preview fails is a failed preview while the pass continues and the next pass retries it, and only a provider-level failure stops it for that pass, named once; a pass that skipped voices names them in one line.
_Avoid_: Pre-generation, prefetch

**Failed preview**:
The state of a catalog voice whose fixed-sentence recording could not be made, from the background pass or from the user's own attempt. The voice stays listed and struck through in the error colour with the reason beside it, and it stays eligible for assignment and automatic casting, because the failure is often the service and never the catalog; its next successful recording clears the state, and the state never survives a restart.
_Avoid_: Broken voice, unplayable voice, dead voice

**Export job**:
One chapter part encoded by one bundled FFmpeg process. The configured export concurrency bounds how many export jobs run at once, independently of synthesis concurrency.

**Child launch plan**:
The shape one batch of children is launched with: how many children, which physical core and how many threads each may use, and the CPU priority class and IO priority they start at. It is derived from the processor topology the app reads once at startup and the batch's width — core zero stays free for the UI, and one thread is planned per SMT sibling — never from a live re-read while children run. The low class is already what every TTS and FFmpeg child gets and the BookNLP analysis worker is not planned by it and keeps the normal class; the Phonon provider consumes the pinning half.

**Log file**:
One day's diagnostic record of the failures the app recorded or died of, kept for seven days in a `logs` folder under the data root. It is a diagnostic, never user data, and nothing in the app reads it back.
_Avoid_: Trace, dump, history

**Log level**:
The lowest severity one launch admits into its log file: error, warning, info, or debug. The configuration names it at launch, and the running app never changes it.
_Avoid_: Verbosity, log mode

## Not yet in the app

Terms the design already fixes for surfaces the app does not ship yet. They are recorded so the names do not drift, not because the app has them.

**Custom voice**:
A saved voice based on a user-supplied synthesis asset. Its identity stays the same when its display name changes; replacing the asset changes its content, not its identity.

**Voice package**:
A custom voice's synthesis asset and descriptive metadata saved together. The metadata describes the voice, not the book's characters or their aliases.

**Custom voice area**:
The reserved folder under the data root that holds user-supplied voice packages, one folder per provider. It is never conversion work, so no cleanup or discard deletes it, and it sits outside the application folder, so replacing the application cannot delete a voice.

**Voice screen**:
The unnumbered rail screen beside Settings that builds custom voices outside the five numbered work areas; it writes voice packages, never the live book.
_Avoid_: Voice tab, voice app, helper exe

**Voice source**:
The single chapter-length audio file the Voice screen slices into reference clips; one file per voice, never DRM.
_Avoid_: Sample dump, input folder

**Voice pool**:
The reference clips one custom voice draws from at synthesis: one folder, one voice identity, a uniform-random clip per chunk, each clip carrying its exact transcript. The user's save-time comment on the voice is a voice note.
_Avoid_: Sample folder, prompt set

**Reference clip**:
A 5–9 second slice of one voice source ending at punctuation, carrying its exact transcript.
_Avoid_: Chunk, sample, prompt

**Golden clip**:
The reference clip one voice measures loudness from; every kept clip matches its level, never its tone.
_Avoid_: Master sample, norm target


**Clip edge silence**:
The exact leading and trailing silence each saved reference clip carries: 300 ms apiece, detected at −40 dBFS with a short fade where padding meets speech.
_Avoid_: Chunk gap, padding

**Clip review**:
The chronological Voice screen list where each reference clip is kept, corrected, or starred golden before save.
_Avoid_: Sample triage, clip queue

**Reference preview**:
A custom voice's preview: a uniform-random pool clip played as-is, never synthesized or cached.
_Avoid_: Voice demo, sample playback

**Voice export**:
One file carrying a voice package between data roots: the pool, the transcripts, and the metadata together.
_Avoid_: Voice backup, seed folder

**Assignment mark**:
The auto or yours mark a voice assignment carries, saying whether automatic casting chose that voice or the user did. It marks the voice, never the casting preference, which carries a source of its own.
_Avoid_: Provenance mark

**Preference source**:
Where a casting preference came from: the evidence suggestion drawn from pronouns, or the user's own choice. It sits on the preference; when no family is suggested there is no source, and the value reads unrestricted.
_Avoid_: Confidence

**Replace bar**:
The in-window, non-modal confirmation that names the live book and a chosen replacement before one book's work replaces the other's. Nothing clears until Replace; a blank live book is replaced without one.
_Avoid_: Replace dialog, overwrite prompt

**Cast carry-over**:
Bringing the character voices of one finished book into a new book project, from the exported book metadata the user picks with the book import. A character is identified by the names the new analysis gives it, never by an analysis cluster id; a character the new analysis does not produce carries nothing, and the carry-over fills no role it did not match.
_Avoid_: Cast import, series sync, voice merge

**Carry-over source**:
The exported book metadata one book project carries its cast from. A book project holds at most one, chosen on the Book screen and replaceable until the analysis runs.
_Avoid_: Seed file, voice file

**Carried assignment**:
The voice a cast carry-over gives one character of the new book. A carried manual choice is a manual assignment and keeps its voice; a carried automatic choice stays automatic and is honored by automatic casting in the new book's priority order, never a lock.
_Avoid_: Imported voice, inherited voice, series voice

**Carry-over stakes**:
The dialogue-passage counts of one carried character added across the two books. It orders the Carry-over screen, so the voices whose loss would cost the most audio are reviewed first; it never ranks a role in automatic casting.
_Avoid_: Score, confidence, weight

**Attribution source**:
Either analysis Review can take: offline BookNLP or online analysis. Both emit characters with dialogue spans.
_Avoid_: Engine, provider

**Online analysis**:
The LLM attribution source, reading raw chapter text through extract, auto-merge, and assign inside one module. The Book screen offers it beside BookNLP under one Analyze action; its expander holds a QA toggle defaulting on and a streaming toggle defaulting off. Its LLM-facing prompts, block sizes, and overlap copy the proven edgetts surface one to one.
_Avoid_: Voice fix-up, LLM merge, re-attribution

**Attribution adapter**:
The online-analysis part that tracks source offsets per sentence line and maps the LLM sentence-index codes to dialogue spans after the stages finish. The model never sees offsets.
_Avoid_: Converter, mapper

**LLM entry**:
One configured remote service online analysis may call, held as one line in the hand-edited env file: name, type, full URL, key, model, input and output token limits, and optional per-entry sampling keys. Entries are tried in order.
_Avoid_: Provider, API key row

**Training chapter**:
One hand-adjudicated chapter the attribution prompt loop may iterate against, with its quote-by-quote speaker table committed beside its single-chapter EPUB.
_Avoid_: Train set, tuning chapter

**Control chapter**:
One hand-adjudicated chapter held out of prompt iteration that proves a landed attribution shape once, guarding against overfit to the training chapters.
_Avoid_: Test set, validation chapter, holdout
