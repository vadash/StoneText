# The voice catalog survives an import and publishes from cache

A new import and a completed conversion each cleared the in-memory catalog, so the Casting picker
opened with empty provider columns until the user pressed Refresh voices, and a fresh process could
not show any provider's rows until the startup read finished. The catalog is not a book fact: it
says which voices exist across the providers, and the cast is judged against it whether or not a
book is loaded. The import now clears the cast and the analysis only; the reset and the recovery
restore keep the catalog too, and a completed read saves the merged catalog with its per-provider
revisions under `<DATA>/catalog/voices.json`. A launch with no unfinished conversion publishes that
cache before any screen reads the book, so the picker has rows on its first frame; the automatic
startup read still replaces it, and a read that lands no fresh provider leaves the saved cache
alone. A recovery launch deliberately does not publish the cache, because a resume must still fail
visibly when a catalog read fails rather than synthesizing from stale display data.

The cache is derived and expendable: a missing, corrupt, or unreadable file is no cache, never a
startup failure. The guards are `CatalogCacheTests`, `CastStateTests.A_new_import_resets_the_cast_state`,
the failed-refresh case in `PreviewStartupTests`, and the `CastingManual` smoke run.
