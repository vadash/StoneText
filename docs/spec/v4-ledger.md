# StoneText v4 ledger

Settled decisions for the v4 UI/UX release. Each entry records the question, the answer, the
reason it holds, and what it unblocked. The spec [v4.md](v4.md) is synthesised from this file, so
a decision that is not here is not settled.

## Round 0

**Q0 — Which draft is v4.** The custom-voice draft held the number v4, and the UI/UX work is the
next release.
Answer: the custom-voice draft is renamed to [v5.md](v5.md), and its inbound links in
`CONTEXT.md`, `v3.md`, and ADR-0016 move with it. v4 is the UI/UX design, application version
4.0.0.
Reason: releases are ordered by number, and the UI/UX work ships before custom voices.
Unblocked: the whole v4 frontier.

## The ask

The statements the grilling started from, as given. They are scope, not settled decisions, until
a round below settles them.

1. No dark mode.
2. A book cannot be dragged and dropped onto the window.
3. Randomize: Auto cast and Recast automatic characters are two buttons for one idea, and the
   pass must also fill the special roles the user did not choose, with a UI mark that says so.
4. BookNLP should prefill the casting preference.
5. Pressing Play must play the voice instantly: generate every available voice ahead of time and
   reuse the cache, since nearly every run produces the same set.
6. The current screen is good for a demo and bad as a UI. The one thing to keep is the six
   provider-by-gender groups; the rest is overhauled.

## Round 1

**Q1 — "No dark mode", and how the light look is built.** Complaint or constraint, and Fluent,
hand-rolled styles, or a theme library.
Answer: a constraint. v4 ships light only and never follows the Windows dark setting. The look is
the .NET 10 built-in Fluent theme pinned `Light` at startup, with the experimental `WPF0001`
warning suppressed once. No NuGet theme library, no hand-rolled control templates. Dark mode is
out of v4 and v5.
Reason: the biggest visual change for the least owned XAML; a future API move is one line.
Unblocked: ADR-0017, Q7, Q8, Q9.

**Q2 — Prefill genders by fixing what counts as evidence.** The shipped classifier vetoes on any
surface outside he/him/his and she/her, and BookNLP attributes `you` and `I` to nearly every
character, so nothing prefilled.
Answer: only he/him/his and she/her count; every other surface is ignored and never a veto; a tie
or no counting surface stays unrestricted. The preference combo keeps showing the effective value
(user override, else evidence) and gains a source mark: from pronouns, or yours.
Reason: the signal was present in real output and was being thrown away by uninformative surfaces.
Unblocked: ADR-0018, the Evidence suggestion glossary rewrite, Q13.

**Q3 — One Randomize button, and what a second press does.**
Answer: one `Randomize` that re-plans every role without a manual choice: characters, narrator,
unknown speaker, and both fallback rows. Each press opens a new cast round; the round is an input
to the plan and is recorded in the cast state and the conversion snapshot, so the same round
reproduces the same cast and a new press genuinely recasts. Manual choices are never moved. Every
role row shows auto or yours. Auto cast and Recast automatic characters are gone.
Reason: A9 keeps its determinism through the recorded round, and the user gets a real recast.
Unblocked: ADR-0019, Q4, Q11.

**Q4 — What the special roles may take from Randomize.**
Answer: narrator and unknown speaker take any voice under the accent filter, distinct from every
other role. The fallback rows take only voices of a fallback-capable provider (Phonon today):
female in the female row, male in the male row, distinct from each other when two eligible voices
exist, still exempt from distinctness against ordinary roles. A user choice in any of the four
rows is kept.
Reason: provider policy already limits fallback voices; Randomize obeys the same rule.
Unblocked: the Fallback voice assignment glossary update.

**Q5 — The preview cache.**
Answer: `<DATA>/previews/<provider>/...`, a derived area that cleanup, discard, and an application
upgrade never touch. Key: provider, voice id, catalog package revision, worker runtime revision,
device mode, and the fixed sentence; any mismatch is a miss and regenerates. Warm-up runs in the
background after each catalog refresh and when the casting screen opens, at each provider's own
lane width and low priority, paused during a conversion. A hit plays at once; a miss synthesizes
on demand with a preparing state. No imported book is needed to play. First run is about 93 voices
and minutes, once; Edge needs the network for its share.
Reason: rebuildable speech is derived data, and the data root is the one place an upgrade keeps.
Unblocked: ADR-0020, the Preview cache and Preview warm-up terms, Q12.

