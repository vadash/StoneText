---
name: StoneText
description: A four-step audiobook workshop for one book at a time.
colors:
  ink: "#1b1b1b"
  ink-muted: "#5a5a5a"
  surface: "#ffffff"
  rail-active: "#eaf2fb"
  rail-hover: "#f0f0f0"
  accent: "#0f6cbd"
  accent-hover: "#115ea3"
  accent-pressed: "#0d4f8c"
  on-accent: "#ffffff"
  control: "#ffffff"
  control-hover: "#f3f3f3"
  control-pressed: "#e8e8e8"
  control-border: "#d0d0d0"
  disabled: "#e6e6e6"
  disabled-ink: "#5f5f5f"
  current-choice-ground: "#d3e7fd"
  current-choice-border: "#0f6cbd"
  edge-ground: "#eaf3fb"
  other-provider-ground: "#e9f5ea"
  divider: "#c8c8c8"
  danger: "#c42b1c"
  danger-ground: "#fdf3f2"
  ink-dark: "#f2f2f2"
  ink-muted-dark: "#b0b0b0"
  surface-dark: "#262626"
  rail-active-dark: "#1d2a36"
  rail-hover-dark: "#2a2a2a"
  accent-dark: "#1f6fbf"
  accent-hover-dark: "#2a7fd3"
  accent-pressed-dark: "#195a9b"
  control-dark: "#333333"
  control-hover-dark: "#3d3d3d"
  control-pressed-dark: "#4a4a4a"
  control-border-dark: "#4d4d4d"
  disabled-dark: "#2b2b2b"
  disabled-ink-dark: "#a6a6a6"
  current-choice-ground-dark: "#1a4468"
  current-choice-border-dark: "#4cc2ff"
  edge-ground-dark: "#17303f"
  other-provider-ground-dark: "#173324"
  divider-dark: "#3a3a3a"
  danger-dark: "#ff99a4"
  danger-ground-dark: "#3a1d1d"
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
    backgroundColor: "{colors.accent}"
    textColor: "{colors.on-accent}"
    rounded: "{rounded.control}"
    padding: "6px 16px"
    height: "32px"
  primary-button-hover:
    backgroundColor: "{colors.accent-hover}"
    textColor: "{colors.on-accent}"
    rounded: "{rounded.control}"
  primary-button-disabled:
    backgroundColor: "{colors.disabled}"
    textColor: "{colors.disabled-ink}"
    rounded: "{rounded.control}"
  secondary-button:
    backgroundColor: "{colors.control}"
    textColor: "{colors.ink}"
    rounded: "{rounded.control}"
    padding: "6px 16px"
    height: "32px"
  secondary-button-hover:
    backgroundColor: "{colors.control-hover}"
    textColor: "{colors.ink}"
    rounded: "{rounded.control}"
  danger-button:
    backgroundColor: "transparent"
    textColor: "{colors.danger}"
    rounded: "{rounded.control}"
    padding: "6px 16px"
    height: "32px"
  text-field:
    backgroundColor: "{colors.control}"
    textColor: "{colors.ink}"
    rounded: "{rounded.control}"
    padding: "4px 6px"
    height: "30px"
  empty-state-card:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.ink}"
    rounded: "{rounded.card}"
    padding: "24px"
  picker-row-current:
    backgroundColor: "{colors.current-choice-ground}"
    textColor: "{colors.ink}"
    rounded: "{rounded.control}"
    padding: "3px 4px"
---

# Design System: StoneText

## Overview

**Creative North Star: "The Quiet Workshop"**

StoneText is a workbench, not a showcase. One book moves left to right through four numbered steps, and the screen shows only the current step's work: import, review, cast, convert. The rail is the map; the page is the bench. Density is moderate because the work is long-running, but the surfaces stay calm so the reader can compare voices, names, and chapters without decoration competing for attention.

The system is flat by design. Depth is tonal: a provider column is tinted at rest, the selected role is tinted and edged, and the current voice keeps an accent ring. There are no shadows, no gradients, and no second accent. Windows Fluent supplies the baseline control geometry; every colour the app owns lives in `Theme.Light.xaml` and `Theme.Dark.xaml` and is read through a `DynamicResource`.

