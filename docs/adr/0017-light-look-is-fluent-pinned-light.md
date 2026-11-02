---
status: superseded by ADR-0023
date: 2026-11-01
---

# The light look is the built-in Fluent theme pinned Light

v4 overhauls the screens, and .NET 10 ships a Fluent theme for WPF behind `Application.ThemeMode`,
which is still marked experimental (`WPF0001`). The decision is to set `ThemeMode.Light` once at
startup, suppress that one warning in the project file, and ship no dark mode: the application
never follows the Windows dark setting. Fluent gives the largest visual change for the least XAML
we own, and if the API moves the exposure is one line.

## Considered options

- Hand-rolled styles over the default Aero2 look: no experimental API, but every control template
  becomes ours to write and keep.
- A theme library (WPF-UI, ModernWpf): a NuGet dependency in a bundle that pins every component,
  plus a dark mode we would have to switch off.

## Consequences

- Every control is restyled, so the smoke samples that read the screen are re-recorded from real
  runs; the `AutomationId`s live on `Label` and `Button` elements and survive the restyle.
- A dark mode, if ever wanted, is a product decision for a later draft, not a flag.
- Windows high contrast is not followed. A high-contrast Windows session still sees the pinned
  Light look, because the theme draws its own palette over the system one; that is the known limit
  of this decision and U9 records it, rather than an adaptation the app promises.
