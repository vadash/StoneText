# StoneText UI/UX review

**Date:** 2026-11-14
**Surfaces:** shell, Book, Review, Carry-over, Casting, Conversion, Settings, Voice
**Method:** design review only. Native WPF, so the web detector does not apply. Evidence is the
source (`MainWindow.xaml`, view models, workflow status records, worker progress) and the user's
Book-screen report. No UI code changed in this pass.
**Status:** decisions settled on 2026-11-14. `DESIGN.md` and `GLOSSARY.md` are updated; the
implementation is pending.

## The short version

The workshop metaphor, the palette, and the error handling are strong. The live-work layer is not.
The Book-screen symptoms have one root cause: StoneText has no instrument for work in flight.

| Symptom | Root cause |
|---|---|
| The log is too small | A `MaxHeight="120"` list with 11px text, inside the page scroller. |
| The status is duplicated | The bottom strip, the stage line, the log lines, and the rail all report the same run. |
| The log cannot be scrolled | `IsHitTestVisible="False"` and no focus, so the scrollbar is dead and the wheel scrolls the page. |
| The log has no useful content | The worker emits six phases, and the log prints those phases as `percent — stage`. A larger cap cannot fix a thin producer. |

The fix is not a bigger box. The fix is one Activity dock that owns work in flight, keeps its
history, and gives the user a receipt at the end. The rail keeps the map. The page keeps the task.
The dock keeps the story.

## Decisions taken

The grilling session on 2026-11-14 settled the open choices. The ADRs are the record:

- Full cutover: the dock header is the only live status; the bottom strip and both page progress
  blocks are removed (ADR-0076).
- Activity is a session-only in-memory stream; the Serilog file remains diagnostics (ADR-0077).
- Carry-over is optional and unnumbered; Review's primary action is `Continue to casting`
  (ADR-0078).
- The target display is 1920×1080, windowed-maximized with the taskbar visible; the 1024×640
  recommendation below is overridden (ADR-0079).
- Offline BookNLP shows the worker's private RAM and CPU in the dock header.
- `synthesis chunk` stays in user-facing copy and is defined once where its count appears.
- The glossary is one `GLOSSARY.md`; `CONTEXT.md` and `GLOSSARY-MAP.md` are deleted.

The findings below are the baseline that led to these decisions.

## Design health

| # | Heuristic | Score | Key issue |
|---|---|---|---|
| 1 | Visibility of system status | 2 | Progress sits at 45% for the longest phase; the log hides after the run; four surfaces compete. |
| 2 | Match system / real world | 2 | Core flow uses plain words; Settings and conversion status leak `chunks`, `Phonon`, `LLM`, `Edge sockets`. |
| 3 | User control and freedom | 2 | Cancel exists for analysis and conversion; no undo for merge; no bulk chapter edit; no way to stop warm-up. |
| 4 | Consistency and standards | 2 | Status has four owners; an optional Carry-over is numbered as a mandatory step; Book and Conversion discard progress blocks differently. |
| 5 | Error prevention | 3 | Hold-to-ban, staged replace, staged merge, conversion lock. Strong. |
| 6 | Recognition rather than recall | 2 | Active step is clear; no shortcuts, no recent files, no help, no visible log location. |
| 7 | Flexibility and efficiency | 1 | No keyboard accelerators; 500 chapters means 500 clicks; the log cannot be copied. |
| 8 | Aesthetic and minimalist design | 2 | Calm system; Book stacks import, analysis, chapters, progress, and log into one scroll. |
| 9 | Error recovery | 3 | Specific in-window messages, resume/discard, no data loss. No open-log or copy-diagnostics action. |
| 10 | Help and documentation | 1 | No in-app help, no explanation of Settings terms, no link to the log folder. |
| **Total** | | **20/40** | **Acceptable. Significant work before the long-run experience is good.** |

Scores are honest, not generous. A 4 means excellent. The visual system alone would score higher;
the review covers the whole task, including the hours-long runs and the end of the job. This table is
the baseline before the decisions above; the Carry-over numbering is now settled, and the 1080p
target removes the minimum-window finding from scope.

## Design specificity

**Verdict: authored world, generic instrument panel.**

The numbered workbench, the 240px rail, the one-accent flat system, the provider bands, and the
voice rows are specific to this product. A category-fluent user can trust the shell. The live layer
is not specific: a plain `ListBox` of `percent — stage` strings could belong to any tool. That layer
also contradicts the stated design rules: the bottom strip restates page state, and the log uses
11px meta text for its body.

Borrow the information model of the supplied example, not its skin. The example is easier to manage
because it is a real instrument: persistent, scrollable, selectable, filterable, and specific about
what happened. Keep StoneText's palette, type, and flat surfaces. Do not copy the example's visual
language.

## What works

- **The rail is a map.** Four numbered steps plus an optional Carry-over entry, a lock mark, and one
  reason line. The 2px active rule and the tint read immediately.
- **Failures stay in the window.** Import, analysis, conversion, casting, and voice failures are
  inline lines with specific copy. No dialog interrupts a long run.