**Key Characteristics:**
- One accent, used for the primary action, the active step, and the current choice.
- Dark is the startup theme; light is a complete second palette, not a filter.
- Flat surfaces with 1px dividers, 4–8px corners, and short, direct copy.
- Selection is a drawn rectangle: a filled ground plus a 2px accent outline that stays for as long as the row is selected, independent of keyboard focus.
- Provider identity is colour plus name: Edge is blue, other providers are green.
- Every state that matters is text or a border, never colour alone.

## Colors

The palette is a Microsoft Fluent blue on near-neutral paper, with a green ground reserved for non-Edge providers.

### Primary
- **Workshop Blue** (`#0f6cbd` light, `#1f6fbf` dark): the one action accent. It fills the primary button, the active rail border, and the current-choice ring. Hover and pressed steps are the same hue at `#115ea3` / `#0d4f8c` (light) and `#2a7fd3` / `#195a9b` (dark).
- **Paper White** (`#ffffff` light, `#262626` dark): the window and card ground. Cards are told apart from the page by a 1px divider, not by a shadow.

### Secondary
- **Provider Blue** (`#eaf3fb` light, `#17303f` dark): the Edge picker columns.
- **Provider Green** (`#e9f5ea` light, `#173324` dark): every other provider's picker columns.

### Neutral
- **Ink** (`#1b1b1b` light, `#f2f2f2` dark): primary text.
- **Muted Ink** (`#5a5a5a` light, `#b0b0b0` dark): purpose lines, status lines, accents, and provenance.
- **Control Fill** (`#ffffff` / `#333333`), **Control Hover** (`#f3f3f3` / `#3d3d3d`), **Control Pressed** (`#e8e8e8` / `#4a4a4a`): secondary buttons and text fields.
- **Control Border** (`#d0d0d0` / `#4d4d4d`): one-pixel outlines.
- **Disabled Fill** (`#e6e6e6` / `#2b2b2b`), **Disabled Ink** (`#6b6b6b` / `#9a9a9a`): a disabled control still reads.
- **Divider** (`#c8c8c8` / `#3a3a3a`): rail edge, section rules, card outlines.
- **Current Choice Ground** (`#d3e7fd` / `#1a4468`) and **Current Choice Border** (`#0f6cbd` / `#4cc2ff`): the selected role row and the one voice that belongs to that role. The ground is deliberately darker than the provider grounds so the rectangle reads as a selection, not as a provider tint, and secondary text still clears 4.5:1 on it.

### Named Rules
**The One Accent Rule.** Workshop Blue marks the primary action, the active step, the selected role, and its current voice. It never fills a card, a header, or more than a thin border. Its rarity is what makes the current choice legible.

**The Provider Ground Rule.** A picker column's ground is a provider fact, not decoration. Edge columns are blue-tinted; every other provider is green-tinted. No column may use the accent as its ground.

## Typography

**Display Font:** Segoe UI (with Segoe UI Variable, sans-serif fallback)
**Body Font:** Segoe UI (same stack)

**Character:** The Windows system face at small sizes: quiet, familiar, and readable for long work sessions. Hierarchy comes from weight and size, never from a second family.

### Hierarchy
- **Display** (600, 24px, 1.2): the page title ("Book", "Review", "Casting", "Conversion").
- **Headline** (600, 16px, 1.3): an empty-state title.
- **Title** (600, 14px, 1.3): section titles such as "Roles" and "Chapters".
- **Body** (400, 12–13px, 1.4): instructions, role names, and voice rows.
- **Label** (600, 11px, 1.2): step labels and field labels; no uppercase tracking.

### Named Rules
**The No Display Face Rule.** A second typeface is never introduced for product UI. Personality lives in spacing, borders, and copy.

## Layout

The window is a fixed 240px rail and a flexible work area, with 20px of page padding and a 4px spacing rhythm that steps to 8, 12, 16, and 24. The rail holds the four numbered steps, then a divider, then Settings, then the theme toggle pinned to the bottom. Each step entry carries its own status line; the active entry is tinted and marked with a 3px accent rule.

The Casting screen is intentionally bounded rather than page-scrolling: a 260px role list on the left, a selected-role strip above the picker, and six equal picker columns on the right. The role list and each picker column scroll on their own vertical bar; the page never scrolls sideways. The minimum window is 1100×700 so the six columns keep their readable width.

