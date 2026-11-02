---
status: accepted
date: 2026-11-02
---

# Dark is the default theme, and a toggle selects Light

v4 pinned the Fluent theme to Light and shipped no dark mode (ADR-0017). Users asked for a dark
look by default, so 4.1.0 sets `Application.ThemeMode` to `Dark` at startup and offers one rail
toggle that switches to `Light` and back; the choice is saved in `<DATA>/window.json` and the
Windows theme is still never consulted. Fluent keeps ownership of the control look, so the change
stays a property value and a mode-aware palette for the five app-owned colours.

## Considered options

- Follow the Windows theme, or offer a third `System` state: a first run on a Light Windows host
  would not be dark, and a third state needs a control the window does not have.
- Hand-rolled dark templates or a theme library: the reason ADR-0017 rejected both still holds.

## Consequences

- ADR-0017 is superseded; its high-contrast limit carries forward unchanged, so neither mode
  follows Windows high contrast.
- The focus ring, dividers, and provider column grounds stop being literals; each has a Light and a
  Dark value, or dark mode shows white column blocks and invisible dividers.
- `<DATA>/window.json` becomes window state rather than placement only. A file without
  `themeMode` is not corrupt: it reads as Dark, so an existing installation upgrades silently.
- The saved mode applies before the first window renders, so a Light choice does not flash Dark.
- Windows-owned surfaces, the OS file picker and the startup fatal box, keep the Windows theme, so
  a Light Windows session shows them Light beside a Dark app.
- Theme is cosmetic state: an unreadable or unwritable file leaves the default or the session mode
  in place, silently.
- No automated run reads WPF pixels. The mode is proven by the toggle's accessible name, a
  restart, the store tests, and one manual look at both modes.