- **Destructive actions are staged.** Replace, merge, and the conversion lock all ask before they
  destroy work. Ban and Allow use a visible 1s hold.
- **The visual system is disciplined.** One accent, tonal depth, no shadows, no gradients. The
  measured contrast pairs hold. This is rare and worth protecting.
- **Focus rings are reserved.** They do not shift layout and appear only for keyboard-arrived
  focus. Many rows carry automation IDs.

## Priority issues

### P1 — The Book log is not operable

**Evidence.** `MainWindow.xaml:353-373`: a `ListBox` with `MaxHeight="120"`,
`IsHitTestVisible="False"`, `Focusable="False"`, 11px `MetaText` rows. It sits inside the page
`ScrollViewer`. `MainWindowViewModel.Analysis.cs:49-59` caps it at 50 lines, formats each line as
`{percent}% — {stage}`, and clears it at each run (`:295`).

**Why it matters.** The scrollbar is visible but cannot be dragged. The wheel scrolls the page, not
the log. The user cannot select or copy a line. After the run, `IsAnalyzing` goes false and the
whole analysis block, log included, disappears (`MainWindow.xaml:338-374`). The 50-line cap is not
the limit; the producer emits only six phases. The log is a progress echo, not a log.

**Move.** Build the Activity dock (below). Make the body hit-testable, focusable, scrollable, and
selectable. Keep the run after it ends.

### P1 — The progress is not truthful

**Evidence.** `workers/booknlp/analysis.py:127-149` reports 5, 10, 40, 45, 90, then the app sets
100. `nlp.process(...)` runs the whole book inside one call between 45 and 90, so the bar cannot
move during the text-analysis phase. The log's last line is `90% — writing results`; the view model
sets `AnalysisStage = "complete"` but never appends it (`MainWindowViewModel.Analysis.cs:317-321`).

**Why it matters.** A bar that does not move reads as a hang. A percent that cannot advance is
worse than no percent. The user cannot tell a slow model from a dead worker. The bar sits at 45%
for the whole text-analysis phase, which is the longest phase.

**Move.** During an opaque phase, do not show a percentage. Show a stage, an elapsed clock, and a
neutral 2px progress track with no fill. When the worker reports a stage, advance the line. Do not
invent intermediate numbers. If BookNLP can later report chapter progress, add it then; do not
fake it now. The same rule applies to conversion: show committed chunks and parts, which are real.

### P1 — Status has four owners

**Evidence.** `MainWindowViewModel.Shell.cs:98-118` composes `BottomStatusText` from Casting
readiness, conversion stage, provider problems, catalog problems, warm-up progress, and the latest
failure. It joins them with two spaces. Every screen change, casting change, and conversion change
raises it. The Casting page also shows `ReadinessText` (`MainWindow.xaml:633`), the Book page shows
`AnalysisStage` and a percent (`:341-352`), the log repeats the same stage, and the rail carries a
status for every step (`:55-143`). The bottom strip is always visible (`:1239-1276`).

**Why it matters.** On the Book screen during analysis, the bottom strip can say
`Not ready: Alice, Bob, Carol, ...` while the page says `Analyzing text` and the log says
`45% — analyzing text`. The longest line has the least value. The user must decide which surface to
trust.

**Move.** Give live status one owner: the Activity dock header. Keep page-local gates (Casting
readiness, conversion lock) on their pages. Keep the rail to place and completion state. Remove the
bottom strip.

### P1 — A finished book has no receipt

**Evidence.** `ConversionState.cs:204-208` says `Book complete: ... both metadata copies saved. The
working data was removed; import an EPUB to start another book.` It never names the output folder.
No command opens the output folder (`grep` finds no `explorer` or shell-open call). The output lives
under `<DATA>/books/<stem>--<uuid>/` (`Workspace/BookOutput.cs`).

**Why it matters.** The run can take hours. At the end the user needs the files. Today the app says
"complete" and stops. The user must know the data root and the generated folder name.

**Move.** Add a completion receipt to the dock: the full output path, `Open folder`, and
`Copy path`. Keep it visible after the run. The same pattern ends an analysis: counts, duration,
and the next screen.

### P2 — Live feedback is below the fold

**Evidence.** The Book screen puts the chapter checklist (`MainWindow.xaml:329-337`) before the
progress block (`:338-374`). The analysis block is inside the page scroller and has no
`ScrollIntoView`. A 40-chapter book pushes the log below the viewport.

**Why it matters.** The user starts Analyze at the top, then sees nothing unless they scroll. The
log exists but is not where the eye is.

**Move.** Move all live work to the dock. The page can keep a short static purpose line. Do not
duplicate progress on the page.

### P2 — No keyboard accelerators

**Evidence.** No `KeyBinding`, `InputBinding`, or access-key use in the app. The only
`RecognizesAccessKey="True"` is in the button template, but no label uses `_`. Every primary action
is mouse-only.

**Why it matters.** This is a repeat-use desktop tool with long runs. A power user must click
through the screens and cannot copy a log line.