## Elevation & Depth

There are no shadows. A card is a 1px divider on the page ground; a notice is a 6px-radius outline; a failure is a 3px red left rule on a tinted ground. The selected role and its current voice are the only elements that get a second outline, and each reserves it in both rest and selected state so the row never shifts. This is a flat, tonal system and must stay flat.

### Named Rules
**The Flat-By-Default Rule.** Surfaces are flat at rest. A border, tint, or 2px ring appears only to state a selection, a provider, or a failure.

## Shapes

Controls and text fields use 4px corners. Notices and rail items use 6px. Empty-state cards use 8px. Focus rings are 2px and sit outside the control's own border. Provider columns are rectangular with a 1px outline and 8px inner padding; their rows are not boxed, so the column reads as one stack.

## Components

### Buttons
- **Shape:** 4px corners, 32px minimum height, `16px 6px` padding, one-pixel border.
- **Primary:** Workshop Blue fill with on-accent white text; hover and pressed darken the same hue. Disabled uses the disabled fill and disabled ink; white text on a pale fill is forbidden.
- **Secondary:** control fill with ink text and a control border; hover and pressed step through the control ramp. Every non-primary action uses this style, never the framework default.
- **Danger:** transparent fill, danger ink and border; hover uses the danger ground. Used for merge, discard, and other destructive actions.
- **Focus:** a 2px Workshop Blue ring outside the border, visible only for keyboard focus.

### Text Fields
- **Style:** control fill, 1px control border, 4px corners, 30px minimum height, 6px horizontal padding.
- **Focus:** the same field chrome with the theme focus ring; the caret uses the ink colour.
- **Disabled:** the disabled fill and disabled ink, so the value stays readable.

### Picker Column
- **Ground:** Edge blue tint or other-provider green tint, 1px divider outline, 8px padding.
- **Header:** provider and gender at 12px SemiBold; an unavailable provider states its reason below the title in muted ink.
- **Rows:** one play control, one voice name, and one detail line. Rows scroll inside the column and never sideways.
- **Current choice:** the row gets the current-choice ground, a 2px current-choice border, and bold text. The border is transparent at rest, so selection never moves the stack. The picker scrolls that row into view when the role changes.

### Role Row
- **Content:** role name and provenance on line one; the assignment and preference chip on line two.
- **Assignment:** `[F] Phonon-Lena` — the metadata gender tag, the provider's product name, and the catalog display name. The voice id is identity, never display text.
- **Selection:** a filled rectangle — the current-choice ground plus a 2px current-choice border with 4px corners — drawn for the whole time the role is selected, so it survives the click that moves focus into the picker. Keyboard focus brightens the same outline instead of replacing it. Hover is a control-hover wash underneath the selection. The row is never given its own checkbox.

### Rail
- **Style:** transparent at rest, 6px corners, 3px left rule, 12px by 8px padding.
- **Active:** rail-active tint and a Workshop Blue left rule.
- **Status:** the second line is 11px muted ink and always states the step's real state.

## Do's and Don'ts

### Do:
- **Do** read every colour through a `DynamicResource` from `Theme.Light.xaml` or `Theme.Dark.xaml`; a literal colour in a view is a bug.
- **Do** use `SecondaryButton` for every action that is not the screen's primary action.
- **Do** keep disabled text at the disabled-ink value on the disabled fill.
- **Do** show a role's voice as `[F] Phonon-Lena`, using the catalog display name and metadata gender.
- **Do** keep the catalog across an import and across a fresh launch; a voice list describes the providers, not the book.
- **Do** draw the selected role as a filled, 2px-outlined rectangle that stays visible while the picker holds focus.
- **Do** highlight the selected role's picker cell with the current-choice ground and border, and scroll it into view.

### Don't:
- **Don't** show a raw voice id or a raw service name such as "Microsoft Server Speech Text to Speech Voice (en-US, AvaNeural)" in the interface.
- **Don't** fill a disabled control with white text on a pale grey fill.
- **Don't** add shadows, gradients, or a second accent colour.
- **Don't** clear the voice catalog when a new book is imported.
- **Don't** let the picker open with empty columns while a refresh runs; publish the cached catalog first.
- **Don't** rely on colour alone for the current choice, the lock, or a failure; pair it with text or a border.
