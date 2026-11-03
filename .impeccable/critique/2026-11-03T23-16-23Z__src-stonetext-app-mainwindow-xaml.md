---
target: src/StoneText.App/MainWindow.xaml
total_score: 18
max_score: 32
na_heuristics: 7,10
p0_count: 0
p1_count: 2
target_identity: "file:C:\\projects\\_hobby\\StoneText\\src\\StoneText.App\\MainWindow.xaml"
target_fingerprint: "sha256:598de0ffb22a9fe353b1675f83140d7447b43bb50230521b57902518ef1466f4"
target_path: "C:\\projects\\_hobby\\StoneText\\src\\StoneText.App\\MainWindow.xaml"
timestamp: 2026-11-03T23-16-23Z
slug: src-stonetext-app-mainwindow-xaml
---
Method: dual-agent (A: CritiqueDesign · B: CritiqueDetector)

## Design Health Score

| # | Heuristic | Score | Key Issue |
|---|-----------|-------|-----------|
| 1 | Visibility of System Status | 3 | Readiness, Randomize count and CPU plan sentence are present, but the role's current voice can sit hidden behind a filter and only the picker title names it. |
| 2 | Match System / Real World | 2 | "Other accents", "in use · Zoe", "Only a female fallback voice can be picked" are system words, not a listener's words. |
| 3 | User Control and Freedom | 3 | Randomize never moves a manual choice, filters and Reset are reversible, but taking a held voice unassigns its previous holder with no undo. |
| 4 | Consistency and Standards | 3 | One flat tonal system, one accent meaning, but the selected role and the current voice draw the identical rectangle. |
| 5 | Error Prevention | 2 | A refused row disables only its name and leaves Play live; a Settings refusal is one line that is easy to miss. |
| 6 | Recognition Rather Than Recall | 1 | The selected role lives in a thin strip and a title line; the user must hold it in mind while scanning three columns of small rows. |
| 7 | Flexibility and Efficiency | n/a | Single-task workshop; efficiency is Randomize plus filters, not accelerators. |
| 8 | Aesthetic and Minimalist Design | 2 | Every provider, section and row renders under one scroll at once; an unavailable provider still holds a third of the width. |
| 9 | Error Recovery | 2 | A refusal is stated once, but strike, dim and red strike overlap as three different "no" marks. |
| 10 | Help and Documentation | n/a | No help surface in scope; purpose lines and the status bar carry guidance. |
| **Total** | | **18/32** | **Acceptable (56%)** | 

## Design Specificity Verdict

**LLM assessment (Assessment A):** Highly specific. The role list plus the fixed three-provider picker, female-above-male sections, the one mark per row and the cast-readiness gate encode StoneText's narrator / character / fallback model; an unrelated app could not reuse this screen unchanged. The shell is a generic master-detail layout, and that is the part that reads category-interchangeable; the content and vocabulary are bespoke.

**Deterministic scan (Assessment B):** `impeccable detect --json src/StoneText.App/MainWindow.xaml` exited 0 with `[]` — zero findings. The detector reads web markup and has no rules for XAML, so an empty result is not a clean bill of health for this target.

**Visual overlays:** not injected. The target is a native WPF window: no URL, no DOM, no CDP port, no live server. Visual evidence is the source plus the user's previous-build captures; a headless screenshot here yields blank WPF frames.

## Overall Impression

The change under review fixed the two things that made this screen feel hostile: the table no longer jumps when the role changes, and one refusal sentence no longer repeats on thirty rows. What is left is density and legibility, not structure. The single biggest opportunity: make the picker state readable at a glance with words, not with three competing decorations.

## What's Working

1. **Stability as a rule.** A role switch restates marks and moves nothing (`DESIGN.md:274-278`); the current voice is named in the title so a filter cannot hide it from memory.
2. **One meaning per decoration.** Flat tonal system, one accent that means selection, red reserved for failure (`DESIGN.md:185-197`); focus rings are reserved so a row never shifts on focus.
3. **Honest Settings.** Commit on blur or Enter, restart still named, a refusal keeps every edit and leaves the file alone (`SettingsViewModel.cs` commit path).

## Priority Issues

