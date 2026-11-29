---
name: StoneText
description: A four-step audiobook workshop for one book at a time.
colors:
  page-dark: "#141414"
  surface-dark: "#1c1c1c"
  zebra-dark: "#2c2c2c"
  rail-dark: "#101010"
  ink-dark: "#f2f2f2"
  ink-muted-dark: "#a8a8a8"
  ink-faint-dark: "#7a7a7a"
  divider-dark: "#333333"
  accent-dark: "#1f6fbf"
  accent-hover-dark: "#2a7fd3"
  accent-pressed-dark: "#195a9b"
  accent-line-dark: "#4cc2ff"
  on-accent: "#ffffff"
  control-dark: "#2a2a2a"
  control-hover-dark: "#333333"
  control-pressed-dark: "#3d3d3d"
  control-border-dark: "#4a4a4a"
  disabled-dark: "#232323"
  disabled-ink-dark: "#8a8a8a"
  provider-edge-dark: "#17303f"
  provider-other-dark: "#173324"
  hover-wash-dark: "#14ffffff"
  inert-selection-dark: "#2e2e2e"
  danger-dark: "#ff99a4"
  danger-ground-dark: "#3a1d1d"
  page-light: "#ffffff"
  surface-light: "#ffffff"
  zebra-light: "#dfe8f2"
  rail-light: "#f7f7f7"
  ink-light: "#1b1b1b"
  ink-muted-light: "#5a5a5a"
  ink-faint-light: "#767676"
  divider-light: "#d6d6d6"
  accent-light: "#0f6cbd"
  accent-hover-light: "#115ea3"
  accent-pressed-light: "#0d4f8c"
  accent-line-light: "#0f6cbd"
  control-light: "#ffffff"
  control-hover-light: "#f3f3f3"
  control-pressed-light: "#e8e8e8"
  control-border-light: "#c8c8c8"
  disabled-light: "#e6e6e6"
  disabled-ink-light: "#5f5f5f"
  provider-edge-light: "#eaf3fb"
  provider-other-light: "#e9f5ea"
  hover-wash-light: "#0d000000"
  inert-selection-light: "#eef1f4"
  danger-light: "#c42b1c"
  danger-ground-light: "#fdf3f2"
typography:
  page-title:
    fontFamily: "Segoe UI, Segoe UI Variable, sans-serif"
    fontSize: "24px"
    fontWeight: 600
    lineHeight: 1.2
  empty-title:
    fontFamily: "Segoe UI, Segoe UI Variable, sans-serif"
    fontSize: "16px"
    fontWeight: 600
    lineHeight: 1.3
  section-title:
    fontFamily: "Segoe UI, Segoe UI Variable, sans-serif"
    fontSize: "14px"
    fontWeight: 600
    lineHeight: 1.3
  body:
    fontFamily: "Segoe UI, Segoe UI Variable, sans-serif"
    fontSize: "12px"
    fontWeight: 400
    lineHeight: 1.4
  meta:
    fontFamily: "Segoe UI, Segoe UI Variable, sans-serif"
    fontSize: "11px"
    fontWeight: 400
    lineHeight: 1.35
  step-label:
    fontFamily: "Segoe UI, Segoe UI Variable, sans-serif"
    fontSize: "11px"
    fontWeight: 600
    lineHeight: 1.2
  activity:
    fontFamily: "Segoe UI, Segoe UI Variable, sans-serif"
    fontSize: "13px"
    fontWeight: 400
    lineHeight: 1.45
  activity-time:
    fontFamily: "Segoe UI, Segoe UI Variable, sans-serif"
    fontSize: "11px"
    fontWeight: 400
    lineHeight: 1.35
rounded:
  control: "4px"
  notice: "6px"
  card: "8px"
spacing:
  xs: "4px"
  sm: "8px"
  md: "12px"
  lg: "16px"
  xl: "24px"
