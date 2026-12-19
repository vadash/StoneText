# StoneText glossary

Product language. One sentence per term. Implementation details and build mechanics stay out; build vocabulary lives in [docs/agents/build.md](docs/agents/build.md).

## Product

**Book project**:
One imported book with its chapters, analysis, cast, and conversion progress.

**Book lock**:
The state where a running or unfinished conversion freezes changes to the live book while every screen stays readable.

**Chapter inclusion**:
Whether the book includes a chapter in analysis and audio.

**Chapter part**:
A contiguous group of a chapter's synthesis chunks exported as one audio file.

**Synthesis chunk**:
A contiguous stretch of an included chapter spoken with one voice; its count is a real progress fact.

**Chapter heading**:
The leading chapter title spoken as its own chunk before the chapter body.

**Scene break**:
A standalone ornament line that is not spoken; the pause after the speech before it is a scene-break pause.

**Screen**:
One of the window's work areas: the four numbered screens (Book, Review, Casting, Conversion) and the unnumbered Carry-over, Settings, Help, and Voice screens.

**Carry-over**:
Bringing the character voices of one finished book into a new book project, matched by character name.

**Carry-over candidate**:
A proposed one-to-one character match and source voice that waits for explicit selection and application.
_Avoid_: carried assignment

**Shared dialogue passages**:
The smaller of a source character's and destination character's dialogue-passage counts.
_Avoid_: replies, combined passages

**Analysis checkpoint**:
The committed analysis result restored on launch before casting, so the Review rows survive an application restart.
_Avoid_: session restore

**Review row**:
One analyzed character in the Review list, with its display name, dialogue-passage count, aliases, and samples.

**Manual merge**:
The user's explicit combining of two or more review rows into one; a merged row is never split.

**Narrator**:
The speaking role for non-dialogue text.

**Unknown speaker**:
The speaking role for dialogue not attributed to a character.

**Static role**:
One of the four roles every cast carries without analysis: narrator, fallback female, fallback male, and unknown speaker.

**Dialogue passage**:
A span of text identified as dialogue, attributed to a character or left unknown.

**Voice assignment**:
The voice selected for a role, by the user or by automatic casting.

**Manual voice assignment**:
A voice the user chose explicitly.

**Automatic voice assignment**:
A voice automatic casting chose.

**Remembered voice**:
A manual voice assignment the configuration keeps for one static role or for the System character row.

**Automatic casting**:
Choosing voices for character roles that hold no manual assignment, one distinct voice per role while eligible voices last.

**Randomize**:
The user action that runs automatic casting under a new cast round.

**Cast round**:
The counter one automatic casting pass runs under; a new round is a real recast.

**Accent selection**:
The US, UK, and other accent buckets the user admits as candidate voices.

**Banned voice**:
A voice the user excludes from automatic casting; it stays manually assignable.

**Excluded provider**:
A provider automatic casting skips; its voices stay manually assignable.
_Avoid_: disabled provider

**Eligible voice**:
A voice automatic casting may choose for a role under the accent selection, casting preference, multilingual mark, banned voices, reserved voices, and excluded providers in force; a child voice never enters a non-child role's pool while a child role's pool keeps every age; manual assignment is never eligibility.
_Avoid_: available voice

**Casting preference**:
A character's male, female, or unrestricted voice preference for automatic casting; it is not a gender identity claim.

**Gender tag**:
The male, female, or unknown label online analysis attaches to a character as casting evidence; it is not a gender identity claim.
_Avoid_: inferred gender, detected gender

**Multilingual voice**:
A voice the provider offers for more than one language; automatic casting never chooses it.

**Fallback voice assignment**:
The voice a fallback row holds so a failed provider does not cost a role its voice.

**TTS provider**:
The synthesis system that produces speech with a voice: Edge, Phonon, or OmniVoice.

**Provider availability**:
A provider's startup declaration that it can synthesize here, with one reason when it cannot.

**Device mode**:
The one Phonon runtime variant the selected device chooses; a conversion frozen on one device never resumes on another.

**Conversion snapshot**:
The fixed book text, roles, voices, and provider sections a started conversion freezes for resume.

**Conversion recovery**:
Continuing unfinished synthesis and export while reusing valid committed work.

**Resume baseline**:
The valid committed work conversion recovery validated for one resumed attempt: its committed chunks, recovery entries and parts, whether synthesis remains, and the continuation phase and finalization.
_Avoid_: seeded conversion

**Conversion discard**:
Deleting one unfinished conversion's work while keeping the source book, other books, custom voices, and finished audiobooks.

**Frozen attempt**:
The frozen facts one conversion attempt runs against: the conversion snapshot with its hash, identity, and chunks, the work tree, and the recovery state it resumes from.
_Avoid_: frozen request

**Audio export**:
The conversion phase that turns committed synthesis chunks into final chapter parts.

**Finalization**:
The conversion phase that writes both metadata copies and leaves cleanup pending.

**Cleanup**:
The conversion phase that removes one finalized conversion's work tree after the audio and metadata are safe.

**Exported book metadata**:
The book and cast information saved twice with a completed audiobook, beside the audio and above its folder.

**Book output**:
The finished audiobook folder under `<DATA>/books`, named from the book stem and conversion identity.

**Attribution source**:
The analysis Review takes: offline BookNLP or online analysis.

**Online analysis**:
The LLM attribution source that reads chapter text through local speaker attribution and grounded linking.

**Audio processing chain**:
The fixed five-stage filter over each concatenated part: EQ, De-Ess, Compressor, Normalize, Fade-In. Silence removal trims each chunk's edges before concatenation.

**Chunk gap**:
The silence the export adds at a chunk seam, selected by the seam's kind.

**Native pop**:
A full-scale transient inside a provider's committed chunk, caught at commit as a quality defect. The chunk is retried up to three attempts; if every attempt still carries a defect, the best playable attempt is kept.

**Activity**:
The user-facing stream of work-in-flight and finished facts shown in the Activity dock; it is not the diagnostic log.
_Avoid_: log

**Custom voice**:
A saved voice built from a user-supplied synthesis asset; its identity survives a display-name change.

**Voice source**:
The merged timeline built from the audio files dropped on the Voice screen, cut into per-speaker pieces and reference clips.

**Voice-source speaker**:
The acoustic diarization cluster that owns one review group of pieces in a voice source, numbered 001, 002, and so on.
_Avoid_: character

**Reference clip**:
One WAV file and its exact transcript sidecar that a custom voice offers for synthesis; a generated reference clip is a 5–9 second per-speaker assembly joined with exactly 300 ms of silence.

**Golden clip**:
The starred reference clip selected during voice creation to set loudness matching; schema-2 `voice.json` saves its filename as `golden_clip`, synthesis pins it on the normal attempt and rotates to other clips on retries, and older packages without a usable pointer fall back to the first usable clip in natural filename order.

**Voice package**:
A custom voice's synthesis asset and metadata saved together.