**Move.** Add `Ctrl+1..4` for the four numbered steps, `Ctrl+,` for Settings, `Ctrl+O` for import,
`Ctrl+Enter` for the page's primary action, Ctrl + backtick for the Activity dock, and `Esc` to
dismiss a staged bar. Add `Ctrl+A` and `Space` to the chapter list. Keep the existing hold
behavior.

### P2 — 11px is the default for information

**Evidence.** `ShellStyles.xaml:37-41` sets `MetaText` to 11px. It is used for the log
(`MainWindow.xaml:370`), every rail status (`:55`, `:79`, `:98`, `:122`, `:141`), and many
secondary lines. The design's body size is 12–13px.

**Why it matters.** At 100% DPI, 11px is about 8.25pt. It is a caption size used for body content.
The log is the place where users read for minutes; it should not use the smallest size in the app.

**Move.** Set the Activity message to 13px and the timestamp to 11px. Raise rail status and other
informational meta to 12px. Keep 11px for true captions, not for the only copy of a fact.

### P2 — The minimum window did not fit common laptops — overridden

**Evidence.** `MainWindow.xaml:4-5` sets `MinWidth="1140"` and `MinHeight="700"`, repeated in
`WindowPlacementRules` (`Persistence/WindowPlacement.cs:19-20`). At 125% scaling, a 1366x768 panel
has about 1093x614 DIPs. The window cannot fit.

**Why the review raised it.** Part of the window sits off-screen; the user cannot reach the rail or
the bottom controls.

**Decision.** The target display is 1920×1080; the window opens windowed-maximized with the Windows
taskbar visible, and the restored floor stays 1140×700. The 1024×640 responsive picker is out of
scope (ADR-0079).

### P2 — An optional step was numbered as mandatory, and it owned the primary action

**Evidence.** Carry-over is step 3 of 5 (`MainWindow.xaml:502`) and the rail numbers it (`:84-102`).
Review's primary action is `Continue to carry-over` (`:398-400`). That command is enabled only while
a carry-over source is attached (`MainWindowViewModel.cs:98-100`). A new book with no source gets a
disabled primary action; the user must use the rail to reach Casting. Carry-over is optional: a new
book can go from Review to Casting without it.

**Why it matters.** The screen's main action points to an optional step and can be disabled, while
the real next step has no primary action. The numbering promises a required sequence. The user must
decide whether step 3 is a gate, and a disabled primary is a dead end.

**Decision.** Four numbered screens; Carry-over stays between Review and Casting as an unnumbered
`Optional` entry, available only while a source is attached; Review's primary action is
`Continue to casting` (ADR-0078).

### P3 — The Book action cluster is crowded

**Evidence.** `MainWindow.xaml:213-278` puts two radio buttons, an expander, Analyze, Import EPUB,
Carry over cast, a source name, and Cancel analysis in the page header. The empty state repeats the
import action (`:294-296`). At the minimum width the left purpose text is squeezed.

**Move.** One import entry (the header button; remove the empty-state button or make it the only
one). Group secondary actions behind a small overflow or a second row. Keep one primary action.

### P3 — The design document disagreed with the app — resolved

**Evidence.** `DESIGN.md:3`, `:120`, and `:222` said four numbered steps while the app had five,
including Carry-over. `DESIGN.md:324-332` said the status bar was silent unless a provider was
unavailable; the view model put readiness and conversion stage in it on every screen.

**Resolution.** `DESIGN.md` now has four numbered steps, the optional Carry-over entry, the Activity
dock, the 1080p windowed-maximized target, and the 13px activity body. The Status Bar section is
gone.

### Minor observations

- The Book empty state has two import buttons.
- Settings puts nine full-width numeric fields in one column, with no units or ranges. `Phonon GPU
  requests` and `Edge sockets` need a one-line explanation.
- `Review` can merge rows but cannot undo. The confirm is good; an undo would be better.
- The bottom strip is one 11px line with no hierarchy. When it wraps, it takes height from the page
  and buries the latest item.
- The Book progress block disappears after the run; the Conversion stage line stays. Pick one
  behavior. The dock solves both.
- The `AnalysisLogLines` lock is harmless but unnecessary on the dispatcher. It is not the problem.

### Cognitive load

| Check | Result |
|---|---|
| Single focus | **Fail.** On Book during analysis, the chapter list and the action cluster compete with the live feedback below the fold. |
| Chunking | **Fail.** The Book header holds two attribution radios, an expander, Analyze, Import, Carry over, a source name, and Cancel. |
| Grouping | **Partial.** Chapters are one undifferentiated checklist, with no count, no bulk action, and no grouping. |
| Visual hierarchy | **Partial.** The page title is strong; the action cluster and the bottom strip have similar weight to it. |
| One thing at a time | **Pass.** The four numbered steps sequence the work; Carry-over is optional. |
| Minimal choices | **Fail.** Book offers import, analyze, carry over, cancel, two attribution modes, and online options at once. |
| Working memory | **Partial.** The carry-over source is named on Book and again on Carry-over; the log is not visible on other screens. |
| Progressive disclosure | **Partial.** Online options is an expander; Settings shows every field and toggle in one column. |

Four failures means high cognitive load. The flow is simple; the Book screen's header is not.