components:
  primary-button:
    backgroundColor: "{colors.accent-dark}"
    textColor: "{colors.on-accent}"
    rounded: "{rounded.control}"
    padding: "6px 16px"
    height: "32px"
  secondary-button:
    backgroundColor: "{colors.control-dark}"
    textColor: "{colors.ink-dark}"
    rounded: "{rounded.control}"
    padding: "6px 16px"
    height: "32px"
  selection:
    backgroundColor: "{colors.accent-dark}"
    textColor: "{colors.on-accent}"
    rounded: "{rounded.control}"
---

# Design System: StoneText

## Overview

**Creative North Star: "The Quiet Workshop"**

StoneText is a workbench, not a showcase. One book moves left to right through four numbered steps —
Book, Review, Casting, Conversion — and the screen shows only the current step's work: import, review,
cast, convert. Carry-over is an optional, unnumbered review between Review and Casting; it proposes
previous character voices for explicit selection and application.
The rail is the map; the page is the bench. The Activity dock under the work area is the live record
of work in flight and finished. Density is moderate because the work is long-running, but the
surfaces stay calm so the reader can compare voices, names, and chapters without decoration
competing with attention.

The system is flat by design. Depth is tonal: the page, the cards, and the six voice groups step
through a short neutral ramp, and exactly one accent fill marks a selection or the screen's primary
action. There are no shadows and no gradients. Windows Fluent supplies the baseline control geometry;
every colour the app owns lives in `Theme.Light.xaml` and `Theme.Dark.xaml` and is read through a
`DynamicResource`.

**Key Characteristics:**
- One accent, one fill strength: the primary action and a selected row are the same solid accent with
  white text. The selection adds bold text, so the two never read alike.
- Dark is the startup theme; light is a complete second palette with the same structure.
- Selection is the accent fill with bold text; it stays for as long as the row is selected,
  independent of focus. No selection outline is drawn.
- Hover is a fill wash that reserves its space: nothing appears, moves, or outlines on hover.
- Provider identity is a header band plus a 2px rule, never a ground under the rows.
- Gender alternates the group ground: female on the surface step, male on the zebra step.
- Every state that matters is text, fill, or a border, never colour alone.
- Live work has one owner: the Activity dock. The bottom strip and the page progress blocks do not
  exist.
- A long run ends with a receipt: counts, duration, the output folder, Open folder, and Copy path.
- The Activity body is 13px; 11px is a caption, never the only copy of a fact.

## Colors

One accent hue per theme, at two strengths: **fill** (buttons, selection) and **line** (focus ring,
active rail rule, scrollbar hover, Activity progress). Everything else is a neutral step. A colour
that is not in the token table below is a bug.

### Token table

| Token (brush key) | Dark | Light | Used for |
|---|---|---|---|
| `ThemePageBrush` | `#141414` | `#ffffff` | window ground, the work area |
| `ThemeSurfaceBrush` | `#1c1c1c` | `#ffffff` | cards, empty-state blocks, the Activity dock header, the female voice group |
| `ThemeZebraBrush` | `#2c2c2c` | `#dfe8f2` | the male voice group ground |
| `ThemeRailBrush` | `#101010` | `#f7f7f7` | the 240px rail and the Activity dock ground |
| `ThemeTextBrush` | `#f2f2f2` | `#1b1b1b` | primary text |
| `ThemeSecondaryTextBrush` | `#a8a8a8` | `#5a5a5a` | purpose lines, accents, provenance, counts |
| `ThemeFaintTextBrush` | `#7a7a7a` | `#767676` | the "in use" tag, disabled-looking meta only |
| `ThemeDividerBrush` | `#333333` | `#d6d6d6` | 1px rules, rail edge, section hairlines |
| `ThemeAccentBrush` | `#1f6fbf` | `#0f6cbd` | primary button fill, selection fill |
| `ThemeAccentHoverBrush` | `#2a7fd3` | `#115ea3` | primary button hover |
| `ThemeAccentPressedBrush` | `#195a9b` | `#0d4f8c` | primary button pressed |
| `ThemeAccentLineBrush` | `#4cc2ff` | `#0f6cbd` | keyboard focus ring, active rail rule, scrollbar hover, Activity progress track |
| `ThemeOnAccentBrush` | `#ffffff` | `#ffffff` | text on an accent fill |
| `ThemeControlBrush` | `#2a2a2a` | `#ffffff` | secondary button, text field, Play |
| `ThemeControlHoverBrush` | `#333333` | `#f3f3f3` | secondary hover |
| `ThemeControlPressedBrush` | `#3d3d3d` | `#e8e8e8` | secondary pressed |
| `ThemeControlBorderBrush` | `#4a4a4a` | `#c8c8c8` | control outlines |
| `ThemeDisabledBrush` | `#232323` | `#e6e6e6` | disabled fill |
| `ThemeDisabledTextBrush` | `#8a8a8a` | `#5f5f5f` | disabled text |
| `ThemeHoverWashBrush` | `#14ffffff` | `#0d000000` | row hover, drawn under a selection |
| `ThemeEdgeBandBrush` | `#17303f` | `#eaf3fb` | the Edge provider header band |
| `ThemeOtherProviderBandBrush` | `#173324` | `#e9f5ea` | every other provider's header band |
| `ThemeErrorBrush` | `#ff99a4` | `#c42b1c` | failure text and icon-free rule |
| `ThemeErrorGroundBrush` | `#3a1d1d` | `#fdf3f2` | failure notice ground |

