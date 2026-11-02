# Preview audio is cached under the data root as derived data

A preview synthesized on every click costs seconds per voice, so v4 generates the fixed preview
sentence for every catalog voice ahead of time and keeps the audio under
`<data>/previews/<provider>/`, keyed by provider, voice id, catalog package revision, worker runtime
revision, device mode, and the sentence. A hit plays at once; a miss synthesizes on demand. The area
is derived data, not user data and not conversion work: nothing in the voice area or the work tree
depends on it, so cleanup and discard never touch it, an application upgrade keeps it because the
data folder is untouched ([ADR-0016](0016-custom-voices-live-under-the-data-root.md)), and deleting
it costs one warm-up.

The application folder was rejected: it is lost on every upgrade, and the portable bundle's files
are hard-linked immutable assets ([ADR-0009](0009-hardlink-staging.md)), which a per-machine cache
is not. The conversion work tree, where previews lived, exists only while a book is imported and is
deleted with the conversion, so every book paid the whole cost again — preview now needs no imported
book.

Warm-up is a background pass that follows the conversion's synthesis groups, one provider at a time
inside a group at that provider's request width, releasing its workers at the batch boundary and
paused while a conversion runs, and scoped to the accent-selected voices plus the voices the cast
holds ([ADR-0027](0027-preview-warm-up-is-scoped-by-the-accent-selection.md)); the Edge share needs
the network, so a smoke proof of warm-up uses the fixture worker and says so.
