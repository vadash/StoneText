---
status: accepted
date: 2026-11-01
---

# Preview audio is cached under the data root as derived data

A preview synthesized on every click costs seconds per voice, so v4 generates the fixed preview
sentence for every catalog voice ahead of time and keeps the audio under `<data>/previews/<provider>/`,
keyed by provider, voice id, catalog package revision, worker runtime revision, device mode, and
the sentence. A hit plays at once; a miss synthesizes on demand. The area is derived data, not
user data and not conversion work: nothing in the voice area or the work tree depends on it, so
cleanup and discard never touch it, an application upgrade keeps it because the data folder is
untouched (ADR-0016), and deleting it costs one warm-up.

## Considered options

- The application folder: lost on every upgrade, and the portable bundle's files are hard-linked
  immutable assets (ADR-0009), which a per-machine cache is not.
- The conversion work tree, where previews live today: it exists only while a book is imported and
  is deleted with the conversion, so every book pays the whole cost again.

## Consequences

- Preview no longer needs an imported book.
- Warm-up is a background pass at each provider's own lane width, paused while a conversion runs;
  the Edge share needs the network, so a smoke proof of warm-up uses the fixture worker and says so.