### Measured pairs

Dark: white on accent `5.14:1`; accent against the page `3.49:1`; ink on surface `14.89:1`; muted on
surface `7.01:1`; muted on zebra `5.87:1`; accent line against the page `8.94:1`; failure text on the
page `8.83:1`. Light: white on accent `5.38:1`; ink on zebra `13.91:1`; muted on zebra `5.57:1`.
Dividers sit at `1.42:1` dark and `1.45:1` light: they separate, they never carry meaning.

### Named Rules

**The One Accent Rule.** One accent hue per theme, used as a fill for the primary action and for
selection, and as a line for the keyboard focus ring, the active rail rule, the scrollbar hover, and
the Activity progress track. It never tints a card, a header band, or a large area.

**The Provider Band Rule.** A provider is a header band in its own tint plus a 2px rule; the rows
under it sit on the neutral group ground. No provider tint may cover a row area. (ADR-0033)

**The Zebra Rule.** The female section of every provider stands on `ThemeSurfaceBrush` and the male
section on `ThemeZebraBrush`. The step is one neutral ramp apart, never a hue, and a hairline divider
closes each section, so the six groups read as six bands rather than a checkerboard.

**The Failure Rule.** Red means failure and nothing else. Selection, focus, and the active step never
use a red hue, so a failed voice and a selected voice can never be confused.

## Typography

**Display Font:** Segoe UI (with Segoe UI Variable, sans-serif fallback)
**Body Font:** Segoe UI (same stack)

**Character:** The Windows system face at small sizes: quiet, familiar, and readable for long work
sessions. Hierarchy comes from weight and size, never from a second family.

### Hierarchy
- **Display** (600, 24px, 1.2): the page title ("Book", "Review", "Casting", "Conversion").
- **Headline** (600, 16px, 1.3): an empty-state title.
- **Title** (600, 14px, 1.3): section titles such as "Roles" and "Chapters".
- **Body** (400, 12–13px, 1.4): instructions, role names, and voice rows.
- **Activity message** (400, 13px, 1.45): one fact per row in the Activity dock.
- **Activity time** (400, 11px, 1.35): the timestamp column; tabular numerals.
- **Activity title** (600, 12px, 1.3): the Activity dock header.
- **Label** (600, 11px, 1.2): step labels and field labels; no uppercase tracking.

### Named Rules
**The No Display Face Rule.** A second typeface is never introduced for product UI. Personality
lives in spacing, borders, and copy. The Activity dock stays in Segoe UI; timestamps use tabular
numerals, never a monospace face.

