---
status: accepted
date: 2026-11-01
---

# A failed or destructive action stays in the window

v4 deletes every app-owned modal, so a failure can no longer arrive as a message box: each one is a
non-modal failure line on the screen that owns the action — import and analysis on Book, refresh,
preview, and assignment on Casting, conversion on Conversion — with the bottom status line carrying
the latest reason and naming the screen that holds it. A destructive action follows the same rule:
a drop or `Import` over a book that has analysis or a cast stages an in-window replace bar naming
both books, and nothing clears until `Replace` is pressed. The startup fatal keeps its message box
because no window exists yet to hold a line, and the OS file picker is a system dialog, not an app
modal, so it stays.

## Considered options

- A `MessageBox`, the shipped behavior: it steals focus, UIA cannot address its text, and a smoke
  run cannot read it as a line.
- An app-owned confirmation dialog: the modal v4 deletes, and the surface most likely to trap a
  keyboard user.

## Consequences

- Every failure needs an owning screen and a line; a failure with no screen is an unfinished design.
- A drop can no longer silently discard minutes of analysis, and the import gate's own reason stays
  readable on the same line the user acts from.