**[P1] The picker is a wall of rows at the minimum window width.**
At 1100px each provider column is about 180px and every row of every column renders under one scroll; an unavailable provider keeps a disabled, empty column, so a third of the width can be dead weight while dozens of rows compete.
Why it matters: casting is a scan-and-choose task; when everything is visible, nothing is findable, and the disabled column reads as a bug.
Fix: collapse an unavailable column to its band (name + reason, no body), and consider a ranked "suggested for this role" first section instead of the flat catalog.
Suggested command: `$impeccable distill`.

**[P1] Taking a held voice destroys the other role's assignment without warning.**
Clicking a row marked `in use · Zoe` reassigns the voice and leaves the previous manual holder unassigned; nothing names the loss at the moment it happens.
Why it matters: the mark is subtle and the readiness sentence changes behind the user's back, so the cost surfaces later as "Not ready".
Fix: name the loser in the picker's one-line area after the take ("Taken from Unknown speaker"), or offer an inline undo.
Suggested command: `$impeccable clarify`.

**[P2] The mark alphabet is denser than the eye can decode.**
Struck name = reserved or unusable, dimmed = out of the fallback row's scope, red strike = preview failed, plus `in use · holder` in the middle slot. Three of those are negative states carried by the same decoration class.
Why it matters: the user cannot tell "someone has it" from "you may not have it" from "it is broken" without hovering, and tooltips are undiscoverable.
Fix: give each state a two-word text tag (`taken`, `reserved`, `failed`) and keep strike only for "cannot pick".
Suggested command: `$impeccable polish`.

**[P2] One invalid Settings field blocks every other field's write.**
A commit reads all five fields, so a stray character in one box silently refuses a valid edit in another.
Why it matters: auto-save promised "change it and it is saved"; a sibling typo breaks that promise without the user touching that field.
Fix: commit only the field that changed, validating the rest from the loaded document.
Suggested command: `$impeccable harden`.

**[P2] Selected role and current voice are the same rectangle.**
`DESIGN.md:288-290` pins this deliberately, but on a screen with two nested selections the eye cannot tell which fill is "the role" and which is "the voice".
Fix: keep the fill for the voice and give the role a left rule plus tint, or invert one of them.
Suggested command: `$impeccable layout`.

## Persona Red Flags

**Alex (power user):** no cascade or bulk assignment; arrow keys are trapped inside one gender section, so crossing from female to male voices takes a fresh click; "Randomize will fill 4 roles" names no roles, so Alex cannot predict the pass.

**Jordan (first-timer):** "Not ready: Narrator, Unknown speaker" states a verdict with no next action; the fallback rows appear among ordinary roles with no explanation until one is selected; the preference editor materialises only after a role is selected, so the first click teaches nothing.

**Sam (accessibility):** the state of a row exists only in its accessible name and in decoration; dim and strike are not announced as words; the scrollbar is thin; a truncated row leans on a tooltip.

## Minor Observations

- The three accent checkboxes show the default selection with no line explaining what they scope; the first surprise is an empty column.
- `Preparing` / `Play` / `Stop` changing label widths makes rows twitch in a table that is otherwise perfectly still.
- The "Characters" separator is drawn inside the first character's row, so it reads like part of that role.
- "Fallback female" / "Fallback male" are the only rows that state a rule once above the columns; ordinary roles have no equivalent hint.

## Questions to Consider

1. If the table never moves, why show every voice at once instead of a short list for the selected role with "show all" behind it?
2. What if the fallback rows only appeared when a participating provider actually requires fallback voices?
3. Could readiness itself drive the picker — one "next deficient role" action instead of a status sentence?

## Run Notes

- Target slug: `src-stonetext-app-mainwindow-xaml`; ignore file: absent.
- Assessments ran as two isolated sub-agents; A returned before B's output entered this context.
- CLI detector: exit 0, `[]`; no rule coverage for XAML, treated as low signal.
- Browser visibility, live server, overlay injection: all skipped — native WPF surface, no DOM or CDP.
- Fallback visual signal: source review of `MainWindow.xaml` / `CastingStyles.xaml` against `DESIGN.md` plus the user's previous-build captures.