### Emotional journey

- **Entry.** The empty state is clear, and a file drop works anywhere. Good.
- **Analysis.** This is the anxiety peak. The bar freezes at 45%, the log is six lines, and the page
  may not show either without a scroll. The user cannot tell slow from stuck.
- **Review and Casting.** Dense but controlled. The role list and picker give the user agency.
- **Conversion.** Hours of work. The stage line is detailed, but it lives below the start button and
  disappears into the page.
- **End.** `Book complete` is an anticlimax. The user gets a sentence, not the files. By the
  peak-end rule, this is the memory they keep.

Reassurance belongs in the dock: a named stage, an elapsed clock, real counts, and a receipt.

### Persona red flags

**Alex, power user.**
- No keyboard shortcut for any screen or action.
- Cannot select or copy a log line for a bug report.
- A 300-chapter book has no `Include all` / `Include none`.
- After a conversion, Alex must find the data root and the generated folder by hand.

**Jordan, first-timer.**
- `Carry-over`, `Phonon`, `OmniVoice`, `LLM concurrency`, and `Edge sockets` are not explained.
- Review's primary action can be disabled when no carry-over source is attached, with no visible
  next step.
- The log says `45% — analyzing text`; it never says what is happening or what to do.
- There is no help entry.

**Sam, keyboard and screen reader.**
- The log is not focusable, not scrollable by keyboard, and not copyable.
- Analysis progress is not a live region. Only the Casting announcement is.
- 11px is the only size for rail status and log rows.
- On a display below 1920×1080 the restored floor can clip; that display is out of scope by
  ADR-0079.

### Questions to consider

- What if the dock were the only place a live operation appears, and the page had no progress block
  at all?
- What if every long run ended with a receipt the user could open, copy, and share?
- What if the rail showed only `done`, `here`, and `locked`, and the dock carried every number?
- What if the first line of the log answered "what is happening now?" instead of "what percent?"

## Target design: the Activity dock

### Decision

Add one **Activity dock** at the bottom of the work area. It is always present, collapsible, and
persistent across screens. It replaces the bottom status strip, the Book analysis log and progress
block, and the Conversion progress block. It is the single owner of work in flight and cross-screen
failures.

This is a refinement of the existing world, not a new visual world. No new palette rows are
needed; the dock uses `ThemeRailBrush`, `ThemeSurfaceBrush`, `ThemeDividerBrush`,
`ThemeAccentLineBrush`, `ThemeTextBrush`, `ThemeSecondaryTextBrush`, `ThemeErrorBrush`, and
`ThemeErrorGroundBrush`.

### Why a dock

| Option | Verdict | Reason |
|---|---|---|
| Bottom dock, collapsible | **Use** | Always visible, keeps width for the three-column picker, familiar desktop pattern, shares the screen with the task. |
| Right side panel | Reject | Width is the scarce dimension. At 1140px it crushes the picker below its 180px column floor. |
| Separate log window | Reject as the primary | It can hide behind the app, steal focus, and split the story. Keep `Open log file` for diagnostics. |
| Per-screen log tab | Reject | Loses cross-step continuity; the user switches screens while work continues. |

### Anatomy

![Activity dock wireframe](activity-dock.svg)

```
┌───────────┬──────────────────────────────────────────────────────────────┐
│  rail     │ page                                                         │
│  240px    │                                                              │
│           ├──────────────────────────────────────────────────────────────┤
│           │ splitter 3px                                                 │
│           │ Activity   Analyzing text · 6:54   Problems  Copy  Open log  │
│           │ ──────────────────────── 2px track, no fill                  │
│           │ 12:40:18  Imported The Gate.epub — 24 chapters, 22 included. │
│           │ 12:41:00  Analyzing text. This can take a few minutes.       │
│           │ ...                                                          │
└───────────┴──────────────────────────────────────────────────────────────┘
```

The dock starts at the work-area edge, to the right of the rail. It does not go under the rail: the
rail is navigation, the dock is work. The page keeps its 20px padding above the dock.

During offline analysis the header adds `RAM 3.8 GB · CPU 312%` after the stage and elapsed time. It
is a live gauge, not a row.

**Collapsed:** 36px. Header plus the 2px progress track. The latest state, problem count, and worker
load while it runs stay visible.
**Expanded:** 200px default, 120px minimum, 45% of the window maximum. The splitter remembers its
height. The body scrolls; the header stays.

### States

| State | Header | Body | Trigger |
|---|---|---|---|
| Idle | `Activity` + `Idle` | Last session rows | No run active |
| Known progress | `Converting · 62% · 12:40` | Rows plus a filled progress track | Conversion reports chunks |
| Opaque phase | `Analyzing text · 6:54 · RAM 3.8 GB · CPU 312%` | Rows; track has no fill | BookNLP is inside one call |
| Problem | `Needs attention · 1 error` in error ink | Error row at the end | A failure lands |
| Complete | `Idle · Analysis finished in 6m 54s` | Full run plus receipt | A run ends |
| Collapsed | One line: state, latest message, problem count, worker load | Hidden | User collapses |

