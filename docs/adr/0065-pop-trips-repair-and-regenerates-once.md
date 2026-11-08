# A committed chunk that trips the pop detector is regenerated once with the same voice.

`CommittedAudio.Verify` checks format, duration, and identity, never content, so the full-scale
15 ms transient of 2026-11-08 committed cleanly. The detector from that incident (isolated
>=15000 peak, concentrated loud samples, quiet 200 ms window) now gates the commit: a trip
returns the existing `Repair` verdict instead of `Accepted`, and the run re-synthesizes the
chunk once with the same voice. A second trip keeps the first attempt and warns by chunk id.
Fallback voices stay reserved for provider failures; a pop is not a voice failure.

The gate needs decoded PCM, so `Verify` takes the `ISampleDecoder` seam and scans only a fresh
commit: audio a resume finds on disk is recorded evidence and is reused as it is, so a kept first
attempt is never re-scanned into another regeneration. The warning lands on the run's stage line
and in the log, naming the chunk, because the committed defect is what a listener will hear and it
must stay visible after the work tree is gone.
