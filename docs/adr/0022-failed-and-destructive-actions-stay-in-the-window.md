# A failed or destructive action stays in the window

v4 deletes every app-owned modal, so a failure arrives as a non-modal failure line on the screen that
owns the action — import and analysis on Book; refresh, preview, and assignment on Casting; conversion
on Conversion — with the bottom status line carrying the latest reason and naming the screen that
holds it. A drop or `Import` over a book that has analysis or a cast stages an in-window replace bar
naming both books, and nothing clears until `Replace` is pressed. The startup fatal keeps its message
box because no window exists yet to hold a line, and the OS file picker is a system dialog, not an app
modal, so it stays.

A `MessageBox` was rejected: it steals focus, UIA cannot address its text, and a smoke run cannot read
it as a line. An app-owned confirmation dialog is the modal v4 deletes and the surface most likely to
trap a keyboard user. Every failure therefore needs an owning screen and a line; a failure with no
screen is an unfinished design.
