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
Refined by Q33: the source mark is named the Preference source, and no-evidence reads Unrestricted.

**Q3 — One Randomize button, and what a second press does.**
Answer: one `Randomize` that re-plans every role without a manual choice: characters, narrator,
unknown speaker, ~~and both fallback rows~~. Each press opens a new cast round; the round is an
input to the plan and is recorded in the cast state and the conversion snapshot, so the same round
reproduces the same cast and a new press genuinely recasts. Manual choices are never moved. Every
role row shows auto or yours. Auto cast and Recast automatic characters are gone.
Reason: A9 keeps its determinism through the recorded round, and the user gets a real recast.
Unblocked: ADR-0019, Q4, Q11.
Struck by Q19: a fallback row is filled only when readiness needs one.

**Q4 — What the special roles may take from Randomize.**
Answer: narrator and unknown speaker take any voice under the accent filter, distinct from every
other role. The fallback rows take only voices of a fallback-capable provider (Phonon today):
female in the female row, male in the male row, distinct from each other when two eligible voices
exist, still exempt from distinctness against ordinary roles. A user choice in any of the four
rows is kept.
Reason: provider policy already limits fallback voices; Randomize obeys the same rule.
Unblocked: the Fallback voice assignment glossary update.
Refined by Q19: the fallback rows are filled only when readiness needs them.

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
Refined by Q27: warm-up yields to a user preview and stops a provider after its first failure.

**Q6 — Drag and drop.**
Answer: the whole window is the drop target. One dropped `.epub` is an Import of that path under
the Import button's rules: refused while a conversion is unfinished or the book is locked~~, and it
replaces the current book the way Import does~~. Several files or a non-epub file is refused with a
visible reason line.
Reason: one import path, one set of gates.
Unblocked: Q9.
Struck by Q24: a loaded book stages a replace bar, and the gate also refuses during analysis or an
in-flight import.

**Q7 — Shell.**
Answer: one window with a left rail of four screens (Book, Review, Casting, Conversion), one work
area per screen, no modal. The casting screen puts the role list left and the picker right. A
bottom status line carries readiness, catalog state, and conversion stage. The assignment window
is deleted.
Reason: a wizard blocks the step back to Review after casting; the modal only repeated the picker.
Unblocked: Q8, Q10, Q14.
Refined by Q30: the bottom line carries only what the active screen does not already show.

**Q8 — Picker and row density.**
Answer: the six provider-by-gender columns and the provider grounds stay. One compact row per
voice: a small play control, the name, the accent. Each column scrolls on its own; a name filter
box sits above the columns; a held voice stays struck through. ~~Role rows carry the voice, the
auto/yours mark, the preference combo with its source mark, and the assign action.~~ Review rows
carry the name box, passages, and aliases; samples fold out on demand.
Reason: one Edge column can hold dozens of voices; the current four-line block per voice is why
the screen scrolls forever.
Unblocked: Q14.
Struck by Q20: role rows are two lines with no assign action; the selected-role strip above the
picker holds the editable preference combo, its source mark, and reset.

**Q9 — UIA ids and proofs.**
Answer: every `AutomationId` whose surface survives is kept. New ids cover the drop target,
Randomize, ~~the provenance mark~~, the preference source, and the preview ready state.
CastingManual, CastingAutomatic, EdgePreview, MixedProviders, and ConversionRecovery are
re-recorded from real runs. Drag-drop and warm-up become steps inside CastingManual and EdgePreview,
not new scenarios.
Reason: samples come only from real runs, and the smoke flows are the only proof of a UI claim.
Unblocked: Q15.
Q33 renames it the Assignment mark.
Refined by Q20, Q22, and Q31: ids also name the replace bar, the selected-role strip, the name
filter, the rail entries, the per-screen failure lines, and the live region.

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
Refined by Q28: a successful analysis clears automatic assignments and lands at round 0.

**Q12 — Refresh the catalog at startup.**
Answer: one automatic refresh at startup, after the provider availability check, so warm-up runs
while the user imports and analyzes. A failed or offline provider keeps its previous rows under
the existing refresh rule and names its reason in the status line; nothing blocks. Refresh voices
stays. Warm-up skips an unavailable provider with one status line.
Reason: warm-up cannot start before a catalog exists, and the user should not have to ask for it.
Unblocked: none.
Refined by Q27: warm-up runs only for providers whose latest catalog read succeeded.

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
Refined by Q20, Q23, Q24, Q30, and Q32: row inventory, lock navigation, the replace bar, the
status lines, and window placement are settled in Round 3.