**The Caption Floor Rule.** 11px is a caption. Any text that carries the only copy of a fact is 12px
or larger. The Activity body is 13px.

## Layout

The window is a fixed 240px rail and a flexible work area. The target is a 1920×1080 display; the
window opens windowed-maximized and leaves the Windows taskbar visible. The restored floor is
1140×700. The rail holds four numbered steps — Book, Review, Casting, Conversion — with Carry-over,
Settings, Help, and Voice unnumbered. Carry-over sits between Review and Casting, marked Optional, and
is available only while a source is attached. Settings, Help, and Voice sit below a divider; the
theme toggle is pinned to the bottom. Each rail entry carries one short state phrase — a count, a
completion word, or a gate; live progress belongs to the Activity dock. The active entry is tinted
and marked with a 2px accent-line rule — the same line the keyboard focus ring draws, because it is
the same idea.

The work area is the page above the Activity dock, with 20px of page padding and a 4px spacing rhythm
that steps to 8, 12, 16, and 24. The dock is a sibling region, not part of the page scroller. It is
36px collapsed and 200px expanded, with a 3px splitter on its top edge. It never goes under the rail,
and its body owns its own scroll.

The Casting screen is a 300px role list on the left and the picker on the right: **three provider
columns under one shared vertical scroll**, each column split into a female section above a male
section, closed by a hairline. The role list has its own scroll. The page never scrolls sideways. At
the 1080p target each provider column is wider than the 180px single-line floor; at the restored
1140×700 floor each column is about that floor. (ADR-0034)

The Voice screen opens in the saved-voice list and switches to creation or detail without leaving the screen. The list names every immediate custom-voice folder once, with its display metadata, usable-clip counts, and damage reason; entry refreshes the list. Detail edits description and clip transcripts, plays one WAV at a time, removes and restores WAV/transcript pairs, and stages unsaved and conflict decisions inline, never in a dialog. The creation surface keeps its own Keep and Golden controls; saved-voice detail never shows them.

## Elevation & Depth

There are no shadows. A card is a tonal step above the page; a notice is a 6px-radius outline; a
failure is a 3px red left rule on a tinted ground. The selected role and its current voice are fills,
not outlines. A keyboard focus ring reserves its space in both rest and selected state, so the row
never shifts when focus arrives, and it appears only for keyboard-arrived focus. This is a flat,
tonal system and must stay flat.

The Activity dock is a flat tonal layer: the rail ground under the body, the surface step under the
header, and a 1px divider at the top edge. Its 2px progress track sits at the header's bottom. It has
no shadow, no card, and no rounded corner.

### Named Rules
**The Flat-By-Default Rule.** Surfaces are flat at rest. A border, tint, or 2px edge appears only to
state keyboard focus, a provider, a failure, or live progress in the Activity dock. Selection is a
fill, and hover is a wash.

**The Section Separation Rule.** Stacked groups inside one panel are separated by 12px of space, a
1px `ThemeDividerBrush` rule, and 12px of space. The rule spans the panel's width, and a group is
never boxed. The casting role list draws it before the character group; the picker draws it above the
`Assign a voice` title. Rows inside a group sit on the 4px rhythm, and the role list uses an 8px gap
between rows.

## Shapes

Controls and text fields use 4px corners. Notices and rail items use 6px. Empty-state cards use 8px.
Focus rings are 2px, sit outside the control's own border, and appear only for keyboard-arrived
focus. Voice groups are rectangular with an
8px header band, a 1px divider under the header, and 8px inner padding; their rows are not boxed, so
the group reads as one stack. The Activity dock is rectangular: a 3px splitter, a 36px header, and a
2px progress track; its rows are not boxed.

## Components

### Buttons
- **Shape:** 4px corners, 32px minimum height, `16px 6px` padding, one-pixel border.
- **Primary:** the accent fill with on-accent white text; hover and pressed step the same hue down.
  Disabled uses the disabled fill and disabled ink; white text on a pale fill is forbidden.
- **Secondary:** control fill, ink text, control border; hover and pressed step the control ramp.
  Every non-primary action — Refresh voices, Randomize, Clear — uses this style.