```mermaid
stateDiagram-v2
    [*] --> Collapsed
    Collapsed --> Expanded: header click / Ctrl+Backtick
    Expanded --> Collapsed: header click / Ctrl+Backtick
    Expanded --> Following: at the latest row
    Following --> Paused: user scrolls up
    Paused --> Following: Jump to latest
    Paused --> Expanded: user scrolls to the top
```

Auto-follow is a mode, not a permanent jump. New rows keep the latest row visible while following.
A manual scroll up pauses follow and shows `Jump to latest`. A new failure does not move the
scroll position, but it expands a collapsed dock and announces once.

### Behavior

- **Toggle.** Click the header, the chevron, or Ctrl + backtick. Use a `ToggleButton` so the
  expanded state is exposed to assistive technology.
- **Persist.** Remember open/closed and height with the window placement, not in `config.json`.
  First launch opens expanded once, so the surface teaches itself; after that, respect the user.
- **History.** Keep the current session, 500 rows. Group rows by run. A new book starts a divider,
  not a clear. Do not lose the previous run when a new one starts.
- **Progress in place.** A run's progress updates the header. Do not append a row for every tick.
  Append facts: start, stage change, milestone, completion, failure.
- **Worker load.** While offline BookNLP runs, sample its private memory and CPU once a second and
  show them in the header. Hide the readout when the worker exits. It is not a row and not a
  live-region announcement.
- **Filter.** One `Problems only` toggle. No level chips, no search. The file log is the deep
  archive.
- **Copy.** `Ctrl+C` copies the selected rows; with no selection, copy the visible rows. Include
  time and text. A `Copy` button in the header does the same. Add `Copy diagnostics` later only if
  support needs it; it can include the version and log path.
- **Open log file.** Opens `<DATA>/logs` in the shell. No dialog. The button is in the header, not
  the body.
- **Clear.** No clear button in the first version. A session log that keeps its history is the
  point. If a clear action is added, put it behind the overflow.
- **Screen switch.** History stays. The active run stays in the header. Switching screens never
  repeats a row.
- **Failure.** Expand the dock if collapsed. Show the failure row with a 3px error rule and the
  error ground. Keep the page's failure line; the dock is the cross-screen pointer, the page is the
  local explanation. Announce once through a polite live region.
- **Completion.** Append a receipt: what was produced, the duration, and the destination. Keep it
  until the next run.

### Content model

An activity row is a user-facing fact. It is not a log record. The two streams have different jobs:

| Stream | Owner | Content | Retention |
|---|---|---|---|
| Activity | `ActivityLog` service | Facts the user can act on: import, stage, counts, fallbacks, output, failures | Session, 500 rows |
| Diagnostics | Serilog file | Stack traces, ids, paths, worker stderr, timing | 7 files / 7 days |

Worker load is a live gauge, not an Activity row: the header reads the BookNLP child's private bytes
and CPU delta once a second, and the value disappears when the child exits. It never enters the
500-entry history.

Do not bind the UI to Serilog. Serilog has no user-facing severity or run grouping, and its file
template is for forensics. Do not log the same fact twice. The workflow emits the fact once; the
activity service renders it, and the file sink keeps the technical record if needed.

Suggested shape:

```
ActivityEntry(
    DateTimeOffset At,
    ActivityKind Kind,        // Note, Progress, Warning, Error
    ActivityScope Scope,      // Book, Review, CarryOver, Casting, Conversion, Voice, App
    string Text,              // one sentence, <= 110 characters
    string? Detail)           // optional second line: next step or technical pointer
```

A run is a group with an id, title, start, end, state, and optional percent. Progress updates the
run, not the row list. A row is appended when the run starts, changes stage, reaches a milestone,
finishes, fails, or produces a receipt.

Rules for copy:

- One fact per row. One sentence. End with a period.
- Use the user's words: `book`, `chapter`, `voice`, `part`, `preview`, `folder`.
- `chunk` is an internal unit. Use it only in diagnostics or when the count is the only truthful
  progress fact, and explain it once.
- Never show a raw voice id, a service name, a stack trace, or a UUID.
- A path is allowed only when it is the user's output or log folder.
- A failure row gets a second line with the next step, or a pointer to the page that owns the fix.
- Do not repeat a page-local gate in the dock. Readiness is a page fact; a running analysis is a
  dock fact.

### What the dock says

This is the useful content the current log lacks. Most facts already exist in the workflow; the
output path and the per-chapter progress need wiring.