**Q15 — Not in v4, and the acceptance rows.**
Answer: not in v4: dark mode, a settings dialog, a book queue, custom voices (v5),
finished-audiobook playback, per-line attribution editing, chapter merge or split, localization, a
device picker, more than one window. `acceptance.md` gains a v4 table proven by the re-recorded
smoke samples, and `evidence.md` records those runs.
Reason: the exclusions keep v4 a UI release; the rows keep every claim earned.
Unblocked: none.
Refined by Q31: the acceptance table gains U9 for keyboard and accessible state.

## Round 3

**Q16 — Casting before a book.** The picker and its previews required an imported book, so a voice
could not be auditioned first.
Answer: Casting is always reachable. With no book it shows the six columns, the filters, and the
previews, with an empty role list reading "Import a book to cast".
Reason: the preview cache needs no book, so the screen should not pretend one is required.
Unblocked: the no-book audition state in the Casting section.

**Q17 — Previews under the lock.** A28 makes casting and previews unavailable during an unfinished
conversion, though the cache is derived data that needs no book.
Answer: a cached hit plays under the lock; a miss is refused with "Previews are paused while a
conversion is unfinished" and never synthesizes; cast edits stay blocked. A28 is amended.
Reason: playing a finished recording writes nothing, while synthesis would touch the provider state
the unfinished conversion froze.
Unblocked: U6's lock clause.

**Q18 — The work tree's preview area.** The work tree held four areas — analysis, native, tmp,
preview — and the preview cache moved under the data root (Q5).
Answer: the preview area is removed. The work tree holds three areas: analysis, native, tmp. The
preview path accessors leave with the area, and the Conversion work tree and Cleanup glossary
entries are amended.
Reason: preview audio is no longer conversion work, and an area nothing writes is a path that lies.
Unblocked: the Conversion work tree term, the Conversion section.

**Q19 — Randomize and the fallback rows.** Q3 had every pass fill both fallback rows.
Answer: a pass fills a fallback row only when readiness needs one, meaning a participating provider
declares that a cast using it requires fallback voices. A manual fallback choice stays. A later
manual voice that brings in a fallback-requiring provider makes Start name the rows still to fill,
and the next Randomize fills them. Randomize is disabled when a pass would change nothing, and a
disabled press never increments the round. Blocked roles and their remedies stand reported even while
it is disabled.
Reason: filling a row a cast cannot use reserves voices and shrinks the pool, and a no-op round
would make the round number a lie.
Unblocked: ADR-0021, which supersedes ADR-0019; Q3 is struck.

**Q20 — Row inventory and how a voice is assigned.** Role rows were to carry the voice, the
auto/yours mark, the preference combo with its source mark, and an assign action.
Answer: no per-row assign action. Selecting a role row retargets the picker, and a voice click
assigns. A role row is two lines: the name and auto or yours; the voice and a read-only preference
chip. The editable preference combo, its source mark, and its reset live in a selected-role strip
above the picker. A picker row is two lines too: the play control and the name, then the accent; the
fixed columns scroll independently, with no horizontal scroll. Q8's role-row inventory and assign
action are struck.
Reason: the assign button repeated the voice click and turned every row into a form.
Unblocked: the role row, the selected-role strip, and the picker row.

**Q21 — Columns of an unavailable provider.** Does an unavailable provider lose its two columns?
Answer: the picker always shows six fixed slots, three providers by two genders. An unavailable
provider's two columns stay in place, disabled, with its reason in the column header and in the
status line.
Reason: a moving layout hides the provider that needs fixing and teaches the wrong column count.
Unblocked: the picker's fixed slots.

**Q22 — Where a failure and a destructive confirmation appear.** v4 deletes the modal, so a message
box has no home.
Answer: one non-modal failure line on the screen that owns the action — import and analysis on
Book, refresh, preview, and assignment on Casting, conversion on Conversion — plus a bottom status
reason that names the screen. No message box after startup; the startup fatal keeps its box because
no window exists yet, and the OS file picker is a system dialog, not an app modal.
Reason: a focus-stealing box cannot be read by a smoke run or reached by a keyboard user.
Unblocked: ADR-0022, U2's no-modal clause.

**Q23 — Navigation under the lock.** The lock blocks work; must it also block the screens?
Answer: Start switches to Conversion. Book, Review, and Casting stay viewable read-only, each with
a lock mark on the rail and the reason. Startup with an offered unfinished conversion opens
Conversion with Resume and Discard; otherwise it opens Book.
Reason: reading a chapter list or a cast breaks nothing, and hiding them strands the user who wants
to check one.
Unblocked: the lock/read-only navigation, Q17.