- **Danger:** transparent fill, danger ink and border; hover uses the danger ground.
- **Focus:** a 2px `ThemeAccentLineBrush` ring outside the border, visible only when focus arrived
  from the keyboard. A mouse click draws no ring.

### Text Fields
- **Style:** control fill, 1px control border, 4px corners, 30px minimum height, 6px horizontal
  padding.
- **Focus:** the same field chrome plus the accent-line ring; the caret uses the ink colour.
- **Disabled:** the disabled fill and disabled ink, so the value stays readable.

### Scrollbars
- **One owner:** each scrolling region owns exactly one scrollbar. A nested list never captures the
  wheel; a wheel over any row scrolls the owning region.
- **Thin:** the 8px thumb, no arrow buttons, transparent track, and the thumb steps to the accent line
  on hover. The native scrollbar is never shown.
- **No sideways scroll:** a screen never scrolls horizontally. Wrapped text sets a row's height,
  never its width.

### Voice Group
- **Provider band:** provider tint (`ThemeEdgeBandBrush` / `ThemeOtherProviderBandBrush`) with the
  provider name at 12px SemiBold and a 2px rule in the same tint above it; the provider's reason line
  sits under the name when it is unavailable. One band per provider column.
- **Section header:** the gender word and the group's voice count at 11px, on the section ground,
  with a 1px divider under it.
- **Ground:** female sections on `ThemeSurfaceBrush`, male sections on `ThemeZebraBrush`.
- **Rows:** one line at rest — the name with the accent in muted ink right-aligned beside it, then
  Play, a compact Ban/Allow icon, and a note control whose slot is always reserved; the control
  appears on hover or keyboard focus. Hover paints `ThemeHoverWashBrush` inside the row, never an
  outline, and never changes the row's size. The row's tooltip never repeats the accent already
  visible in the row; it carries a mark reason, a catalog problem, a preview failure, or a voice
  characteristic. The row
  set is the same for every role; a role change restates each row's mark and moves nothing. A
  role-wide rule is stated once, above the columns, never repeated on every row it refuses, and a
  refused row's own reason is stated once, under the picker, on the click that asks for it. The name
  is its own select control beside Play, so a refused voice disables only the name and Play stays live.
- **Hold decisions:** Ban and Allow commit only after a 1s hold with a visible fill; releasing early
  cancels, and Space or Enter on the focused control runs the same hold. Neither uses the failure hue.
- **Banned voice:** a muted `banned` tag beside the accent and normal text, because the row stays
  manually selectable; the Ban control shows the release glyph, and the same hold releases it.
- **Multilingual voice:** a muted `multilingual` tag beside the accent, independent of the Ban control,
  because automatic casting never picks it and a manual choice still may.
- **Voice note:** a second muted line under the name. Its control opens one inline single-line box
  under the row; Enter or lost focus saves, Esc cancels, and an empty box clears the note.
- **Selected voice:** the accent fill and white bold text, with no outline. The fill stays for as
  long as the row is the current voice, whether or not the picker holds focus; the only edge is the
  keyboard focus ring.

### Saved Voice Editor
- **Modes:** list, detail, and creation are one screen. List is the entry point; Create switches to the existing creation surface; selecting a voice opens its staged detail; Back returns to the list.
- **Rows:** every immediate folder of both provider areas stays listed, damaged or duplicated rows with their reasons. An OmniVoice row shows the display name and clip counts; a Phonon row shows `Phonon — <display name>` and its raw accent code plus gender. The folder name is the selection key; creation remains OmniVoice-only.
- **Detail:** an OmniVoice detail edits name, gender, enum accent, note, and its clip rows (stable stem, WAV duration, verbatim transcript, damage reason, Play, Remove/Undo). A Phonon detail has no clip list and no asset controls: name, gender, a two-letter uppercase accent box, a full-width multiline note, `Preview voice` in the action bar playing the fixed sentence through the shared casting audition, plus Open folder and Copy path. The save writes voice.json only; the tensor is never rewritten or deleted.
- **Identity:** the folder name selects in the library; voice identity uses the provider plus the internal voice id (the Phonon tensor basename without `.safetensors` and `@epoch`).
- **Decisions:** unsaved navigation, Save/Discard/Cancel, external-change Reload/Overwrite, failures, preview state, and save status all appear as inline bars on this screen. Only one preview plays at a time; selection never autoplays; leaving the screen stops the shared audition. Open voices folder opens `<data>/voices`, where a manual Phonon copy is discovered on the next refresh or startup.