| When | Row | Source | Available |
|---|---|---|---|
| Import | `Imported The Gate.epub — 24 chapters, 22 included.` | `ImportResult`, `Rows` | yes |
| Analysis start | `Analysis started (offline BookNLP).` | View model | yes |
| Analysis stage | `Loaded the BookNLP models (37s).` | Worker progress + clock | yes |
| Opaque phase | `Analyzing text. This can take a few minutes.` | Stage 45 | yes |
| Analysis end | `Analysis finished in 6m 54s — 137 characters, 812 dialogue spans.` | `AnalysisResult` | yes |
| Screen move | `Switched to Review.` | Shell | yes |
| Review edit | `Merged 3 rows into "Mara".` | Review commands | add |
| Catalog | `Edge voices refreshed — 322 voices.` | Catalog read | yes |
| Provider | `Phonon unavailable: no CUDA device. Edge remains available.` | Registry | yes |
| Warm-up | `Preparing previews: 12 of 93.` | Warm-up | throttle to start/end |
| Randomize | `Randomized 41 roles. 3 keep fallback voices.` | Cast round | yes |
| Conversion start | `Conversion started — 22 parts, 1,840 chunks.` | `ConversionStatus` | yes |
| Part done | `Chapter 4 part 1 done — 12 of 22 parts.` | Part commit | yes |
| Milestone | `Synthesis: 1,000 of 1,840 chunks.` | Status | yes, throttle |
| Fallback | `7 chunks used the fallback voice for Narrator.` | Status | yes |
| Export | `Exported 22 chapter files.` | Status | yes |
| Complete | `Book complete. Output: D:\Audiobooks\books\The Gate--a1b2c3d4` | `BookOutput` + status | path needs wiring |
| Failure | `Analysis failed: the worker exited before it reported a result.` | Failure text | yes |
| Voice | `Saved "Mara" — 42 clips, golden clip 12.` | Voice view model | add |
| Settings | `Configuration saved. Restart StoneText to apply it.` | Settings view model | yes |

Example run:

```
12:40:18  Imported The Gate.epub — 24 chapters, 22 included.
12:40:22  Analysis started (offline BookNLP).
12:40:23  Preparing the text for 22 chapters.
12:40:59  Loaded the BookNLP models (37s).
12:41:00  Analyzing text. This can take a few minutes.
12:47:12  Analysis finished in 6m 54s — 137 characters, 812 dialogue spans.
12:47:12  Switched to Review.
```

```
13:02:10  Conversion started — 22 parts, 1,840 chunks.
13:02:12  Writing the conversion checkpoint.
13:03:44  Chapter 1 part 1 done — 84 chunks.
13:03:44  Exported chapter 1 (6m 12s audio).
...
13:41:02  Synthesis finished — all 1,840 chunks committed.
13:41:09  Exported 22 chapter files.
13:41:10  Book complete.
          Output: D:\Audiobooks\books\The Gate--a1b2c3d4     [Open folder] [Copy path]
```

Do not log every percent. Do not log every chunk by default. The `Details` switch is not in the
first version; the file log has the firehose.

### Visual specification

| Part | Value |
|---|---|
| Ground | `ThemeRailBrush` — one neutral step away from the page, the same layer as the rail |
| Header | `ThemeSurfaceBrush`; title 12px SemiBold; state 12px `ThemeSecondaryTextBrush` |
| Top edge | 3px splitter; `ThemeDividerBrush` at rest, `ThemeAccentLineBrush` on hover |
| Progress track | 2px, full width, `ThemeDividerBrush`; fill `ThemeAccentLineBrush` for known progress |
| Known progress | Track fill grows with the producer's count; the header names the count and elapsed time |
| Unknown progress | Track only; no fill, no fake movement. The stage and elapsed clock are the proof of life |
| Worker load | 12px secondary in the header, `RAM 3.8 GB · CPU 312%`; private bytes and percent of one core, tabular numerals; hidden when the worker exits |
| Row | 28px minimum; 13px/1.45 message in `ThemeTextBrush`; 11px time in `ThemeSecondaryTextBrush` |
| Row padding | 16px left, 16px right, 4px vertical; message column starts after a 64px time column |
| Run separator | 12px space above and below a 1px `ThemeDividerBrush` rule |
| Error row | `ThemeErrorGroundBrush`, 3px `ThemeErrorBrush` left rule, message in `ThemeErrorBrush` |
| Warning row | Normal ground; a `Warning` word in `ThemeErrorBrush` only when it is a failure of a capability |
| Buttons | `CompactButton`, 11px, in the header only |
| Fonts | Segoe UI only; no monospace. Set tabular numerals on time and counts. |
| Shadows / gradients | None. The dock stays flat. |

No new colour. If a visual cannot be built from the token table, the design is wrong.

### The five rules

**The One Live Owner Rule.** A live operation appears in one place. The dock owns work in flight
and failures from other screens. The page owns its gate. The rail owns place and completion. No
fact is restated on a second surface.

**The Operable Log Rule.** A log must scroll, focus, select, copy, and keep its history. A log that
cannot be operated is a picture of a log.

**The Truthful Progress Rule.** Show a percentage only when a producer reports it. When progress is
opaque, show the stage and the elapsed time. Never animate a number forward.

**The Receipt Rule.** Every long run ends with what it produced, how long it took, and where it
went. A completion message without a destination is unfinished.

**The Caption Floor Rule.** 11px is a caption. Any text that carries the only copy of a fact is
12px or larger. The Activity body is 13px.

### Accessibility

- The header is a `ToggleButton` with an accessible name (`Activity log`) and
  `AutomationProperties.HelpText` that describes Ctrl + backtick.
