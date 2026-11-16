# StoneText glossary

Product and build language. One sentence per term. Implementation details and synonym lists stay out.

## Product

**Book project**:
One imported book with its chapters, analysis, cast, and conversion progress.

**Book snapshot**:
One consistent read of the live book that a screen renders.

**Book lock**:
The state where a running or unfinished conversion freezes changes to the live book while every screen stays readable.

**Chapter inclusion**:
Whether the book includes a chapter in analysis and audio.

**Chapter part**:
A contiguous group of a chapter's synthesis chunks exported as one audio file.

**Synthesis chunk**:
A contiguous stretch of an included chapter spoken with one voice; its count is a real progress fact.

**Screen**:
One of the window's work areas: the four numbered screens (Book, Review, Casting, Conversion) and the unnumbered Carry-over, Settings, Help, and Voice screens.

**Carry-over**:
Bringing the character voices of one finished book into a new book project, matched by character name.

**Carry-over source**:
The exported book metadata one book project takes its carried cast from.

**Carried assignment**:
The voice a carry-over gives one matched character; a carried manual choice stays manual and a carried automatic choice stays automatic.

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
A manual voice assignment the configuration keeps for one static role.

**Automatic casting**:
Choosing voices for character roles that hold no manual assignment, one distinct voice per role while eligible voices last.

**Randomize**:
The user action that runs automatic casting under a new cast round.

**Cast round**:
The counter one automatic casting pass runs under; a new round is a real recast.

**Accent selection**:
The US, UK, and other accent buckets the user admits as candidate voices.

**Selected role**:
The cast role the picker is serving.

**Current voice**:
The voice assignment of the selected role.

**Voice offer**:
The catalog rows the picker shows, narrowed by accent selection and the name filter.

**Voice mark**:
The one state a picker row shows for the selected role: eligible, held, reserved, refused, or unavailable.

**Voice group**:
The voices one provider offers for one gender.

**Held voice**:
A catalog voice some role's assignment names.

**Reserved voice**:
A voice a fallback row holds, which no other role may take.

**Multilingual voice**:
A voice the provider offers for more than one language; automatic casting never chooses it.

**Banned voice**:
A voice the user excludes from automatic casting; it stays manually assignable.

**Excluded provider**:
A provider automatic casting skips; its voices stay manually assignable.
_Avoid_: disabled provider

**Voice note**:
Free text the user keeps on a catalog voice.

**Casting preference**:
A character's male, female, or unrestricted voice preference for automatic casting; it is not a gender identity claim.

**Evidence suggestion**:
The preference a character's pronoun evidence points to before the user chooses.

**Cast readiness**:
The check that every speaking role and both fallback rows hold an available voice.

**Fallback voice assignment**:
The voice a fallback row holds so a failed provider does not cost a role its voice.

**TTS provider**:
The synthesis system that produces speech with a voice: Edge, Phonon, or OmniVoice.

**Provider availability**:
A provider's startup declaration that it can synthesize here, with one reason when it cannot.

**Voice catalog refresh**:
The read of every held provider's catalog; a failed provider keeps its previous rows and reports its reason.

**Voice catalog cache**:
The last completed catalog under `<DATA>/catalog/voices.json`; it is derived and expendable.

**Device mode**:
The one Phonon runtime variant the selected device chooses; a conversion frozen on one device never resumes on another.

**Conversion snapshot**:
The fixed book text, roles, voices, and provider sections a started conversion freezes for resume.

**Conversion recovery**:
Continuing unfinished synthesis and export while reusing valid committed work.

**Conversion discard**:
Deleting one unfinished conversion's work while keeping the source book, other books, custom voices, and finished audiobooks.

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

**Preview cache**:
The derived recordings of the fixed preview sentence, keyed by provider, voice, revisions, device, and sentence.

**Preview warm-up**:
The background pass that fills the preview cache for admitted and assigned voices.

**Failed preview**:
A voice whose fixed-sentence recording failed; it stays listed, struck through, and assignable.

**Attribution source**:
The analysis Review takes: offline BookNLP or online analysis.

**Online analysis**:
The LLM attribution source that reads raw chapter text through extract, auto-merge, and assign.

**Audio processing chain**:
The fixed six-stage export filter: EQ, De-Ess, Compressor, Silence removal, Normalize, Fade-In.

**Chunk gap**:
The silence the export adds at a chunk seam, selected by the seam's kind.

**Native pop**:
A full-scale transient inside a provider's committed chunk, caught at commit and retried once.

**Activity**:
The user-facing stream of work-in-flight and finished facts shown in the Activity dock; it is not the diagnostic log.

**Activity entry**:
One timestamped fact in the Activity stream.

**Activity dock**:
The collapsible bottom panel that owns live status and the Activity stream.

**Output receipt**:
The end-of-run Activity row that names what was produced and where it went, with Open folder and Copy path.

**Log file**:
One day's diagnostic record of failures and fatal exits under `<DATA>/logs`; the app never reads it back.

**Log level**:
The lowest severity one launch admits into its log file.

**Settings screen**:
The unnumbered screen that edits the configuration the next launch reads; each change writes the validated file.

**Help screen**:
The unnumbered screen that answers Import, Analyze, and Convert and opens the log folder.

**Voice screen**:
The unnumbered screen that builds custom voices from one chapter audio file.

**Theme mode**:
The window's colour scheme: dark on first start, light after the toggle; it never follows Windows.

**Replace bar**:
The in-window confirmation that names the live book and a chosen replacement before one replaces the other.

**Custom voice**:
A saved voice built from a user-supplied synthesis asset; its identity survives a display-name change.

**Voice source**:
The one chapter-length audio file the Voice screen slices into reference clips.

**Reference clip**:
A 5–9 second slice of one voice source ending at punctuation, with its exact transcript.

**Golden clip**:
The reference clip one custom voice measures loudness from.

**Voice package**:
A custom voice's synthesis asset and metadata saved together.

## Build and release

**Build cache**:
The area `Invoke-Fetch` leaves its fetch units in; no clear deletes it.

**Fetch unit**:
One artifact group Fetch materializes as a single directory under the build cache.

**Worker bundle**:
The runtime, worker source, and model trees a portable bundle carries.

**Portable bundle**:
The distribution folder the build produces, named `StoneText-win-x64` under `.work/portable`; the name is fixed and carries no version, and the folder holds the hard-linked runtime and model trees and the published app.

**Portable data folder**:
The `data` folder beside a portable bundle's executable, chosen by an empty `data_root`.

**Application folder**:
The folder the StoneText executable runs from.

**Assemble marker**:
The file beside a portable bundle that records the input times that decide the next link pass.

**Test lane**:
The script that builds the solution once, runs the test tiers, and owns the test-run tree's disposal.

**Source version**:
The version in `Directory.Build.props` that stamps the assembly and the window title; it names no folder and never forces a relink.

**Smoke sample**:
The committed recording one smoke scenario declares as its proof.

**Smoke mutation**:
The one-field corruption of a smoke sample the verdict must fail.

**Smoke verdict**:
The pure function over recorded evidence that passes or fails one smoke scenario.

**Proof drift**:
One committed smoke sample, mutation, or verdict criterion that no longer matches the live app surface; the live surface wins by definition.