### Role Row
- **Content:** role name and provenance on line one; the assignment and the casting-preference chip on
  line two.
- **Assignment:** `[F] Edge-Ava` — the metadata gender tag, the provider's product name, and the
  catalog display name. The voice id is identity, never display text.
- **Selection:** the same fill as a selected voice — accent fill, white bold text, no outline — drawn
  for the whole time the role is selected, so it survives the click that moves focus into the picker.
  Hover is `ThemeHoverWashBrush` drawn under the selection, never an outline. The row never gets a
  checkbox.

### Carry-over Review
- **Pending state:** analysis or source attachment creates candidates without changing a cast; every
  candidate starts unselected, and the summary names selected, Certain, Uncertain, hidden minor, and
  pending state.
- **Groups:** Certain and Uncertain appear only when populated. Each row shows both character names,
  passage counts, shared passages, match basis, conflict reason, and voice. No manual pairing,
  alternate-source picker, or separate Reject action exists.
- **Actions:** Exact display-name rows stay individually selectable when alias evidence makes them
  Uncertain; the name conflict stays visible. Select certain and Apply selected are explicit. Drop
  restores the prior assignment; Refresh matches is required after rename or merge, and Reconfirm
  accepts an unchanged stale voice.
- **Optional help:** Check uncertain with LLM may promote only safe one-to-one alias matches. It never
  selects or applies a voice; progress belongs to Activity and failure stays inline.


### Activity Dock
- **Place:** under the work area, to the right of the rail, outside every page `ScrollViewer`. The dock
  owns its own scroll; a wheel over it never scrolls the page. The bottom status strip does not exist.
- **States:** 36px collapsed (header and progress track only) and 200px expanded. The first launch
  opens expanded; the open state and height are remembered. A 3px splitter sets the height from 120px
  to 45% of the window.
- **Header:** `Activity` at 12px SemiBold; the live state at 12px muted, for example
  `Analyzing text · 6:54 · RAM 3.8 GB · CPU 312%`; a right-aligned `Problems` toggle, `Copy`,
  `Open log file`, and the expand chevron. The header is a `ToggleButton`.
- **Progress track:** 2px across the header's bottom, filled with `ThemeAccentLineBrush` only when a
  producer reports real progress. An opaque phase shows the track only: a named stage and the elapsed
  clock are the proof of life. No number moves without a source.
- **Worker load:** while offline BookNLP runs, the header reports the worker's private memory and CPU
  as a percent of one core, sampled once a second. The readout disappears when the worker exits and is
  never a live-region announcement.
- **Rows:** one user-facing fact per row, 13px/1.45, with a 64px 11px time column and a 28px minimum
  row. Rows group by run with 12px of space and a 1px divider. No monospace, no zebra, no cards.
- **Error row:** `ThemeErrorGroundBrush` with a 3px `ThemeErrorBrush` left rule and the word `Error`.
  The page's local failure line stays. A provider unavailable at startup is one error row and a
  problem count, not a strip repeated on every screen.
- **Warning row:** a quiet left rule and the word `Warning`. It carries a degraded fact the run
  continued past and the user can act on or must know, such as fallback voices covering chunks or a
  preview warm-up that skipped voices. It names no id, service, path, or stack. Problems keeps
  Warning and Error, and a Warning never expands a collapsed dock; only an Error does.
