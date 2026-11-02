# Dark is the default theme, and a toggle selects Light

v4 pinned the Fluent theme to Light and shipped no dark mode
([ADR-0017](0017-light-look-is-fluent-pinned-light.md)). 4.1.0 sets `Application.ThemeMode` to
`Dark` at startup and offers one rail toggle that switches to `Light` and back; the choice is saved
in `<DATA>/window.json` and the Windows theme is still never consulted. Fluent keeps ownership of
the control look, so the change stays a property value plus a mode-aware palette for the five
app-owned colours.

Following the Windows theme, or a third `System` state, was rejected: a first run on a Light Windows
host would not be dark, and the window has no control for one. Hand-rolled dark templates or a theme
library lose for the reasons ADR-0017 gave.

The focus ring, dividers, and provider column grounds stop being literals; each needs a Light and a
Dark value or dark mode shows white column blocks and invisible dividers. `<DATA>/window.json`
becomes window state rather than placement only, and a file without `themeMode` reads as Dark, so an
existing install upgrades silently. The saved mode applies before the first window renders, so Light
does not flash Dark. Neither mode follows Windows high contrast, ADR-0017's limit carrying forward;
OS-owned surfaces keep the Windows theme. An unreadable or unwritable file leaves the default or
session mode in place, silently. The mode is proven by the toggle's accessible name, a restart, the
store tests, and a manual look.