- The body is focusable. `PageUp`, `PageDown`, `Home`, `End`, arrow keys, and the wheel scroll it.
  `Ctrl+C` copies. A visible focus ring uses the existing `ThemeAccentLineBrush`.
- Text selection uses the platform selection visual, not the app's accent selection fill. Selection
  of a voice and selection of text are different ideas; do not reuse the fill.
- The header state is a polite live region. It changes at stage boundaries, not at every percent.
  A failure is announced once. Do not make every row a live region.
- The worker load is not announced; it changes every second. The stage and elapsed state is the
  live region.
- Error rows carry the word `Error` (or a labeled glyph), not only red. The 3px rule and the ground
  are additional cues.
- Rows use a minimum height, not a fixed height, so text scaling and long strings do not clip.
- The dock must work at the 1920×1080 windowed-maximized target and at the restored 1140×700 floor.
- Keep the hidden UIA surfaces (`CastingLiveRegion`, `CastingPreviewDuration`) when the bottom strip
  is removed. Move them to the window root.

### Implementation notes for the later pass

- Put `ActivityLog` in a dependency-free module. It owns the ring buffer, run grouping, throttling,
  and text. It does not reference WPF or Serilog. Inject it at the root, as the other collaborators
  are.
- Feed it from the workflow and view models at the point where the fact is known. Do not parse
  Serilog output and do not re-log every status property.
- Batch progress updates. At most four per second. Stage changes are immediate. Marshal to the
  dispatcher through the existing `_marshal` seam.
- Virtualize the body with `VirtualizingStackPanel` and recycling. 500 rows must not allocate 500
  containers at once.
- Keep the dock outside every page `ScrollViewer`. One scroll owner per region.
- Remove `AnalysisLogLines`, `AppendAnalysisLog`, `BottomStatusText`, and the bottom `Border` in the
  same change that adds the dock. Do not leave two status surfaces "for now".
- `NoteFailure` becomes an activity entry plus the page line. The page line stays; the dock entry is
  the cross-screen pointer.
- Persist the dock state with `window.json` through `WindowPlacementStore`. Add a default for older
  files.
- Add automation IDs: `ActivityDock`, `ActivityToggle`, `ActivityState`, `ActivityList`,
  `ActivityCopy`, `ActivityOpenLog`, `ActivityProblemsOnly`, `ActivityJumpToLatest`,
  `ActivityReceipt`.
- The output receipt needs the resolved output folder. `BookOutput` already derives it; pass the
  folder to the completion status or the view model. Do not parse the folder name in the view.
- Sample the BookNLP child through its process handle: private bytes and `TotalProcessorTime` delta
  once a second. Guard an exited or access-denied process and stop the sampler with the run.

### Acceptance criteria

- During analysis, the dock is visible without scrolling. The newest row stays visible while
  following.
- The wheel over the dock scrolls the dock. The scrollbar can be dragged. A row can be selected and
  copied.
- After the run ends, the rows and the completion receipt are still visible. Switching to Review
  does not clear them.
- A second run adds a divider and keeps the first run.
- The dock header is the only live status line on the screen. The bottom strip is gone.
- An opaque phase shows a stage and an elapsed clock, with no percentage and no moving fill.
- During offline analysis, the header shows the BookNLP worker's private RAM and CPU; both
  disappear when the worker exits.
- A failure expands the dock, shows the same message once, and keeps the page's local failure line.
- At the end of a conversion, the output folder and `Open folder` are visible and the path can be
  copied.
- A screen reader hears the dock state at stage changes and hears a failure once.
- No raw voice id, service name, stack trace, or UUID is visible.
- The dock works at the 1920×1080 windowed-maximized target and at the restored 1140×700 floor.

## Secondary changes

### Status ownership

| Surface | Owns | Never shows |
|---|---|---|
| Rail | Where you are; locked; one short state phrase per step | Live percentages, provider reasons, failure messages |
| Page | The task; its gate; its primary action; its local failure | Cross-screen work, another screen's failure |
| Dock | Work in flight; activity history; cross-screen failures; receipts | Page-local readiness as a permanent banner |
| File log | Diagnostics | User copy |

This is the rule that removes the duplicate strip. The dock may show Casting readiness only when a
run is blocked by it, and only as the reason line for that run.

### Book layout

- Move the live work out of the page. Keep the dock.
- Replace the chapter `ItemsControl` with a virtualized `ListBox` and a bounded height (about
  320px at the restored floor, more when maximized). A 500-chapter book must not realize 500
  checkboxes or make a 10,000px page.
- Add `Include all` / `Include none` and a count line. The current list has only per-row checkboxes.
- One import entry. Keep `Import EPUB…` in the header and remove the duplicate empty-state button,
  or make the empty state the only entry.
- Keep Analyze as the primary action. Put Carry over cast with the secondary actions.

### Truthful progress

- Analysis: stage + elapsed + a 2px track. No percentage between 45 and 90. Do not fake
  per-chapter progress. Show the BookNLP worker's private RAM and CPU while it runs.
- Conversion: keep committed chunks and parts. Add a row when each chapter part commits. Show the
  fallback and pop-kept facts as rows, not as a suffix on a long sentence.