- **History:** the current session, 500 entries. A new book adds a divider, never a clear. The body is
  focusable and selectable; `Ctrl+C` copies. Text selection uses the platform selection visual, not the
  accent selection fill.
- **Follow:** new rows keep the latest row visible while following. A manual scroll up pauses follow
  and shows `Jump to latest`; an Error expands a collapsed dock but never moves the scroll, and a
  Warning leaves the dock as it is.
- **Completion receipt:** after a conversion the last row names the book output folder and offers
  `Open folder` and `Copy path`. It stays until the next run.
- **Access:** the header exposes expanded/collapsed; the body scrolls with PageUp, PageDown, Home, and
  End; stage changes and failures are announced once; the worker load is not.
- **Sources:** the dock reads an in-memory Activity stream, never the diagnostic log file. Activity
  rows carry no raw voice id, service name, UUID, or stack trace. (ADR-0076, ADR-0077)

### Named Rules
**The One Live Owner Rule.** A live operation appears in one place: the dock header. The page owns
its gate, and the rail owns place and one state phrase. No fact is restated on a second surface.

**The Operable Log Rule.** The Activity body must scroll, focus, select, copy, and keep its history.
A log that cannot be operated is a picture of a log.

**The Truthful Progress Rule.** Show a percentage only when a producer reports it. When progress is
opaque, show the stage and elapsed time. Never animate a number forward.

**The Receipt Rule.** Every long run ends with what it produced, how long it took, and where it went.
A completion message without a destination is unfinished.

## Do's and Don'ts

### Do:
- **Do** read every colour through a `DynamicResource` from `Theme.Light.xaml` or `Theme.Dark.xaml`; a
  literal colour in a view is a bug.
- **Do** use the token table; adding a colour means adding a row to it first.
- **Do** use `SecondaryButton` for every action that is not the screen's primary action.
- **Do** keep disabled text at the disabled-ink value on the disabled fill.
- **Do** show a role's voice as `[F] Edge-Ava`, using the catalog display name and metadata gender.
- **Do** draw the selected role and its current voice with the same accent fill and bold text.
- **Do** make hover a fill wash that reserves its space; nothing appears, moves, or outlines on hover.
- **Do** show a focus ring only when focus arrived from the keyboard.
- **Do** keep the picker's scroll position across a role change; the picker title names the role's current voice, so the table never moves to find it.
- **Do** keep the catalog across an import and across a fresh launch.
- **Do** keep live work in the Activity dock; the page keeps its primary action, its gate, and its
  local failure line.
- **Do** show a stage and elapsed time when progress is opaque; show a percentage only when a producer
  reports it.
- **Do** show the BookNLP worker's private memory and CPU while offline analysis runs.
- **Do** end a long run with a receipt naming the output folder and offering `Open folder` and
  `Copy path`.
- **Do** define `synthesis chunk` once where its count appears.

### Don't:
- **Don't** show a raw voice id or a raw service name such as "Microsoft Server Speech Text to
  Speech Voice (en-US, AvaNeural)" in the interface.
- **Don't** fill a disabled control with white text on a pale grey fill.
- **Don't** add shadows, gradients, or a second accent hue.
- **Don't** paint a provider tint under a row area; it belongs to the header band.
- **Don't** use red for anything but failure.
- **Don't** clear the voice catalog when a new book is imported.
- **Don't** let the picker open with empty columns while a refresh runs; publish the cached catalog
  first.
- **Don't** draw an outline on a hovered row, or let hover change a row's geometry.
- **Don't** repeat a value already visible in a row in its tooltip; a tooltip carries a reason or a
  voice characteristic.
- **Don't** repeat live status on the page, in a rail entry, or in a bottom strip.
- **Don't** parse the diagnostic log into the dock, or put raw ids, service names, UUIDs, or stack
  traces in Activity.
- **Don't** use monospace in the dock, or the accent selection fill for text selection.
- **Don't** show a percentage for the opaque BookNLP analysis phase.
- **Don't** rely on colour alone for the current voice, the lock, or a failure; pair it with text or
  a border.