**Q24 — Import and the loaded book.** Q6 makes a drop replace the current book at once.
Answer: a drop follows CanImport exactly (`!_importing && !AnalysisInFlight && !IsBookLocked`), and
the reason names the gate that actually failed, analysis included. If the live book has analysis or
a cast, both Import and a drop stage an in-window replace bar naming both books; nothing clears
until Replace, and a blank book imports at once. Q6's unconditional replace is struck.
Reason: one import used to discard minutes of analysis and a whole cast without asking; the bar asks
inside the window.
Unblocked: ADR-0022, U3.

**Q25 — Preview controls and a pending synthesis.**
Answer: a row's play control becomes Stop while that voice plays, and clicking it stops. Selecting
another voice stops the first. A miss shows Preparing with play disabled, and selecting another
voice cancels the pending synthesis. Leaving Casting and closing the app stop the player.
Reason: one player needs one visible owner, and a synthesis the user has walked away from is spent
work.
Unblocked: U6's preparing state.

**Q26 — What makes a cache entry playable.** A written file can be half-written or unreadable.
Answer: an entry is written to a temporary file in the same provider folder and renamed into place,
and a hit requires the final file. A decode failure deletes the entry, reports the player's
failure, and the next click is a miss that synthesizes again; there is no automatic retry loop.
Reason: a rename within one folder is atomic, so a torn entry is never offered as a hit, and a
corrupt recording repairs itself on the next click.
Unblocked: the complete-entry rule, U6.

**Q27 — Warm-up when a provider misbehaves.**
Answer: warm-up runs only for providers whose latest catalog read succeeded, so a later successful
refresh warms a provider that was offline at startup. A synthesis failure stops that provider for
that pass after the first failure and names it once, keeping what landed. A user preview goes ahead
of warm-up, which yields after its current item. App close cancels warm-up and reaps its children
before the preview and conversion drain.
Reason: one dead provider must not spend the whole pass or the log, and the user's click outranks
the background.
Unblocked: the Q5 and Q12 refinements, U7.

**Q28 — Analysis and round 0.** Q11 resets the round on a new analysis; what becomes of the
assignments?
Answer: a successful new analysis clears every automatic assignment and keeps manual assignments
whose character identity survives; the round lands at 0 with no automatic provenance. A failed
analysis resets nothing.
Reason: the cast was planned for the old character list, while a manual choice names a person, not
a revision.
Unblocked: the Cast round reset rule, ADR-0021's consequence.

**Q29 — What the name filter matches, and how long it lives.**
Answer: a case-insensitive substring over display name and accent, trimmed. It persists across role
selection and screen switches until cleared. A held voice and the selected role's own voice stay
visible with a reason when they do not match.
Reason: a filter that forgets itself is retyped all day, and hiding a role's own choice makes the
cast look broken.
Unblocked: U8, the picker filter.

**Q30 — What each status line carries.**
Answer: the per-screen line is that screen's summary. The bottom line carries only what the active
screen does not already show — readiness when off Casting, stage when off Conversion — plus provider
availability, catalog and warm-up progress, and the latest failure reason. No sentence appears
twice.
Reason: two lines repeating one sentence teach the user to read neither.
Unblocked: the status lines in the window section.

**Q31 — Keyboard operation and accessible state.**
Answer: Tab moves from the rail to the screen content; arrow keys move in the role list and within a
picker column; Enter assigns; Space plays or stops. A role row's accessible name carries auto or
yours and its preference source; a picker row's carries who holds its voice. Preparing, ready, and
readiness changes announce through one live region. Windows high contrast is not followed, because
the theme is pinned Light. U9 is added to the acceptance table.
Reason: a keyboard user must reach every assignment the mouse reaches, and one live region keeps the
announcements ordered.
Unblocked: U9, the new AutomationIds.

**Q32 — Where the window comes back.**
Answer: placement lives in `<DATA>/window.json`, written on close and ignored if corrupt; restore is
clamped to the virtual screen at the 1100 by 700 minimum. Maximized is stored separately and
restored only when its saved normal rectangle still lies on a screen; otherwise the clamped normal
rectangle is restored.
Reason: a monitor can disappear between runs, and a window restored off-screen cannot be reached.
Unblocked: U2's restart clause.

**Q33 — Naming the two marks.** Q9's provenance mark and Q2's source mark name two different facts.
Answer: the mark on the voice is the Assignment mark, auto or yours; the mark on the preference is
the Preference source, from pronouns or yours. When no family is suggested, no source mark is shown
and the value reads Unrestricted. CONTEXT.md carries both terms; Q9's provenance mark is struck.
Reason: one name for two independent facts hides which of them the user set.
Unblocked: the last open term.

The frontier is empty again: Round 3 settles every question the design left open.