- Consider an elapsed clock in the dock header for every run. It is the cheapest proof of life.
- When a run ends, replace the progress with a receipt. Do not leave the bar at 100% forever.

### Keyboard and accessibility

| Key | Action |
|---|---|
| `Ctrl+1` … `Ctrl+4` | Book, Review, Casting, Conversion |
| `Ctrl+,` | Settings |
| `Ctrl+O` | Import EPUB |
| `Ctrl+Enter` | The page's primary action |
| Ctrl + backtick | Toggle the Activity dock |
| `Esc` | Dismiss a staged replace or merge bar |
| `Ctrl+A`, `Space` | Select all chapters; toggle one |
| `Ctrl+C` | Copy selected activity rows |

Use access keys only where a menu does not exist. `Ctrl+1..4` follows the four numbered screens.
Carry-over and Voice have no shortcut; the rail and the Book action remain their paths.

### Copy and help

- Settings: add units (`ms`, `threads`, `requests`) and a one-line explanation for each term.
  Group the fields: Performance, Audio processing, Files and configuration. Two short fields per row
  fit at 1140px.
- Keep `synthesis chunk` in the conversion status and the dock count; define it once where the count
  appears as "one stretch of text spoken with one voice." Do not rename it to "parts" or "audio
  segments": `chapter part` is the exported file.
- `Carry-over` needs one sentence on the page: it keeps voices from a previous book and never
  assigns a voice the new book does not need. The page has a purpose line; make it concrete.
- Add a `Help` or `?` entry beside Settings with three short topics: Import, Analyze, Convert. Link
  to the log folder from there. Do not build a full help system.

### Documentation follow-up

- Done in this session: `DESIGN.md` has four numbered steps, the optional Carry-over entry, the
  Activity dock, the 1080p windowed-maximized target, the 13px activity body, and the five named
  rules. `GLOSSARY.md` is one file; `CONTEXT.md` and `GLOSSARY-MAP.md` are deleted. ADR-0076,
  ADR-0077, ADR-0078, and ADR-0079 record the decisions.
- Still to do at implementation: update the smoke-lane agent doc with the new automation IDs, and add
  one dock assertion. Do not add a screenshot suite.

## Build order

1. **Activity model.** `ActivityEntry`, `ActivityRun`, `ActivityLog`. Ring buffer, grouping,
   throttling. Unit tests for history retention, progress replacement, and problem filtering.
2. **Dock shell.** Collapsed and expanded, splitter, persistence, auto-follow, copy, open logs.
   Complete-history behavior. The dock uses only existing tokens.
3. **Cutover.** Move the Book and Conversion status into the dock. Remove the bottom strip, the
   page progress blocks, and `AnalysisLogLines`. Move the hidden UIA surfaces. This is one change,
   not a gradual double surface.
4. **Receipts.** Completion rows with counts, duration, output path, `Open folder`, `Copy path`.
5. **Keyboard and accessibility.** The table above, the live region, the focus behavior.
6. **Book layout and Settings copy.** Virtualized chapter list, bulk include, one import entry,
   grouped Settings with units.

Steps 1 and 2 are independently testable. Step 3 is the risky one; it changes the shell. Do not
ship a half-cutover.

## Appendix: evidence map

Evidence at review time. The decisions above supersede the findings that name a fix.

| Claim | Evidence |
|---|---|
| Log is 120px, 11px, non-interactive, not focusable | `MainWindow.xaml:353-373` |
| Log lives inside the page scroller and disappears after the run | `MainWindow.xaml:195-200`, `:338-374` |
| Log clears each run and caps at 50 rows | `MainWindowViewModel.Analysis.cs:49-59`, `:295` |
| Log never records `complete` | `MainWindowViewModel.Analysis.cs:317-321` |
| Worker reports six phases; 45→90 is one call | `workers/booknlp/analysis.py:127-149` |
| Bottom strip repeats readiness, stage, provider, failure | `MainWindowViewModel.Shell.cs:98-118` |
| Bottom strip is always visible | `MainWindow.xaml:1239-1276` |
| Chapter list precedes the progress block | `MainWindow.xaml:329-374` |
| No keyboard bindings | `grep` for `KeyBinding`/`InputBinding` finds none |
| 11px is the meta default | `ShellStyles.xaml:37-41` |
| Minimum window is 1140x700 | `MainWindow.xaml:4-5`; `Persistence/WindowPlacement.cs:19-20` |
| Carry-over is step 3 of 5 | `MainWindow.xaml:502`; rail `:84-102` |
| DESIGN said four steps and a silent status bar | `DESIGN.md:3`, `:120`, `:222`, `:324-332` (resolved) |
| Completion names no output folder | `Workflow/ConversionState.cs:204-208`; no shell-open call |
| Output folder is derived under the data root | `Workspace/BookOutput.cs:11-35` |
| Activity stream is session-only and separate from Serilog | ADR-0077 |
| Supported display is 1920x1080, windowed-maximized | ADR-0079 |
| Carry-over is optional and unnumbered | ADR-0078 |
