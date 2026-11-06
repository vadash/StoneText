# Voice screen review list and docked save

The Voice screen's clip review is a single chronological virtualized list: each row shows its index, start time, duration, editable transcript, play control, Keep checkbox, and one Golden star. Every row arrives unkept with no Golden star; keeping a row makes the first kept row golden, unkeeping the starred row moves the star to the first kept row, transcript edits commit on lost focus or Enter and write `ref_text` verbatim without re-running STT, and Save writes kept rows only so the unreviewed tail of a 500-plus chapter costs nothing. The save bar (kept and golden counts, name, gender, accent, note, Save) is a docked footer outside the scroll viewport, enabled at two or more kept clips with a golden and a name. No waveform, reorder, filter, or bulk action ships in v1.

## Considered Options

- Save behind the scroll or on a second stage: rejected, users stop at 20–30 rows and must never hunt for Save in a 500-plus list.
- Docked footer plus defaults-carry: picked, the list owns the scroll and Save stays pinned and live-counted.