**Q6 — Drag and drop.**
Answer: the whole window is the drop target. One dropped `.epub` is an Import of that path under
the Import button's rules: refused while a conversion is unfinished or the book is locked, and it
replaces the current book the way Import does. Several files or a non-epub file is refused with a
visible reason line.
Reason: one import path, one set of gates.
Unblocked: Q9.

**Q7 — Shell.**
Answer: one window with a left rail of four screens (Book, Review, Casting, Conversion), one work
area per screen, no modal. The casting screen puts the role list left and the picker right. A
bottom status line carries readiness, catalog state, and conversion stage. The assignment window
is deleted.
Reason: a wizard blocks the step back to Review after casting; the modal only repeated the picker.
Unblocked: Q8, Q10, Q14.

**Q8 — Picker and row density.**
Answer: the six provider-by-gender columns and the provider grounds stay. One compact row per
voice: a small play control, the name, the accent. Each column scrolls on its own; a name filter
box sits above the columns; a held voice stays struck through. Role rows carry the voice, the
auto/yours mark, the preference combo with its source mark, and the assign action. Review rows
carry the name box, passages, and aliases; samples fold out on demand.
Reason: one Edge column can hold dozens of voices; the current four-line block per voice is why
the screen scrolls forever.
Unblocked: Q14.

**Q9 — UIA ids and proofs.**
Answer: every `AutomationId` whose surface survives is kept. New ids cover the drop target,
Randomize, the provenance mark, the preference source, and the preview ready state. CastingManual,
CastingAutomatic, EdgePreview, MixedProviders, and ConversionRecovery are re-recorded from real
runs. Drag-drop and warm-up become steps inside CastingManual and EdgePreview, not new scenarios.
Reason: samples come only from real runs, and the smoke flows are the only proof of a UI claim.
Unblocked: Q15.

## Round 2

**Q10 — Rail entries are screens.** "Stage" already names the conversion status line.
Answer: the four screens are Book, Review, Casting, Conversion.
Reason: one word per concept.
Unblocked: the Screen term.

**Q11 — Cast round lifecycle.**
Answer: the round starts at 0, meaning no automatic pass has run. Randomize increments it. A new
import or a new analysis resets it to 0. Manual assignments, preference edits, and filter changes
do not change it. A cast may convert at round 0 when every role is manual.
Reason: the round is an input to the plan, so only the action that re-plans may move it.
Unblocked: the Cast round term's reset rule.

**Q12 — Refresh the catalog at startup.**
Answer: one automatic refresh at startup, after the provider availability check, so warm-up runs
while the user imports and analyzes. A failed or offline provider keeps its previous rows under
the existing refresh rule and names its reason in the status line; nothing blocks. Refresh voices
stays. Warm-up skips an unavailable provider with one status line.
Reason: warm-up cannot start before a catalog exists, and the user should not have to ask for it.
Unblocked: none.

**Q13 — Reset a preference to the evidence.**
Answer: a user pick is yours until reset; a small reset beside the combo clears the override and
returns the row to from pronouns. The workflow already accepts a null preference.
Reason: an override must be undoable without re-analysis.
Unblocked: none.

**Q14 — Shell defaults.**
Answer: minimum window size 1100 by 700; size, position, and maximized state remembered under the
data root. Each rail entry shows one status line: Book the chapters included, Review the character
count, Casting the readiness, Conversion the stage. Book holds Import, the drop target, chapter
inclusion, Analyze, Cancel analysis, and analysis progress. Review holds rename, merge, and
samples. Casting holds Refresh voices, the accent filter, the name filter, Randomize, the role
list, and the picker. Conversion holds Start, Cancel, Resume, Discard, progress, stage, failure,
and the locked notice.
Reason: every existing control keeps a home, and no screen holds another screen's job.
Unblocked: none.

**Q15 — Not in v4, and the acceptance rows.**
Answer: not in v4: dark mode, a settings dialog, a book queue, custom voices (v5),
finished-audiobook playback, per-line attribution editing, chapter merge or split, localization, a
device picker, more than one window. `acceptance.md` gains a v4 table proven by the re-recorded
smoke samples, and `evidence.md` records those runs.
Reason: the exclusions keep v4 a UI release; the rows keep every claim earned.
Unblocked: none. The frontier is empty.
